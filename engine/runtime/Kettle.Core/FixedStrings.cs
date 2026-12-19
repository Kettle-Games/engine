using System.Runtime.CompilerServices;
using System.Text;

namespace Kettle;

// Unity.Collections' fixed strings, with their names and meanings: a UTF-8 string inside a struct of a fixed size
// (2 bytes of length, the text, a terminating zero), so it needs no allocation and can live in a network variable.
// Text too long for one is cut at a character boundary. Written from Unity's documentation.

/// <summary>Up to 29 bytes of UTF-8 text in 32 bytes.</summary>
public struct FixedString32Bytes : IEquatable<FixedString32Bytes>
{
    [InlineArray(29)] struct Bytes { byte b; }
    ushort length;
    Bytes bytes;
#pragma warning disable CS0169
    byte terminator;
#pragma warning restore CS0169

    public const int UTF8MaxLengthInBytes = 29;
    public FixedString32Bytes(string text) { this = default; length = (ushort)FixedText.Copy(text, bytes); }
    public int Length => length;
    public bool IsEmpty => length == 0;
    public override string ToString() => Encoding.UTF8.GetString(((ReadOnlySpan<byte>)bytes)[..length]);
    public bool Equals(FixedString32Bytes other) => ((ReadOnlySpan<byte>)bytes)[..length].SequenceEqual(((ReadOnlySpan<byte>)other.bytes)[..other.length]);
    public override bool Equals(object obj) => obj is FixedString32Bytes o && Equals(o);
    public override int GetHashCode() { var h = new HashCode(); h.AddBytes(((ReadOnlySpan<byte>)bytes)[..length]); return h.ToHashCode(); }
    public static bool operator ==(FixedString32Bytes a, FixedString32Bytes b) => a.Equals(b);
    public static bool operator !=(FixedString32Bytes a, FixedString32Bytes b) => !a.Equals(b);
    public static implicit operator FixedString32Bytes(string text) => new(text);
    /// <summary>Replaces the text with as much of <paramref name="text"/> as fits.</summary>
    public CopyError CopyFromTruncated(string text)
    {
        this = default;
        length = (ushort)FixedText.Copy(text, bytes);
        return FixedText.Truncated(text, length);
    }
}

/// <summary>Up to 61 bytes of UTF-8 text in 64 bytes.</summary>
public struct FixedString64Bytes : IEquatable<FixedString64Bytes>
{
    [InlineArray(61)] struct Bytes { byte b; }
    ushort length;
    Bytes bytes;
#pragma warning disable CS0169
    byte terminator;
#pragma warning restore CS0169

    public const int UTF8MaxLengthInBytes = 61;
    public FixedString64Bytes(string text) { this = default; length = (ushort)FixedText.Copy(text, bytes); }
    public int Length => length;
    public bool IsEmpty => length == 0;
    public override string ToString() => Encoding.UTF8.GetString(((ReadOnlySpan<byte>)bytes)[..length]);
    public bool Equals(FixedString64Bytes other) => ((ReadOnlySpan<byte>)bytes)[..length].SequenceEqual(((ReadOnlySpan<byte>)other.bytes)[..other.length]);
    public override bool Equals(object obj) => obj is FixedString64Bytes o && Equals(o);
    public override int GetHashCode() { var h = new HashCode(); h.AddBytes(((ReadOnlySpan<byte>)bytes)[..length]); return h.ToHashCode(); }
    public static bool operator ==(FixedString64Bytes a, FixedString64Bytes b) => a.Equals(b);
    public static bool operator !=(FixedString64Bytes a, FixedString64Bytes b) => !a.Equals(b);
    public static implicit operator FixedString64Bytes(string text) => new(text);
    /// <summary>Replaces the text with as much of <paramref name="text"/> as fits.</summary>
    public CopyError CopyFromTruncated(string text)
    {
        this = default;
        length = (ushort)FixedText.Copy(text, bytes);
        return FixedText.Truncated(text, length);
    }
}

/// <summary>Up to 125 bytes of UTF-8 text in 128 bytes.</summary>
public struct FixedString128Bytes : IEquatable<FixedString128Bytes>
{
    [InlineArray(125)] struct Bytes { byte b; }
    ushort length;
    Bytes bytes;
#pragma warning disable CS0169
    byte terminator;
#pragma warning restore CS0169

    public const int UTF8MaxLengthInBytes = 125;
    public FixedString128Bytes(string text) { this = default; length = (ushort)FixedText.Copy(text, bytes); }
    public int Length => length;
    public bool IsEmpty => length == 0;
    public override string ToString() => Encoding.UTF8.GetString(((ReadOnlySpan<byte>)bytes)[..length]);
    public bool Equals(FixedString128Bytes other) => ((ReadOnlySpan<byte>)bytes)[..length].SequenceEqual(((ReadOnlySpan<byte>)other.bytes)[..other.length]);
    public override bool Equals(object obj) => obj is FixedString128Bytes o && Equals(o);
    public override int GetHashCode() { var h = new HashCode(); h.AddBytes(((ReadOnlySpan<byte>)bytes)[..length]); return h.ToHashCode(); }
    public static bool operator ==(FixedString128Bytes a, FixedString128Bytes b) => a.Equals(b);
    public static bool operator !=(FixedString128Bytes a, FixedString128Bytes b) => !a.Equals(b);
    public static implicit operator FixedString128Bytes(string text) => new(text);
    /// <summary>Replaces the text with as much of <paramref name="text"/> as fits.</summary>
    public CopyError CopyFromTruncated(string text)
    {
        this = default;
        length = (ushort)FixedText.Copy(text, bytes);
        return FixedText.Truncated(text, length);
    }
}

/// <summary>Up to 509 bytes of UTF-8 text in 512 bytes.</summary>
public struct FixedString512Bytes : IEquatable<FixedString512Bytes>
{
    [InlineArray(509)] struct Bytes { byte b; }
    ushort length;
    Bytes bytes;
#pragma warning disable CS0169
    byte terminator;
#pragma warning restore CS0169

    public const int UTF8MaxLengthInBytes = 509;
    public FixedString512Bytes(string text) { this = default; length = (ushort)FixedText.Copy(text, bytes); }
    public int Length => length;
    public bool IsEmpty => length == 0;
    public override string ToString() => Encoding.UTF8.GetString(((ReadOnlySpan<byte>)bytes)[..length]);
    public bool Equals(FixedString512Bytes other) => ((ReadOnlySpan<byte>)bytes)[..length].SequenceEqual(((ReadOnlySpan<byte>)other.bytes)[..other.length]);
    public override bool Equals(object obj) => obj is FixedString512Bytes o && Equals(o);
    public override int GetHashCode() { var h = new HashCode(); h.AddBytes(((ReadOnlySpan<byte>)bytes)[..length]); return h.ToHashCode(); }
    public static bool operator ==(FixedString512Bytes a, FixedString512Bytes b) => a.Equals(b);
    public static bool operator !=(FixedString512Bytes a, FixedString512Bytes b) => !a.Equals(b);
    public static implicit operator FixedString512Bytes(string text) => new(text);
    /// <summary>Replaces the text with as much of <paramref name="text"/> as fits.</summary>
    public CopyError CopyFromTruncated(string text)
    {
        this = default;
        length = (ushort)FixedText.Copy(text, bytes);
        return FixedText.Truncated(text, length);
    }
}

/// <summary>Up to 4093 bytes of UTF-8 text in 4096 bytes.</summary>
public struct FixedString4096Bytes : IEquatable<FixedString4096Bytes>
{
    [InlineArray(4093)] struct Bytes { byte b; }
    ushort length;
    Bytes bytes;
#pragma warning disable CS0169
    byte terminator;
#pragma warning restore CS0169

    public const int UTF8MaxLengthInBytes = 4093;
    public FixedString4096Bytes(string text) { this = default; length = (ushort)FixedText.Copy(text, bytes); }
    public int Length => length;
    public bool IsEmpty => length == 0;
    public override string ToString() => Encoding.UTF8.GetString(((ReadOnlySpan<byte>)bytes)[..length]);
    public bool Equals(FixedString4096Bytes other) => ((ReadOnlySpan<byte>)bytes)[..length].SequenceEqual(((ReadOnlySpan<byte>)other.bytes)[..other.length]);
    public override bool Equals(object obj) => obj is FixedString4096Bytes o && Equals(o);
    public override int GetHashCode() { var h = new HashCode(); h.AddBytes(((ReadOnlySpan<byte>)bytes)[..length]); return h.ToHashCode(); }
    public static bool operator ==(FixedString4096Bytes a, FixedString4096Bytes b) => a.Equals(b);
    public static bool operator !=(FixedString4096Bytes a, FixedString4096Bytes b) => !a.Equals(b);
    public static implicit operator FixedString4096Bytes(string text) => new(text);
    /// <summary>Replaces the text with as much of <paramref name="text"/> as fits.</summary>
    public CopyError CopyFromTruncated(string text)
    {
        this = default;
        length = (ushort)FixedText.Copy(text, bytes);
        return FixedText.Truncated(text, length);
    }
}

/// <summary>What a copy into a fixed string did.</summary>
public enum CopyError { None, Truncation }

static class FixedText
{
    internal static CopyError Truncated(string text, int written) =>
        written < (string.IsNullOrEmpty(text) ? 0 : Encoding.UTF8.GetByteCount(text)) ? CopyError.Truncation : CopyError.None;

    /// <summary>Copies as much of the text as fits, whole characters only; returns the bytes written.</summary>
    internal static int Copy(string text, Span<byte> into)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        int max = into.Length;
        if (Encoding.UTF8.GetByteCount(text) <= max) return Encoding.UTF8.GetBytes(text, into);
        int used = 0;
        Span<byte> one = stackalloc byte[4];
        foreach (var rune in text.EnumerateRunes())
        {
            int n = rune.EncodeToUtf8(one);
            if (used + n > max) break;
            one[..n].CopyTo(into[used..]);
            used += n;
        }
        return used;
    }
}
