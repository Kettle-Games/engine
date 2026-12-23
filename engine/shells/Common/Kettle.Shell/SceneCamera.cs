using System.Numerics;
using Kettle.UI;

namespace Kettle.Shells;

// the shell's own rectangle, not Unity's Kettle.Rect
using Rect = Kettle.UI.Rect;

/// <summary>The scene view's camera with Unity's controls, shared by the shells. It is view state only (never a
/// command). In perspective:
/// <list type="bullet">
/// <item>right-drag: look around (the camera turns where it stands); with W A S D (and Q E down/up) held: fly, Shift
///   for three times the speed; the wheel while the right button is held changes the fly speed</item>
/// <item>middle-drag: pan (the world follows the pointer)</item>
/// <item>Alt + left-drag: orbit the pivot; Alt + right-drag: zoom (right or up is closer)</item>
/// <item>the wheel: dolly towards the pivot; F: frame the selection</item>
/// </list>
/// <see cref="TopDown"/> switches to a straight-down orthographic view (the level shell's grid): right- or middle-drag
/// and Alt + left-drag pan, the wheel zooms at the pointer, F frames.
/// <para>With <see cref="Style"/> <see cref="ShellInputStyle.Touch"/> (a touch shell) a one-finger drag (the left button)
/// orbits, or pans top-down, without Alt; and on any shell two fingers pinch to zoom (the spread) and pan together (their
/// middle carries the world).</para></summary>
public sealed class SceneCamera
{
    public enum Gesture { None, Look, Pan, Orbit, Zoom, Pinch }

    /// <summary>Touch: a plain one-finger (left) drag orbits, as Alt + left-drag does on the desktop.</summary>
    public ShellInputStyle Style;
    Vector2 pinchMid;
    float pinchSpread;

    public Vector3 Pivot;
    /// <summary>Degrees: 0 looks along +Z; the heading turns right as it falls.</summary>
    public float Yaw = 35;
    /// <summary>Degrees above the pivot (positive looks down).</summary>
    public float Pitch = 32;
    public float Distance = 22;
    /// <summary>Metres a second when flying (before Shift).</summary>
    public float FlySpeed = 6;
    public bool TopDown;
    /// <summary>Points per metre in the top-down view.</summary>
    public float Zoom2D = 28;
    /// <summary>Degrees, top to bottom (the pill's Field of view changes it).</summary>
    public float Fov = DefaultFov;
    public const float DefaultFov = 50;
    /// <summary>Degrees per point of a look or orbit drag.</summary>
    public const float TurnRate = 0.25f;

    public Gesture Active { get; private set; }
    public Vector3 Eye { get; private set; }
    public Matrix4x4 View, Projection, ViewProjection, Inverse;
    Rect view;
    float screenW = 1280, screenH = 720;

    // F: a short eased move to the framed spot
    Vector3 fromPivot, toPivot;
    float fromDistance, toDistance, fromZoom, toZoom, framing = -1;
    const float FrameTime = 0.15f;

    public Vector3 Back
    {
        get
        {
            float y = Yaw * MathF.PI / 180, p = Pitch * MathF.PI / 180;
            return new Vector3(MathF.Cos(p) * MathF.Sin(y), MathF.Sin(p), -MathF.Cos(p) * MathF.Cos(y));
        }
    }
    public Vector3 Forward => -Back;
    public Vector3 Right => Vector3.Normalize(Vector3.Cross(Vector3.UnitY, Forward));
    public Vector3 Up => Vector3.Cross(Forward, Right);

    /// <summary>Handles this frame's pointer and keys for the view in <paramref name="viewRect"/> (points; the picture
    /// fills the <paramref name="width"/> × <paramref name="height"/> canvas). A gesture starts only with the pointer
    /// in the view and not over a panel, and lasts until its button is let go. Returns true while a gesture holds the
    /// pointer (the shell's tools then leave the left button alone). Then works out the matrices.</summary>
    public bool Update(in ShellInput input, Rect viewRect, float width, float height, bool overUi, bool typing)
    {
        view = viewRect; screenW = width; screenH = height;
        float dt = input.Dt > 0 ? input.Dt : 1 / 60f;
        bool alt = input.Is(ViewKeys.Alt);
        bool inView = view.Contains(input.Pointer) && !overUi;

        // two fingers: a pinch (zoom by the spread, pan by the middle), from wherever the gesture was
        if (input.Fingers >= 2 && (Active != Gesture.None || inView))
        {
            var mid = (input.Pointer + input.Finger2) / 2;
            float spread = Vector2.Distance(input.Pointer, input.Finger2);
            if (Active != Gesture.Pinch) { Active = Gesture.Pinch; pinchMid = mid; pinchSpread = spread; }
            Pinch(mid, spread);
            framing = -1;
            Compute();
            return true;
        }
        if (Active == Gesture.Pinch)
        {
            // a finger lifted: the gesture ends, and the one left doesn't orbit until it's lifted too
            if (input.Held && input.Fingers == 1) { Compute(); return true; }
            Active = Gesture.None;
        }

        // which gesture, if any: started in the view, held until its button is let go
        if (Active == Gesture.None && inView)
        {
            if (input.RightHeld) Active = alt ? Gesture.Zoom : TopDown ? Gesture.Pan : Gesture.Look;
            else if (input.MiddleHeld) Active = Gesture.Pan;
            else if ((alt || Style == ShellInputStyle.Touch) && input.Held && input.Pressed) Active = TopDown ? Gesture.Pan : Gesture.Orbit;
        }
        else if (Active is Gesture.Look or Gesture.Zoom && !input.RightHeld) Active = Gesture.None;
        else if (Active == Gesture.Pan && !input.RightHeld && !input.MiddleHeld && !input.Held) Active = Gesture.None;
        else if (Active == Gesture.Orbit && !input.Held) Active = Gesture.None;

        var d = input.Delta;
        switch (Active)
        {
            case Gesture.Look:
            {
                // turn where the camera stands: the eye stays, the pivot swings round it
                var eye = Pivot + Back * Distance;
                Turn(d);
                Pivot = eye - Back * Distance;
                // fly with W A S D, Q E; the wheel sets the speed
                if (input.Wheel != 0) FlySpeed = Math.Clamp(FlySpeed * MathF.Pow(1.2f, input.Wheel), 0.25f, 500);
                if (!typing)
                {
                    var move = Vector3.Zero;
                    if (input.Is(ViewKeys.W)) move += Forward;
                    if (input.Is(ViewKeys.S)) move -= Forward;
                    if (input.Is(ViewKeys.D)) move += Right;
                    if (input.Is(ViewKeys.A)) move -= Right;
                    if (input.Is(ViewKeys.E)) move += Vector3.UnitY;
                    if (input.Is(ViewKeys.Q)) move -= Vector3.UnitY;
                    if (move != Vector3.Zero) Pivot += Vector3.Normalize(move) * FlySpeed * (input.Is(ViewKeys.Shift) ? 3 : 1) * dt;
                }
                break;
            }
            case Gesture.Orbit:
                Turn(d);
                break;
            case Gesture.Pan:
                if (TopDown) Pivot += new Vector3(-d.X, 0, d.Y) / Zoom2D;
                else Pivot += (-Right * d.X + Up * d.Y) * MetresPerPoint();
                break;
            case Gesture.Zoom:
                if (TopDown) Zoom2D = Math.Clamp(Zoom2D * MathF.Exp((d.X - d.Y) * 0.005f), 2, 400);
                else Distance = Math.Clamp(Distance * MathF.Exp(-(d.X - d.Y) * 0.005f), 0.2f, 5000);
                break;
        }

        // the wheel over the view: dolly (perspective) or zoom at the pointer (top-down)
        if (Active != Gesture.Look && input.Wheel != 0 && inView)
        {
            if (TopDown)
            {
                var before = Ground(input.Pointer);
                Zoom2D = Math.Clamp(Zoom2D * MathF.Pow(1.15f, input.Wheel), 2, 400);
                Compute();
                if (before is { } b && Ground(input.Pointer) is { } a) Pivot += b - a;
            }
            else Distance = Math.Clamp(Distance * MathF.Pow(0.87f, input.Wheel), 0.2f, 5000);
            framing = -1;
        }

        if (framing >= 0)
        {
            framing = MathF.Min(1, framing + dt / FrameTime);
            float t = 1 - (1 - framing) * (1 - framing) * (1 - framing);   // ease out
            Pivot = Vector3.Lerp(fromPivot, toPivot, t);
            Distance = fromDistance + (toDistance - fromDistance) * t;
            Zoom2D = fromZoom + (toZoom - fromZoom) * t;
            if (framing >= 1) framing = -1;
        }
        Compute();
        return Active != Gesture.None;
    }

    void Turn(Vector2 d)
    {
        Yaw -= d.X * TurnRate;
        Pitch = Math.Clamp(Pitch + d.Y * TurnRate, -89, 89);
        if (Yaw > 180) Yaw -= 360; else if (Yaw < -180) Yaw += 360;
    }

    /// <summary>Two fingers moved: the world under their middle follows it, and spreading them comes closer.</summary>
    void Pinch(Vector2 mid, float spread)
    {
        Compute();
        var before = Ground(pinchMid);
        if (pinchSpread > 1 && spread > 1)
        {
            float k = spread / pinchSpread;
            if (TopDown) Zoom2D = Math.Clamp(Zoom2D * k, 2, 400);
            else Distance = Math.Clamp(Distance / k, 0.2f, 5000);
        }
        Compute();
        if (TopDown)
        {
            // the ground that was under the fingers' middle is under it again
            if (before is { } b && Ground(mid) is { } a) Pivot += b - a;
        }
        else Pivot += (-Right * (mid.X - pinchMid.X) + Up * (mid.Y - pinchMid.Y)) * MetresPerPoint();
        pinchMid = mid; pinchSpread = spread;
    }

    float MetresPerPoint() => 2 * Distance * MathF.Tan(Fov * MathF.PI / 360) / Math.Max(1, view.H);

    /// <summary>Moves (eased, over 0.15 s) to look at a sphere at <paramref name="centre"/> of <paramref name="radius"/>.</summary>
    public void Frame(Vector3 centre, float radius, bool instant = false)
    {
        if (!float.IsFinite(centre.X + centre.Y + centre.Z) || !float.IsFinite(radius * 1000)) return;   // no view holds it, and the camera wouldn't come back
        radius = MathF.Max(radius, 0.25f);
        fromPivot = Pivot; fromDistance = Distance; fromZoom = Zoom2D;
        toPivot = centre;
        toDistance = MathF.Max(1, radius / MathF.Sin(Fov * MathF.PI / 360) * 1.1f);
        toZoom = Math.Clamp(MathF.Min(view.W, view.H) * 0.4f / radius, 2, 400);
        framing = 0;
        if (instant) { framing = -1; Pivot = toPivot; Distance = toDistance; Zoom2D = toZoom; Compute(); }
    }

    /// <summary>Frames saved objects (and everything under them): their positions and sizes from the saved data.
    /// False when there is nothing to frame.</summary>
    /// <summary>An object's box (the unit cube's matrix into the world) from what it draws, when the shell knows it;
    /// null: sized by its Transform's scale.</summary>
    public Func<ObjectId, Matrix4x4?> BoxOf;

    public bool FrameObjects(SceneData scene, IEnumerable<ObjectId> ids, bool instant = false)
    {
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        bool any = false;
        void Add(ObjectId id)
        {
            var o = scene.Get(id);
            if (o == null) return;
            if (BoxOf?.Invoke(id) is { } box)
            {
                // what it draws (the running game's renderer bounds), corner by corner
                for (int i = 0; i < 8; i++)
                {
                    var p = Vector3.Transform(new Vector3((i & 1) == 0 ? -0.5f : 0.5f, (i & 2) == 0 ? -0.5f : 0.5f, (i & 4) == 0 ? -0.5f : 0.5f), box);
                    lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p);
                }
            }
            else
            {
                var at = Placement.World(scene, id).Translation;
                float r = Math.Min(Placement.Size(scene, id), 50) / 2;
                lo = Vector3.Min(lo, at - new Vector3(r)); hi = Vector3.Max(hi, at + new Vector3(r));
            }
            any = true;
            foreach (var c in o.Children) Add(c);
        }
        foreach (var id in ids) Add(id);
        if (!any) return false;
        Frame((lo + hi) / 2, (hi - lo).Length() / 2, instant);
        return true;
    }

    /// <summary>Works out the matrices for the current view rectangle (an off-centre frustum, so the view's middle
    /// is the camera's middle while the picture fills the window).</summary>
    public void Compute(Rect viewRect, float width, float height) { view = viewRect; screenW = width; screenH = height; Compute(); }

    void Compute()
    {
        var vc = view.H > 0 ? view.Center : new Vector2(screenW / 2, screenH / 2);
        if (TopDown)
        {
            Eye = new Vector3(Pivot.X, Pivot.Y + 500, Pivot.Z);
            View = Matrix4x4.CreateLookAtLeftHanded(Eye, new Vector3(Pivot.X, Pivot.Y, Pivot.Z), Vector3.UnitZ);
            float l = -vc.X / Zoom2D, r = (screenW - vc.X) / Zoom2D, t = vc.Y / Zoom2D, b = -(screenH - vc.Y) / Zoom2D;
            Projection = Matrix4x4.CreateOrthographicOffCenterLeftHanded(l, r, b, t, 0.1f, 2000);
        }
        else
        {
            Eye = Pivot + Back * Distance;
            var up = MathF.Abs(Pitch) > 89.5f ? Forward with { Y = 0 } : Vector3.UnitY;
            View = Matrix4x4.CreateLookAtLeftHanded(Eye, Pivot, up == Vector3.Zero ? Vector3.UnitZ : up);
            float near = Math.Clamp(Distance * 0.005f, 0.02f, 1), far = Math.Max(2000, Distance * 20);
            float s = near * MathF.Tan(Fov * MathF.PI / 360) / Math.Max(1, view.H > 0 ? view.H / 2 : screenH / 2);
            Projection = Matrix4x4.CreatePerspectiveOffCenterLeftHanded(-vc.X * s, (screenW - vc.X) * s, -(screenH - vc.Y) * s, vc.Y * s, near, far);
        }
        ViewProjection = View * Projection;
        Matrix4x4.Invert(ViewProjection, out Inverse);
    }

    // ---- between the screen (points) and the world ----

    public Vector2? ScreenOf(Vector3 w)
    {
        var p = Vector4.Transform(new Vector4(w, 1), ViewProjection);
        if (p.W <= 1e-4f) return null;
        return ToScreen(p);
    }

    Vector2 ToScreen(Vector4 p) => new((p.X / p.W * 0.5f + 0.5f) * screenW, (0.5f - p.Y / p.W * 0.5f) * screenH);

    /// <summary>A world segment on screen, cut where it passes behind the camera; false when all of it is behind.</summary>
    public bool Segment(Vector3 a, Vector3 b, out Vector2 sa, out Vector2 sb)
    {
        var pa = Vector4.Transform(new Vector4(a, 1), ViewProjection);
        var pb = Vector4.Transform(new Vector4(b, 1), ViewProjection);
        const float eps = 1e-3f;
        sa = sb = default;
        if (pa.W < eps && pb.W < eps) return false;
        if (pa.W < eps) pa = Vector4.Lerp(pa, pb, (eps - pa.W) / (pb.W - pa.W));
        else if (pb.W < eps) pb = Vector4.Lerp(pb, pa, (eps - pb.W) / (pa.W - pb.W));
        sa = ToScreen(pa); sb = ToScreen(pb);
        return true;
    }

    public (Vector3 from, Vector3 dir) Ray(Vector2 s)
    {
        float x = s.X / screenW * 2 - 1, y = 1 - s.Y / screenH * 2;
        var a = Vector4.Transform(new Vector4(x, y, 0, 1), Inverse);
        var b = Vector4.Transform(new Vector4(x, y, 1, 1), Inverse);
        var from = new Vector3(a.X, a.Y, a.Z) / a.W;
        var to = new Vector3(b.X, b.Y, b.Z) / b.W;
        return (from, Vector3.Normalize(to - from));
    }

    public static Vector3? OnPlane((Vector3 from, Vector3 dir) ray, float height)
    {
        if (MathF.Abs(ray.dir.Y) < 1e-5f) return null;
        float t = (height - ray.from.Y) / ray.dir.Y;
        var at = ray.from + ray.dir * t;
        return t >= 0 && float.IsFinite(at.X + at.Z) ? at : null;   // a camera at the far end of what a float holds has no ground
    }

    /// <summary>The point on the ground (y = 0) under a screen point.</summary>
    /// <summary>The ground under a screen point: what <see cref="Surface"/> hits (the terrain, the host's), else the
    /// y = 0 plane.</summary>
    public Vector3? Ground(Vector2 s)
    {
        var ray = Ray(s);
        return Surface?.Invoke(ray.from, ray.dir) ?? OnPlane(ray, 0);
    }

    /// <summary>The first ground a ray (origin, direction) meets, or null: the editor host gives the terrain's. One for
    /// every view (set at startup).</summary>
    public static Func<Vector3, Vector3, Vector3?> Surface;
}
