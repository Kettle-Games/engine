using System.Numerics;
using Kettle.UI;

namespace Kettle.Shells;

// the shell's own rectangle, not Unity's Kettle.Rect
using Rect = Kettle.UI.Rect;

/// <summary>The ground grid both shells draw over the picture: lines every <c>step</c> metres (doubled until they're
/// at least 8 points apart), every fifth one stronger, the X axis red and the Z axis blue. Lines that pass behind the
/// camera are cut where they do.</summary>
public static class GroundGrid
{
    public static void Draw(UiCanvas c, SceneCamera cam, Rect view, float step)
    {
        float lo0, hi0, lo1, hi1;
        if (cam.TopDown)
        {
            var a = cam.Ground(new Vector2(view.X, view.Bottom)) ?? cam.Pivot;
            var b = cam.Ground(new Vector2(view.Right, view.Y)) ?? cam.Pivot;
            lo0 = MathF.Min(a.X, b.X); hi0 = MathF.Max(a.X, b.X); lo1 = MathF.Min(a.Z, b.Z); hi1 = MathF.Max(a.Z, b.Z);
            while (step * cam.Zoom2D < 8) step *= 2;
        }
        else
        {
            // around the point on the ground the camera looks at, as far as it is away (and a little more)
            var centre = cam.Ground(view.Center) ?? cam.Pivot with { Y = 0 };
            float reach = Math.Clamp(MathF.Max(cam.Distance, MathF.Abs(cam.Eye.Y)) * 2.5f, 10, 600);
            while (reach / step > 60) step *= 2;
            lo0 = centre.X - reach; hi0 = centre.X + reach; lo1 = centre.Z - reach; hi1 = centre.Z + reach;
        }
        var faint = Theme.GridLine;
        var strong = faint with { a = MathF.Min(1, faint.a * 2.2f) };
        // counted, not summed: far from the origin (an object at 1e30, framed) a step is lost in the rounding, and x += step never ends
        float x0 = MathF.Floor(lo0 / step) * step, z0 = MathF.Floor(lo1 / step) * step;
        int nx = Lines(x0, hi0, step), nz = Lines(z0, hi1, step);
        for (int i = 0; i < nx; i++)
        {
            float x = x0 + i * step;
            bool axis = MathF.Abs(x) < step / 2;
            if (cam.Segment(new Vector3(x, 0, lo1), new Vector3(x, 0, hi1), out var s0, out var s1))
                c.Line(s0, s1, axis ? Theme.AxisZ : Major(x, step) ? strong : faint);
        }
        for (int i = 0; i < nz; i++)
        {
            float z = z0 + i * step;
            bool axis = MathF.Abs(z) < step / 2;
            if (cam.Segment(new Vector3(lo0, 0, z), new Vector3(hi0, 0, z), out var s0, out var s1))
                c.Line(s0, s1, axis ? Theme.AxisX : Major(z, step) ? strong : faint);
        }
    }

    /// <summary>How many grid lines from <paramref name="lo"/> to <paramref name="hi"/>: none where a step no longer
    /// moves the number (or it isn't one).</summary>
    static int Lines(float lo, float hi, float step)
    {
        float n = (hi - lo) / step;
        return n >= 0 && n < 4096 && lo + step > lo && hi + step > hi ? (int)n + 1 : 0;
    }

    static bool Major(float v, float step) => MathF.Abs(MathF.IEEERemainder(v, step * 5)) < step / 2;
}
