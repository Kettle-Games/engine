using System.Numerics;
using Kettle.UI;

namespace Kettle.Shells;

// the shell's own rectangle, not Unity's Kettle.Rect
using Rect = Kettle.UI.Rect;

/// <summary>Which handles the selection gets: move arrows, rotate rings, scale cubes (Unity's W, E, R).</summary>
public enum GizmoTool { Move, Rotate, Scale }

/// <summary>The handles' drawing and their screen maths, shared by the shells: rings drawn as the camera sees
/// them, distances to them, the angle a drag turned, and the hover fade (docs/EditorLook.md, way A: handles fade in
/// as the cursor comes near the selection and out as it leaves). Nothing here allocates.</summary>
public static class Gizmo
{
    public static readonly Color[] AxisColors = { new(0.95f, 0.3f, 0.3f, 1), new(0.4f, 0.9f, 0.35f, 1), new(0.3f, 0.55f, 1, 1) };
    public static readonly Color Active = new(1, 0.9f, 0.3f, 1);
    public static readonly Vector3[] Axes = { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ };
    public static readonly string[] MoveIds = { "move x", "move y", "move z" };
    public static readonly string[] RotateIds = { "rotate x", "rotate y", "rotate z" };
    public static readonly string[] ScaleIds = { "scale x", "scale y", "scale z" };
    public const int RingSteps = 48;

    /// <summary>The faded strength of the handles, eased toward: full within <paramref name="reach"/> points of the
    /// gizmo's centre, nothing beyond 2.2× that, full while dragging. A floor keeps them faintly there, so a newcomer
    /// sees there's something to grab.</summary>
    public static float Fade(float current, Vector2 pointer, Vector2 centre, float reach, float dt, bool dragging, float floor = 0.18f)
    {
        float d = Vector2.Distance(pointer, centre);
        float target = dragging ? 1 : Math.Clamp(1 - (d - reach) / (reach * 1.2f), 0, 1);
        target = floor + (1 - floor) * target;
        float rate = MathF.Min(1, dt * 14);
        return current + (target - current) * rate;
    }

    /// <summary>Two unit vectors that span the plane square to <paramref name="axis"/>.</summary>
    public static (Vector3 u, Vector3 v) Basis(Vector3 axis)
    {
        var other = MathF.Abs(axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
        var u = Vector3.Normalize(Vector3.Cross(axis, other));
        return (u, Vector3.Cross(axis, u));
    }

    static Vector3 RingPoint(Vector3 centre, Vector3 u, Vector3 v, float radius, int i)
    {
        float a = i * (MathF.Tau / RingSteps);
        return centre + (u * MathF.Cos(a) + v * MathF.Sin(a)) * radius;
    }

    /// <summary>Draws the ring of <paramref name="radius"/> metres round <paramref name="axis"/> through
    /// <paramref name="centre"/>; the half facing away from the camera is drawn fainter. Returns the ring's point
    /// nearest the camera (its grab point), or null when none of it is on screen.</summary>
    public static Vector2? Ring(UiCanvas c, SceneCamera cam, Vector3 centre, Vector3 axis, float radius, Color color, float thickness)
    {
        var (u, v) = Basis(axis);
        Vector2? grab = null;
        float nearest = float.MaxValue;
        var eye = cam.Eye;
        for (int i = 0; i < RingSteps; i++)
        {
            var a = RingPoint(centre, u, v, radius, i);
            var b = RingPoint(centre, u, v, radius, i + 1);
            if (cam.ScreenOf(a) is not { } sa || cam.ScreenOf(b) is not { } sb) continue;
            // the back half (further than the centre) fainter, as through glass
            bool back = Vector3.DistanceSquared((a + b) / 2, eye) > Vector3.DistanceSquared(centre, eye) + radius * radius * 0.05f;
            c.Line(sa, sb, back ? color with { a = color.a * 0.35f } : color, back ? MathF.Max(1, thickness - 1) : thickness);
            float d = Vector3.DistanceSquared(a, eye);
            if (d < nearest) { nearest = d; grab = sa; }
        }
        return grab;
    }

    /// <summary>The screen distance from <paramref name="p"/> to the ring's front half (points), or infinity.</summary>
    public static float RingDistance(SceneCamera cam, Vector3 centre, Vector3 axis, float radius, Vector2 p)
    {
        var (u, v) = Basis(axis);
        float best = float.PositiveInfinity;
        var eye = cam.Eye;
        for (int i = 0; i < RingSteps; i++)
        {
            var a = RingPoint(centre, u, v, radius, i);
            var b = RingPoint(centre, u, v, radius, i + 1);
            if (Vector3.DistanceSquared((a + b) / 2, eye) > Vector3.DistanceSquared(centre, eye) + radius * radius * 0.05f) continue;
            if (cam.ScreenOf(a) is not { } sa || cam.ScreenOf(b) is not { } sb) continue;
            best = MathF.Min(best, SegmentDistance(p, sa, sb));
        }
        return best;
    }

    public static float SegmentDistance(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        float t = ab.LengthSquared() < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / ab.LengthSquared(), 0, 1);
        return Vector2.Distance(p, a + ab * t);
    }

    /// <summary>Which way a positive turn about <paramref name="axis"/> goes on screen at the ring's grab side: +1 when
    /// it increases the screen angle round the centre, −1 when it decreases it (the axis faces away). Worked out by
    /// projecting a small turn, so it holds for any camera.</summary>
    public static float ScreenSense(SceneCamera cam, Vector3 centre, Vector3 axis, float radius)
    {
        if (cam.ScreenOf(centre) is not { } o) return 1;
        var (u, v) = Basis(axis);
        float bestSense = 1, bestSize = 0;
        // try a few places round the ring: the one that projects largest gives the clearest answer
        for (int i = 0; i < 8; i++)
        {
            float a = i * MathF.Tau / 8;
            var w0 = u * MathF.Cos(a) + v * MathF.Sin(a);
            var w1 = Vector3.Transform(w0, Quaternion.CreateFromAxisAngle(axis, 0.05f));
            if (cam.ScreenOf(centre + w0 * radius) is not { } s0 || cam.ScreenOf(centre + w1 * radius) is not { } s1) continue;
            float d = Wrap(Angle(s1 - o) - Angle(s0 - o));
            float size = (s0 - o).Length();
            if (size > bestSize && MathF.Abs(d) > 1e-5f) { bestSize = size; bestSense = MathF.Sign(d); }
        }
        return bestSense;
    }

    public static float Angle(Vector2 d) => MathF.Atan2(d.Y, d.X);

    /// <summary>An angle brought into −π..π.</summary>
    public static float Wrap(float a)
    {
        while (a > MathF.PI) a -= MathF.Tau;
        while (a < -MathF.PI) a += MathF.Tau;
        return a;
    }

    /// <summary>A local rotation (Euler degrees) turned by <paramref name="degrees"/> about a world axis, for an
    /// object whose parent sits at <paramref name="parentWorld"/>: the Euler degrees to save.</summary>
    public static Vector3 Turned(Vector3 localEuler, Matrix4x4 parentWorld, Vector3 worldAxis, float degrees)
    {
        var parent = RotationOf(parentWorld);
        var axisInParent = Vector3.Normalize(Vector3.Transform(worldAxis, Quaternion.Inverse(parent)));
        var turn = Quaternion.CreateFromAxisAngle(axisInParent, degrees * MathF.PI / 180);
        var q = Quaternion.Normalize(turn * Euler.ToQuaternion(localEuler));
        var e = Euler.FromQuaternion(q);
        return new Vector3(Tidy(e.X), Tidy(e.Y), Tidy(e.Z));
    }

    /// <summary>The rotation in a matrix, its scale taken out.</summary>
    public static Quaternion RotationOf(Matrix4x4 m)
    {
        var x = new Vector3(m.M11, m.M12, m.M13);
        var y = new Vector3(m.M21, m.M22, m.M23);
        var z = new Vector3(m.M31, m.M32, m.M33);
        if (x.LengthSquared() < 1e-12f || y.LengthSquared() < 1e-12f || z.LengthSquared() < 1e-12f) return Quaternion.Identity;
        x = Vector3.Normalize(x); y = Vector3.Normalize(y); z = Vector3.Normalize(z);
        var r = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(r));
    }

    /// <summary>Degrees rounded to a hundredth, kept in 0..360 (and −0 made 0), so saved values read cleanly.</summary>
    public static float Tidy(float degrees)
    {
        float d = MathF.Round(degrees, 2) % 360;
        if (d < 0) d += 360;
        if (d >= 359.995f || MathF.Abs(d) < 0.005f) d = 0;
        return d;
    }

    /// <summary>An object's own axes in the world (unit length), for scale handles.</summary>
    public static Vector3 LocalAxis(Matrix4x4 world, int i)
    {
        var a = i == 0 ? new Vector3(world.M11, world.M12, world.M13) : i == 1 ? new Vector3(world.M21, world.M22, world.M23) : new Vector3(world.M31, world.M32, world.M33);
        return a.LengthSquared() < 1e-12f ? Axes[i] : Vector3.Normalize(a);
    }
}
