using System.Globalization;
using System.Numerics;
using Kettle.Kernel;
using Kettle.UI;

namespace Kettle.Shells.Studio;

using Rect = Kettle.UI.Rect;

/// <summary>The tool pill's View group (docs/EditorLook.md round 4, off by default, added from Tools in the pill; past
/// the pill's width they go to its second row): Colliders (every collider's shape drawn in the world), Gizmos (the
/// editor's marks in the world: the ground grid), Camera speed and Field of view (each click the next step); Navmesh
/// and Wireframe say "not yet".</summary>
public sealed partial class StudioShell
{
    /// <summary>Every collider's shape drawn over the world.</summary>
    public bool ShowColliders;
    /// <summary>The editor's marks in the world (the ground grid) hidden.</summary>
    public bool HideGizmos;

    static readonly float[] Speeds = { 1, 3, 6, 12, 24, 48 };
    static readonly float[] Fovs = { 35, 50, 70, 90 };
    float speedWordOf = -1, fovWordOf = -1;
    string speedWord, fovWord;
    Func<string, string> pillWordsFn;
    Func<string, bool> pillLitFn;
    Func<string, string> pillWords => pillWordsFn ??= PillWord;
    Func<string, bool> pillLit => pillLitFn ??= PillLit;

    /// <summary>A pill tool's word, for the ones that show a value ("6 m/s", "50°"); null for an icon.</summary>
    string PillWord(string id)
    {
        switch (id)
        {
            case "speed":
                if (Camera.FlySpeed != speedWordOf) { speedWordOf = Camera.FlySpeed; speedWord = Lines.N(MathF.Round(Camera.FlySpeed, 1)) + " m/s"; }
                return speedWord;
            case "fov":
                if (Camera.Fov != fovWordOf) { fovWordOf = Camera.Fov; fovWord = Camera.Fov.ToString("0", CultureInfo.InvariantCulture) + "°"; }
                return fovWord;
            case "terrain": return "Terrain";
            default: return null;
        }
    }

    bool PillLit(string id) => id switch { "colliders" => ShowColliders, "gizmos" => !HideGizmos, _ => false };

    /// <summary>Camera speed: the next step up, round to the slowest.</summary>
    void NextSpeed()
    {
        foreach (var s in Speeds) if (s > Camera.FlySpeed * 1.01f) { Camera.FlySpeed = s; return; }
        Camera.FlySpeed = Speeds[0];
    }

    /// <summary>Field of view: the next step up, round to the narrowest.</summary>
    void NextFov()
    {
        foreach (var f in Fovs) if (f > Camera.Fov + 0.5f) { Camera.Fov = f; return; }
        Camera.Fov = Fovs[0];
    }

    // ---- colliders ----

    readonly List<(ObjectId obj, int shape, Vector3 size, Vector3 center)> colliders = new();
    int collidersSeen = -1;
    object collidersOf;
    static readonly Color ColliderInk = new(0.45f, 0.95f, 0.5f, 0.9f);

    void RefreshColliders()
    {
        int seen = k.History.Timeline.Count;
        if (seen == collidersSeen && ReferenceEquals(collidersOf, k.Scene)) return;
        collidersSeen = seen; collidersOf = k.Scene;
        colliders.Clear();
        foreach (var o in k.Scene.Objects)
            foreach (var comp in o.Components)
            {
                int shape = comp.Type switch { "Collider" => -1, "BoxCollider" => 0, "SphereCollider" => 1, "CapsuleCollider" => 2, _ => -2 };
                if (shape == -2) continue;
                if (shape == -1)
                {
                    var v = comp.Get("shape");
                    shape = v == null ? 0 : v.Kind == ValueKind.Number ? (int)v.AsNumber : v.Kind == ValueKind.String ? v.AsString switch { "Sphere" => 1, "Capsule" => 2, _ => 0 } : 0;
                }
                var size = comp.Get("size") is { } sv && sv.TryVector3(out var s) ? s : Vector3.One;
                var center = comp.Get("center") is { } cv && cv.TryVector3(out var cc) ? cc : Vector3.Zero;
                colliders.Add((o.Id, shape, size, center));
            }
    }

    /// <summary>Every collider in the open scene, in green: boxes as wire boxes, spheres as three rings, capsules as
    /// two rings and their sides.</summary>
    void Colliders(UiCanvas c)
    {
        if (k.ActiveScene == null) return;
        RefreshColliders();
        foreach (var (obj, shape, size, center) in colliders)
        {
            if (!k.Scene.Contains(obj)) continue;
            var world = Placement.World(k.Scene, obj);
            if (shape == 0) { WireBox(c, Matrix4x4.CreateScale(size) * Matrix4x4.CreateTranslation(center) * world); continue; }
            float r = size.X / 2;
            if (shape == 1)
            {
                var m = Matrix4x4.CreateTranslation(center) * world;
                for (int axis = 0; axis < 3; axis++) Ring(c, m, Vector3.Zero, r, axis);
                continue;
            }
            float half = MathF.Max(0, size.Y / 2 - r);
            var mc = Matrix4x4.CreateTranslation(center) * world;
            Ring(c, mc, new Vector3(0, half, 0), r, 1);
            Ring(c, mc, new Vector3(0, -half, 0), r, 1);
            for (int i = 0; i < 4; i++)
            {
                float a = i * MathF.PI / 2;
                var side = new Vector3(MathF.Cos(a) * r, 0, MathF.Sin(a) * r);
                Edge(c, Vector3.Transform(side + new Vector3(0, half, 0), mc), Vector3.Transform(side - new Vector3(0, half, 0), mc));
            }
            Ring(c, mc, new Vector3(0, half, 0), r, 0, top: true);
            Ring(c, mc, new Vector3(0, -half, 0), r, 0, top: false);
        }
    }

    void WireBox(UiCanvas c, Matrix4x4 m)
    {
        for (int i = 0; i < 12; i++)
        {
            // the 12 edges of a unit cube: 4 along each axis
            int axis = i / 4, j = i % 4;
            var a = new Vector3(-0.5f);
            var b = new Vector3(-0.5f);
            int u = (axis + 1) % 3, v = (axis + 2) % 3;
            Set(ref a, u, (j & 1) == 0 ? -0.5f : 0.5f); Set(ref a, v, (j & 2) == 0 ? -0.5f : 0.5f);
            b = a; Set(ref b, axis, 0.5f);
            Edge(c, Vector3.Transform(a, m), Vector3.Transform(b, m));
        }
        static void Set(ref Vector3 p, int axis, float x) { if (axis == 0) p.X = x; else if (axis == 1) p.Y = x; else p.Z = x; }
    }

    /// <summary>A ring of radius <paramref name="r"/> round <paramref name="axis"/> (0 x, 1 y, 2 z) at
    /// <paramref name="at"/>; with <paramref name="top"/> set, a half ring (a capsule's cap) over or under it.</summary>
    void Ring(UiCanvas c, Matrix4x4 m, Vector3 at, float r, int axis, bool? top = null)
    {
        const int steps = 24;
        int from = 0, to = steps;
        if (top != null) { from = top.Value ? 0 : steps / 2; to = from + steps / 2; }
        Vector3 Point(int i)
        {
            float a = i * MathF.Tau / steps;
            float x = MathF.Cos(a) * r, y = MathF.Sin(a) * r;
            return at + axis switch { 0 => new Vector3(0, y, x), 1 => new Vector3(x, 0, y), _ => new Vector3(x, y, 0) };
        }
        var prev = Vector3.Transform(Point(from), m);
        for (int i = from + 1; i <= to; i++)
        {
            var next = Vector3.Transform(Point(i), m);
            Edge(c, prev, next);
            prev = next;
        }
    }

    void Edge(UiCanvas c, Vector3 a, Vector3 b)
    {
        if (ScreenOf(a) is { } sa && ScreenOf(b) is { } sb) c.Line(sa, sb, ColliderInk, 1.5f);
    }
}
