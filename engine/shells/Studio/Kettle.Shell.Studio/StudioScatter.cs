using System.Globalization;
using System.Numerics;
using Kettle.Kernel;
using Kettle.UI;

namespace Kettle.Shells.Studio;

using Rect = Kettle.UI.Rect;

/// <summary>Scattered items: a field's list of placed things (Bards' ScatterField: 17,736 trees, logs and stones as
/// <c>instances</c> of <c>kinds</c>) are picked one by one in the view as objects are, and the handles move, turn and
/// scale the one picked. Each change is one <c>set …instances[N].member</c>: one item, one undo (see SetItem).</summary>
public sealed partial class StudioShell
{
    /// <summary>One placed item of a component's list.</summary>
    sealed class PickedItem
    {
        public ObjectId Obj, Comp;
        public string Type, Kind;
        public int Index;
        public Vector3 Position, Center, Extent;
        public Quaternion Rotation = Quaternion.Identity;
        public float Scale = 1;
        public string Label;
    }

    PickedItem item;
    int itemSeen = -1;

    /// <summary>The scattered item picked ("Props · oak 1489"), or null.</summary>
    public string PickedItemLabel => item?.Label;

    /// <summary>The fields that are lists of placed items, found once per change to the scene.</summary>
    readonly List<(ObjectId obj, ComponentData comp, Value list, Value kinds)> scatters = new();
    int scattersSeen = -1;
    string scattersScene;

    void RefreshScatters()
    {
        int seen = k.History.Timeline.Count;
        if (seen == scattersSeen && ReferenceEquals(scattersScene, k.ActiveScene)) return;
        scattersSeen = seen; scattersScene = k.ActiveScene;
        scatters.Clear();
        if (k.ActiveScene == null) return;
        foreach (var o in k.Scene.DepthFirst())
            foreach (var c in o.Components)
                if (c.Get("instances") is { Kind: ValueKind.Array, Count: > 0 } list && list[0].Kind == ValueKind.Object && list[0].Get("position") is { } p && p.TryVector3(out _))
                    scatters.Add((o.Id, c, list, c.Get("kinds")));
    }

    /// <summary>An item's box: its kind's first collider (Unity's Bounds: m_Center, m_Extent), else a 1 × 2 × 1 m one.</summary>
    static void ItemBox(Value kinds, int kind, out Vector3 center, out Vector3 extent, out string name)
    {
        center = new Vector3(0, 1, 0); extent = new Vector3(0.5f, 1, 0.5f); name = "item";
        if (kinds is not { Kind: ValueKind.Array } || kind < 0 || kind >= kinds.Count) return;
        var k = kinds[kind];
        if (k.Get("name") is { Kind: ValueKind.String } n) name = n.AsString;
        if (k.Get("colliders") is { Kind: ValueKind.Array, Count: > 0 } cs)
        {
            if (cs[0].Get("m_Center") is { } c && c.TryVector3(out var cv)) center = cv;
            if (cs[0].Get("m_Extent") is { } e && e.TryVector3(out var ev)) extent = Vector3.Max(ev, new Vector3(0.25f));
        }
    }

    static PickedItem ReadItem(ObjectId obj, ComponentData comp, Value kinds, Value v, int index)
    {
        var it = new PickedItem { Obj = obj, Comp = comp.Id, Type = comp.Type, Index = index };
        v.Get("position").TryVector3(out it.Position);
        if (v.Get("rotation") is { Kind: ValueKind.Array, Count: 4 } r)
            it.Rotation = new Quaternion((float)r[0].AsNumber, (float)r[1].AsNumber, (float)r[2].AsNumber, (float)r[3].AsNumber);
        if (v.Get("scale") is { Kind: ValueKind.Number } s) it.Scale = (float)s.AsNumber;
        int kind = v.Get("kind") is { Kind: ValueKind.Number } kv ? (int)kv.AsNumber : 0;
        ItemBox(kinds, kind, out it.Center, out it.Extent, out it.Kind);
        return it;
    }

    /// <summary>The scattered item under a screen point nearer than <paramref name="nearerThan"/>, or null.</summary>
    PickedItem ItemAt(Vector2 screen, float nearerThan)
    {
        RefreshScatters();
        if (scatters.Count == 0) return null;
        var (from, dir) = Ray(screen);
        static float Inv(float d) => 1 / (MathF.Abs(d) < 1e-8f ? 1e-8f : d);
        float best = nearerThan;
        PickedItem found = null;
        foreach (var (obj, comp, list, kinds) in scatters)
        {
            // the ray in the field's own space (Bards' fields sit at the origin, but a moved one moves its items)
            var world = Placement.World(k.Scene, obj);
            if (!Matrix4x4.Invert(world, out var toLocal)) continue;
            var lf = Vector3.Transform(from, toLocal);
            var ld = Vector3.TransformNormal(dir, toLocal);
            float scaleT = ld.Length();
            if (scaleT < 1e-8f) continue;
            ld /= scaleT;
            var inv = new Vector3(Inv(ld.X), Inv(ld.Y), Inv(ld.Z));
            int lastKind = -1; Vector3 center = default, extent = default;
            for (int i = 0; i < list.Count; i++)
            {
                var v = list[i];
                if (v.Get("position") is not { } pv || !pv.TryVector3(out var p)) continue;
                int kind = v.Get("kind") is { Kind: ValueKind.Number } kv ? (int)kv.AsNumber : 0;
                if (kind != lastKind) { ItemBox(kinds, kind, out center, out extent, out _); lastKind = kind; }
                float s = v.Get("scale") is { Kind: ValueKind.Number } sv ? (float)sv.AsNumber : 1;
                var c = p + center * s;
                var e = extent * s;
                if (!RayMeetsBox(lf, inv, c - e, c + e, out float near)) continue;
                float t = near / scaleT;
                if (t < best) { best = t; found = ReadItem(obj, comp, kinds, v, i); }
            }
        }
        if (found != null) found.Label = $"{k.Scene.Get(found.Obj).Name} · {found.Kind} {found.Index.ToString(CultureInfo.InvariantCulture)}";
        return found;
    }

    /// <summary>A click in the view: a scattered item nearer than any object picks it (and selects its field's
    /// object, whose card shows the list). True when it did.</summary>
    bool PickItem(Vector2 screen)
    {
        // an object nearer than the item wins (the view picks objects up to 6 m across: never the ground under it)
        var hit = ItemAt(screen, lastPickT);
        if (hit == null) { item = null; return false; }
        bool same = item != null && item.Obj == hit.Obj && item.Index == hit.Index;
        item = hit;
        itemSeen = k.History.Timeline.Count;
        if (k.Selection.Selected.Count != 1 || k.Selection.Selected[0] != hit.Obj) Commands.Send("select " + Ref(hit.Obj));
        if (!same) Toasts.Say($"{hit.Label} · one of {k.Scene.Get(hit.Obj).Name}'s placed items: the handles move, turn and scale it");
        return true;
    }

    /// <summary>Keeps the picked item with the selection and its values with the file (after an undo too).</summary>
    void FollowItem()
    {
        if (item == null) return;
        if (Selected() != item.Obj) { item = null; return; }
        int seen = k.History.Timeline.Count;
        if (seen == itemSeen) return;
        itemSeen = seen;
        var comp = k.Scene.Get(item.Obj)?.GetComponent(item.Comp);
        if (comp?.Get("instances") is not { Kind: ValueKind.Array } list || item.Index >= list.Count) { item = null; return; }
        var fresh = ReadItem(item.Obj, comp, comp.Get("kinds"), list[item.Index], item.Index);
        fresh.Label = item.Label;
        item = fresh;
    }

    bool ItemOf(ObjectId id) => item != null && id == item.Obj && !id.IsNone;

    /// <summary>The picked item in the world: its place, turn and size inside its field's object.</summary>
    Matrix4x4 ItemWorld() => Matrix4x4.CreateScale(item.Scale) * Matrix4x4.CreateFromQuaternion(item.Rotation)
        * Matrix4x4.CreateTranslation(item.Position) * Placement.World(k.Scene, item.Obj);

    /// <summary>The picked item's box on screen.</summary>
    Rect? ItemScreenBox()
    {
        var m = Matrix4x4.CreateScale(item.Extent * 2 * item.Scale) * Matrix4x4.CreateTranslation(item.Center * item.Scale)
            * Matrix4x4.CreateFromQuaternion(item.Rotation) * Matrix4x4.CreateTranslation(item.Position) * Placement.World(k.Scene, item.Obj);
        return ScreenBoxOf(m);
    }

    /// <summary>The end of a handle drag on the picked item: one <c>set …instances[N].member</c>.</summary>
    void CommitItem(in ShellInput input)
    {
        string at = $"{Ref(item.Obj)}.{item.Type}.instances[{item.Index.ToString(CultureInfo.InvariantCulture)}]";
        switch (dragTool)
        {
            case GizmoTool.Move when dragDelta.Length() > 1e-3f:
            {
                Matrix4x4.Invert(Placement.World(k.Scene, item.Obj), out var toLocal);
                var p = Vector3.Transform(Vector3.Transform(item.Position, Placement.World(k.Scene, item.Obj)) + dragDelta, toLocal);
                p = new Vector3(MathF.Round(p.X, 3), MathF.Round(p.Y, 3), MathF.Round(p.Z, 3));
                Commands.Send($"set {at}.position {Lines.V(p)}");
                break;
            }
            case GizmoTool.Rotate when MathF.Abs(TurnDegrees(input)) > 0.05f:
            {
                var q = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Axes[dragAxis], TurnDegrees(input) * MathF.PI / 180) * item.Rotation);
                Commands.Send(string.Create(CultureInfo.InvariantCulture, $"set {at}.rotation [{q.X:0.######}, {q.Y:0.######}, {q.Z:0.######}, {q.W:0.######}]"));
                break;
            }
            case GizmoTool.Scale when Vector3.Distance(dragScale, Vector3.One) > 1e-3f:
            {
                // an item has one size: the axis dragged (or all) scales it
                float f = dragAxis == 0 ? dragScale.X : dragAxis == 2 ? dragScale.Z : dragScale.Y;
                Commands.Send($"set {at}.scale {Lines.N(MathF.Round(item.Scale * f, 3))}");
                break;
            }
        }
    }
}
