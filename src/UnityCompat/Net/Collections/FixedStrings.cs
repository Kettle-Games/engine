// Unity.Collections fixed strings: UTF-8 bytes stored inline (2-byte length + bytes + a null terminator),
// so they are unmanaged and can live in NetworkVariables / NetworkLists. Written from the public docs.
// The five types differ only in size.
using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Kettle.Net;

namespace Unity.Collections
{
    [InlineArray(30)] internal struct FixedBytes30 { byte e0; }

    /// <summary>A UTF-8 string of at most 29 bytes, stored inline in 32 bytes.</summary>
    public struct FixedString32Bytes : INativeList<byte>, IUTF8Bytes, IEquatable<FixedString32Bytes>, IComparable<FixedString32Bytes>
    {
        public const int UTF8MaxLengthInBytes = 29;
        ushort utf8LengthInBytes;
        FixedBytes30 bytes;

        public FixedString32Bytes(string source) { this = default; FixedStringUtil.Assign(Bytes, ref utf8LengthInBytes, source, UTF8MaxLengthInBytes, "FixedString32Bytes", true); }
        public static implicit operator FixedString32Bytes(string s) => new FixedString32Bytes(s);

        [UnscopedRef] Span<byte> Bytes => bytes;
        public int Length { readonly get => utf8LengthInBytes; set { if ((uint)value > UTF8MaxLengthInBytes) throw new ArgumentOutOfRangeException(nameof(value)); if (value < utf8LengthInBytes) Bytes.Slice(value, utf8LengthInBytes - value).Clear(); utf8LengthInBytes = (ushort)value; } }
        public int Capacity { readonly get => UTF8MaxLengthInBytes; set { } }
        public readonly bool IsEmpty => utf8LengthInBytes == 0;
        public string Value => ToString();
        public byte this[int index] { readonly get => ((ReadOnlySpan<byte>)bytes)[index]; set => Bytes[index] = value; }
        [UnscopedRef] public ref byte ElementAt(int index) => ref Bytes[index];
        public void Clear() { Bytes.Clear(); utf8LengthInBytes = 0; }
        public bool TryResize(int newLength, NativeArrayOptions clearOptions = NativeArrayOptions.ClearMemory) { if ((uint)newLength > UTF8MaxLengthInBytes) return false; Length = newLength; return true; }
        [UnscopedRef] public readonly ReadOnlySpan<byte> AsReadOnlySpan() => ((ReadOnlySpan<byte>)bytes).Slice(0, utf8LengthInBytes);

        public CopyError CopyFrom(string source) => FixedStringUtil.Assign(Bytes, ref utf8LengthInBytes, source, UTF8MaxLengthInBytes, null, false);
        public CopyError CopyFromTruncated(string source) { FixedStringUtil.Assign(Bytes, ref utf8LengthInBytes, source, UTF8MaxLengthInBytes, null, false); return CopyError.None; }
        public FormatError Append(string s) => FixedStringUtil.Append(Bytes, ref utf8LengthInBytes, s, UTF8MaxLengthInBytes);
        public FormatError Append(char c) => Append(c.ToString());

        public override readonly string ToString() => FixedStringUtil.Decode(AsReadOnlySpan());
        public readonly string ConvertToString() => ToString();
        public override readonly int GetHashCode() => FixedStringUtil.Hash(AsReadOnlySpan());
        public readonly bool Equals(FixedString32Bytes other) => AsReadOnlySpan().SequenceEqual(other.AsReadOnlySpan());
        public readonly bool Equals(string other) => ToString() == other;
        public override readonly bool Equals(object obj) => obj is FixedString32Bytes f ? Equals(f) : obj is string s && Equals(s);
        public readonly int CompareTo(FixedString32Bytes other) => AsReadOnlySpan().SequenceCompareTo(other.AsReadOnlySpan());
        public static bool operator ==(in FixedString32Bytes a, in FixedString32Bytes b) => a.Equals(b);
        public static bool operator !=(in FixedString32Bytes a, in FixedString32Bytes b) => !a.Equals(b);

        internal readonly void WireWrite(NetWriter w) { w.WriteVarUInt(utf8LengthInBytes); w.WriteBytes(AsReadOnlySpan()); }
        internal void WireRead(NetReader r) { int n = (int)r.ReadVarUInt(); if (n > UTF8MaxLengthInBytes) throw new FormatException("FixedString32Bytes too long on the wire"); Clear(); r.ReadSpan(n).CopyTo(Bytes); utf8LengthInBytes = (ushort)n; }
    }

    [InlineArray(62)] internal struct FixedBytes62 { byte e0; }

    /// <summary>A UTF-8 string of at most 61 bytes, stored inline in 64 bytes.</summary>
    public struct FixedString64Bytes : INativeList<byte>, IUTF8Bytes, IEquatable<FixedString64Bytes>, IComparable<FixedString64Bytes>
    {
        public const int UTF8MaxLengthInBytes = 61;
        ushort utf8LengthInBytes;
        FixedBytes62 bytes;

        public FixedString64Bytes(string source) { this = default; FixedStringUtil.Assign(Bytes, ref utf8LengthInBytes, source, UTF8MaxLengthInBytes, "FixedString64Bytes", true); }
        public static implicit operator FixedString64Bytes(string s) => new FixedString64Bytes(s);

        [UnscopedRef] Span<byte> Bytes => bytes;
        public int Length { readonly get => utf8LengthInBytes; set { if ((uint)value > UTF8MaxLengthInBytes) throw new ArgumentOutOfRangeException(nameof(value)); if (value < utf8LengthInBytes) Bytes.Slice(value, utf8LengthInBytes - value).Clear(); utf8LengthInBytes = (ushort)value; } }
        public int Capacity { readonly get => UTF8MaxLengthInBytes; set { } }
        public readonly bool IsEmpty => utf8LengthInBytes == 0;
        public string Value => ToString();
        public byte this[int index] { readonly get => ((ReadOnlySpan<byte>)bytes)[index]; set => Bytes[index] = value; }
        [UnscopedRef] public ref byte ElementAt(int index) => ref Bytes[index];
        public void Clear() { Bytes.Clear(); utf8LengthInBytes = 0; }
        public bool TryResize(int newLength, NativeArrayOptions clearOptions = NativeArrayOptions.ClearMemory) { if ((uint)newLength > UTF8MaxLengthInBytes) return false; Length = newLength; return true; }
        [UnscopedRef] public readonly ReadOnlySpan<byte> AsReadOnlySpan() => ((ReadOnlySpan<byte>)bytes).Slice(0, utf8LengthInBytes);

        public CopyError CopyFrom(string source) => FixedStringUtil.Assign(Bytes, ref utf8LengthInBytes, source, UTF8MaxLengthInBytes, null, false);
        public CopyError CopyFromTruncated(string source) { FixedStringUtil.Assign(Bytes, ref utf8LengthInBytes, source, UTF8MaxLengthInBytes, null, false); return CopyError.None; }
        public FormatError Append(string s) => FixedStringUtil.Append(Bytes, ref utf8LengthInBytes, s, UTF8MaxLengthInBytes);
        public FormatError Append(char c) => Append(c.ToString());

        public override readonly string ToString() => FixedStringUtil.Decode(AsReadOnlySpan());
        public readonly string ConvertToString() => ToString();
        public override readonly int GetHashCode() => FixedStringUtil.Hash(AsReadOnlySpan());
        public readonly bool Equals(FixedString64Bytes other) => AsReadOnlySpan().SequenceEqual(other.AsReadOnlySpan());
        public readonly bool Equals(string other) => ToString() == other;
        public override readonly bool Equals(object obj) => obj is FixedString64Bytes f ? Equals(f) : obj is string s && Equals(s);
        public readonly int CompareTo(FixedString64Bytes other) => AsReadOnlySpan().SequenceCompareTo(other.AsReadOnlySpan());
        public static bool operator ==(in FixedString64Bytes a, in FixedString64Bytes b) => a.Equals(b);
        public static bool operator !=(in FixedString64Bytes a, in FixedString64Bytes b) => !a.Equals(b);

        internal readonly void WireWrite(NetWriter w) { w.WriteVarUInt(utf8LengthInBytes); w.WriteBytes(AsReadOnlySpan()); }
        internal void WireRead(NetReader r) { int n = (int)r.ReadVarUInt(); if (n > UTF8MaxLengthInBytes) throw new FormatException("FixedString64Bytes too long on the wire"); Clear(); r.ReadSpan(n).CopyTo(Bytes); utf8LengthInBytes = (ushort)n; }
    }

    [InlineArray(126)] internal struct FixedBytes126 { byte e0; }

    /// <summary>A UTF-8 string of at most 125 bytes, stored inline in 128 bytes.</summary>
    public struct FixedString128Bytes : INativeList<byte>, IUTF8Bytes, IEquatable<FixedString128Bytes>, IComparable<FixedString128Bytes>
    {
        public const int UTF8MaxLengthInBytes = 125;
        ushort utf8LengthInBytes;
        FixedBytes126 bytes;

        public FixedString128Bytes(string source) { this = default; FixedStringUtil.Assign(Bytes, ref utf8LengthInBytes, source, UTF8MaxLengthInBytes, "FixedString128Bytes", true); }
        public static implicit operator FixedString128Bytes(string s) => new FixedString128Bytes(s);

        [UnscopedRef] Span<byte> Bytes => bytes;
        public int Length { readonly get => utf8LengthInBytes; set { if ((uint)value > UTF8MaxLengthInBytes) throw new ArgumentOutOfRangeException(nameof(value)); if (value < utf8LengthInBytes) Bytes.Slice(value, utf8LengthInBytes - value).Clear(); utf8LengthInBytes = (ushort)value; } }
        public int Capacity { readonly get => UTF8MaxLengthInBytes; set { } }
        public readonly bool IsEmpty => utf8LengthInBytes == 0;
        public string Value => ToString();
        public byte this[int index] { readonly get => ((ReadOnlySpan<byte>)bytes)[index]; set => Bytes[index] = value; }
        [UnscopedRef] public ref byte ElementAt(int index) => ref Bytes[index];
        public void Clear() { Bytes.Clear(); utf8LengthInBytes = 0; }
        public bool TryResize(int newLength, NativeArrayOptions clearOptions = NativeArrayOptions.ClearMemory) { if ((uint)newLength > UTF8MaxLengthInBytes) return false; Length = newLength; return true; }
        [UnscopedRef] public readonly ReadOnlySpan<byte> AsReadOnlySpan() => ((ReadOnlySpan<byte>)bytes).Slice(0, utf8LengthInBytes);

        public CopyError CopyFrom(string source) => FixedStringUtil.Assign(Bytes, ref utf8LengthInBytes, source, UTF8MaxLengthInBytes, null, false);
        public CopyError CopyFromTruncated(string source) { FixedStringUtil.Assign(Bytes, ref utf8LengthInBytes, source, UTF8MaxLengthInBytes, null, false); return CopyError.None; }
        public FormatError Append(string s) => FixedStringUtil.Append(Bytes, ref utf8LengthInBytes, s, UTF8MaxLengthInBytes);
        public FormatError Append(char c) => Append(c.ToString());

        public override readonly string ToString() => FixedStringUtil.Decode(AsReadOnlySpan());
        public readonly string ConvertToString() => ToString();
        public override readonly int GetHashCode() => FixedStringUtil.Hash(AsReadOnlySpan());
        public readonly bool Equals(FixedString128Bytes other) => AsReadOnlySpan().SequenceEqual(other.AsReadOnlySpan());
        public readonly bool Equals(string other) => ToString() == other;
        public override readonly bool Equals(object obj) => obj is FixedString128Bytes f ? Equals(f) : obj is string s && Equals(s);
        public readonly int CompareTo(FixedString128Bytes other) => AsReadOnlySpan().SequenceCompareTo(other.AsReadOnlySpan());
        public static bool operator ==(in FixedString128Bytes a, in FixedString128Bytes b) => a.Equals(b);
        public static bool operator !=(in FixedString128Bytes a, in FixedString128Bytes b) => !a.Equals(b);

        internal readonly void WireWrite(NetWriter w) { w.WriteVarUInt(utf8LengthInBytes); w.WriteBytes(AsReadOnlySpan()); }
        internal void WireRead(NetReader r) { int n = (int)r.ReadVarUInt(); if (n > UTF8MaxLengthInBytes) throw new FormatException("FixedString128Bytes too long on the wire"); Clear(); r.ReadSpan(n).CopyTo(Bytes); utf8LengthInBytes = (ushort)n; }
    }

    [InlineArray(510)] internal struct FixedBytes510 { byte e0; }

    /// <summary>A UTF-8 string of at most 509 bytes, stored inline in 512 bytes.</summary>
    public struct FixedString512Bytes : INativeList<byte>, IUTF8Bytes, IEquatable<FixedString512Bytes>, IComparable<FixedString512Bytes>
    {
        public const int UTF8MaxLengthInBytes = 509;
        ushort utf8LengthInBytes;
        FixedBytes510 bytes;

        public FixedString512Bytes(string source) { this = default; FixedStringUtil.Assign(Bytes, ref utf8LengthInBytes, source, UTF8MaxLengthInBytes, "FixedString512Bytes", true); }
        public static implicit operator FixedString512Bytes(string s) => new FixedString512Bytes(s);

        [UnscopedRef] Span<byte> Bytes => bytes;
        public int Length { readonly get => utf8LengthInBytes; set { if ((uint)value > UTF8MaxLengthInBytes) throw new ArgumentOutOfRangeException(nameof(value)); if (value < utf8LengthInBytes) Bytes.Slice(value, utf8LengthInBytes - value).Clear(); utf8LengthInBytes = (ushort)value; } }
        public int Capacity { readonly get => UTF8MaxLengthInBytes; set { } }
        public readonly bool IsEmpty => utf8LengthInBytes == 0;
        public string Value => ToString();
        public byte this[int index] { readonly get => ((ReadOnlySpan<byte>)bytes)[index]; set => Bytes[index] = value; }
        [UnscopedRef] public ref byte ElementAt(int index) => ref Bytes[index];
        public void Clear() { Bytes.Clear(); utf8LengthInBytes = 0; }
        public bool TryResize(int newLength, NativeArrayOptions clearOptions = NativeArrayOptions.ClearMemory) { if ((uint)newLength > UTF8MaxLengthInBytes) return false; Length = newLength; return true; }
        [UnscopedRef] public readonly ReadOnlySpan<byte> AsReadOnlySpan() => ((ReadOnlySpan<byte>)bytes).Slice(0, utf8LengthInBytes);

        public CopyError CopyFrom(string source) => FixedStringUtil.Assign(Bytes, ref utf8LengthInBytes, source, UTF8MaxLengthInBytes, null, false);
        public CopyError CopyFromTruncated(string source) { FixedStringUtil.Assign(Bytes, ref utf8LengthInBytes, source, UTF8MaxLengthInBytes, null, false); return CopyError.None; }
        public FormatError Append(string s) => FixedStringUtil.Append(Bytes, ref utf8LengthInBytes, s, UTF8MaxLengthInBytes);
        public FormatError Append(char c) => Append(c.ToString());

        public override readonly string ToString() => FixedStringUtil.Decode(AsReadOnlySpan());
        public readonly string ConvertToString() => ToString();
        public override readonly int GetHashCode() => FixedStringUtil.Hash(AsReadOnlySpan());
        public readonly bool Equals(FixedString512Bytes other) => AsReadOnlySpan().SequenceEqual(other.AsReadOnlySpan());
        public readonly bool Equals(string other) => ToString() == other;
        public override readonly bool Equals(object obj) => obj is FixedString512Bytes f ? Equals(f) : obj is string s && Equals(s);
        public readonly int CompareTo(FixedString512Bytes other) => AsReadOnlySpan().SequenceCompareTo(other.AsReadOnlySpan());
        public static bool operator ==(in FixedString512Bytes a, in FixedString512Bytes b) => a.Equals(b);
        public static bool operator !=(in FixedString512Bytes a, in FixedString512Bytes b) => !a.Equals(b);

        internal readonly void WireWrite(NetWriter w) { w.WriteVarUInt(utf8LengthInBytes); w.WriteBytes(AsReadOnlySpan()); }
        internal void WireRead(NetReader r) { int n = (int)r.ReadVarUInt(); if (n > UTF8MaxLengthInBytes) throw new FormatException("FixedString512Bytes too long on the wire"); Clear(); r.ReadSpan(n).CopyTo(Bytes); utf8LengthInBytes = (ushort)n; }
    }

    [InlineArray(4094)] internal struct FixedBytes4094 { byte e0; }

    /// <summary>A UTF-8 string of at most 4093 bytes, stored inline in 4096 bytes.</summary>
    public struct FixedString4096Bytes : INativeList<byte>, IUTF8Bytes, IEquatable<FixedString4096Bytes>, IComparable<FixedString4096Bytes>
    {
        public const int UTF8MaxLengthInBytes = 4093;
        ushort utf8LengthInBytes;
        FixedBytes4094 bytes;

        public FixedString4096Bytes(string source) { this = default; FixedStringUtil.Assign(Bytes, ref utf8LengthInBytes, source, UTF8MaxLengthInBytes, "FixedString4096Bytes", true); }
        public static implicit operator FixedString4096Bytes(string s) => new FixedString4096Bytes(s);

        [UnscopedRef] Span<byte> Bytes => bytes;
        public int Length { readonly get => utf8LengthInBytes; set { if ((uint)value > UTF8MaxLengthInBytes) throw new ArgumentOutOfRangeException(nameof(value)); if (value < utf8LengthInBytes) Bytes.Slice(value, utf8LengthInBytes - value).Clear(); utf8LengthInBytes = (ushort)value; } }
        public int Capacity { readonly get => UTF8MaxLengthInBytes; set { } }
        public readonly bool IsEmpty => utf8LengthInBytes == 0;
        public string Value => ToString();
        public byte this[int index] { readonly get => ((ReadOnlySpan<byte>)bytes)[index]; set => Bytes[index] = value; }
        [UnscopedRef] public ref byte ElementAt(int index) => ref Bytes[index];
        public void Clear() { Bytes.Clear(); utf8LengthInBytes = 0; }
        public bool TryResize(int newLength, NativeArrayOptions clearOptions = NativeArrayOptions.ClearMemory) { if ((uint)newLength > UTF8MaxLengthInBytes) return false; Length = newLength; return true; }
        [UnscopedRef] public readonly ReadOnlySpan<byte> AsReadOnlySpan() => ((ReadOnlySpan<byte>)bytes).Slice(0, utf8LengthInBytes);

        public CopyError CopyFrom(string source) => FixedStringUtil.Assign(Bytes, ref utf8LengthInBytes, source, UTF8MaxLengthInBytes, null, false);
        public CopyError CopyFromTruncated(string source) { FixedStringUtil.Assign(Bytes, ref utf8LengthInBytes, source, UTF8MaxLengthInBytes, null, false); return CopyError.None; }
        public FormatError Append(string s) => FixedStringUtil.Append(Bytes, ref utf8LengthInBytes, s, UTF8MaxLengthInBytes);
        public FormatError Append(char c) => Append(c.ToString());

        public override readonly string ToString() => FixedStringUtil.Decode(AsReadOnlySpan());
        public readonly string ConvertToString() => ToString();
        public override readonly int GetHashCode() => FixedStringUtil.Hash(AsReadOnlySpan());
        public readonly bool Equals(FixedString4096Bytes other) => AsReadOnlySpan().SequenceEqual(other.AsReadOnlySpan());
        public readonly bool Equals(string other) => ToString() == other;
        public override readonly bool Equals(object obj) => obj is FixedString4096Bytes f ? Equals(f) : obj is string s && Equals(s);
        public readonly int CompareTo(FixedString4096Bytes other) => AsReadOnlySpan().SequenceCompareTo(other.AsReadOnlySpan());
        public static bool operator ==(in FixedString4096Bytes a, in FixedString4096Bytes b) => a.Equals(b);
        public static bool operator !=(in FixedString4096Bytes a, in FixedString4096Bytes b) => !a.Equals(b);

        internal readonly void WireWrite(NetWriter w) { w.WriteVarUInt(utf8LengthInBytes); w.WriteBytes(AsReadOnlySpan()); }
        internal void WireRead(NetReader r) { int n = (int)r.ReadVarUInt(); if (n > UTF8MaxLengthInBytes) throw new FormatException("FixedString4096Bytes too long on the wire"); Clear(); r.ReadSpan(n).CopyTo(Bytes); utf8LengthInBytes = (ushort)n; }
    }

}
