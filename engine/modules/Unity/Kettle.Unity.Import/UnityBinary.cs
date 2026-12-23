using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Kettle.Unity.Import;

/// <summary>A large array of numbers from a binary file, kept as its bytes (a heightmap, a texture's pixels).</summary>
public sealed class YBlob : YNode
{
    public readonly byte[] Bytes;
    public readonly string ElementType;
    public readonly int ElementSize;
    public YBlob(byte[] bytes, string type, int size) { Bytes = bytes; ElementType = type; ElementSize = size; }
    public override int Count => ElementSize == 0 ? 0 : Bytes.Length / ElementSize;
}

/// <summary>
/// Unity's binary serialized files (version 17 to 22, as the editor writes assets such as terrain data when
/// they're too big for text), read through the type tree each file carries: every object becomes the same mapping
/// the YAML reader makes, with large number arrays kept as <see cref="YBlob"/>. The type tree's names come from the
/// file or from Unity's table of common names (a public list of strings, reproduced here by name).
/// </summary>
public static class UnityBinary
{
    public static bool Is(ReadOnlySpan<byte> head)
    {
        if (head.Length < 48) return false;
        uint version = BinaryPrimitives.ReadUInt32BigEndian(head[8..]);
        return version is >= 9 and <= 30 && !head[..5].SequenceEqual("%YAML"u8);
    }

    sealed class Node { public int Level; public string Type, Name; public int Size; public int Flags; public bool IsArray; public readonly List<Node> Children = new(); }

    public static List<UnityObject> Read(byte[] data, string source)
    {
        var r = new Reader(data) { BigEndian = true };
        uint metaSize = r.U32(); long fileSize = r.U32(); uint version = r.U32(); long dataOffset = r.U32();
        if (version < 17) throw new FormatException($"{source}: serialized file version {version} is older than this reader knows");
        byte endian = 0;
        if (version >= 9) { endian = r.U8(); r.Skip(3); }
        if (version >= 22) { metaSize = r.U32(); fileSize = r.I64(); dataOffset = r.I64(); r.I64(); }
        r.BigEndian = endian != 0;
        string unityVersion = r.CString();
        r.I32();   // platform
        bool typeTree = r.U8() != 0;
        if (!typeTree) throw new FormatException($"{source}: no type tree (a player build's file); only the editor's assets can be read");
        int typeCount = r.Count();
        var types = new List<(int classId, Node root)>();
        for (int t = 0; t < typeCount; t++)
        {
            int classId = r.I32();
            r.U8();   // stripped
            short scriptIndex = r.I16();
            if (classId == 114 || scriptIndex >= 0 || classId < 0) r.Skip(16);
            r.Skip(16);   // type hash
            types.Add((classId, ReadTree(r, version, source)));
            if (version >= 21) { int deps = r.I32(); r.Skip(deps * 4); }
        }
        int count = r.Count();
        var table = new List<(long pathId, long start, int typeIndex)>(count);
        for (int i = 0; i < count; i++)
        {
            r.Align(4);
            long pathId = r.I64();
            long start = version >= 22 ? r.I64() : r.U32();
            r.U32();   // size
            table.Add((pathId, start, r.I32()));
        }
        // then the scripts the file names, and the other files its references point into (PPtr m_FileID n: the nth)
        int scripts = r.I32();
        for (int i = 0; i < scripts; i++) { r.I32(); r.Align(4); r.I64(); }
        int externalCount = r.Count();
        var externals = new string[externalCount];
        for (int i = 0; i < externalCount; i++)
        {
            r.CString();   // a path that's always empty
            externals[i] = Guid(r.Bytes(16));
            r.I32();   // type
            r.CString();   // its path, as Unity last saw it
        }
        var objects = new List<UnityObject>();
        foreach (var (pathId, start, typeIndex) in table)
        {
            var (classId, root) = types[typeIndex];
            var body = new Reader(data) { BigEndian = r.BigEndian, At = (int)(dataOffset + start), Externals = externals };
            var value = ReadValue(body, root) as YMap ?? new YMap();
            objects.Add(new UnityObject { ClassId = classId, FileId = pathId, Type = root.Type, Body = value });
        }
        return objects;
    }

    // a GUID's 16 bytes as Unity writes it in text: each byte's low half first
    static string Guid(byte[] b)
    {
        var sb = new StringBuilder(32);
        foreach (byte x in b) sb.Append("0123456789abcdef"[x & 15]).Append("0123456789abcdef"[x >> 4]);
        return sb.ToString();
    }

    static Node ReadTree(Reader r, uint version, string source)
    {
        int nodeCount = r.Count(), stringSize = r.Count();
        var raw = new (int level, byte flags, uint typeOff, uint nameOff, int size, int meta)[nodeCount];
        for (int i = 0; i < nodeCount; i++)
        {
            r.U16();   // version
            byte level = r.U8(), flags = r.U8();
            uint typeOff = r.U32(), nameOff = r.U32();
            int size = r.I32();
            r.I32();   // index
            int meta = r.I32();
            if (version >= 19) r.I64();   // ref type hash
            raw[i] = (level, flags, typeOff, nameOff, size, meta);
        }
        var strings = r.Bytes(stringSize);
        string Str(uint off)
        {
            if ((off & 0x80000000) != 0) return CommonString((int)(off & 0x7FFFFFFF)) ?? throw new FormatException($"{source}: common string {off & 0x7FFFFFFF} unknown");
            int end = (int)off; while (end < strings.Length && strings[end] != 0) end++;
            return Encoding.UTF8.GetString(strings, (int)off, end - (int)off);
        }
        var stack = new List<Node>();
        Node root = null;
        foreach (var (level, flags, typeOff, nameOff, size, meta) in raw)
        {
            var n = new Node { Level = level, Type = Str(typeOff), Name = Str(nameOff), Size = size, Flags = meta, IsArray = (flags & 1) != 0 };
            while (stack.Count > level) stack.RemoveAt(stack.Count - 1);
            if (stack.Count > 0) stack[^1].Children.Add(n); else root = n;
            stack.Add(n);
        }
        return root;
    }

    const int AlignFlag = 0x4000;

    static YNode ReadValue(Reader r, Node n)
    {
        YNode v = ReadInner(r, n);
        if ((n.Flags & AlignFlag) != 0) r.Align(4);
        return v;
    }

    static int PrimitiveSize(string type) => type switch
    {
        "SInt8" or "UInt8" or "char" or "bool" => 1,
        "SInt16" or "UInt16" or "short" or "unsigned short" => 2,
        "SInt32" or "UInt32" or "int" or "unsigned int" or "float" or "Type*" => 4,
        "SInt64" or "UInt64" or "long long" or "unsigned long long" or "double" or "FileSize" => 8,
        _ => 0,
    };

    static YNode ReadInner(Reader r, Node n)
    {
        int prim = PrimitiveSize(n.Type);
        if (prim > 0 && n.Children.Count == 0) return new YScalar(r.Primitive(n.Type));
        if (n.Type == "string")
        {
            int len = r.I32();
            string s = Encoding.UTF8.GetString(r.Bytes(len));
            if (n.Children.Count > 0 && (n.Children[0].Flags & AlignFlag) != 0) r.Align(4);
            return new YScalar(s);
        }
        if (n.Type == "TypelessData")
        {
            int len = r.I32();
            return new YBlob(r.Bytes(len), "UInt8", 1);
        }
        if (n.IsArray || n.Type == "Array")
        {
            int count = r.Count();
            var item = n.Children[1];
            int isize = PrimitiveSize(item.Type);
            if (isize > 0 && item.Children.Count == 0)
            {
                var bytes = r.Bytes(count * isize);
                if (count > 64) return new YBlob(bytes, item.Type, isize);
                var small = new YSeq();
                var sr = new Reader(bytes) { BigEndian = r.BigEndian };
                for (int i = 0; i < count; i++) small.Items.Add(new YScalar(sr.Primitive(item.Type)));
                return small;
            }
            var seq = new YSeq();
            for (int i = 0; i < count; i++) seq.Items.Add(ReadValue(r, item));
            return seq;
        }
        // a vector/map/set wraps its "Array" child: the value is the array itself
        if (n.Children.Count == 1 && (n.Children[0].IsArray || n.Children[0].Type == "Array"))
            return ReadValue(r, n.Children[0]);
        var map = new YMap();
        foreach (var c in n.Children) map.Items.Add(new(c.Name, ReadValue(r, c)));
        // PPtrs read like the text format's references
        if (n.Type.StartsWith("PPtr<", StringComparison.Ordinal) && map["m_PathID"] is YNode pid)
        {
            var refMap = new YMap();
            refMap.Items.Add(new("fileID", new YScalar(pid.Text)));
            refMap.Items.Add(new("fileIndex", map["m_FileID"]));
            // in another file: its GUID, as a text reference has
            if (map["m_FileID"]?.Int() is int file and > 0 && r.Externals != null && file <= r.Externals.Length)
                refMap.Items.Add(new("guid", new YScalar(r.Externals[file - 1])));
            return refMap;
        }
        return map;
    }

    sealed class Reader
    {
        readonly byte[] d;
        public int At;
        public bool BigEndian;
        /// <summary>The GUIDs of the files the file's references point into.</summary>
        public string[] Externals;
        public Reader(byte[] data) { d = data; }
        public void Skip(int n) => At += n;
        public void Align(int a) => At = (At + a - 1) / a * a;
        ReadOnlySpan<byte> Take(int n) { var s = d.AsSpan(At, n); At += n; return s; }
        public byte U8() => d[At++];
        public short I16() => BigEndian ? BinaryPrimitives.ReadInt16BigEndian(Take(2)) : BinaryPrimitives.ReadInt16LittleEndian(Take(2));
        public ushort U16() => BigEndian ? BinaryPrimitives.ReadUInt16BigEndian(Take(2)) : BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
        public int I32() => BigEndian ? BinaryPrimitives.ReadInt32BigEndian(Take(4)) : BinaryPrimitives.ReadInt32LittleEndian(Take(4));
        public uint U32() => BigEndian ? BinaryPrimitives.ReadUInt32BigEndian(Take(4)) : BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
        public long I64() => BigEndian ? BinaryPrimitives.ReadInt64BigEndian(Take(8)) : BinaryPrimitives.ReadInt64LittleEndian(Take(8));
        /// <summary>How many things follow: never more than the file has bytes (a damaged count would fill the memory).</summary>
        public int Count()
        {
            int n = I32();
            return n >= 0 && n <= d.Length ? n : throw new FormatException($"a count of {n} in a file of {d.Length} bytes: it's damaged");
        }
        public byte[] Bytes(int n) => Take(n).ToArray();
        public string CString() { int s = At; while (d[At] != 0) At++; string str = Encoding.UTF8.GetString(d, s, At - s); At++; return str; }

        public string Primitive(string type)
        {
            var ci = CultureInfo.InvariantCulture;
            return type switch
            {
                "SInt8" => ((sbyte)U8()).ToString(ci),
                "UInt8" or "char" or "bool" => U8().ToString(ci),
                "SInt16" or "short" => I16().ToString(ci),
                "UInt16" or "unsigned short" => U16().ToString(ci),
                "SInt32" or "int" => I32().ToString(ci),
                "UInt32" or "unsigned int" or "Type*" => U32().ToString(ci),
                "float" => BitConverter.Int32BitsToSingle(I32()).ToString("R", ci),
                "SInt64" or "long long" or "FileSize" => I64().ToString(ci),
                "UInt64" or "unsigned long long" => ((ulong)I64()).ToString(ci),
                "double" => BitConverter.Int64BitsToDouble(I64()).ToString("R", ci),
                _ => throw new FormatException("not a number type: " + type),
            };
        }
    }

    // Unity's table of common type-tree names, in its order; a name's offset is where it starts in the
    // zero-separated list
    static readonly string[] Common =
    {
        "AABB", "AnimationClip", "AnimationCurve", "AnimationState", "Array", "Base", "BitField", "bitset", "bool", "char",
        "ColorRGBA", "Component", "data", "deque", "double", "dynamic_array", "FastPropertyName", "first", "float", "Font",
        "GameObject", "Generic Mono", "GradientNEW", "GUID", "GUIStyle", "int", "list", "long long", "map", "Matrix4x4f",
        "MdFour", "MonoBehaviour", "MonoScript", "m_ByteSize", "m_Curve", "m_EditorClassIdentifier", "m_EditorHideFlags",
        "m_Enabled", "m_ExtensionPtr", "m_GameObject", "m_Index", "m_IsArray", "m_IsStatic", "m_MetaFlag", "m_Name",
        "m_ObjectHideFlags", "m_PrefabInternal", "m_PrefabParentObject", "m_Script", "m_StaticEditorFlags", "m_Type",
        "m_Version", "Object", "pair", "PPtr<Component>", "PPtr<GameObject>", "PPtr<Material>", "PPtr<MonoBehaviour>",
        "PPtr<MonoScript>", "PPtr<Object>", "PPtr<Prefab>", "PPtr<Sprite>", "PPtr<TextAsset>", "PPtr<Texture>",
        "PPtr<Texture2D>", "PPtr<Transform>", "Prefab", "Quaternionf", "Rectf", "RectInt", "RectOffset", "second", "set",
        "short", "size", "SInt16", "SInt32", "SInt64", "SInt8", "staticvector", "string", "TextAsset", "TextMesh", "Texture",
        "Texture2D", "Transform", "TypelessData", "UInt16", "UInt32", "UInt64", "UInt8", "unsigned int",
        "unsigned long long", "unsigned short", "vector", "Vector2f", "Vector3f", "Vector4f", "m_ScriptingClassIdentifier",
        "Gradient", "Type*", "int2_storage", "int3_storage", "BoundsInt", "m_CorrespondingSourceObject",
        "m_PrefabInstance", "m_PrefabAsset", "FileSize", "Hash128", "RenderingLayerMask",
    };
    static Dictionary<int, string> commonByOffset;

    static string CommonString(int offset)
    {
        if (commonByOffset == null)
        {
            var map = new Dictionary<int, string>();
            int at = 0;
            foreach (var s in Common) { map[at] = s; at += s.Length + 1; }
            commonByOffset = map;
        }
        return commonByOffset.TryGetValue(offset, out var name) ? name : null;
    }
}
