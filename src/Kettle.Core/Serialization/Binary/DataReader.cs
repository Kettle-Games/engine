using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Kettle.Serialization.Binary
{
    /// <summary>Forward reader over a byte span with selectable endianness. Positions are span-relative.</summary>
    internal ref struct DataReader
    {
        readonly ReadOnlySpan<byte> data;
        public int Position;
        public bool BigEndian;

        public DataReader(ReadOnlySpan<byte> data, bool bigEndian)
        {
            this.data = data;
            Position = 0;
            BigEndian = bigEndian;
        }

        public int Length => data.Length;
        public int Remaining => data.Length - Position;

        public ReadOnlySpan<byte> Take(int count)
        {
            if (count < 0 || count > Remaining)
                throw new EndOfStreamException($"need {count} bytes at {Position}, have {Remaining}");
            var s = data.Slice(Position, count);
            Position += count;
            return s;
        }

        public void Align(int to = 4)
        {
            int rem = Position % to;
            if (rem != 0) Position += to - rem;
            if (Position > data.Length) Position = data.Length;
        }

        public byte U8() => Take(1)[0];
        public sbyte S8() => (sbyte)Take(1)[0];
        public bool Bool() => Take(1)[0] != 0;
        public short S16() => BigEndian ? BinaryPrimitives.ReadInt16BigEndian(Take(2)) : BinaryPrimitives.ReadInt16LittleEndian(Take(2));
        public ushort U16() => BigEndian ? BinaryPrimitives.ReadUInt16BigEndian(Take(2)) : BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
        public int S32() => BigEndian ? BinaryPrimitives.ReadInt32BigEndian(Take(4)) : BinaryPrimitives.ReadInt32LittleEndian(Take(4));
        public uint U32() => BigEndian ? BinaryPrimitives.ReadUInt32BigEndian(Take(4)) : BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
        public long S64() => BigEndian ? BinaryPrimitives.ReadInt64BigEndian(Take(8)) : BinaryPrimitives.ReadInt64LittleEndian(Take(8));
        public ulong U64() => BigEndian ? BinaryPrimitives.ReadUInt64BigEndian(Take(8)) : BinaryPrimitives.ReadUInt64LittleEndian(Take(8));
        public float F32() => BitConverter.Int32BitsToSingle(S32());
        public double F64() => BitConverter.Int64BitsToDouble(S64());

        /// <summary>Null-terminated UTF-8 string.</summary>
        public string CString()
        {
            var rest = data.Slice(Position);
            int end = rest.IndexOf((byte)0);
            if (end < 0) throw new EndOfStreamException("unterminated string");
            Position += end + 1;
            return Encoding.UTF8.GetString(rest.Slice(0, end));
        }

        /// <summary>Copies <paramref name="count"/> elements of an unmanaged primitive in one go.</summary>
        public T[] Array<T>(int count) where T : unmanaged
        {
            int size = Unsafe.SizeOf<T>();
            var bytes = Take(checked(count * size));
            var result = new T[count];
            bytes.CopyTo(MemoryMarshal.AsBytes(result.AsSpan()));
            if (BigEndian && size > 1) Swap(MemoryMarshal.AsBytes(result.AsSpan()), size);
            return result;
        }

        static void Swap(Span<byte> bytes, int size)
        {
            for (int i = 0; i + size <= bytes.Length; i += size)
                bytes.Slice(i, size).Reverse();
        }
    }
}
