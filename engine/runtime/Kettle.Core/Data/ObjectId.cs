using System.Globalization;
using System.Security.Cryptography;

namespace Kettle;

/// <summary>A stable 64-bit ID, written as 16 lowercase hex digits. Random when made, so objects created on two
/// branches never collide; never reused. <see cref="None"/> (zero) means "no object".</summary>
public readonly struct ObjectId : IEquatable<ObjectId>, IComparable<ObjectId>
{
    public readonly ulong Value;
    public ObjectId(ulong value) { Value = value; }
    public static readonly ObjectId None = default;
    public bool IsNone => Value == 0;

    public static ObjectId New()
    {
        Span<byte> b = stackalloc byte[8];
        ulong v;
        do { RandomNumberGenerator.Fill(b); v = BitConverter.ToUInt64(b); } while (v == 0);
        return new ObjectId(v);
    }

    public override string ToString() => Value.ToString("x16", CultureInfo.InvariantCulture);

    public static bool TryParse(ReadOnlySpan<char> s, out ObjectId id)
    {
        id = default;
        if (s.Length != 16) return false;
        if (!ulong.TryParse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong v) || v == 0) return false;
        id = new ObjectId(v);
        return true;
    }

    public static ObjectId Parse(string s) => TryParse(s, out var id) ? id : throw new FormatException($"\"{s}\" is not an object ID (16 hex digits)");

    public bool Equals(ObjectId o) => Value == o.Value;
    public override bool Equals(object o) => o is ObjectId x && x.Value == Value;
    public override int GetHashCode() => Value.GetHashCode();
    public int CompareTo(ObjectId o) => Value.CompareTo(o.Value);
    public static bool operator ==(ObjectId a, ObjectId b) => a.Value == b.Value;
    public static bool operator !=(ObjectId a, ObjectId b) => a.Value != b.Value;
}
