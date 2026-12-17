using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace Kettle.Serialization.Binary
{
    public enum BinaryNodeKind
    {
        /// <summary>A number or bool; see <see cref="BinaryNode.Value"/>.</summary>
        Primitive,
        String,
        /// <summary>Named fields in <see cref="BinaryNode.Children"/>.</summary>
        Struct,
        /// <summary>Elements (non-primitive) in <see cref="BinaryNode.Children"/>.</summary>
        Array,
        /// <summary>A typed primitive array (byte[], short[], float[] …) in <see cref="BinaryNode.Data"/>.</summary>
        PrimitiveArray,
        /// <summary>TypelessData: raw bytes in <see cref="BinaryNode.Data"/>.</summary>
        Bytes,
    }

    /// <summary>A value read from a serialized object through its TypeTree.</summary>
    public sealed class BinaryNode
    {
        public string Name;
        public string TypeName;
        public BinaryNodeKind Kind;
        /// <summary>Boxed primitive (sbyte, byte, short, ushort, int, uint, long, ulong, float, double, bool) or string.</summary>
        public object Value;
        /// <summary>Typed array for <see cref="BinaryNodeKind.PrimitiveArray"/> / <see cref="BinaryNodeKind.Bytes"/>.</summary>
        public Array Data;
        /// <summary>Struct fields or array elements.</summary>
        public List<BinaryNode> Children;

        public BinaryNode(string name, string typeName, BinaryNodeKind kind)
        {
            Name = name;
            TypeName = typeName;
            Kind = kind;
        }

        static readonly BinaryNode Missing = new BinaryNode("<missing>", "<missing>", BinaryNodeKind.Struct) { Children = new List<BinaryNode>() };

        public bool IsMissing => ReferenceEquals(this, Missing);

        /// <summary>Struct field by name; a shared "missing" node (IsMissing) when absent, so chains don't throw.</summary>
        public BinaryNode this[string field]
        {
            get
            {
                if (Kind == BinaryNodeKind.Struct && Children != null)
                    foreach (var c in Children)
                        if (c.Name == field) return c;
                return Missing;
            }
        }

        /// <summary>Array element (non-primitive arrays) or struct field by position.</summary>
        public BinaryNode this[int index] => Children[index];

        public bool Has(string field) => !this[field].IsMissing;

        /// <summary>Elements for arrays, fields for structs, typed length for primitive arrays.</summary>
        public int Count => Data != null ? Data.Length : Children?.Count ?? 0;

        // ---- primitives ----

        public long AsLong() => Value switch
        {
            null => throw Wrong("a number"),
            bool b => b ? 1 : 0,
            ulong u => unchecked((long)u),
            float f => (long)f,
            double d => (long)d,
            string => throw Wrong("a number"),
            _ => Convert.ToInt64(Value, CultureInfo.InvariantCulture),
        };

        public int AsInt() => checked((int)AsLong());
        public uint AsUInt() => unchecked((uint)AsLong());
        public ulong AsULong() => Value is ulong u ? u : unchecked((ulong)AsLong());
        public bool AsBool() => AsLong() != 0;

        public double AsDouble() => Value switch
        {
            null => throw Wrong("a number"),
            bool b => b ? 1 : 0,
            string => throw Wrong("a number"),
            _ => Convert.ToDouble(Value, CultureInfo.InvariantCulture),
        };

        public float AsFloat() => (float)AsDouble();

        public string AsString() => Value as string ?? throw Wrong("a string");

        // ---- common structs ----

        /// <summary>(m_FileID, m_PathID) of a PPtr.</summary>
        public (int FileID, long PathID) AsPPtr() => (this["m_FileID"].AsInt(), this["m_PathID"].AsLong());

        public bool IsPPtr => TypeName != null && TypeName.StartsWith("PPtr<", StringComparison.Ordinal);

        /// <summary>x, y, z fields (Vector3f).</summary>
        public (float X, float Y, float Z) AsVector3() => (this["x"].AsFloat(), this["y"].AsFloat(), this["z"].AsFloat());

        // ---- arrays ----

        public byte[] AsByteArray() => As<byte>();
        public short[] AsInt16Array() => As<short>();
        public ushort[] AsUInt16Array() => As<ushort>();
        public int[] AsInt32Array() => As<int>();
        public uint[] AsUInt32Array() => As<uint>();
        public long[] AsInt64Array() => As<long>();
        public float[] AsFloatArray() => As<float>();
        public double[] AsDoubleArray() => As<double>();
        public bool[] AsBoolArray() => As<bool>();

        /// <summary>
        /// The typed array; when the stored element type differs but has the same size (e.g. ushort
        /// vs short, sbyte vs byte) the bits are reinterpreted into a new array.
        /// </summary>
        public T[] As<T>() where T : unmanaged
        {
            if (Data is T[] same) return same;
            if (Data == null) throw Wrong($"a {typeof(T).Name}[]");
            Span<byte> src = Data switch
            {
                byte[] a => a.AsSpan(),
                sbyte[] a => MemoryMarshal.AsBytes(a.AsSpan()),
                bool[] a => MemoryMarshal.AsBytes(a.AsSpan()),
                short[] a => MemoryMarshal.AsBytes(a.AsSpan()),
                ushort[] a => MemoryMarshal.AsBytes(a.AsSpan()),
                int[] a => MemoryMarshal.AsBytes(a.AsSpan()),
                uint[] a => MemoryMarshal.AsBytes(a.AsSpan()),
                float[] a => MemoryMarshal.AsBytes(a.AsSpan()),
                long[] a => MemoryMarshal.AsBytes(a.AsSpan()),
                ulong[] a => MemoryMarshal.AsBytes(a.AsSpan()),
                double[] a => MemoryMarshal.AsBytes(a.AsSpan()),
                _ => throw Wrong($"a {typeof(T).Name}[]"),
            };
            int elemSize = System.Runtime.CompilerServices.Unsafe.SizeOf<T>();
            int srcElem = src.Length / Math.Max(1, Data.Length);
            if (Data.Length > 0 && srcElem != elemSize) throw Wrong($"a {typeof(T).Name}[]");
            var result = new T[src.Length / elemSize];
            src.CopyTo(MemoryMarshal.AsBytes(result.AsSpan()));
            return result;
        }

        InvalidOperationException Wrong(string wanted) =>
            new InvalidOperationException($"{TypeName} {Name} ({Kind}{(Data != null ? " " + Data.GetType().Name : "")}) is not {wanted}");

        // ---- printing ----

        public override string ToString()
        {
            switch (Kind)
            {
                case BinaryNodeKind.Primitive: return $"{TypeName} {Name} = {FormatValue(Value)}";
                case BinaryNodeKind.String: return $"{TypeName} {Name} = \"{Value}\"";
                case BinaryNodeKind.PrimitiveArray:
                case BinaryNodeKind.Bytes: return $"{TypeName} {Name} [{Data.Length} x {Data.GetType().GetElementType().Name}]";
                case BinaryNodeKind.Array: return $"{TypeName} {Name} [{Children.Count}]";
                default: return $"{TypeName} {Name}";
            }
        }

        static string FormatValue(object v) => v is float f ? f.ToString("R", CultureInfo.InvariantCulture)
            : v is double d ? d.ToString("R", CultureInfo.InvariantCulture)
            : Convert.ToString(v, CultureInfo.InvariantCulture);

        /// <summary>Indented dump. Arrays show at most <paramref name="maxElements"/> entries.</summary>
        public void Dump(TextWriter w, int maxElements = 8, int maxDepth = 32, string indent = "", string label = "")
        {
            string head = indent + label;
            switch (Kind)
            {
                case BinaryNodeKind.Struct:
                    if (IsPPtr)
                    {
                        var (fid, pid) = AsPPtr();
                        w.WriteLine($"{head}{TypeName} {Name} = {{fileID {fid}, pathID {pid}}}");
                        return;
                    }
                    if (Children.Count > 0 && Children.TrueForAll(c => c.Kind == BinaryNodeKind.Primitive) && Children.Count <= 16)
                    {
                        var parts = Children.ConvertAll(c => $"{c.Name}: {FormatValue(c.Value)}");
                        w.WriteLine($"{head}{TypeName} {Name} = {{{string.Join(", ", parts)}}}");
                        return;
                    }
                    w.WriteLine($"{head}{TypeName} {Name}");
                    if (maxDepth <= 0) return;
                    foreach (var c in Children) c.Dump(w, maxElements, maxDepth - 1, indent + "  ");
                    return;
                case BinaryNodeKind.Array:
                    w.WriteLine($"{head}{TypeName} {Name} [{Children.Count}]");
                    if (maxDepth <= 0) return;
                    for (int i = 0; i < Children.Count && i < maxElements; i++)
                        Children[i].Dump(w, maxElements, maxDepth - 1, indent + "  ", $"[{i}] ");
                    if (Children.Count > maxElements) w.WriteLine($"{indent}  … {Children.Count - maxElements} more");
                    return;
                case BinaryNodeKind.PrimitiveArray:
                case BinaryNodeKind.Bytes:
                {
                    int n = Math.Min(Data.Length, maxElements);
                    var parts = new string[n];
                    for (int i = 0; i < n; i++) parts[i] = FormatValue(Data.GetValue(i));
                    string more = Data.Length > n ? ", …" : "";
                    w.WriteLine($"{head}{TypeName} {Name} [{Data.Length} x {Data.GetType().GetElementType().Name}] = [{string.Join(", ", parts)}{more}]");
                    return;
                }
                default:
                    w.WriteLine(head + ToString());
                    return;
            }
        }
    }
}
