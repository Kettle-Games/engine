using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Kettle.Serialization.Binary
{
    /// <summary>A type stored in a serialized file's metadata (class ID plus its TypeTree, if present).</summary>
    public sealed class SerializedType
    {
        public int ClassID;
        public bool IsStripped;
        public short ScriptTypeIndex = -1;
        public byte[] ScriptID;          // 16 bytes, MonoBehaviour / ref types only
        public byte[] OldTypeHash;       // 16 bytes
        public TypeTreeNode Root;        // null when the file has no type trees
        public List<TypeTreeNode> Nodes; // flat, depth-first
        public int[] TypeDependencies;
        public string ClassName, Namespace, AssemblyName; // ref types only

        public string TypeName => Root?.Type ?? $"Class{ClassID}";
    }

    /// <summary>One entry of the objects table.</summary>
    public readonly struct ObjectInfo
    {
        public readonly long PathID;
        public readonly long ByteStart; // absolute file offset
        public readonly uint ByteSize;
        public readonly int TypeIndex;
        public readonly int ClassID;
        public readonly string TypeName;

        public ObjectInfo(long pathID, long byteStart, uint byteSize, int typeIndex, int classID, string typeName)
        {
            PathID = pathID; ByteStart = byteStart; ByteSize = byteSize;
            TypeIndex = typeIndex; ClassID = classID; TypeName = typeName;
        }

        public override string ToString() => $"{PathID} {TypeName} ({ClassID}) @{ByteStart} [{ByteSize}]";
    }

    /// <summary>A MonoBehaviour script reference: (file index, local ID of the MonoScript).</summary>
    public readonly struct ScriptTypeReference
    {
        public readonly int FileIndex;
        public readonly long LocalIdentifierInFile;
        public ScriptTypeReference(int fileIndex, long localID) { FileIndex = fileIndex; LocalIdentifierInFile = localID; }
    }

    /// <summary>Another file referenced by PPtrs with m_FileID = index + 1.</summary>
    public sealed class ExternalReference
    {
        public string TempEmpty;
        public byte[] GuidBytes;
        /// <summary>The guid in the 32-hex-char form Unity writes in .meta files.</summary>
        public string Guid;
        public int Type;
        public string PathName;
        public override string ToString() => $"{Guid} type {Type} '{PathName}'";
    }

    /// <summary>
    /// Reads a Unity binary serialized file (assets, scenes and editor-saved binary .asset files):
    /// header, metadata (types with TypeTrees, objects, scripts, externals) and, through
    /// <see cref="ReadObject"/>, any object as a generic <see cref="BinaryNode"/> tree.
    /// Supports format versions 14..22 (Unity 2017 to Unity 6).
    /// </summary>
    public sealed class SerializedFileReader : IDisposable
    {
        public string Path { get; private set; }
        public uint Version { get; private set; }
        public long MetadataSize { get; private set; }
        public long FileSize { get; private set; }
        public long DataOffset { get; private set; }
        public bool BigEndian { get; private set; }
        public string UnityVersion { get; private set; }
        public int TargetPlatform { get; private set; }
        public bool EnableTypeTree { get; private set; }
        public string UserInformation { get; private set; }

        public readonly List<SerializedType> Types = new List<SerializedType>();
        public readonly List<ObjectInfo> Objects = new List<ObjectInfo>();
        public readonly List<ScriptTypeReference> ScriptTypes = new List<ScriptTypeReference>();
        public readonly List<ExternalReference> Externals = new List<ExternalReference>();
        public readonly List<SerializedType> RefTypes = new List<SerializedType>();

        readonly Dictionary<long, int> objectIndex = new Dictionary<long, int>();
        FileStream stream;

        SerializedFileReader() { }

        public static SerializedFileReader Open(string path)
        {
            var r = new SerializedFileReader { Path = path };
            r.stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.RandomAccess);
            try { r.ReadMetadata(); }
            catch { r.Dispose(); throw; }
            return r;
        }

        /// <summary>Quick check of the header: does this look like a binary serialized file?</summary>
        public static bool IsSerializedFile(string path)
        {
            try
            {
                using var fs = File.OpenRead(path);
                if (fs.Length < 48) return false;
                Span<byte> h = stackalloc byte[48];
                fs.ReadExactly(h);
                var r = new DataReader(h, true);
                r.Position = 8;
                uint version = r.U32();
                if (version < 9 || version > 50) return false;
                if (version >= 22)
                {
                    r.Position = 32;
                    long dataOffset = r.S64();
                    return dataOffset > 0 && dataOffset <= fs.Length;
                }
                r.Position = 4;
                uint fileSize = r.U32();
                return fileSize == fs.Length;
            }
            catch { return false; }
        }

        public void Dispose()
        {
            stream?.Dispose();
            stream = null;
        }

        void ReadMetadata()
        {
            Span<byte> head = stackalloc byte[48];
            stream.Position = 0;
            stream.ReadExactly(head);
            var h = new DataReader(head, true);
            uint legacyMetadataSize = h.U32();
            uint legacyFileSize = h.U32();
            Version = h.U32();
            uint legacyDataOffset = h.U32();
            if (Version < 14 || Version > 22)
                throw new NotSupportedException($"{Path}: serialized file format {Version} not supported (14..22)");
            BigEndian = h.U8() != 0;
            h.Position += 3;
            long metadataStart;
            if (Version >= 22)
            {
                MetadataSize = h.U32();
                FileSize = h.S64();
                DataOffset = h.S64();
                h.S64(); // unknown / reserved
                metadataStart = 48;
            }
            else
            {
                MetadataSize = legacyMetadataSize;
                FileSize = legacyFileSize;
                DataOffset = legacyDataOffset;
                metadataStart = 20;
            }

            var meta = new byte[MetadataSize];
            stream.Position = metadataStart;
            stream.ReadExactly(meta);
            var r = new DataReader(meta, BigEndian);

            UnityVersion = r.CString();
            TargetPlatform = r.S32();
            EnableTypeTree = r.Bool();

            int typeCount = r.S32();
            for (int i = 0; i < typeCount; i++) Types.Add(ReadType(ref r, false));

            int objectCount = r.S32();
            for (int i = 0; i < objectCount; i++)
            {
                r.Align();
                long pathID = r.S64();
                long byteStart = Version >= 22 ? r.S64() : r.U32();
                uint byteSize = r.U32();
                int typeIndex = r.S32();
                if (Version < 17) throw new NotSupportedException("object tables before format 17");
                var t = typeIndex >= 0 && typeIndex < Types.Count ? Types[typeIndex] : null;
                objectIndex[pathID] = Objects.Count;
                Objects.Add(new ObjectInfo(pathID, DataOffset + byteStart, byteSize, typeIndex,
                    t?.ClassID ?? 0, t?.TypeName ?? "?"));
            }

            int scriptCount = r.S32();
            for (int i = 0; i < scriptCount; i++)
            {
                int fileIndex = r.S32();
                r.Align();
                long localID = r.S64();
                ScriptTypes.Add(new ScriptTypeReference(fileIndex, localID));
            }

            int externalCount = r.S32();
            for (int i = 0; i < externalCount; i++)
            {
                var e = new ExternalReference { TempEmpty = r.CString() };
                e.GuidBytes = r.Take(16).ToArray();
                e.Guid = GuidToString(e.GuidBytes);
                e.Type = r.S32();
                e.PathName = r.CString();
                Externals.Add(e);
            }

            if (Version >= 20)
            {
                int refCount = r.S32();
                for (int i = 0; i < refCount; i++) RefTypes.Add(ReadType(ref r, true));
            }

            if (r.Remaining > 0) UserInformation = r.CString();
        }

        SerializedType ReadType(ref DataReader r, bool isRefType)
        {
            var t = new SerializedType { ClassID = r.S32() };
            if (Version >= 16) t.IsStripped = r.U8() != 0;
            if (Version >= 17) t.ScriptTypeIndex = r.S16();
            if ((isRefType && t.ScriptTypeIndex >= 0) || (Version < 16 && t.ClassID < 0) || (Version >= 16 && t.ClassID == 114))
                t.ScriptID = r.Take(16).ToArray();
            t.OldTypeHash = r.Take(16).ToArray();

            if (EnableTypeTree)
            {
                ReadTypeTreeBlob(ref r, t);
                if (Version >= 21)
                {
                    if (isRefType)
                    {
                        t.ClassName = r.CString();
                        t.Namespace = r.CString();
                        t.AssemblyName = r.CString();
                    }
                    else
                    {
                        int n = r.S32();
                        t.TypeDependencies = new int[n];
                        for (int i = 0; i < n; i++) t.TypeDependencies[i] = r.S32();
                    }
                }
            }
            return t;
        }

        void ReadTypeTreeBlob(ref DataReader r, SerializedType t)
        {
            int nodeCount = r.S32();
            int stringBufferSize = r.S32();
            int nodeSize = Version >= 19 ? 32 : 24;
            var nodeBytes = r.Take(checked(nodeCount * nodeSize));
            var strings = r.Take(stringBufferSize);

            var flat = new List<TypeTreeNode>(nodeCount);
            var nr = new DataReader(nodeBytes, BigEndian);
            for (int i = 0; i < nodeCount; i++)
            {
                var n = new TypeTreeNode
                {
                    Version = nr.U16(),
                    Level = nr.U8(),
                    TypeFlags = nr.U8(),
                };
                n.Type = ResolveString(strings, nr.U32());
                n.Name = ResolveString(strings, nr.U32());
                n.ByteSize = nr.S32();
                n.Index = nr.S32();
                n.MetaFlag = nr.S32();
                if (Version >= 19) n.RefTypeHash = nr.U64();
                flat.Add(n);
            }
            t.Nodes = flat;
            t.Root = TypeTreeNode.Link(flat);
        }

        static string ResolveString(ReadOnlySpan<byte> local, uint offset)
        {
            if ((offset & 0x80000000u) != 0)
            {
                uint common = offset & 0x7FFFFFFFu;
                return CommonStrings.Get(common) ?? $"?common{common}";
            }
            if (offset >= local.Length) return $"?local{offset}";
            var rest = local.Slice((int)offset);
            int end = rest.IndexOf((byte)0);
            if (end < 0) end = rest.Length;
            return Encoding.UTF8.GetString(rest.Slice(0, end));
        }

        /// <summary>Unity's text form of a GUID: each byte's two hex digits, low nibble first.</summary>
        public static string GuidToString(ReadOnlySpan<byte> bytes)
        {
            const string hex = "0123456789abcdef";
            var chars = new char[bytes.Length * 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                chars[i * 2] = hex[bytes[i] & 0xF];
                chars[i * 2 + 1] = hex[bytes[i] >> 4];
            }
            return new string(chars);
        }

        public bool TryGetObject(long pathID, out ObjectInfo info)
        {
            if (objectIndex.TryGetValue(pathID, out int i)) { info = Objects[i]; return true; }
            info = default;
            return false;
        }

        public SerializedType GetSerializedType(in ObjectInfo info) =>
            info.TypeIndex >= 0 && info.TypeIndex < Types.Count ? Types[info.TypeIndex] : null;

        /// <summary>The raw serialized bytes of an object.</summary>
        public byte[] ReadObjectBytes(long pathID)
        {
            if (!TryGetObject(pathID, out var info))
                throw new KeyNotFoundException($"{Path}: no object with pathID {pathID}");
            var bytes = new byte[info.ByteSize];
            lock (stream)
            {
                stream.Position = info.ByteStart;
                stream.ReadExactly(bytes);
            }
            return bytes;
        }

        /// <summary>Reads an object through its TypeTree into a generic value tree.</summary>
        public BinaryNode ReadObject(long pathID) => ReadObject(pathID, out _);

        /// <summary>
        /// Reads an object; <paramref name="bytesConsumed"/> should equal the object's ByteSize
        /// (a mismatch means the TypeTree walk went wrong).
        /// </summary>
        public BinaryNode ReadObject(long pathID, out int bytesConsumed)
        {
            if (!TryGetObject(pathID, out var info))
                throw new KeyNotFoundException($"{Path}: no object with pathID {pathID}");
            var type = GetSerializedType(info);
            if (type?.Root == null)
                throw new NotSupportedException($"{Path}: object {pathID} ({info.TypeName}) has no TypeTree");
            return TypeTreeObjectReader.Read(type.Root, ReadObjectBytes(pathID), BigEndian, out bytesConsumed);
        }

        /// <summary>The first object of the given type name (e.g. "TerrainData"), or null.</summary>
        public ObjectInfo? FindFirst(string typeName)
        {
            foreach (var o in Objects)
                if (o.TypeName == typeName) return o;
            return null;
        }
    }
}
