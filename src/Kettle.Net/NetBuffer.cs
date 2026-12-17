using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Kettle.Net
{
    /// <summary>Growable little-endian byte writer. Reused (pooled), so writing a message allocates nothing once warm.</summary>
    public sealed class NetWriter
    {
        byte[] data;
        int length;

        public NetWriter(int capacity = 256) { data = new byte[Math.Max(16, capacity)]; }

        public int Length { get => length; set { Ensure(value - length); length = value; } }
        public byte[] Data => data;
        public ReadOnlySpan<byte> Span => new ReadOnlySpan<byte>(data, 0, length);
        public void Clear() => length = 0;
        public byte[] ToArray() => Span.ToArray();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Ensure(int extra)
        {
            if (length + extra <= data.Length) return;
            int n = data.Length * 2;
            while (n < length + extra) n *= 2;
            Array.Resize(ref data, n);
        }

        public void WriteByte(byte v) { Ensure(1); data[length++] = v; }
        public void WriteBool(bool v) => WriteByte(v ? (byte)1 : (byte)0);
        public void WriteUShort(ushort v) { Ensure(2); BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(length), v); length += 2; }
        public void WriteShort(short v) { Ensure(2); BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(length), v); length += 2; }
        public void WriteUInt(uint v) { Ensure(4); BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(length), v); length += 4; }
        public void WriteInt(int v) { Ensure(4); BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(length), v); length += 4; }
        public void WriteULong(ulong v) { Ensure(8); BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(length), v); length += 8; }
        public void WriteLong(long v) { Ensure(8); BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(length), v); length += 8; }
        public void WriteFloat(float v) { Ensure(4); BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(length), v); length += 4; }
        public void WriteDouble(double v) { Ensure(8); BinaryPrimitives.WriteDoubleLittleEndian(data.AsSpan(length), v); length += 8; }

        /// <summary>7-bit variable-length unsigned integer.</summary>
        public void WriteVarUInt(ulong v)
        {
            Ensure(10);
            while (v >= 0x80) { data[length++] = (byte)(v | 0x80); v >>= 7; }
            data[length++] = (byte)v;
        }

        public void WriteBytes(ReadOnlySpan<byte> bytes)
        {
            Ensure(bytes.Length);
            bytes.CopyTo(data.AsSpan(length));
            length += bytes.Length;
        }

        /// <summary>Length-prefixed byte array (null = length 0 with a flag).</summary>
        public void WriteByteArray(byte[] bytes)
        {
            if (bytes == null) { WriteVarUInt(0); return; }
            WriteVarUInt((ulong)bytes.Length + 1);
            WriteBytes(bytes);
        }

        /// <summary>Raw copy of an unmanaged value (the platform is little-endian everywhere we run).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteUnmanaged<T>(in T value) where T : unmanaged
        {
            int size = Unsafe.SizeOf<T>();
            Ensure(size);
            Unsafe.WriteUnaligned(ref data[length], value);
            length += size;
        }

        /// <summary>Raw copy of a value that has no references (checked by the caller).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteRaw<T>(in T value)
        {
            int size = Unsafe.SizeOf<T>();
            Ensure(size);
            Unsafe.WriteUnaligned(ref data[length], value);
            length += size;
        }

        /// <summary>UTF-8 string with a length prefix (null distinguished from empty).</summary>
        public void WriteString(string s)
        {
            if (s == null) { WriteVarUInt(0); return; }
            int max = Encoding.UTF8.GetMaxByteCount(s.Length);
            Ensure(max + 10);
            int n = Encoding.UTF8.GetByteCount(s);
            WriteVarUInt((ulong)n + 1);
            Encoding.UTF8.GetBytes(s, 0, s.Length, data, length);
            length += n;
        }

        /// <summary>Reserves 4 bytes for a length written later with <see cref="PatchLength"/>.</summary>
        public int ReserveLength() { Ensure(4); int at = length; length += 4; return at; }
        public void PatchLength(int at) => BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at), length - at - 4);

        // ---- pool ----
        static readonly Stack<NetWriter> pool = new Stack<NetWriter>();
        static readonly object poolGate = new object();
        public static NetWriter Rent() { lock (poolGate) { if (pool.Count > 0) { var w = pool.Pop(); w.length = 0; return w; } } return new NetWriter(); }
        public static void Return(NetWriter w) { if (w == null) return; w.length = 0; lock (poolGate) { if (pool.Count < 64) pool.Push(w); } }
    }

    /// <summary>Little-endian reader over a byte array segment. Reusable: <see cref="SetSource"/> points it at new data.</summary>
    public sealed class NetReader
    {
        byte[] data;
        int position, end;

        public NetReader() { data = Array.Empty<byte>(); }
        public NetReader(byte[] data) => SetSource(data, 0, data.Length);
        public NetReader(byte[] data, int offset, int count) => SetSource(data, offset, count);

        public void SetSource(byte[] source, int offset, int count) { data = source; position = offset; end = offset + count; }
        public int Position { get => position; set => position = value; }
        public int End { get => end; set => end = value; }
        public int Remaining => end - position;
        public byte[] Data => data;
        public ReadOnlySpan<byte> RemainingSpan => new ReadOnlySpan<byte>(data, position, end - position);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void Need(int n) { if (position + n > end) throw new IndexOutOfRangeException($"Net message too short: need {n} more bytes, {end - position} left"); }

        public byte ReadByte() { Need(1); return data[position++]; }
        public bool ReadBool() => ReadByte() != 0;
        public ushort ReadUShort() { Need(2); var v = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(position)); position += 2; return v; }
        public short ReadShort() { Need(2); var v = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(position)); position += 2; return v; }
        public uint ReadUInt() { Need(4); var v = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position)); position += 4; return v; }
        public int ReadInt() { Need(4); var v = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(position)); position += 4; return v; }
        public ulong ReadULong() { Need(8); var v = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(position)); position += 8; return v; }
        public long ReadLong() { Need(8); var v = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(position)); position += 8; return v; }
        public float ReadFloat() { Need(4); var v = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(position)); position += 4; return v; }
        public double ReadDouble() { Need(8); var v = BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan(position)); position += 8; return v; }

        public ulong ReadVarUInt()
        {
            ulong v = 0; int shift = 0;
            while (true)
            {
                byte b = ReadByte();
                v |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return v;
                shift += 7;
                if (shift > 63) throw new FormatException("Bad varint");
            }
        }

        public ReadOnlySpan<byte> ReadSpan(int n) { Need(n); var s = new ReadOnlySpan<byte>(data, position, n); position += n; return s; }
        public void Skip(int n) { Need(n); position += n; }

        public byte[] ReadByteArray()
        {
            ulong n = ReadVarUInt();
            if (n == 0) return null;
            return ReadSpan((int)(n - 1)).ToArray();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T ReadUnmanaged<T>() where T : unmanaged
        {
            int size = Unsafe.SizeOf<T>();
            Need(size);
            var v = Unsafe.ReadUnaligned<T>(ref data[position]);
            position += size;
            return v;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T ReadRaw<T>()
        {
            int size = Unsafe.SizeOf<T>();
            Need(size);
            var v = Unsafe.ReadUnaligned<T>(ref data[position]);
            position += size;
            return v;
        }

        public string ReadString()
        {
            ulong n = ReadVarUInt();
            if (n == 0) return null;
            int len = (int)(n - 1);
            Need(len);
            var s = Encoding.UTF8.GetString(data, position, len);
            position += len;
            return s;
        }
    }
}
