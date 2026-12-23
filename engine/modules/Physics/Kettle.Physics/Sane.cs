using System.Numerics;

namespace Kettle.Physics;

/// <summary>
/// What Jolt may be given. A NaN, an infinity or an absurd size reaches native code as an access violation, or as a
/// body that touches everything and spreads its NaN to what it meets, so numbers are looked at where they enter: a
/// value that can't be used is left out (a force, a pose) or replaced (a size, a mass). Usable values pass unchanged.
/// </summary>
static class Sane
{
    /// <summary>The furthest place, fastest speed and strongest push given to Jolt (its floats square these).</summary>
    public const float Far = 1e8f;
    /// <summary>The largest shape, in metres (its inertia grows with the fifth power).</summary>
    public const float Large = 1e6f;

    public static bool Fine(float v) => MathF.Abs(v) <= Far;   // false for NaN
    public static bool Fine(Vector3 v) => Fine(v.X) && Fine(v.Y) && Fine(v.Z);
    public static bool Fine(Quaternion q)
    {
        float l = q.LengthSquared();
        return l > 1e-12f && l < 1e12f;
    }

    /// <summary>A rotation Jolt can use: unit length, no turn at all for one that means nothing.</summary>
    public static Quaternion Unit(Quaternion q)
    {
        if (!Fine(q)) return Quaternion.Identity;
        return MathF.Abs(q.LengthSquared() - 1) > 1e-3f ? Quaternion.Normalize(q) : q;
    }

    /// <summary>A length within a shape's limits (NaN and infinity: the smallest).</summary>
    public static float Size(float v)
    {
        v = MathF.Abs(v);
        return float.IsFinite(v) ? Math.Clamp(v, Shapes.MinSize, Large) : Shapes.MinSize;
    }

    /// <summary>A place inside a body: within a shape's limits, else none.</summary>
    public static Vector3 Offset(Vector3 v) => Fine(v) && v.LengthSquared() <= Large * Large ? v : Vector3.Zero;

    public static float Within(float v, float min, float max, float otherwise) => float.IsNaN(v) ? otherwise : Math.Clamp(v, min, max);
    public static Vector3 Or(Vector3 v, Vector3 otherwise) => Fine(v) ? v : otherwise;
}
