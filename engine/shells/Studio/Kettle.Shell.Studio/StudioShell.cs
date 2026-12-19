using System.Globalization;
using System.Numerics;
using Kettle.Kernel;
using Kettle.Render;
using Kettle.UI;
using K = Kettle.Kernel.Kernel;

namespace Kettle.Shells.Studio;

// the shell's own rectangle, not Unity's Kettle.Rect
using Rect = Kettle.UI.Rect;

/// <summary>The studio shell: the whole project in Unity-familiar panels. Hierarchy on the left, a 3D scene view with
/// a move gizmo in the middle, the full inspector on the right, and below them the project window, the console with a
/// command bar, Changes and History. Like every shell it holds only how it looks (camera, open folders, tabs) and
/// changes the game only by sending the kernel command lines.</summary>
public sealed class StudioShell : IShell
{
    public string Name => "studio";
    readonly K k;
    public CommandSender Commands { get; }
    readonly Widgets ui = new();
    readonly HistoryPanel history;
    readonly ChangesPanel changesPanel;

    // view state only
    public Vector3 Pivot;
    public float Yaw = 35, Pitch = 32, Distance = 22;
    const float Fov = 50;
    Rect view;
    float screenW = 1280, screenH = 720;
    Matrix4x4 viewMatrix, projection, viewProjection, inverse;
    Vector3 eye;
    public int BottomTab;
    static readonly string[] BottomTabs = { "Project", "Console", "Changes", "History" };
    readonly HashSet<ObjectId> collapsed = new();
    public string Folder = "", File;
    string bar = "", addType = "";

    // a gizmo drag
    int dragAxis = -1;                 // 0 x, 1 y, 2 z, 3 the ground plane
    ObjectId dragging;
    Vector2 dragStart;
    Vector3 dragOrigin, dragDelta;

    // the console: the last lines the log wrote
    readonly (string level, string text)[] console = new (string, string)[300];
    int consoleCount, consoleNext;
    readonly object consoleGate = new();
    readonly Action<string, string> listen;

    public StudioShell(K kernel)
    {
        k = kernel;
        Commands = new CommandSender(kernel);
        history = new HistoryPanel(kernel, Commands);
        changesPanel = new ChangesPanel(kernel, Commands);
        listen = (level, text) =>
        {
            lock (consoleGate)
            {
                console[consoleNext] = (level, text);
                consoleNext = (consoleNext + 1) % console.Length;
                consoleCount = Math.Min(consoleCount + 1, console.Length);
            }
        };
        Log.Written += listen;
        // start looking at the selection, else the scene's middle
        if (k.ActiveScene != null)
        {
            var sel = k.Selection.Selected;
            Pivot = sel.Count > 0 && k.Scene.Contains(sel[0]) ? Placement.World(k.Scene, sel[0]).Translation : Vector3.Zero;
        }
    }

    public Rect? Find(string label) => ui.Find(label);

    // ---- the frame ----

    public void Frame(in ShellInput input, UiCanvas c, SceneRenderer renderer)
    {
        c.Begin(renderer?.Width ?? c.PixelWidth, renderer?.Height ?? c.PixelHeight);
        screenW = c.Width;    // points: the canvas's layout space, whatever the UI scale
        screenH = c.Height;
        ui.Begin(c, input);
        var all = new Rect(0, 0, screenW, screenH);
        var (top, rest) = all.TakeTop(40);
        var (right, main) = rest.TakeRight(310);
        var (bottom, upper) = main.TakeBottom(Math.Min(240, main.H * 0.4f));
        var (left, viewRect) = upper.TakeLeft(230);
        view = viewRect;

        // camera: orbit with the right (or middle) button, zoom with the wheel; view state, never commands
        if (input.PanHeld && view.Contains(input.Pointer - input.PanDelta))
        {
            Yaw += input.PanDelta.X * 0.3f;
            Pitch = Math.Clamp(Pitch + input.PanDelta.Y * 0.3f, -10, 89);
        }
        if (input.Wheel != 0 && view.Contains(input.Pointer)) Distance = Math.Clamp(Distance * MathF.Pow(0.87f, input.Wheel), 1.5f, 400);
        Camera();
        if (renderer != null) renderer.SetView(viewMatrix, projection, eye);
        if (!ui.Typing) Shortcuts(input);

        SceneOverlay(c, input);
        TopBar(top);
        Hierarchy(left);
        Inspector(right);
        Bottom(bottom);
        if (!ui.PointerOverUi || dragAxis >= 0) ViewInput(input);
        ui.End();
    }

    void Shortcuts(in ShellInput input)
    {
        if (input.Key(ShellKeys.Ctrl | ShellKeys.Z)) Commands.Send(input.Key(ShellKeys.Shift) ? "redo" : "undo");
        else if (input.Key(ShellKeys.Ctrl | ShellKeys.Y)) Commands.Send("redo");
        else if (input.Key(ShellKeys.Ctrl | ShellKeys.S)) Commands.Send("save");
        else if (input.Key(ShellKeys.Delete) && Selected() is { IsNone: false } id) Commands.Send("delete " + Ref(id));
    }

    // ---- the camera and its maths ----

    void Camera()
    {
        float yaw = Yaw * MathF.PI / 180, pitch = Pitch * MathF.PI / 180;
        var back = new Vector3(MathF.Cos(pitch) * MathF.Sin(yaw), MathF.Sin(pitch), -MathF.Cos(pitch) * MathF.Cos(yaw));
        eye = Pivot + back * Distance;
        viewMatrix = Matrix4x4.CreateLookAtLeftHanded(eye, Pivot, Vector3.UnitY);
        // an off-centre frustum, so the scene view's middle is the camera's middle though the picture fills the window
        const float near = 0.1f, far = 2000;
        var vc = view.H > 0 ? view.Center : new Vector2(screenW / 2, screenH / 2);
        float s = near * MathF.Tan(Fov * MathF.PI / 360) / Math.Max(1, view.H / 2);
        projection = Matrix4x4.CreatePerspectiveOffCenterLeftHanded(-vc.X * s, (screenW - vc.X) * s, -(screenH - vc.Y) * s, vc.Y * s, near, far);
        viewProjection = viewMatrix * projection;
        Matrix4x4.Invert(viewProjection, out inverse);
    }

    public Vector2? ScreenOf(Vector3 w)
    {
        var p = Vector4.Transform(new Vector4(w, 1), viewProjection);
        if (p.W <= 1e-4f) return null;
        return new Vector2((p.X / p.W * 0.5f + 0.5f) * screenW, (0.5f - p.Y / p.W * 0.5f) * screenH);
    }

    (Vector3 from, Vector3 dir) Ray(Vector2 s)
    {
        float x = s.X / screenW * 2 - 1, y = 1 - s.Y / screenH * 2;
        var a = Vector4.Transform(new Vector4(x, y, 0, 1), inverse);
        var b = Vector4.Transform(new Vector4(x, y, 1, 1), inverse);
        var from = new Vector3(a.X, a.Y, a.Z) / a.W;
        var to = new Vector3(b.X, b.Y, b.Z) / b.W;
        return (from, Vector3.Normalize(to - from));
    }

    static Vector3? OnPlane((Vector3 from, Vector3 dir) ray, float height)
    {
        if (MathF.Abs(ray.dir.Y) < 1e-5f) return null;
        float t = (height - ray.from.Y) / ray.dir.Y;
        return t < 0 ? null : ray.from + ray.dir * t;
    }

    public Vector3? WorldAt(Vector2 screen) => OnPlane(Ray(screen), 0);

    // ---- what the scene view shows over the picture ----

    ObjectId Selected()
    {
        var sel = k.Selection.Selected;
        return sel.Count > 0 && k.ActiveScene != null && k.Scene.Contains(sel[0]) ? sel[0] : ObjectId.None;
    }

    /// <summary>Objects the view picks: anything at most 6 m across (grounds and suns are picked in the hierarchy).</summary>
    IEnumerable<(ObjectId id, Vector3 at, float radius, int depth)> Pickable()
    {
        if (k.ActiveScene == null) yield break;
        var scene = k.Scene;
        foreach (var o in scene.DepthFirst())
        {
            if (o.GetComponent("Light") is { } l && l.Get("kind")?.ToJson() == "\"directional\"") continue;
            if (o.GetComponent("Camera") != null) continue;
            float size = Placement.Size(scene, o.Id);
            if (size > 6) continue;
            int depth = 0;
            for (var p = o.Parent; !p.IsNone; p = scene.Get(p).Parent) depth++;
            yield return (o.Id, Placement.World(scene, o.Id).Translation, Math.Clamp(size * 0.6f, 0.35f, 3), depth);
        }
    }

    ObjectId PickAt(Vector2 screen)
    {
        var (from, dir) = Ray(screen);
        var best = ObjectId.None;
        float bestT = float.MaxValue;
        int bestDepth = -1;
        foreach (var (id, at, radius, depth) in Pickable())
        {
            var m = from - at;
            float b = Vector3.Dot(m, dir), c = m.LengthSquared() - radius * radius, disc = b * b - c;
            if (disc < 0) continue;
            float t = -b - MathF.Sqrt(disc);
            if (t < 0) continue;
            if (t < bestT - 0.05f || (t < bestT + 0.05f && depth > bestDepth)) { best = id; bestT = t; bestDepth = depth; }
        }
        return best;
    }

    /// <summary>The screen box around an object's unit cube (its Transform's scale), or null when behind the camera.</summary>
    Rect? ScreenBox(ObjectId id)
    {
        var m = Placement.World(k.Scene, id);
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        for (int i = 0; i < 8; i++)
        {
            var corner = new Vector3((i & 1) == 0 ? -0.5f : 0.5f, (i & 2) == 0 ? -0.5f : 0.5f, (i & 4) == 0 ? -0.5f : 0.5f);
            if (ScreenOf(Vector3.Transform(corner, m)) is not { } s) return null;
            x0 = MathF.Min(x0, s.X); y0 = MathF.Min(y0, s.Y); x1 = MathF.Max(x1, s.X); y1 = MathF.Max(y1, s.Y);
        }
        return new Rect(x0, y0, x1 - x0, y1 - y0);
    }

    static readonly Color[] AxisColors = { new(0.95f, 0.3f, 0.3f, 1), new(0.4f, 0.9f, 0.35f, 1), new(0.3f, 0.55f, 1, 1) };
    static readonly string[] AxisIds = { "move x", "move y", "move z" };
    static readonly Vector3[] Axes = { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ };
    float GizmoLength => Distance * 0.11f;

    void SceneOverlay(UiCanvas c, in ShellInput input)
    {
        c.Clip(view);
        if (k.ActiveScene == null) { c.Text(view.X + 12, view.Y + 12, "No scene open: open one from the Project window.", Theme.Dim); c.NoClip(); return; }
        // a metre grid on the ground around the pivot, then the axes
        float gx = MathF.Round(Pivot.X), gz = MathF.Round(Pivot.Z);
        int reach = (int)Math.Clamp(Distance, 10, 40);
        for (int i = -reach; i <= reach; i++)
        {
            var faint = new Color(1, 1, 1, i % 5 == 0 ? 0.12f : 0.05f);
            if (ScreenOf(new Vector3(gx + i, 0, gz - reach)) is { } a0 && ScreenOf(new Vector3(gx + i, 0, gz + reach)) is { } a1) c.Line(a0, a1, faint);
            if (ScreenOf(new Vector3(gx - reach, 0, gz + i)) is { } b0 && ScreenOf(new Vector3(gx + reach, 0, gz + i)) is { } b1) c.Line(b0, b1, faint);
        }
        if (ScreenOf(new Vector3(-50, 0, 0)) is { } ax0 && ScreenOf(new Vector3(50, 0, 0)) is { } ax1) c.Line(ax0, ax1, new Color(1, 0.4f, 0.4f, 0.35f));
        if (ScreenOf(new Vector3(0, 0, -50)) is { } az0 && ScreenOf(new Vector3(0, 0, 50)) is { } az1) c.Line(az0, az1, new Color(0.4f, 0.6f, 1, 0.35f));

        // locks held by others, the object under the pointer, the selection
        foreach (var o in k.Scene.Objects)
            if (Lines.LockedBy(k, o.Id) is { } by && ScreenBox(o.Id) is { } lb)
            {
                c.Outline(lb, Theme.Warn, 2);
                c.Text(lb.X, lb.Y - 18, $"{o.Name}: {by}", Theme.Warn);
            }
        if (view.Contains(input.Pointer) && !ui.PointerOverUi && dragAxis < 0 && PickAt(input.Pointer) is { IsNone: false } hover && ScreenBox(hover) is { } hb)
            c.Outline(hb, new Color(1, 1, 1, 0.35f), 1);
        var id = Selected();
        if (!id.IsNone)
        {
            var origin = Placement.World(k.Scene, id).Translation;
            var at = origin + (dragAxis >= 0 && id == dragging ? dragDelta : Vector3.Zero);
            if (ScreenBox(id) is { } sb) { c.Outline(sb, Theme.Accent, 2); c.Text(sb.X, sb.Bottom + 3, k.Scene.Get(id).Name, Theme.Text); }
            if (ScreenOf(at) is { } o)
            {
                for (int i = 0; i < 3; i++)
                {
                    if (ScreenOf(at + Axes[i] * GizmoLength) is not { } e) continue;
                    var col = dragAxis == i ? new Color(1, 0.9f, 0.3f, 1) : AxisColors[i];
                    c.Line(o, e, col, 3);
                    var handle = new Rect(e.X - 7, e.Y - 7, 14, 14);
                    c.Fill(handle, col);
                    ui.Place(AxisIds[i], handle);
                }
                var centre = new Rect(o.X - 8, o.Y - 8, 16, 16);
                c.Outline(centre, dragAxis == 3 ? new Color(1, 0.9f, 0.3f, 1) : Theme.Text, 2);
                ui.Place("move xz", centre);
                if (dragAxis >= 0)
                    c.Text(o.X + 14, o.Y + 10, $"{Lines.N(at.X)}, {Lines.N(at.Y)}, {Lines.N(at.Z)}", Theme.Text);
            }
        }
        c.NoClip();
    }

    // ---- clicks and drags in the view ----

    void ViewInput(in ShellInput input)
    {
        var id = Selected();
        if (input.Pressed && view.Contains(input.Pointer))
        {
            // a gizmo handle first, then picking
            int axis = -1;
            if (!id.IsNone)
            {
                for (int i = 0; i < 3; i++) if (ui.Find(AxisIds[i]) is { } h && h.Contains(input.Pointer)) axis = i;
                if (axis < 0 && ui.Find("move xz") is { } m && m.Contains(input.Pointer)) axis = 3;
            }
            if (axis >= 0 && Lines.LockedBy(k, id) is { } by) Commands.LastRefusal($"{k.Scene.Get(id).Name} is locked by {by}");
            else if (axis >= 0)
            {
                dragAxis = axis; dragging = id; dragStart = input.Pointer; dragDelta = Vector3.Zero;
                dragOrigin = Placement.World(k.Scene, id).Translation;
                Commands.Send("lock " + Ref(id));
            }
            else
            {
                var hit = PickAt(input.Pointer);
                if (hit.IsNone) { if (k.Selection.Selected.Count > 0) Commands.Send("select none"); }
                else if (k.Selection.Selected.Count != 1 || k.Selection.Selected[0] != hit) Commands.Send("select " + Ref(hit));
            }
        }
        if (dragAxis >= 0)
        {
            if (!k.Scene.Contains(dragging)) { dragAxis = -1; return; }
            if (dragAxis == 3)
            {
                if (OnPlane(Ray(dragStart), dragOrigin.Y) is { } a && OnPlane(Ray(input.Pointer), dragOrigin.Y) is { } b) dragDelta = b - a;
            }
            else if (ScreenOf(dragOrigin) is { } o && ScreenOf(dragOrigin + Axes[dragAxis] * GizmoLength) is { } e)
            {
                var along = e - o;
                float pixels = along.Length();
                if (pixels > 2) dragDelta = Axes[dragAxis] * (Vector2.Dot(input.Pointer - dragStart, along / pixels) / pixels * GizmoLength);
            }
            if (input.Released)
            {
                if (dragDelta.Length() > 1e-3f)
                {
                    // the new world position, into the parent's space: one command for the whole drag
                    Matrix4x4.Invert(Placement.ParentWorld(k.Scene, dragging), out var toLocal);
                    var local = Vector3.Transform(dragOrigin + dragDelta, toLocal);
                    local = new Vector3(MathF.Round(local.X, 2), MathF.Round(local.Y, 2), MathF.Round(local.Z, 2));
                    Commands.Send($"set {Ref(dragging)}.Transform.localPosition {Lines.V(local)}");
                }
                Commands.Send("unlock " + Ref(dragging));
                dragAxis = -1;
                dragging = ObjectId.None;
            }
        }
    }

    // ---- panels ----

    void TopBar(Rect r)
    {
        ui.Panel(r);
        var c = ui.Canvas;
        c.Text(r.X + 12, r.Y + 9, k.Project?.Name ?? "Kettle", Theme.Text, TextSize.Large);
        c.Text(r.X + 120, r.Y + 13, "studio", Theme.Dim);
        bool paused = k.Live?.Runtime.Paused ?? true;
        string[] labels = { paused ? "Resume" : "Pause", "Step", "Restart", "Undo", "Redo", "Save" };
        switch (ui.Buttons(new Rect(r.X + 190, r.Y + 7, 520, 26), labels))
        {
            case 0: Commands.Send(paused ? "resume" : "pause"); break;
            case 1: Commands.Send("step"); break;
            case 2: Commands.Send("restart scene"); break;
            case 3: Commands.Send("undo"); break;
            case 4: Commands.Send("redo"); break;
            case 5: Commands.Send("save"); break;
        }
        float x = r.X + 730;
        long frame = k.Live?.Runtime.Frame ?? k.Frame;
        x += c.Text(x, r.Y + 13, "frame " + frame.ToString(CultureInfo.InvariantCulture), Theme.Dim) + 14;
        if (k.Session is { } s) x += c.Text(x, r.Y + 13, $"{s.Name} in a session of {s.People.Count(p => p.Value.online)}", Theme.Accent) + 14;
        if (Commands.LastAnswer.Length > 0)
            c.Text(x, r.Y + 13, Lines.Short(Commands.LastAnswer.Replace('\n', ' '), Math.Max(8, (int)((r.Right - x) / 7))), Commands.LastOk ? Theme.Good : Theme.Warn);
    }

    void Hierarchy(Rect r)
    {
        ui.Panel(r);
        c_EdgeRight(r);
        var area = r.Inset(Theme.Pad);
        var (head, rest) = area.TakeTop(Theme.Row);
        ui.Canvas.Text(head.X, head.Y + 5, "Hierarchy", Theme.Dim);
        if (ui.Button(new Rect(head.Right - 80, head.Y, 80, head.H), "+ Object", id: "new object") && k.ActiveScene != null)
            Commands.Send("create Object" + (Pivot != Vector3.Zero ? $" with Transform localPosition={Lines.V(Round(Pivot))}" : ""));
        area = rest.TakeTop(Theme.Gap).rest;
        if (k.ActiveScene == null) return;
        var scene = k.Scene;
        float top = ui.BeginScroll(area, "hierarchy");
        float y = top;
        var selected = k.Selection.Selected;
        void Walk(ObjectId id, int depth)
        {
            var o = scene.Get(id);
            var row = new Rect(area.X, y, area.W - 6, 22);
            y += 22;
            bool open = !collapsed.Contains(id);
            string mark = o.Children.Count == 0 ? "  " : open ? "- " : "+ ";
            string locked = Lines.LockedBy(k, id);
            if (row.Bottom >= area.Y && row.Y <= area.Bottom)
            {
                var toggle = new Rect(row.X + depth * 14, row.Y, 16, row.H);
                if (o.Children.Count > 0 && ui.Clicked(toggle)) { if (open) collapsed.Add(id); else collapsed.Remove(id); open = !open; }
                else if (ui.Row(row, mark + o.Name + (locked != null ? $" ({locked})" : ""), selected.Contains(id), "hierarchy " + scene.PathOf(id), depth * 14,
                             locked != null ? Theme.Warn : null)
                         && (selected.Count != 1 || selected[0] != id))
                    Commands.Send("select " + Ref(id));
            }
            if (open) foreach (var child in o.Children.ToArray()) Walk(child, depth + 1);
        }
        foreach (var root in scene.Roots.ToArray()) Walk(root, 0);
        ui.EndScroll(area, "hierarchy", y - top);
    }

    void c_EdgeRight(Rect r) => ui.Canvas.Fill(new Rect(r.Right - 1, r.Y, 1, r.H), Theme.PanelEdge);

    static Vector3 Round(Vector3 v) => new(MathF.Round(v.X, 2), MathF.Round(v.Y, 2), MathF.Round(v.Z, 2));

    void Inspector(Rect r)
    {
        ui.Panel(r);
        ui.Canvas.Fill(new Rect(r.X, r.Y, 1, r.H), Theme.PanelEdge);
        var c = ui.Canvas;
        var area = r.Inset(Theme.Pad);
        ui.Heading(ref area, "Inspector");
        var id = Selected();
        if (id.IsNone) { FileInspector(area); return; }
        var o = k.Scene.Get(id);
        string me = Ref(id);

        var (nameRow, rest) = area.TakeTop(Theme.Row);
        area = rest.TakeTop(Theme.Gap).rest;
        if (ui.TextField(nameRow, "inspector name", o.Name, out var name) && name.Trim().Length > 0) Commands.Send($"rename {me} {Lines.Quote(name.Trim())}");
        var (pathRow, rest2) = area.TakeTop(20);
        area = rest2;
        c.Text(pathRow.X, pathRow.Y + 2, Lines.Short(k.Scene.PathOf(id), (int)(pathRow.W / 7)), Theme.Dim);
        if (Lines.LockedBy(k, id) is { } by)
        {
            var (lockRow, r3) = area.TakeTop(20);
            area = r3;
            c.Text(lockRow.X, lockRow.Y + 2, "locked by " + by, Theme.Warn);
        }
        var (parentRow, rest3) = area.TakeTop(Theme.Row);
        area = rest3.TakeTop(Theme.Gap).rest;
        c.Text(parentRow.X, parentRow.Y + 5, "parent", Theme.Dim);
        string parent = o.Parent.IsNone ? "root" : k.Scene.PathOf(o.Parent);
        if (ui.TextField(new Rect(parentRow.X + 70, parentRow.Y, parentRow.W - 70, parentRow.H), "inspector parent", parent, out var newParent) && newParent.Trim().Length > 0)
            Commands.Send($"reparent {me} {(newParent.Trim() == "root" ? "root" : Lines.Quote(newParent.Trim()))}");

        // the bottom: add a component, delete
        var (deleteRow, body) = area.TakeBottom(Theme.Row);
        var (addRow, list) = body.TakeBottom(Theme.Row + Theme.Gap);
        if (ui.Button(deleteRow, "Delete", id: "inspector delete")) Commands.Send("delete " + me);
        var addField = new Rect(addRow.X, addRow.Y, addRow.W, Theme.Row);
        c.Text(addField.X, addField.Y - 18, "add component", Theme.Dim);
        if (ui.TextField(addField, "add component", addType, out var type) && type.Trim().Length > 0) Commands.Send($"add {me} {type.Trim()}");
        list = list.TakeBottom(list.H - 20).bottom;

        // every component and field, editable
        float top = ui.BeginScroll(list, "inspector");
        float y = top;
        var seen = new Dictionary<string, int>();
        foreach (var comp in o.Components.ToArray())   // a copy: a field edit changes the lists while they're drawn
        {
            int index = seen.GetValueOrDefault(comp.Type);
            seen[comp.Type] = index + 1;
            string address = $"{me}.{comp.Type}{(index > 0 ? $"[{index}]" : "")}";
            string label = comp.Type + (index > 0 ? $"[{index}]" : "");
            var head = new Rect(list.X, y, list.W - 6, 22);
            y += 24;
            c.Fill(head, Theme.Button);
            c.Text(head.X + 6, head.Y + 3, comp.Name != null ? $"{comp.Type} \"{comp.Name}\"" : comp.Type, Theme.Text);
            if (comp.Type != "Transform" && ui.Button(new Rect(head.Right - 22, head.Y, 22, head.H), "x", id: "remove " + label)) Commands.Send("remove " + address);
            foreach (var (field, value) in comp.Fields.ToArray())
            {
                var row = new Rect(list.X, y, list.W - 6, Theme.Row - 2);
                y += Theme.Row;
                if (row.Bottom < list.Y || row.Y > list.Bottom) continue;
                c.Text(row.X + 4, row.Y + 4, Lines.Short(field, 14), Theme.Dim);
                var edit = new Rect(row.X + 108, row.Y, row.W - 108, row.H);
                Field(edit, $"field {label}.{field}", $"{address}.{field}", value);
            }
            y += Theme.Gap;
        }
        ui.EndScroll(list, "inspector", y - top);
    }

    /// <summary>One field's editor by its value: a number, a toggle, three numbers for a vector, else its text.</summary>
    void Field(Rect r, string id, string address, Value value)
    {
        if (value.Kind == ValueKind.Bool)
        {
            if (ui.Toggle(r, id, value.AsBool)) Commands.Send($"set {address} {(value.AsBool ? "false" : "true")}");
            ui.Canvas.Text(r.X + 20, r.Y + 4, value.AsBool ? "on" : "off", Theme.Dim);
            return;
        }
        if (value.TryVector3(out var v) && value.Kind == ValueKind.Array)
        {
            float w = (r.W - 2 * Theme.Gap) / 3;
            string[] names = { "x", "y", "z" };
            for (int i = 0; i < 3; i++)
            {
                float current = i == 0 ? v.X : i == 1 ? v.Y : v.Z;
                if (ui.TextField(new Rect(r.X + i * (w + Theme.Gap), r.Y, w, r.H), id + "." + names[i], Lines.N(current), out var t)
                    && float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out float f))
                {
                    var nv = i == 0 ? v with { X = f } : i == 1 ? v with { Y = f } : v with { Z = f };
                    Commands.Send($"set {address} {Lines.V(nv)}");
                }
            }
            return;
        }
        if (value.Kind == ValueKind.Number)
        {
            if (ui.TextField(r, id, Lines.N((float)value.AsNumber), out var t))
            {
                if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) Commands.Send($"set {address} {t.Trim()}");
                else Commands.LastRefusal($"\"{t}\" isn't a number");
            }
            return;
        }
        string shown = value.Kind == ValueKind.String ? value.AsString : value.IsRef ? "-> " + (value.RefPath ?? value.RefId.ToString()) : value.ToJson();
        if (value.IsRef) { ui.Canvas.Text(r.X + 5, r.Y + 4, Lines.Short(shown, (int)(r.W / 7)), Theme.Text); return; }
        if (ui.TextField(r, id, shown, out var text))
            Commands.Send($"set {address} {(value.Kind == ValueKind.String ? "\"" + text.Replace("\"", "'") + "\"" : text)}");
    }

    void FileInspector(Rect area)
    {
        var c = ui.Canvas;
        if (File == null) { c.Text(area.X, area.Y + 4, "Nothing selected", Theme.Dim); return; }
        var e = k.Workspace.Files.All.FirstOrDefault(f => f.Path == File);
        if (e == null) { File = null; return; }
        c.Text(area.X, area.Y, Path.GetFileName(e.Path), Theme.Text, TextSize.Large);
        c.Text(area.X, area.Y + 30, e.Type, Theme.Dim);
        c.Text(area.X, area.Y + 50, Lines.Short(e.Path, (int)(area.W / 7)), Theme.Dim);
        if (e.Labels.Count > 0) c.Text(area.X, area.Y + 70, "labels: " + string.Join(", ", e.Labels), Theme.Dim);
    }

    void Bottom(Rect r)
    {
        ui.Panel(r);
        ui.Canvas.Fill(new Rect(r.X, r.Y, r.W, 1), Theme.PanelEdge);
        var (tabs, body) = r.TakeTop(Theme.Row);
        ui.Canvas.Fill(tabs, new Color(0.09f, 0.1f, 0.115f, 1));
        BottomTab = ui.Tabs(tabs, BottomTabs, BottomTab);
        var area = body.Inset(Theme.Pad);
        switch (BottomTab)
        {
            case 0: ProjectWindow(area); break;
            case 1: Console(area); break;
            case 2: changesPanel.Draw(ui, area); break;
            case 3: history.Draw(ui, area); break;
        }
    }

    void ProjectWindow(Rect area)
    {
        var c = ui.Canvas;
        var files = k.Workspace.Files.All.Where(f => f.Path != null).OrderBy(f => f.Path, StringComparer.Ordinal).ToList();
        var folders = new SortedSet<string>(StringComparer.Ordinal) { "" };
        foreach (var f in files)
            for (int i = f.Path.IndexOf('/'); i >= 0; i = f.Path.IndexOf('/', i + 1)) folders.Add(f.Path[..i]);

        var (left, right) = area.TakeLeft(170);
        float top = ui.BeginScroll(left, "folders");
        float y = top;
        foreach (var folder in folders)
        {
            int depth = folder.Length == 0 ? 0 : folder.Count(ch => ch == '/') + 1;
            string name = folder.Length == 0 ? k.Project?.Name ?? "Project" : folder[(folder.LastIndexOf('/') + 1)..];
            if (ui.Row(new Rect(left.X, y, left.W - 8, 20), name, folder == Folder, "folder " + (folder.Length == 0 ? "/" : folder), depth * 12)) Folder = folder;
            y += 20;
        }
        ui.EndScroll(left, "folders", y - top);

        // the selected file's actions, then the folder's files
        var (actions, list) = right.TakeTop(Theme.Row);
        list = list.TakeTop(Theme.Gap).rest;
        var chosen = files.FirstOrDefault(f => f.Path == File);
        if (chosen != null)
        {
            float x = actions.X;
            c.Text(x, actions.Y + 5, Lines.Short(chosen.Path, 34), Theme.Text);
            x += 250;
            if (chosen.Type == "prefab" && ui.Button(new Rect(x, actions.Y, 70, actions.H), "Place", id: "project place") && k.ActiveScene != null)
            {
                var at = Round(new Vector3(Pivot.X, 0, Pivot.Z));
                var world = k.Scene.Roots.FirstOrDefault(id => k.Scene.Get(id).Name == "World");
                Commands.Send($"place {Lines.Quote(chosen.Path)}{(world.IsNone ? "" : " in " + Ref(world))} at {Lines.V(at)}");
            }
            if (chosen.Type == "scene" && ui.Button(new Rect(x, actions.Y, 70, actions.H), "Open", id: "project open")) Commands.Send("open " + Lines.Quote(chosen.Path));
            if (ui.Button(new Rect(x + 76, actions.Y, 70, actions.H), "Delete", id: "project delete")) { Commands.Send("file delete " + Lines.Quote(chosen.Path)); File = null; }
        }
        else c.Text(actions.X, actions.Y + 5, "Pick a file: prefabs place at the view's centre, scenes open.", Theme.Dim);

        float ftop = ui.BeginScroll(list, "files");
        float fy = ftop;
        foreach (var f in files)
        {
            string dir = f.Path.Contains('/') ? f.Path[..f.Path.LastIndexOf('/')] : "";
            if (dir != Folder) continue;
            var row = new Rect(list.X, fy, list.W - 8, 20);
            fy += 20;
            if (ui.Row(row, $"{Path.GetFileName(f.Path)}", f.Path == File, "file " + f.Path))
            {
                File = f.Path;
                if (k.Selection.Selected.Count > 0) Commands.Send("select none");
            }
            c.Text(row.Right - 70, row.Y + 2, f.Type ?? "", Theme.Dim);
        }
        ui.EndScroll(list, "files", fy - ftop);
    }

    void Console(Rect area)
    {
        var c = ui.Canvas;
        var (barRow, lines) = area.TakeBottom(Theme.Row);
        lines = lines.TakeBottom(lines.H - Theme.Gap).bottom;
        if (ui.TextField(barRow, "command bar", bar, out var line))
        {
            bar = "";
            if (line.Trim().Length > 0)
            {
                Log.Info("> " + line.Trim());
                Commands.Send(line.Trim(), Who.Bar);
                Log.Info(Commands.LastAnswer);
            }
        }
        (string level, string text)[] shown;
        lock (consoleGate)
        {
            shown = new (string, string)[consoleCount];
            for (int i = 0; i < consoleCount; i++) shown[i] = console[(consoleNext - consoleCount + i + console.Length) % console.Length];
        }
        // newest at the bottom
        float h = 18;
        int fit = (int)(lines.H / h);
        int from = Math.Max(0, shown.Length - fit);
        float y = lines.Bottom - (shown.Length - from) * h;
        for (int i = from; i < shown.Length; i++, y += h)
        {
            var (level, text) = shown[i];
            var color = level == "error" ? new Color(1, 0.45f, 0.45f, 1) : level == "warn" ? Theme.Warn : text.StartsWith("> ", StringComparison.Ordinal) ? Theme.Accent : Theme.Text;
            c.Text(lines.X + 4, y, Lines.Short(text.Replace('\n', ' '), (int)(lines.W / 7)), color);
        }
    }

    string Ref(ObjectId id) => Lines.Ref(k.Scene, id);

    public void Dispose() => Log.Written -= listen;
}
