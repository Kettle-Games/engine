using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Kettle.Net;
using Unity.Collections;
using UnityEngine;

namespace Unity.Netcode
{
    /// <summary>A type that writes and reads itself through a <see cref="BufferSerializer{T}"/>.</summary>
    public interface INetworkSerializable
    {
        void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter;
    }

    /// <summary>Marker: an unmanaged struct that is safe to send as raw memory.</summary>
    public interface INetworkSerializeByMemcpy { }

    public interface IReaderWriter
    {
        bool IsReader { get; }
        bool IsWriter { get; }
        FastBufferReader GetFastBufferReader();
        FastBufferWriter GetFastBufferWriter();
    }

    /// <summary>Writes little-endian values into a growable buffer (wraps Kettle's pooled <see cref="NetWriter"/>).</summary>
    public struct FastBufferWriter : IDisposable
    {
        internal NetWriter W;
        internal FastBufferWriter(NetWriter w) { W = w; }
        public FastBufferWriter(int size, Allocator allocator, int maxSize = -1) { W = new NetWriter(Math.Max(16, size)); }

        public bool IsInitialized => W != null;
        public int Position { get => W.Length; set => W.Length = value; }
        public int Length => W.Length;
        public int Capacity => W.Data.Length;
        public int MaxCapacity => int.MaxValue;
        public byte[] ToArray() => W.ToArray();
        public void Truncate(int targetSize = -1) { if (targetSize >= 0 && targetSize < W.Length) W.Length = targetSize; }
        public void Seek(int where) => W.Length = where;
        public bool TryBeginWrite(int bytes) { W.Ensure(bytes); return true; }
        public bool TryBeginWriteValue<T>(in T value) where T : unmanaged { W.Ensure(Unsafe.SizeOf<T>()); return true; }
        public void Dispose() { }

        public void WriteByteSafe(byte value) => W.WriteByte(value);
        public void WriteByte(byte value) => W.WriteByte(value);
        public void WriteBytesSafe(byte[] value, int size = -1, int offset = 0) => W.WriteBytes(new ReadOnlySpan<byte>(value, offset, size < 0 ? value.Length - offset : size));
        public void WriteBytes(byte[] value, int size = -1, int offset = 0) => WriteBytesSafe(value, size, offset);
        public void WriteValueSafe<T>(in T value) where T : unmanaged => NetSerializer<T>.Write(W, value);
        public void WriteValue<T>(in T value) where T : unmanaged => NetSerializer<T>.Write(W, value);
        public void WriteValueSafe<T>(T[] value) where T : unmanaged => WriteArray(value);
        public void WriteValue<T>(T[] value) where T : unmanaged => WriteArray(value);
        public void WriteValueSafe(string s, bool oneByteChars = false) => W.WriteString(s);
        public void WriteValue(string s, bool oneByteChars = false) => W.WriteString(s);
        public void WriteNetworkSerializable<T>(in T value) where T : INetworkSerializable => NetSerializer<T>.Write(W, value);
        public void WriteNetworkSerializable<T>(T[] array, int count = -1, int offset = 0) where T : INetworkSerializable
        {
            if (array == null) { W.WriteVarUInt(0); return; }
            int n = count < 0 ? array.Length - offset : count;
            W.WriteVarUInt((ulong)n + 1);
            for (int i = 0; i < n; i++) NetSerializer<T>.Write(W, array[offset + i]);
        }

        void WriteArray<T>(T[] value) where T : unmanaged
        {
            if (value == null) { W.WriteVarUInt(0); return; }
            W.WriteVarUInt((ulong)value.Length + 1);
            W.WriteBytes(MemoryMarshal.AsBytes(value.AsSpan()));
        }

        public struct ForPrimitives { }
        public struct ForEnums { }
        public struct ForStructs { }
        public struct ForNetworkSerializable { }
        public struct ForFixedStrings { }
        public struct ForGeneric { }
    }

    /// <summary>Reads what a <see cref="FastBufferWriter"/> wrote.</summary>
    public struct FastBufferReader : IDisposable
    {
        internal NetReader R;
        internal FastBufferReader(NetReader r) { R = r; }
        public FastBufferReader(byte[] buffer, Allocator copyAllocator, int length = -1, int offset = 0) { R = new NetReader(buffer, offset, length < 0 ? buffer.Length - offset : length); }
        public FastBufferReader(ArraySegment<byte> buffer, Allocator copyAllocator, int length = -1, int offset = 0) { R = new NetReader(buffer.Array, buffer.Offset + offset, length < 0 ? buffer.Count - offset : length); }
        public FastBufferReader(FastBufferWriter writer, Allocator copyAllocator, int length = -1, int offset = 0) { var a = writer.ToArray(); R = new NetReader(a, offset, length < 0 ? a.Length - offset : length); }

        public bool IsInitialized => R != null;
        public int Position => R.Position;
        public int Length => R.End;
        public void Seek(int where) => R.Position = where;
        public bool TryBeginRead(int bytes) => R.Remaining >= bytes;
        public bool TryBeginReadValue<T>(in T value) where T : unmanaged => R.Remaining >= Unsafe.SizeOf<T>();
        public byte[] ToArray() => R.RemainingSpan.ToArray();
        public void Dispose() { }

        public void ReadByteSafe(out byte value) => value = R.ReadByte();
        public void ReadByte(out byte value) => value = R.ReadByte();
        public void ReadBytesSafe(ref byte[] value, int size, int offset = 0) { if (value == null || value.Length < offset + size) Array.Resize(ref value, offset + size); R.ReadSpan(size).CopyTo(value.AsSpan(offset)); }
        public void ReadValueSafe<T>(out T value) where T : unmanaged => value = NetSerializer<T>.Read(R);
        public void ReadValue<T>(out T value) where T : unmanaged => value = NetSerializer<T>.Read(R);
        public void ReadValueSafe<T>(out T[] value) where T : unmanaged => value = ReadArray<T>();
        public void ReadValue<T>(out T[] value) where T : unmanaged => value = ReadArray<T>();
        public void ReadValueSafe(out string s, bool oneByteChars = false) => s = R.ReadString();
        public void ReadValue(out string s, bool oneByteChars = false) => s = R.ReadString();
        public void ReadNetworkSerializable<T>(out T value) where T : INetworkSerializable, new() => value = NetSerializer<T>.Read(R);
        public void ReadNetworkSerializable<T>(out T[] value) where T : INetworkSerializable, new()
        {
            ulong n = R.ReadVarUInt();
            if (n == 0) { value = null; return; }
            value = new T[n - 1];
            for (int i = 0; i < value.Length; i++) value[i] = NetSerializer<T>.Read(R);
        }

        T[] ReadArray<T>() where T : unmanaged
        {
            ulong n = R.ReadVarUInt();
            if (n == 0) return null;
            var a = new T[n - 1];
            R.ReadSpan(a.Length * Unsafe.SizeOf<T>()).CopyTo(MemoryMarshal.AsBytes(a.AsSpan()));
            return a;
        }
    }

    public struct BufferSerializerWriter : IReaderWriter
    {
        readonly FastBufferWriter writer;
        public BufferSerializerWriter(FastBufferWriter writer) { this.writer = writer; }
        public bool IsReader => false;
        public bool IsWriter => true;
        public FastBufferReader GetFastBufferReader() => throw new InvalidOperationException("Cannot retrieve a FastBufferReader from a serializer where IsReader = false");
        public FastBufferWriter GetFastBufferWriter() => writer;
    }

    public struct BufferSerializerReader : IReaderWriter
    {
        readonly FastBufferReader reader;
        public BufferSerializerReader(FastBufferReader reader) { this.reader = reader; }
        public bool IsReader => true;
        public bool IsWriter => false;
        public FastBufferReader GetFastBufferReader() => reader;
        public FastBufferWriter GetFastBufferWriter() => throw new InvalidOperationException("Cannot retrieve a FastBufferWriter from a serializer where IsWriter = false");
    }

    /// <summary>Two-way serializer handed to <see cref="INetworkSerializable.NetworkSerialize"/>: the same calls write or read.</summary>
    public readonly struct BufferSerializer<TReaderWriter> where TReaderWriter : IReaderWriter
    {
        readonly TReaderWriter impl;
        public BufferSerializer(TReaderWriter implementation) { impl = implementation; }

        public bool IsReader => impl.IsReader;
        public bool IsWriter => impl.IsWriter;
        public FastBufferReader GetFastBufferReader() => impl.GetFastBufferReader();
        public FastBufferWriter GetFastBufferWriter() => impl.GetFastBufferWriter();

        NetWriter W => impl.GetFastBufferWriter().W;
        NetReader R => impl.GetFastBufferReader().R;

        void Raw<T>(ref T value)
        {
            if (impl.IsReader) value = NetSerializer<T>.Read(R);
            else NetSerializer<T>.Write(W, value);
        }

        public void SerializeValue(ref string s, bool oneByteChars = false) { if (impl.IsReader) s = R.ReadString(); else W.WriteString(s); }
        public void SerializeValue(ref byte value) => Raw(ref value);
        public void SerializeValue<T>(ref T value, FastBufferWriter.ForPrimitives unused = default) where T : unmanaged, IComparable, IConvertible, IComparable<T>, IEquatable<T> => Raw(ref value);
        public void SerializeValue<T>(ref T[] value, FastBufferWriter.ForPrimitives unused = default) where T : unmanaged, IComparable, IConvertible, IComparable<T>, IEquatable<T> => Array(ref value);
        public void SerializeValue<T>(ref T value, FastBufferWriter.ForEnums unused = default) where T : unmanaged, Enum => Raw(ref value);
        public void SerializeValue<T>(ref T[] value, FastBufferWriter.ForEnums unused = default) where T : unmanaged, Enum => Array(ref value);
        public void SerializeValue<T>(ref T value, FastBufferWriter.ForStructs unused = default) where T : unmanaged, INetworkSerializeByMemcpy => Raw(ref value);
        public void SerializeValue<T>(ref T[] value, FastBufferWriter.ForStructs unused = default) where T : unmanaged, INetworkSerializeByMemcpy => Array(ref value);
        public void SerializeValue<T>(ref T value, FastBufferWriter.ForNetworkSerializable unused = default) where T : INetworkSerializable, new() => Raw(ref value);
        public void SerializeValue<T>(ref T[] value, FastBufferWriter.ForNetworkSerializable unused = default) where T : INetworkSerializable, new()
        {
            if (impl.IsReader) impl.GetFastBufferReader().ReadNetworkSerializable(out value);
            else impl.GetFastBufferWriter().WriteNetworkSerializable(value);
        }
        public void SerializeValue<T>(ref T value, FastBufferWriter.ForFixedStrings unused = default) where T : unmanaged, INativeList<byte>, IUTF8Bytes
        {
            if (impl.IsReader)
            {
                int n = (int)R.ReadVarUInt();
                value.Length = n;
                var src = R.ReadSpan(n);
                for (int i = 0; i < n; i++) value[i] = src[i];
            }
            else
            {
                var w = W;
                int n = value.Length;
                w.WriteVarUInt((ulong)n);
                for (int i = 0; i < n; i++) w.WriteByte(value[i]);
            }
        }
        public void SerializeValue(ref Vector2 value) => Raw(ref value);
        public void SerializeValue(ref Vector3 value) => Raw(ref value);
        public void SerializeValue(ref Vector4 value) => Raw(ref value);
        public void SerializeValue(ref Quaternion value) => Raw(ref value);
        public void SerializeValue(ref Color value) => Raw(ref value);
        public void SerializeValue(ref Color32 value) => Raw(ref value);
        public void SerializeValue(ref Vector2Int value) => Raw(ref value);
        public void SerializeValue(ref Vector3Int value) => Raw(ref value);
        public void SerializeValue(ref Vector2[] value) => Array(ref value);
        public void SerializeValue(ref Vector3[] value) => Array(ref value);
        public void SerializeValue(ref Quaternion[] value) => Array(ref value);
        public void SerializeValue(ref Color[] value) => Array(ref value);

        public void SerializeNetworkSerializable<T>(ref T value) where T : INetworkSerializable, new() => Raw(ref value);
        public bool PreCheck(int amount) => true;
        public void SerializeValuePreChecked<T>(ref T value, FastBufferWriter.ForPrimitives unused = default) where T : unmanaged, IComparable, IConvertible, IComparable<T>, IEquatable<T> => Raw(ref value);
        public void SerializeValuePreChecked(ref byte value) => Raw(ref value);
        public void SerializeValuePreChecked(ref string s, bool oneByteChars = false) => SerializeValue(ref s, oneByteChars);
        public void SerializeValuePreChecked(ref Vector3 value) => Raw(ref value);
        public void SerializeValuePreChecked(ref Quaternion value) => Raw(ref value);

        void Array<T>(ref T[] value) where T : unmanaged
        {
            if (impl.IsReader) impl.GetFastBufferReader().ReadValueSafe(out value);
            else impl.GetFastBufferWriter().WriteValueSafe(value);
        }
    }

    /// <summary>
    /// How one value type goes on the wire, chosen once per T: fixed strings as length + UTF-8, unmanaged
    /// values as raw little-endian memory, strings / byte arrays length-prefixed, INetworkSerializable through
    /// its NetworkSerialize. No Reflection.Emit; the type checks fold away per instantiation.
    /// </summary>
    internal static class NetSerializer<T>
    {
        enum Kind { Raw, Fs32, Fs64, Fs128, Fs512, Fs4096, String, Bytes, Serializable, Unsupported }
        static readonly Kind kind = Classify();
        static bool warned;

        static Kind Classify()
        {
            var t = typeof(T);
            if (t == typeof(FixedString32Bytes)) return Kind.Fs32;
            if (t == typeof(FixedString64Bytes)) return Kind.Fs64;
            if (t == typeof(FixedString128Bytes)) return Kind.Fs128;
            if (t == typeof(FixedString512Bytes)) return Kind.Fs512;
            if (t == typeof(FixedString4096Bytes)) return Kind.Fs4096;
            if (typeof(INetworkSerializable).IsAssignableFrom(t)) return Kind.Serializable;
            if (!RuntimeHelpers.IsReferenceOrContainsReferences<T>()) return Kind.Raw;
            if (t == typeof(string)) return Kind.String;
            if (t == typeof(byte[])) return Kind.Bytes;
            return Kind.Unsupported;
        }

        public static bool IsFixedString => kind >= Kind.Fs32 && kind <= Kind.Fs4096;

        public static void Write(NetWriter w, in T value)
        {
            switch (kind)
            {
                case Kind.Raw: w.WriteRaw(value); return;
                case Kind.Fs32: Unsafe.As<T, FixedString32Bytes>(ref Unsafe.AsRef(in value)).WireWrite(w); return;
                case Kind.Fs64: Unsafe.As<T, FixedString64Bytes>(ref Unsafe.AsRef(in value)).WireWrite(w); return;
                case Kind.Fs128: Unsafe.As<T, FixedString128Bytes>(ref Unsafe.AsRef(in value)).WireWrite(w); return;
                case Kind.Fs512: Unsafe.As<T, FixedString512Bytes>(ref Unsafe.AsRef(in value)).WireWrite(w); return;
                case Kind.Fs4096: Unsafe.As<T, FixedString4096Bytes>(ref Unsafe.AsRef(in value)).WireWrite(w); return;
                case Kind.String: w.WriteString((string)(object)value); return;
                case Kind.Bytes: w.WriteByteArray((byte[])(object)value); return;
                case Kind.Serializable:
                    {
                        if (!typeof(T).IsValueType) { w.WriteBool(value != null); if (value == null) return; }
                        var ser = new BufferSerializer<BufferSerializerWriter>(new BufferSerializerWriter(new FastBufferWriter(w)));
                        ((INetworkSerializable)value).NetworkSerialize(ser);
                        return;
                    }
                default: Unsupported(); return;
            }
        }

        public static T Read(NetReader r)
        {
            switch (kind)
            {
                case Kind.Raw: return r.ReadRaw<T>();
                case Kind.Fs32: { var v = default(T); Unsafe.As<T, FixedString32Bytes>(ref v).WireRead(r); return v; }
                case Kind.Fs64: { var v = default(T); Unsafe.As<T, FixedString64Bytes>(ref v).WireRead(r); return v; }
                case Kind.Fs128: { var v = default(T); Unsafe.As<T, FixedString128Bytes>(ref v).WireRead(r); return v; }
                case Kind.Fs512: { var v = default(T); Unsafe.As<T, FixedString512Bytes>(ref v).WireRead(r); return v; }
                case Kind.Fs4096: { var v = default(T); Unsafe.As<T, FixedString4096Bytes>(ref v).WireRead(r); return v; }
                case Kind.String: return (T)(object)r.ReadString();
                case Kind.Bytes: return (T)(object)r.ReadByteArray();
                case Kind.Serializable:
                    {
                        if (!typeof(T).IsValueType && !r.ReadBool()) return default;
                        object boxed = typeof(T).IsValueType ? default(T) : Activator.CreateInstance<T>();
                        var ser = new BufferSerializer<BufferSerializerReader>(new BufferSerializerReader(new FastBufferReader(r)));
                        ((INetworkSerializable)boxed).NetworkSerialize(ser);
                        return (T)boxed;
                    }
                default: Unsupported(); return default;
            }
        }

        public static bool AreEqual(in T a, in T b)
        {
            if (kind == Kind.Raw)
                return MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<T, byte>(ref Unsafe.AsRef(in a)), Unsafe.SizeOf<T>())
                    .SequenceEqual(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<T, byte>(ref Unsafe.AsRef(in b)), Unsafe.SizeOf<T>()));
            if (kind == Kind.Bytes)
            {
                var x = (byte[])(object)a; var y = (byte[])(object)b;
                if (ReferenceEquals(x, y)) return true;
                if (x == null || y == null) return false;
                return x.AsSpan().SequenceEqual(y);
            }
            return EqualityComparer<T>.Default.Equals(a, b);
        }

        static void Unsupported()
        {
            if (warned) return;
            warned = true;
            Kettle.Log.NotYet($"Netcode serialization of {typeof(T).FullName}");
        }
    }
}
