using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using Kettle.Render;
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
        public int KindIndex;
        public string Label;
        /// <summary>Its address for <c>set</c>: <c>World/Props.ScatterField.instances[1489]</c>.</summary>
        public string Address;
        /// <summary>What the inspector's card shows, made when the item changes, not per frame.</summary>
        public string[] PositionText = new string[3], RotationText = new string[3];
        public string ScaleText;
        public Vector3 Euler;

        public void Texts()
        {
            Euler = Kettle.Euler.FromQuaternion(Rotation);
            for (int i = 0; i < 3; i++)
            {
                PositionText[i] = Lines.N(i == 0 ? Position.X : i == 1 ? Position.Y : Position.Z);
                RotationText[i] = Lines.N(MathF.Round(i == 0 ? Euler.X : i == 1 ? Euler.Y : Euler.Z, 2));
            }
            ScaleText = Lines.N(Scale);
        }
    }

    PickedItem item;
    int itemSeen = -1;

    /// <summary>The scattered item picked ("oak 1489 in Props"), or null.</summary>
    public string PickedItemLabel => item?.Label;
    /// <summary>The picked item's box on screen (its look's outermost points), for checks.</summary>
    public Rect? PickedItemBox => item == null ? null : ItemScreenBox(default);

    /// <summary>The fields that are lists of placed items, found once per change to the scene.</summary>
    readonly List<(ObjectId obj, ComponentData comp, Value list, Value kinds)> scatters = new();
    /// <summary>Each kind's look in the running game, by field: its first LOD's mesh (its render bounds: trunk and
    /// crown) and materials, read once from the live component (Bards' ScatterField.Kind: lods, materials).</summary>
    readonly Dictionary<ObjectId, KindLook[]> looks = new();

    sealed class KindLook
    {
        public Mesh Mesh;
        public Material[] Materials;
        public Vector3 Center, Extent;
        /// <summary>The mesh's outermost points, along 26 directions (a box's faces, edges and corners): its screen
        /// box hugs the shape, where a box's corners near the camera project far wider. Null: use the box.</summary>
        public Vector3[] Hull;
        public bool HasBounds;
    }
    int scattersSeen = -1;
    string scattersScene;

    /// <summary>The project's prop-field setting (kettle.project.json "scatter"), or null when it has none.</summary>
    ScatterSetting Scatter => k.Project?.Scatter;

    void RefreshScatters()
    {
        int seen = k.History.Timeline.Count;
        if (seen == scattersSeen && ReferenceEquals(scattersScene, k.ActiveScene)) return;
        scattersSeen = seen; scattersScene = k.ActiveScene;
        scatters.Clear();
        looks.Clear();
        // the project's prop field (kettle.project.json "scatter": its component type and field names); none, no items
        if (k.ActiveScene == null || Scatter is not { } sc) return;
        foreach (var o in k.Scene.DepthFirst())
            foreach (var c in o.Components)
                if (c.Type == sc.Type && c.Get(sc.Instances) is { Kind: ValueKind.Array, Count: > 0 } list)
                    scatters.Add((o.Id, c, list, c.Get(sc.Kinds)));
    }

    /// <summary>An item's box: its kind's render bounds in the running game (its first LOD's mesh: trunk and crown),
    /// else its first collider (Unity's Bounds: m_Center, m_Extent), else a 1 × 2 × 1 m one.</summary>
    void ItemBox(ObjectId obj, ObjectId comp, Value kinds, int kind, out Vector3 center, out Vector3 extent, out string name)
    {
        center = new Vector3(0, 1, 0); extent = new Vector3(0.5f, 1, 0.5f); name = "item";
        if (kinds is not { Kind: ValueKind.Array } || kind < 0 || kind >= kinds.Count) return;
        var kd = kinds[kind];
        if (kd.Get(Scatter?.KindName ?? "name") is { Kind: ValueKind.String } n) name = n.AsString;
        if (LooksOf(obj, comp) is { } ls && kind < ls.Length && ls[kind] is { HasBounds: true } look) { center = look.Center; extent = look.Extent; return; }
        if (kd.Get("colliders") is { Kind: ValueKind.Array, Count: > 0 } cs)
        {
            if (cs[0].Get("m_Center") is { } c && c.TryVector3(out var cv)) center = cv;
            if (cs[0].Get("m_Extent") is { } e && e.TryVector3(out var ev)) extent = Vector3.Max(ev, new Vector3(0.25f));
        }
    }

    /// <summary>The kinds' looks of a field's component in the running game (null when it isn't running or has no
    /// kinds with meshes). Reflection once per change to the scene, not per frame.</summary>
    KindLook[] LooksOf(ObjectId obj, ObjectId comp)
    {
        if (looks.TryGetValue(comp, out var found)) return found;
        KindLook[] result = null;
        try
        {
            if (LiveNow?.Find(obj)?.GetComponent(comp) is { } b
                && Scatter is { } sc && b.GetType().GetField(sc.Kinds, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(b) is IList list)
            {
                result = new KindLook[list.Count];
                for (int i = 0; i < list.Count; i++)
                {
                    var look = result[i] = new KindLook();
                    if (list[i] is not { } kindObj) continue;
                    foreach (var f in kindObj.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                    {
                        if (f.FieldType == typeof(Mesh[]) && look.Mesh == null && f.GetValue(kindObj) is Mesh[] ms) foreach (var m in ms) if (m != null) { look.Mesh = m; break; }
                        if (f.FieldType == typeof(Material[]) && f.GetValue(kindObj) is Material[] mats) look.Materials = mats;
                    }
                    if (look.Mesh != null && look.Mesh.bounds.size != Vector3.Zero)
                    {
                        look.Center = look.Mesh.bounds.center; look.Extent = Vector3.Max(look.Mesh.bounds.extents, new Vector3(0.25f)); look.HasBounds = true;
                        look.Hull = HullOf(look.Mesh.vertices);
                    }
                }
            }
        }
        catch (Exception e) when (e is TargetInvocationException or InvalidOperationException or NotSupportedException) { result = null; }
        if (result != null || LiveNow == null) looks[comp] = result;   // not running yet: asked again later
        return result;
    }

    /// <summary>The points of <paramref name="vs"/> furthest along each of 26 directions (once per kind).</summary>
    static Vector3[] HullOf(Vector3[] vs)
    {
        if (vs == null || vs.Length == 0) return null;
        var dirs = new List<Vector3>(26);
        for (int x = -1; x <= 1; x++) for (int y = -1; y <= 1; y++) for (int z = -1; z <= 1; z++)
            if (x != 0 || y != 0 || z != 0) dirs.Add(new Vector3(x, y, z));
        var hull = new Vector3[dirs.Count];
        for (int d = 0; d < dirs.Count; d++)
        {
            float best = float.MinValue;
            foreach (var v in vs) { float t = Vector3.Dot(v, dirs[d]); if (t > best) { best = t; hull[d] = v; } }
        }
        return hull;
    }

    PickedItem ReadItem(ObjectId obj, ComponentData comp, Value kinds, Value v, int index)
    {
        var sc = Scatter;
        var it = new PickedItem { Obj = obj, Comp = comp.Id, Type = comp.Type, Index = index };
        v.Get(sc.Position)?.TryVector3(out it.Position);
        if (v.Get(sc.Rotation) is { Kind: ValueKind.Array, Count: 4 } r)
            it.Rotation = new Quaternion((float)r[0].AsNumber, (float)r[1].AsNumber, (float)r[2].AsNumber, (float)r[3].AsNumber);
        if (v.Get(sc.Scale) is { Kind: ValueKind.Number } s) it.Scale = (float)s.AsNumber;
        int kind = v.Get(sc.Kind) is { Kind: ValueKind.Number } kv ? (int)kv.AsNumber : 0;
        ItemBox(obj, comp.Id, kinds, kind, out it.Center, out it.Extent, out it.Kind);
        it.KindIndex = kind;
        it.Address = $"{Ref(obj)}.{comp.Type}.{sc.Instances}[{index.ToString(CultureInfo.InvariantCulture)}]";
        it.Texts();
        return it;
    }

    /// <summary>The scattered item under a screen point nearer than <paramref name="nearerThan"/>, or null.</summary>
    PickedItem ItemAt(Vector2 screen, float nearerThan)
    {
        RefreshScatters();
        if (scatters.Count == 0 || Scatter is not { } sc) return null;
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
            // a turned item's box (the crown leans with it): its corners' box, as the selection draws it
            for (int i = 0; i < list.Count; i++)
            {
                var v = list[i];
                if (v.Get(sc.Position) is not { } pv || !pv.TryVector3(out var p)) continue;
                int kind = v.Get(sc.Kind) is { Kind: ValueKind.Number } kv ? (int)kv.AsNumber : 0;
                if (kind != lastKind) { ItemBox(obj, comp.Id, kinds, kind, out center, out extent, out _); lastKind = kind; }
                float s = v.Get(sc.Scale) is { Kind: ValueKind.Number } sv ? (float)sv.AsNumber : 1;
                var q = v.Get(sc.Rotation) is { Kind: ValueKind.Array, Count: 4 } rv
                    ? new Quaternion((float)rv[0].AsNumber, (float)rv[1].AsNumber, (float)rv[2].AsNumber, (float)rv[3].AsNumber) : Quaternion.Identity;
                var c = p + Vector3.Transform(center * s, q);
                var rm = Matrix4x4.CreateFromQuaternion(q);
                var e = new Vector3(
                    MathF.Abs(rm.M11) * extent.X + MathF.Abs(rm.M21) * extent.Y + MathF.Abs(rm.M31) * extent.Z,
                    MathF.Abs(rm.M12) * extent.X + MathF.Abs(rm.M22) * extent.Y + MathF.Abs(rm.M32) * extent.Z,
                    MathF.Abs(rm.M13) * extent.X + MathF.Abs(rm.M23) * extent.Y + MathF.Abs(rm.M33) * extent.Z) * s;
                if (!RayMeetsBox(lf, inv, c - e, c + e, out float near)) continue;
                float t = near / scaleT;
                if (t < best) { best = t; found = ReadItem(obj, comp, kinds, v, i); }
            }
        }
        if (found != null) found.Label = $"{found.Kind} {found.Index.ToString(CultureInfo.InvariantCulture)} in {k.Scene.Get(found.Obj).Name}";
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
        itemWhere = itemBack = null;
        if (k.Selection.Selected.Count != 1 || k.Selection.Selected[0] != hit.Obj) Commands.Send("select " + Ref(hit.Obj));
        if (!same) Toasts.Say($"{hit.Label} · a placed item: the handles move, turn and scale it");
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
        if (Scatter is not { } sc || comp?.Get(sc.Instances) is not { Kind: ValueKind.Array } list || item.Index >= list.Count) { item = null; return; }
        var fresh = ReadItem(item.Obj, comp, comp.Get(sc.Kinds), list[item.Index], item.Index);
        fresh.Label = item.Label;
        item = fresh;
    }

    bool ItemOf(ObjectId id) => item != null && id == item.Obj && !id.IsNone;

    /// <summary>The picked item's place, turn and size with the handle drag so far (its own when not dragged).</summary>
    (Vector3 position, Quaternion rotation, float scale) Dragged(in ShellInput input)
    {
        var (p, q, sc) = (item.Position, item.Rotation, item.Scale);
        if (dragAxis < 0 || !ItemOf(dragging)) return (p, q, sc);
        switch (dragTool)
        {
            case GizmoTool.Move:
                var world = Placement.World(k.Scene, item.Obj);
                Matrix4x4.Invert(world, out var toLocal);
                p = Vector3.Transform(Vector3.Transform(p, world) + dragDelta, toLocal);
                break;
            case GizmoTool.Rotate:
                q = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Axes[dragAxis], TurnDegrees(input) * MathF.PI / 180) * q);
                break;
            case GizmoTool.Scale:
                // an item has one size: the axis dragged (or all) scales it
                sc *= dragAxis == 0 ? dragScale.X : dragAxis == 2 ? dragScale.Z : dragScale.Y;
                break;
        }
        return (p, q, sc);
    }

    Matrix4x4 ItemMatrix(Vector3 p, Quaternion q, float sc) => Matrix4x4.CreateScale(sc) * Matrix4x4.CreateFromQuaternion(q)
        * Matrix4x4.CreateTranslation(p) * Placement.World(k.Scene, item.Obj);

    /// <summary>F with a placed item picked: frames that tree, not its field's thousands.</summary>
    bool FrameItem()
    {
        if (item == null) return false;
        var w = ItemWorld();
        Camera.Frame(Vector3.Transform(item.Center, w), (item.Extent * item.Scale).Length());
        return true;
    }

    /// <summary>The picked item in the world: its place, turn and size inside its field's object.</summary>
    Matrix4x4 ItemWorld() => ItemMatrix(item.Position, item.Rotation, item.Scale);

    /// <summary>The picked item's box on screen, following a drag.</summary>
    Rect? ItemScreenBox(in ShellInput input)
    {
        var (p, q, sc) = Dragged(input);
        var world = ItemMatrix(p, q, sc);
        if (LooksOf(item.Obj, item.Comp) is { } ls && item.KindIndex < ls.Length && ls[item.KindIndex] is { Hull: { } hull })
        {
            float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
            foreach (var h in hull)
            {
                if (ScreenOf(Vector3.Transform(h, world)) is not { } s) return null;
                x0 = MathF.Min(x0, s.X); y0 = MathF.Min(y0, s.Y); x1 = MathF.Max(x1, s.X); y1 = MathF.Max(y1, s.Y);
            }
            return new Rect(x0, y0, x1 - x0, y1 - y0);
        }
        return ScreenBoxOf(Matrix4x4.CreateScale(item.Extent * 2) * Matrix4x4.CreateTranslation(item.Center) * world);
    }

    /// <summary>While a handle drags the picked item, the item drawn where it is going (its kind's mesh and materials,
    /// in the editor's view only): the field itself changes once, on release. Nothing is made per frame.</summary>
    void ItemGhost(in ShellInput input, SceneRenderer renderer)
    {
        if (item == null || dragAxis < 0 || !ItemOf(dragging) || k.Live == null) return;   // the game draws it (its runtime is current)
        if (LooksOf(item.Obj, item.Comp) is not { } ls || item.KindIndex >= ls.Length || ls[item.KindIndex] is not { Mesh: { } mesh } look) return;
        var (p, q, sc) = Dragged(input);
        var m = ItemMatrix(p, q, sc);
        int subs = Math.Max(1, mesh.subMeshCount);
        for (int i = 0; i < subs; i++)
        {
            var mat = look.Materials is { Length: > 0 } mats ? mats[Math.Min(i, mats.Length - 1)] : null;
            if (mat == null) continue;
            var rp = new RenderParams(mat) { camera = renderer?.SceneViewCamera };
            Graphics.RenderMesh(rp, mesh, i, m);
        }
    }

    /// <summary>The end of a handle drag on the picked item: one <c>set …instances[N].member</c>.</summary>
    void CommitItem(in ShellInput input)
    {
        string at = item.Address;
        var (p, q, sc) = Dragged(input);
        switch (dragTool)
        {
            case GizmoTool.Move when dragDelta.Length() > 1e-3f:
                Commands.Send($"set {at}.{Scatter.Position} {Lines.V(new Vector3(MathF.Round(p.X, 3), MathF.Round(p.Y, 3), MathF.Round(p.Z, 3)))}");
                break;
            case GizmoTool.Rotate when MathF.Abs(TurnDegrees(input)) > 0.05f:
                Commands.Send(RotationCommand(at, q));
                break;
            case GizmoTool.Scale when Vector3.Distance(dragScale, Vector3.One) > 1e-3f:
                Commands.Send($"set {at}.{Scatter.Scale} {Lines.N(MathF.Round(sc, 3))}");
                break;
        }
    }

    string RotationCommand(string at, Quaternion q) =>
        string.Create(CultureInfo.InvariantCulture, $"set {at}.{Scatter.Rotation} [{q.X:0.######}, {q.Y:0.######}, {q.Z:0.######}, {q.W:0.######}]");

    // ---- the inspector for a picked item: "oak 1489 in Props", its kind, place, turn and size ----

    static readonly string[] ItemPositionIds = { "item position x", "item position y", "item position z" };
    static readonly string[] ItemRotationIds = { "item rotation x", "item rotation y", "item rotation z" };
    static readonly string[] XyzLetters = { "X", "Y", "Z" };

    void ItemInspector(Rect r)
    {
        var c = ui.Canvas;
        float x = r.X + 14, w = r.W - 28, y = r.Y + 10;
        var close = new Rect(r.Right - 14 - 24, y - 2, 24, 24);
        if (FocusChrome.IconButton(ui, close, Icon.Close, "item close")) { item = null; return; }
        c.Text(x, y, item.Kind + " " + item.Index.ToString(CultureInfo.InvariantCulture), Theme.Text, TextSize.Large);
        y += c.LineHeight(TextSize.Large) + 1;
        c.Text(x, y, itemWhere ??= $"in {k.Scene.Get(item.Obj).Name} · a placed item of its {Words(item.Type, true)}", Theme.Dim, TextSize.Small);
        y += 22;
        // back to the field's object (its card has the whole list)
        float bw = FocusChrome.WordWidth(c, Icon.None, itemBack ??= "Show " + k.Scene.Get(item.Obj).Name) + 22;
        var back = new Rect(x, y, bw, 26);
        c.RoundFill(back, 8, new Color(1, 1, 1, 0.08f));
        if (FocusChrome.WordButton(ui, back, Icon.None, itemBack, "item back")) { item = null; return; }
        y += 38;
        c.Fill(new Rect(x, y, w, 1), FocusChrome.Separator);
        y += 12;
        c.Text(x, y, "Placed item", Theme.Text);
        y += 26;
        c.Text(x, y, "Kind", Theme.Dim, TextSize.Small);
        c.Text(x + 90, y, item.Kind, Theme.Text, TextSize.Small);
        y += 24;
        ItemVector(ref y, x, w, "Position", ItemPositionIds, item.PositionText, rotation: false);
        ItemVector(ref y, x, w, "Rotation", ItemRotationIds, item.RotationText, rotation: true);
        c.Text(x, y, "Scale", Theme.Dim, TextSize.Small);
        y += 16;
        if (ui.TextField(new Rect(x, y, MathF.Min(w, 120), 28), "item scale", item.ScaleText, out var st)
            && float.TryParse(st.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float sn) && sn > 0)
            Commands.Send($"set {item.Address}.{Scatter.Scale} {Lines.N(sn)}");
    }

    string itemWhere, itemBack;

    static Vector3 With(Vector3 v, int axis, float n) => axis == 0 ? v with { X = n } : axis == 1 ? v with { Y = n } : v with { Z = n };

    void ItemVector(ref float y, float x, float w, string label, string[] ids, string[] texts, bool rotation)
    {
        var c = ui.Canvas;
        c.Text(x, y, label, Theme.Dim, TextSize.Small);
        y += 16;
        float cw = (w - 16) / 3;
        for (int i = 0; i < 3; i++)
        {
            var cell = new Rect(x + i * (cw + 8), y, cw, 28);
            var chip = new Rect(cell.X, cell.Y + 6, 16, 16);
            c.RoundFill(chip, 4, Gizmo.AxisColors[i]);
            c.Text(chip.X + 4, chip.Y + 1, XyzLetters[i], Theme.Text, TextSize.Small);
            if (ui.TextField(new Rect(cell.X + 20, cell.Y, cell.W - 20, cell.H), ids[i], texts[i], out var t)
                && float.TryParse(t.Trim().TrimEnd('°'), NumberStyles.Float, CultureInfo.InvariantCulture, out float n))
            {
                // a turn is typed in degrees (Unity's order) and saved as the item's quaternion
                if (rotation) Commands.Send(RotationCommand(item.Address, Quaternion.Normalize(Kettle.Euler.ToQuaternion(With(item.Euler, i, n)))));
                else Commands.Send($"set {item.Address}.{Scatter.Position} {Lines.V(With(item.Position, i, n))}");
            }
        }
        y += 40;
    }
}
