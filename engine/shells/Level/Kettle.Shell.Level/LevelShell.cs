using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Kettle.Render;
using Kettle.Shells;
using Kettle.UI;
using K = Kettle.Kernel.Kernel;

namespace Kettle.Shells.Level;

// the shell's own rectangle, not Unity's Kettle.Rect
using Rect = Kettle.UI.Rect;

/// <summary>The level shell: the scene seen from above on a snapped grid. Tools: select (and move by dragging),
/// place the chosen prefab, erase, play from here. A small inspector for the selection. Everything it changes goes
/// to the kernel as a command line; what it keeps is only how it looks (view, tool, prefab).</summary>
public sealed partial class LevelShell : IShell
{
    public string Name => "level";
    public enum Tool { Select, Place, Erase, PlayHere }

    readonly K k;
    public CommandSender Commands { get; }
    readonly Widgets ui = new();

    // view state only
    public Vector2 Center;               // world X, Z at the middle of the view
    public float PixelsPerMeter = 28;
    public float Grid = 1;
    public Tool Current = Tool.Select;
    public string Prefab;                // file path of the prefab the place tool puts down
    Rect view;
    ObjectId dragging;
    Vector3 dragFrom;
    Vector2 pressedAt;
    bool locked;                         // a soft lock taken for this drag (in a shared session)
    public int RightTab;                 // inspector, changes, history
    static readonly string[] RightTabs = { "Inspector", "Changes", "History" };
    readonly HistoryPanel history;
    readonly ChangesPanel changes;

    static readonly string[] ToolNames = { "Select", "Place", "Erase", "Play here" };

    public LevelShell(K kernel)
    {
        k = kernel;
        Commands = new CommandSender(kernel);
        history = new HistoryPanel(kernel, Commands);
        changes = new ChangesPanel(kernel, Commands);
        Prefab = Prefabs().FirstOrDefault();
    }

    public Rect? Find(string label) => ui.Find(label);

    // ---- the frame ----

    public void Frame(in ShellInput input, UiCanvas c, SceneRenderer renderer)
    {
        c.Begin(renderer?.Width ?? c.PixelWidth, renderer?.Height ?? c.PixelHeight);
        ui.Begin(c, input);
        var all = new Rect(0, 0, c.Width, c.Height);
        var (top, rest) = all.TakeTop(40);
        var (status, middle) = (new Rect(rest.X, rest.Bottom - 26, rest.W, 26), new Rect(rest.X, rest.Y, rest.W, rest.H - 26));
        var (left, centre) = middle.TakeLeft(190);
        var (right, viewRect) = centre.TakeRight(300);
        view = viewRect;

        // view first (under the panels): zoom and pan are view state, never commands
        if (input.Wheel != 0 && view.Contains(input.Pointer))
            PixelsPerMeter = Math.Clamp(PixelsPerMeter * MathF.Pow(1.15f, input.Wheel), 6, 160);
        if (input.PanHeld) Center += new Vector2(-input.PanDelta.X, input.PanDelta.Y) / PixelsPerMeter;
        if (renderer != null) SetView(renderer, c);
        DrawGrid(c, input);

        TopBar(top);
        Palette(left);
        RightPanel(right);
        StatusBar(status, input);

        if (!ui.PointerOverUi) ViewInput(input);
        ui.End();
    }

    void SetView(SceneRenderer r, UiCanvas c)
    {
        var eye = new Vector3(Center.X, 60, Center.Y);
        var v = Matrix4x4.CreateLookAtLeftHanded(eye, new Vector3(Center.X, 0, Center.Y), Vector3.UnitZ);
        var vc = view.Center;
        // in points, as the canvas lays out (the picture fills the window whatever the UI scale)
        float l = -vc.X / PixelsPerMeter, rgt = (c.Width - vc.X) / PixelsPerMeter;
        float t = vc.Y / PixelsPerMeter, b = -(c.Height - vc.Y) / PixelsPerMeter;
        var p = Matrix4x4.CreateOrthographicOffCenterLeftHanded(l, rgt, b, t, 0.1f, 200);
        r.SetView(v, p, eye);
    }

    public Vector3? WorldAt(Vector2 s)
    {
        var vc = view.Center;
        return new Vector3(Center.X + (s.X - vc.X) / PixelsPerMeter, 0, Center.Y - (s.Y - vc.Y) / PixelsPerMeter);
    }

    public Vector2? ScreenOf(Vector3 w)
    {
        var vc = view.Center;
        return new Vector2(vc.X + (w.X - Center.X) * PixelsPerMeter, vc.Y - (w.Z - Center.Y) * PixelsPerMeter);
    }

    Vector3 Snap(Vector3 w) => new(MathF.Floor(w.X / Grid) * Grid + Grid / 2, 0, MathF.Floor(w.Z / Grid) * Grid + Grid / 2);

    // ---- the grid and what is on it ----

    void DrawGrid(UiCanvas c, in ShellInput input)
    {
        c.Clip(view);
        var a = WorldAt(new Vector2(view.X, view.Bottom)).Value;
        var b = WorldAt(new Vector2(view.Right, view.Y)).Value;
        float step = Grid;
        while (step * PixelsPerMeter < 8) step *= 2;
        for (float x = MathF.Floor(a.X / step) * step; x <= b.X; x += step)
        {
            float sx = ScreenOf(new Vector3(x, 0, 0)).Value.X;
            bool axis = MathF.Abs(x) < step / 2;
            c.Line(new(sx, view.Y), new(sx, view.Bottom), axis ? new Color(1, 0.4f, 0.4f, 0.55f) : new Color(1, 1, 1, Major(x, step) ? 0.22f : 0.1f));
        }
        for (float z = MathF.Floor(a.Z / step) * step; z <= b.Z; z += step)
        {
            float sy = ScreenOf(new Vector3(0, 0, z)).Value.Y;
            bool axis = MathF.Abs(z) < step / 2;
            c.Line(new(view.X, sy), new(view.Right, sy), axis ? new Color(0.4f, 0.6f, 1, 0.55f) : new Color(1, 1, 1, Major(z, step) ? 0.22f : 0.1f));
        }

        var scene = k.ActiveScene == null ? null : k.Scene;
        if (scene != null)
            foreach (var (id, pos, _) in Pickable(scene))
            {
                bool selected = k.Selection.Selected.Contains(id);
                var s = ScreenOf(pos).Value;
                float half = MathF.Max(5, PixelsPerMeter * 0.45f);
                var r = new Rect(s.X - half, s.Y - half, half * 2, half * 2);
                string lockedBy = Lines.LockedBy(k, id);
                c.Outline(r, lockedBy != null ? Theme.Warn : selected ? Theme.Accent : new Color(1, 1, 1, 0.28f), selected || lockedBy != null ? 2 : 1);
                if (lockedBy != null) c.Text(r.X, r.Y - 18, $"{scene.Get(id).Name}: {lockedBy}", Theme.Warn);
                else if (selected) c.Text(r.X, r.Bottom + 2, scene.Get(id).Name, Theme.Text);
            }

        if (view.Contains(input.Pointer) && !ui.PointerOverUi)
        {
            var cell = Snap(WorldAt(input.Pointer).Value);
            var s = ScreenOf(cell).Value;
            float h = Grid * PixelsPerMeter / 2;
            c.Fill(new Rect(s.X - h, s.Y - h, 2 * h, 2 * h), new Color(Theme.Accent.r, Theme.Accent.g, Theme.Accent.b, 0.18f));
            if (Current == Tool.Place && Prefab != null) c.Text(s.X + h + 4, s.Y - 8, PrefabName(Prefab), Theme.Text);
        }
        c.NoClip();
    }

    static bool Major(float v, float step) => MathF.Abs(MathF.IEEERemainder(v, step * 5)) < step / 2;

    /// <summary>Objects the grid shows and picks: roots and their children (a prefab's parts are picked with it),
    /// leaving out the camera's helpers and anything wider than 4 m (grounds).</summary>
    static IEnumerable<(ObjectId id, Vector3 pos, int depth)> Pickable(SceneData scene)
    {
        foreach (var root in scene.Roots)
        {
            var o = scene.Get(root);
            if (Small(o)) yield return (root, SavedWorld(scene, root), 0);
            foreach (var child in o.Children)
                if (Small(scene.Get(child))) yield return (child, SavedWorld(scene, child), 1);
        }
    }

    static bool Small(ObjectData o)
    {
        var t = o.Components.FirstOrDefault(c => c.Type == "Transform");
        if (t?.Get("localScale") is { } v && v.TryVector3(out var s) && (s.X > 4 || s.Z > 4)) return false;
        return !o.Components.Any(c => c.Type is "Light" && c.Get("kind")?.ToJson() == "\"directional\"");
    }

    /// <summary>An object's saved position in the world (its Transform and its parents').</summary>
    public static Vector3 SavedWorld(SceneData scene, ObjectId id)
    {
        var m = Matrix4x4.Identity;
        for (var o = scene.Get(id); o != null; o = o.Parent.IsNone ? null : scene.Get(o.Parent)) m *= Local(o);
        return m.Translation;
    }

    static Matrix4x4 Local(ObjectData o)
    {
        var t = o.Components.FirstOrDefault(c => c.Type == "Transform");
        Vector3 p = Vector3.Zero, r = Vector3.Zero, s = Vector3.One;
        t?.Get("localPosition")?.TryVector3(out p);
        t?.Get("localRotation")?.TryVector3(out r);
        if (t?.Get("localScale") is { } sv) sv.TryVector3(out s);
        return Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(Euler.ToQuaternion(r)) * Matrix4x4.CreateTranslation(p);
    }

    ObjectId PickAt(Vector3 w)
    {
        if (k.ActiveScene == null) return ObjectId.None;
        var best = ObjectId.None;
        float bestD = Math.Max(0.75f, Grid * 0.75f);
        int bestDepth = -1;
        foreach (var (id, pos, depth) in Pickable(k.Scene))
        {
            float d = new Vector2(pos.X - w.X, pos.Z - w.Z).Length();
            if (d < bestD - 0.05f || (d < bestD + 0.05f && depth > bestDepth)) { best = id; bestD = d; bestDepth = depth; }
        }
        return best;
    }

    // ---- clicks in the view ----

    void ViewInput(in ShellInput input)
    {
        if (!view.Contains(input.Pointer)) { if (input.Released) dragging = ObjectId.None; return; }
        var w = WorldAt(input.Pointer).Value;
        var cell = Snap(w);
        switch (Current)
        {
            case Tool.Select:
                if (input.Pressed)
                {
                    var hit = PickAt(w);
                    if (hit.IsNone) { if (k.Selection.Selected.Count > 0) Commands.Send("select none"); }
                    else if (!k.Selection.Selected.Contains(hit) || k.Selection.Selected.Count != 1) Commands.Send("select " + Ref(hit));
                    // someone else holding it in a shared session: it can be selected, not dragged
                    if (!input.Released && !hit.IsNone && Lines.LockedBy(k, hit) is { } by) Commands.LastRefusal($"{k.Scene.Get(hit).Name} is locked by {by}");
                    else if (!input.Released) { dragging = hit; dragFrom = cell; pressedAt = input.Pointer; }
                }
                // a real drag takes a soft lock (others' edits to it are refused until it's let go)
                if (input.Held && !dragging.IsNone && !locked && Vector2.Distance(input.Pointer, pressedAt) > 4 && k.Session != null)
                    locked = Commands.Send("lock " + Ref(dragging));
                if (input.Released && !dragging.IsNone)
                {
                    if (Vector3.Distance(cell, dragFrom) > 1e-3f && k.Scene.Contains(dragging)) Move(dragging, cell - dragFrom);
                    if (locked && k.Scene.Contains(dragging)) Commands.Send("unlock " + Ref(dragging));
                    locked = false;
                    dragging = ObjectId.None;
                }
                break;
            case Tool.Place:
                if (input.Pressed && Prefab != null)
                    Commands.Send($"place {Quote(Prefab)}{(World() is { } wd ? " in " + Ref(wd) : "")} at {V(cell)}");
                break;
            case Tool.Erase:
                if (input.Pressed && PickAt(w) is var e && !e.IsNone) Commands.Send("delete " + Ref(e));
                break;
            case Tool.PlayHere:
                if (input.Pressed) Commands.Send($"play from {V(new Vector3(cell.X, PlayerHeight(), cell.Z))}");
                break;
        }
    }

    float PlayerHeight()
    {
        string path = k.Project?.Player ?? "Player";
        var o = k.ActiveScene == null ? null : k.Scene.Objects.FirstOrDefault(x => k.Scene.PathOf(x.Id) == path);
        return o == null ? 0 : SavedWorld(k.Scene, o.Id).Y;
    }

    /// <summary>Moves an object by a world offset (its saved localPosition, through a command).</summary>
    void Move(ObjectId id, Vector3 by)
    {
        var o = k.Scene.Get(id);
        var t = o.Components.FirstOrDefault(c => c.Type == "Transform");
        Vector3 p = Vector3.Zero;
        t?.Get("localPosition")?.TryVector3(out p);
        Commands.Send($"set {Ref(id)}.Transform.localPosition {V(p + by)}");
    }

    void Turn(ObjectId id, float degrees)
    {
        var t = k.Scene.Get(id).Components.FirstOrDefault(c => c.Type == "Transform");
        Vector3 r = Vector3.Zero;
        t?.Get("localRotation")?.TryVector3(out r);
        float y = (r.Y + degrees) % 360;
        if (y < 0) y += 360;
        Commands.Send($"set {Ref(id)}.Transform.localRotation {V(new Vector3(r.X, y, r.Z))}");
    }

    ObjectId? World()
    {
        if (k.ActiveScene == null) return null;
        foreach (var r in k.Scene.Roots) if (k.Scene.Get(r).Name == "World") return r;
        return null;
    }

    // ---- panels ----

    void TopBar(Rect r)
    {
        ui.Panel(r);
        var c = ui.Canvas;
        c.Text(r.X + 12, r.Y + 9, k.Project?.Name ?? "Kettle", Theme.Text, TextSize.Large);
        c.Text(r.X + 120, r.Y + 13, "level", Theme.Dim);
        var live = k.Live;
        bool paused = live?.Runtime.Paused ?? true;
        var row = new Rect(r.X + 190, r.Y + 7, 470, 26);
        string[] labels = { paused ? "Resume" : "Pause", "Restart", "Undo", "Redo", "Save" };
        switch (ui.Buttons(row, labels))
        {
            case 0: Commands.Send(paused ? "resume" : "pause"); break;
            case 1: Commands.Send("restart scene"); break;
            case 2: Commands.Send("undo"); break;
            case 3: Commands.Send("redo"); break;
            case 4: Commands.Send("save"); break;
        }
    }

    void Palette(Rect r)
    {
        ui.Panel(r);
        var area = r.Inset(Theme.Pad);
        ui.Heading(ref area, "Tools");
        for (int i = 0; i < ToolNames.Length; i++)
        {
            var (row, rest) = area.TakeTop(Theme.Row);
            if (ui.Button(row, ToolNames[i], (int)Current == i)) Current = (Tool)i;
            area = rest.TakeTop(Theme.Gap).rest;
        }
        area = area.TakeTop(Theme.Pad).rest;
        ui.Heading(ref area, "Prefabs");
        foreach (var p in Prefabs())
        {
            var (row, rest) = area.TakeTop(Theme.Row);
            if (ui.Button(row, PrefabName(p), Current == Tool.Place && p == Prefab)) { Prefab = p; Current = Tool.Place; }
            area = rest.TakeTop(Theme.Gap).rest;
        }
        area = area.TakeTop(Theme.Pad).rest;
        ui.Heading(ref area, "Grid");
        var (g, _) = area.TakeTop(Theme.Row);
        string[] sizes = { "0.5", "1", "2" };
        int picked = ui.Buttons(g, sizes, Grid == 0.5f ? 0 : Grid == 1 ? 1 : 2, "grid ");
        if (picked >= 0) Grid = picked == 0 ? 0.5f : picked == 1 ? 1 : 2;
    }

    void RightPanel(Rect r)
    {
        ui.Panel(r);
        var (tabs, body) = r.TakeTop(Theme.Row);
        ui.Canvas.Fill(tabs, new Color(0.09f, 0.1f, 0.115f, 1));
        RightTab = ui.Tabs(tabs, RightTabs, RightTab);
        switch (RightTab)
        {
            case 1: changes.Draw(ui, body.Inset(Theme.Pad)); break;
            case 2: history.Draw(ui, body.Inset(Theme.Pad)); break;
            default: Inspector(body); break;
        }
    }

    void Inspector(Rect r)
    {
        var c = ui.Canvas;
        var area = r.Inset(Theme.Pad);
        var sel = k.Selection.Selected;
        if (sel.Count == 0 || k.ActiveScene == null || !k.Scene.Contains(sel[0]))
        {
            c.Text(area.X, area.Y + 4, "Nothing selected", Theme.Dim);
            c.Text(area.X, area.Y + 24, "Click an object with Select.", Theme.Dim);
            return;
        }
        var id = sel[0];
        var o = k.Scene.Get(id);
        c.Text(area.X, area.Y, o.Name, Theme.Text, TextSize.Large);
        area = area.TakeTop(32).rest;
        c.Text(area.X, area.Y, k.Scene.PathOf(id), Theme.Dim);
        area = area.TakeTop(24).rest;

        var t = o.Components.FirstOrDefault(x => x.Type == "Transform");
        Vector3 p = Vector3.Zero, rot = Vector3.Zero;
        t?.Get("localPosition")?.TryVector3(out p);
        t?.Get("localRotation")?.TryVector3(out rot);
        Row(ref area, "x", p.X, "x -", "x +", d => Move(id, new Vector3(d * Grid, 0, 0)));
        Row(ref area, "z", p.Z, "z -", "z +", d => Move(id, new Vector3(0, 0, d * Grid)));
        Row(ref area, "turn", rot.Y, "turn -", "turn +", d => Turn(id, d * 90));
        area = area.TakeTop(Theme.Pad).rest;

        ui.Heading(ref area, "Components");
        foreach (var comp in o.Components)
        {
            if (area.H < 40) break;
            c.Text(area.X, area.Y, comp.Name != null ? $"{comp.Type} \"{comp.Name}\"" : comp.Type, Theme.Text);
            area = area.TakeTop(20).rest;
            foreach (var f in comp.Fields)
            {
                if (area.H < 40) break;
                string v = f.Value.ToJson();
                if (v.Length > 22) v = v[..19] + "...";
                c.Text(area.X + 10, area.Y, f.Key, Theme.Dim);
                c.Text(area.X + 110, area.Y, v, Theme.Text);
                area = area.TakeTop(18).rest;
            }
        }
        var (del, _) = new Rect(r.X + Theme.Pad, r.Bottom - Theme.Pad - Theme.Row, r.W - 2 * Theme.Pad, Theme.Row).TakeTop(Theme.Row);
        if (ui.Button(del, "Delete")) Commands.Send("delete " + Ref(id));
    }

    void Row(ref Rect area, string name, float value, string minus, string plus, Action<float> nudge)
    {
        var (row, rest) = area.TakeTop(Theme.Row);
        area = rest.TakeTop(Theme.Gap).rest;
        var c = ui.Canvas;
        c.Text(row.X, row.Y + 5, name, Theme.Dim);
        c.Text(row.X + 50, row.Y + 5, value.ToString("0.##", CultureInfo.InvariantCulture), Theme.Text);
        if (ui.Button(new Rect(row.Right - 64, row.Y, 30, row.H), "-", id: minus)) nudge(-1);
        if (ui.Button(new Rect(row.Right - 30, row.Y, 30, row.H), "+", id: plus)) nudge(1);
    }

    void StatusBar(Rect r, in ShellInput input)
    {
        ui.Panel(r);
        var c = ui.Canvas;
        float x = r.X + 10;
        long frame = k.Live?.Runtime.Frame ?? k.Frame;
        x += c.Text(x, r.Y + 5, "frame " + frame.ToString(CultureInfo.InvariantCulture), Theme.Dim) + 16;
        if (view.Contains(input.Pointer))
        {
            var cell = Snap(WorldAt(input.Pointer).Value);
            x += c.Text(x, r.Y + 5, $"cell ({cell.X.ToString("0.##", CultureInfo.InvariantCulture)}, {cell.Z.ToString("0.##", CultureInfo.InvariantCulture)})", Theme.Dim) + 16;
        }
        if (Commands.LastAnswer.Length > 0)
            c.Text(x, r.Y + 5, Commands.LastAnswer.Length > 90 ? Commands.LastAnswer[..90] : Commands.LastAnswer, Commands.LastOk ? Theme.Good : Theme.Warn);
    }

    // ---- helpers ----

    IEnumerable<string> Prefabs()
        => k.Workspace.Files.All.Where(e => e.Type == "prefab").Select(e => e.Path).OrderBy(p => p, StringComparer.Ordinal);

    static string PrefabName(string path)
    {
        string n = Path.GetFileName(path);
        n = n.EndsWith(".prefab.json", StringComparison.OrdinalIgnoreCase) ? n[..^".prefab.json".Length] : n;
        return n.Length == 0 ? path : char.ToUpperInvariant(n[0]) + n[1..];
    }

    string Ref(ObjectId id)
    {
        string path = k.Scene.PathOf(id);
        return SimplePath().IsMatch(path) ? path : "#" + id;
    }

    static string Quote(string s) => SimplePath().IsMatch(s.Replace(".", "")) ? s : "\"" + s + "\"";

    static string V(Vector3 v) => $"({N(v.X)}, {N(v.Y)}, {N(v.Z)})";
    static string N(float f) => (MathF.Abs(f) < 1e-5f ? 0 : f).ToString("0.###", CultureInfo.InvariantCulture);

    [GeneratedRegex("^[A-Za-z0-9_/]+$")]
    private static partial Regex SimplePath();

    public void Dispose() { }
}
