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

/// <summary>The level shell: the scene on a snapped ground grid, in a perspective scene view with Unity's controls
/// (<see cref="SceneCamera"/>), or straight down (the view's Top-down switch). Tools: select (and move by dragging),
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
    /// <summary>The view's camera: perspective with Unity's controls, or top-down.</summary>
    public SceneCamera Camera { get; } = new() { Yaw = 0, Pitch = 55, Distance = 26 };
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
    /// <summary>The History panel (checks read its rows).</summary>
    public HistoryPanel History => history;
    readonly ChangesPanel changes;
    // focus mode: the right panel slides in on a selection (or pinned from the pill)
    public PanelMode Panels { get; set; }
    readonly FocusChrome chrome;
    Slide rightSlide;
    public bool PinRight;
    public Toasts Toasts => chrome.Toasts;
    static readonly string[] PillButtonsPlay = { "Pause", "Restart", "Undo", "Redo", "Save" };
    static readonly string[] PillButtonsPaused = { "Resume", "Restart", "Undo", "Redo", "Save" };
    static readonly string[] PillSwitches = { "Panel" };

    static readonly string[] ToolNames = { "Select", "Place", "Erase", "Play here" };

    public LevelShell(K kernel)
    {
        k = kernel;
        Commands = new CommandSender(kernel);
        history = new HistoryPanel(kernel, Commands);
        changes = new ChangesPanel(kernel, Commands);
        chrome = new FocusChrome(kernel, Commands);
        Prefab = Prefabs().FirstOrDefault();
    }

    public Rect? Find(string label) => ui.Find(label);
    public Rect ViewRect => view;

    /// <summary>A panel's tab row and the body below it: across the top (Dark), or inset in the rounded panel (Frost).</summary>
    (Rect tabs, Rect body) TabRow(Rect r)
    {
        if (Theme.Margin <= 0)
        {
            var (t, rest) = r.TakeTop(Theme.Row);
            ui.Canvas.Fill(t, Theme.TabStrip);
            return (t, rest);
        }
        float p = Theme.Pad * 0.6f;
        return (new Rect(r.X + p, r.Y + p, Math.Max(0, r.W - 2 * p), Theme.Row), r.Below(Theme.Row + p, 0));
    }

    // ---- the frame ----

    public void Frame(in ShellInput input, UiCanvas c, SceneRenderer renderer)
    {
        c.Begin(renderer?.Width ?? c.PixelWidth, renderer?.Height ?? c.PixelHeight);
        ui.Begin(c, input);
        if (Panels == PanelMode.Focus) { FocusFrame(input, c, renderer); ui.End(); return; }
        // docked edge to edge (Dark), or floating with the theme's margin round and between them (Frost)
        float m = Theme.Margin;
        var all = new Rect(0, 0, c.Width, c.Height).Inset(m);
        var top = all.TakeTop(40).top;
        var rest = all.Below(40, m);
        var status = rest.TakeBottom(26).bottom;
        var middle = new Rect(rest.X, rest.Y, rest.W, Math.Max(0, rest.H - 26 - m));
        var left = middle.TakeLeft(190).left;
        var centre = new Rect(middle.X + 190 + m, middle.Y, Math.Max(0, middle.W - 190 - m), middle.H);
        var right = centre.TakeRight(300).right;
        view = new Rect(centre.X, centre.Y, Math.Max(0, centre.W - 300 - m), centre.H);

        // the camera first (under the panels): view state, never commands
        if (!ui.Typing && input.Tapped(ViewKeys.F) && k.ActiveScene != null) Camera.FrameObjects(k.Scene, k.Selection.Selected);
        bool cameraBusy = Camera.Update(input, view, c.Width, c.Height, false, ui.Typing);
        if (renderer != null) renderer.SetView(Camera.View, Camera.Projection, Camera.Eye);
        DrawGrid(c, input, cameraBusy);

        TopBar(top);
        Palette(left);
        RightPanel(right);
        StatusBar(status, input);
        ViewToggle();

        if (!ui.PointerOverUi && !cameraBusy && !input.Is(ViewKeys.Alt)) ViewInput(input);
        else if (input.Released) dragging = ObjectId.None;
        AltPick(input);
        ui.End();
    }

    /// <summary>Only what's needed: the world, the top pill and the tool rail; the inspector slides in on a selection
    /// (or when pinned from the pill); prefabs show only while the Place tool is in use; changes come as toasts.</summary>
    void FocusFrame(in ShellInput input, UiCanvas c, SceneRenderer renderer)
    {
        float m = FocusChrome.Margin, below = m + FocusChrome.PillHeight + m;
        view = new Rect(0, 0, c.Width, c.Height);
        bool selected = k.ActiveScene != null && k.Selection.Selected.Count > 0 && k.Scene.Contains(k.Selection.Selected[0]);
        rightSlide.Target = selected || PinRight;
        rightSlide.Step(input.Dt);

        if (!ui.Typing && input.Tapped(ViewKeys.F) && k.ActiveScene != null) Camera.FrameObjects(k.Scene, k.Selection.Selected);
        if (!ui.Typing && input.Key(ShellKeys.Escape) && k.Selection.Selected.Count > 0) Commands.Send("select none");
        bool cameraBusy = Camera.Update(input, view, c.Width, c.Height, false, ui.Typing);
        if (renderer != null) renderer.SetView(Camera.View, Camera.Projection, Camera.Eye);
        DrawGrid(c, input, cameraBusy);

        var labels = (k.Live?.Runtime.Paused ?? true) ? PillButtonsPaused : PillButtonsPlay;
        switch (chrome.Pill(ui, c.Width, "level", labels, PillSwitches, PinRight ? 1 : 0, out _))
        {
            case 0: Commands.Send(labels == PillButtonsPaused ? "resume" : "pause"); break;
            case 1: Commands.Send("restart scene"); break;
            case 2: Commands.Send("undo"); break;
            case 3: Commands.Send("redo"); break;
            case 4: Commands.Send("save"); break;
            case 5: PinRight = !PinRight; if (!PinRight) RightTab = 0; break;
        }
        const float railW = 132;
        Palette(new Rect(m, below, railW, MathF.Min(RailHeight(), c.Height - below - m)), Current == Tool.Place);
        if (rightSlide.Visible)
        {
            const float w = 300;
            float x = c.Width - m - w + (1 - rightSlide.Eased) * (w + m + 24);
            RightPanel(new Rect(x, below, w, Math.Max(0, c.Height - below - m)));
        }
        var toggle = new Rect(c.Width - m - 104, m + 8, 104, 24);
        Theme.DrawControl(c, toggle, Theme.Panel);
        if (ui.Button(toggle, Camera.TopDown ? "Perspective" : "Top-down", id: "view mode")) Camera.TopDown = !Camera.TopDown;
        chrome.DrawToasts(ui, input.Dt, c.Width, c.Height);

        if (!ui.PointerOverUi && !cameraBusy && !input.Is(ViewKeys.Alt)) ViewInput(input);
        else if (input.Released) dragging = ObjectId.None;
        AltPick(input);
    }

    /// <summary>The tool rail's height: tools, prefabs while placing, the grid.</summary>
    float RailHeight()
    {
        int prefabCount = Current == Tool.Place ? Prefabs().Count : 0;
        int sections = prefabCount > 0 ? 3 : 2;
        int rows = ToolNames.Length + prefabCount;
        return 2 * Theme.Pad + sections * Theme.Row + rows * (Theme.Row + Theme.Gap) + (sections - 1) * Theme.Pad + Theme.Row;
    }

    void ViewToggle()
    {
        var r = new Rect(view.Right - 112, view.Y + 8, 104, 24);
        // it sits on the world, so it gets the panels' glass under it (legible over sky or grass)
        if (Theme.Margin > 0) Theme.DrawControl(ui.Canvas, r, Theme.Panel);
        if (ui.Button(r, Camera.TopDown ? "Perspective" : "Top-down", id: "view mode")) Camera.TopDown = !Camera.TopDown;
    }

    public Vector3? WorldAt(Vector2 s) => Camera.Ground(s);
    public Vector2? ScreenOf(Vector3 w) => Camera.ScreenOf(w);

    Vector3 Snap(Vector3 w) => new(MathF.Floor(w.X / Grid) * Grid + Grid / 2, 0, MathF.Floor(w.Z / Grid) * Grid + Grid / 2);

    // ---- the grid and what is on it ----

    void DrawGrid(UiCanvas c, in ShellInput input, bool cameraBusy)
    {
        c.Clip(view);
        GroundGrid.Draw(c, Camera, view, Grid);

        var scene = k.ActiveScene == null ? null : k.Scene;
        if (scene != null)
            foreach (var (id, pos, depth) in Pickable(scene))
            {
                bool selected = k.Selection.Selected.Contains(id);
                if (depth > 1 && !selected) continue;   // a marker per unit, not per part
                string lockedBy = Lines.LockedBy(k, id);
                var color = lockedBy != null ? Theme.Warn : selected ? Theme.Accent : Theme.Marker;
                if (!Square(c, pos with { Y = 0 }, 0.45f, color, selected || lockedBy != null ? 2 : 1, out var box)) continue;
                if (lockedBy != null) c.Text(box.X, box.Y - 18, $"{scene.Get(id).Name}: {lockedBy}", Theme.Warn);
                else if (selected) c.Text(box.X, box.Bottom + 2, scene.Get(id).Name, Theme.Text);
            }

        if (view.Contains(input.Pointer) && !ui.PointerOverUi && !cameraBusy && WorldAt(input.Pointer) is { } under)
        {
            var cell = Snap(under);
            float h = Grid / 2;
            if (ScreenOf(cell + new Vector3(-h, 0, -h)) is { } a && ScreenOf(cell + new Vector3(h, 0, -h)) is { } b
                && ScreenOf(cell + new Vector3(h, 0, h)) is { } d && ScreenOf(cell + new Vector3(-h, 0, h)) is { } e)
            {
                c.FillQuad(a, b, d, e, Theme.Accent with { a = 0.18f });
                if (Current == Tool.Place && Prefab != null) c.Text(MathF.Max(b.X, d.X) + 4, (b.Y + d.Y) / 2 - 8, PrefabName(Prefab), Theme.Text);
            }
        }
        c.NoClip();
    }

    /// <summary>A square of <paramref name="half"/> metres around a ground point, outlined as the camera sees it;
    /// <paramref name="box"/> is its screen bounds.</summary>
    bool Square(UiCanvas c, Vector3 at, float half, Color color, float thickness, out Rect box)
    {
        box = default;
        Span<Vector2> s = stackalloc Vector2[4];
        for (int i = 0; i < 4; i++)
        {
            var corner = at + new Vector3(i is 0 or 3 ? -half : half, 0, i < 2 ? -half : half);
            if (ScreenOf(corner) is not { } p) return false;
            s[i] = p;
        }
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        for (int i = 0; i < 4; i++)
        {
            c.Line(s[i], s[(i + 1) % 4], color, thickness);
            x0 = MathF.Min(x0, s[i].X); y0 = MathF.Min(y0, s[i].Y); x1 = MathF.Max(x1, s[i].X); y1 = MathF.Max(y1, s[i].Y);
        }
        box = new Rect(x0, y0, x1 - x0, y1 - y0);
        return true;
    }

    // what the grid shows and picks, worked out once per change to the scene (not per frame)
    readonly List<(ObjectId id, Vector3 pos, int depth)> pickable = new();
    int pickSeen = -1;
    object pickScene;

    readonly Dictionary<ObjectId, int> pickableAt = new();
    readonly List<ObjectId> pickMoved = new();
    readonly Stack<ObjectId> pickStack = new();

    List<(ObjectId id, Vector3 pos, int depth)> Pickable(SceneData scene)
    {
        var change = Lines.Changes(k, k.ActiveScene, ref pickSeen, pickMoved);
        if (ReferenceEquals(scene, pickScene))
        {
            if (change == SceneChange.Nothing) return pickable;
            // a move: only the moved objects and what they carry
            if (change == SceneChange.Moves && ReposeAll(scene)) return pickable;
        }
        pickScene = scene;
        pickable.Clear();
        pickableAt.Clear();
        foreach (var p in PickableNow(scene)) { pickableAt[p.id] = pickable.Count; pickable.Add(p); }
        return pickable;
    }

    /// <summary>Follows every moved object (a loop, not a lambda: a captured scene would cost a closure on every call).</summary>
    bool ReposeAll(SceneData scene)
    {
        foreach (var id in pickMoved) if (!Repose(scene, id)) return false;
        return true;
    }

    /// <summary>Follows a moved object and everything under it; false when the list must be made again.</summary>
    bool Repose(SceneData scene, ObjectId id)
    {
        if (!scene.Contains(id)) return false;
        pickStack.Clear();
        pickStack.Push(id);
        while (pickStack.Count > 0)
        {
            var o = scene.Get(pickStack.Pop());
            bool small = Small(o);
            if (pickableAt.TryGetValue(o.Id, out int i))
            {
                if (!small) return false;
                pickable[i] = (o.Id, SavedWorld(scene, o.Id), pickable[i].depth);
            }
            else if (small) return false;
            foreach (var child in o.Children) pickStack.Push(child);
        }
        return true;
    }

    /// <summary>Objects the grid picks, at any depth (a click selects the unit holding them: see <see cref="Picking"/>),
    /// leaving out the camera's helpers and anything wider than 4 m (grounds).</summary>
    static IEnumerable<(ObjectId id, Vector3 pos, int depth)> PickableNow(SceneData scene)
    {
        var stack = new Stack<(ObjectId id, int depth)>();
        for (int i = scene.Roots.Count - 1; i >= 0; i--) stack.Push((scene.Roots[i], 0));
        while (stack.Count > 0)
        {
            var (id, depth) = stack.Pop();
            var o = scene.Get(id);
            if (Small(o)) yield return (id, SavedWorld(scene, id), depth);
            for (int i = o.Children.Count - 1; i >= 0; i--) stack.Push((o.Children[i], depth + 1));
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

    // the inspector's component lines, written once per change to the selection or the scene, not per frame
    readonly List<(string text, string value)> componentLines = new();
    ObjectId linesFor;
    ObjectData linesObject;
    int linesSeen = -1;

    List<(string text, string value)> ComponentLines(ObjectId id, ObjectData o)
    {
        int seen = k.History.Timeline.Count;
        if (id == linesFor && seen == linesSeen && ReferenceEquals(o, linesObject)) return componentLines;
        linesFor = id; linesSeen = seen; linesObject = o;
        componentLines.Clear();
        foreach (var comp in o.Components)
        {
            componentLines.Add((comp.Name != null ? $"{comp.Type} \"{comp.Name}\"" : comp.Type, null));
            foreach (var f in comp.Fields) componentLines.Add((f.Key, Lines.Short(Lines.Plain(f.Value), 22)));
        }
        return componentLines;
    }

    ObjectId stepHit = ObjectId.None;
    Vector2 altFrom = new(-1, -1);

    /// <summary>A click (no drag) on what holds the selection: one level deeper toward what was hit.</summary>
    void StepDeeper(Vector2 pointer)
    {
        var hit = stepHit;
        stepHit = ObjectId.None;
        if (hit.IsNone || !k.Scene.Contains(hit) || Vector2.Distance(pointer, pressedAt) > 4) return;
        var next = Picking.Choose(OpenScene, hit, k.Selection.Selected);
        if (!next.IsNone && (k.Selection.Selected.Count != 1 || k.Selection.Selected[0] != next)) Commands.Send("select " + Ref(next));
    }

    /// <summary>Alt-click (press and let go without moving): the deepest object under the pointer, directly.</summary>
    void AltPick(in ShellInput input)
    {
        if (!input.Is(ViewKeys.Alt) || Current != Tool.Select) return;
        if (input.Pressed) altFrom = input.Pointer;
        if (!input.Released || Vector2.Distance(altFrom, input.Pointer) > 4 || !view.Contains(input.Pointer) || ui.PointerOverUi) return;
        if (WorldAt(input.Pointer) is not { } w || PickAt(w) is not { IsNone: false } hit) return;
        if (k.Selection.Selected.Count != 1 || k.Selection.Selected[0] != hit) Commands.Send("select " + Ref(hit));
    }

    /// <summary>The open scene's data, or null with none open.</summary>
    SceneData OpenScene => k.ActiveScene == null ? null : k.Scene;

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
        if (!view.Contains(input.Pointer) || WorldAt(input.Pointer) is not { } w) { if (input.Released) dragging = ObjectId.None; return; }
        var cell = Snap(w);
        switch (Current)
        {
            case Tool.Select:
                if (input.Pressed)
                {
                    var hit = PickAt(w);
                    var sel = k.Selection.Selected;
                    pressedAt = input.Pointer; dragFrom = cell;
                    // pressing on what holds the selection keeps it (to drag it); a click without a drag steps deeper
                    bool holds = sel.Count == 1 && Picking.Holds(OpenScene, sel[0], hit);
                    var target = holds ? sel[0] : Picking.Choose(OpenScene, hit, sel);
                    stepHit = holds ? hit : ObjectId.None;
                    if (target.IsNone) { if (sel.Count > 0) Commands.Send("select none"); }
                    else if (!holds) Commands.Send("select " + Ref(target));
                    if (input.Released) StepDeeper(input.Pointer);
                    // someone else holding it in a shared session: it can be selected, not dragged
                    else if (!target.IsNone && Lines.LockedBy(k, target) is { } by) Commands.LastRefusal($"{k.Scene.Get(target).Name} is locked by {by}");
                    else dragging = target;
                }
                // a real drag takes a soft lock (others' edits to it are refused until it's let go)
                if (input.Held && !dragging.IsNone && !locked && Vector2.Distance(input.Pointer, pressedAt) > 4 && k.Session != null)
                    locked = Commands.Send("lock " + Ref(dragging));
                if (input.Released && !input.Pressed && !stepHit.IsNone && Vector3.Distance(cell, dragFrom) <= 1e-3f) StepDeeper(input.Pointer);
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
                if (input.Pressed && Picking.Unit(OpenScene, PickAt(w)) is var e && !e.IsNone) Commands.Send("delete " + Ref(e));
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
        float tx = r.X + 12 + Theme.Current.Radius / 2;
        tx += c.Text(tx, ui.TextY(r, TextSize.Large), Lines.Short(k.Project?.Name ?? "Kettle", 12), Theme.Text, TextSize.Large) + 10;
        c.Text(tx, ui.TextY(r), "level", Theme.Dim);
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

    void Palette(Rect r, bool showPrefabs = true)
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
        if (showPrefabs)
        {
            area = area.TakeTop(Theme.Pad).rest;
            ui.Heading(ref area, "Prefabs");
            foreach (var p in Prefabs())
            {
                var (row, rest) = area.TakeTop(Theme.Row);
                if (ui.Button(row, PrefabName(p), Current == Tool.Place && p == Prefab)) { Prefab = p; Current = Tool.Place; }
                // its picture at the button's left (once the editor has made it)
                ui.Canvas.Picture(new Rect(row.X + 3, row.Y + 3, row.H - 6, row.H - 6), p, Color.white);
                area = rest.TakeTop(Theme.Gap).rest;
            }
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
        var (tabs, body) = TabRow(r);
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
        foreach (var (text, value) in ComponentLines(id, o))
        {
            if (area.H < 40) break;
            if (value == null) { c.Text(area.X, area.Y, text, Theme.Text); area = area.TakeTop(20).rest; continue; }
            c.Text(area.X + 10, area.Y, text, Theme.Dim);
            c.Text(area.X + 110, area.Y, value, Theme.Text);
            area = area.TakeTop(18).rest;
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
        float x = r.X + 10 + Theme.Current.Radius / 2, ty = ui.TextY(r);
        long frame = k.Live?.Runtime.Frame ?? k.Frame;
        x += c.Text(x, ty, "frame " + frame.ToString(CultureInfo.InvariantCulture), Theme.Dim) + 16;
        if (view.Contains(input.Pointer) && WorldAt(input.Pointer) is { } under)
        {
            var cell = Snap(under);
            x += c.Text(x, ty, $"cell ({cell.X.ToString("0.##", CultureInfo.InvariantCulture)}, {cell.Z.ToString("0.##", CultureInfo.InvariantCulture)})", Theme.Dim) + 16;
        }
        if (Commands.LastAnswer.Length > 0)
            c.Text(x, ty, Commands.LastAnswer.Length > 90 ? Commands.LastAnswer[..90] : Commands.LastAnswer, Commands.LastOk ? Theme.Text : Theme.Warn);
    }

    // ---- helpers ----

    readonly List<string> prefabs = new();
    int prefabsSeen = -1, prefabsCount = -1;

    /// <summary>The project's prefabs by path, listed once per change.</summary>
    List<string> Prefabs()
    {
        int seen = k.History.Timeline.Count;
        int count = k.Workspace.Files.All is ICollection<Kettle.Kernel.FileIndex.Entry> all ? all.Count : -2;
        if (seen == prefabsSeen && count == prefabsCount && count >= 0) return prefabs;
        prefabsSeen = seen; prefabsCount = count;
        prefabs.Clear();
        prefabs.AddRange(k.Workspace.Files.All.Where(e => e.Type == "prefab").Select(e => e.Path).OrderBy(p => p, StringComparer.Ordinal));
        return prefabs;
    }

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

    public void Dispose() => chrome.Dispose();
}
