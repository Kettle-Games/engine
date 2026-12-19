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
    /// <summary>The History panel (checks read its rows).</summary>
    public HistoryPanel History => history;
    readonly ChangesPanel changesPanel;
    // focus mode: the hierarchy shows when asked for (the pill, or the pointer at the left edge), the inspector
    // slides in on a selection or a chosen file, the project window and console open from the pill
    public PanelMode Panels { get; set; }
    readonly FocusChrome chrome;
    Slide leftSlide, rightSlide, bottomSlide;
    public bool PinLeft, PinRight, PinBottom;
    Rect leftShown;
    public Toasts Toasts => chrome.Toasts;
    static readonly string[] TopButtonsPlay = { "Pause", "Step", "Restart", "From start", "Undo", "Redo", "Save" };
    static readonly string[] TopButtonsPaused = { "Resume", "Step", "Restart", "From start", "Undo", "Redo", "Save" };
    static readonly string[] PillButtonsPlay = { "Pause", "Step", "Restart", "Undo", "Redo", "Save" };
    static readonly string[] PillButtonsPaused = { "Resume", "Step", "Restart", "Undo", "Redo", "Save" };
    static readonly string[] PillSwitches = { "Hierarchy", "Project", "Inspector" };

    // view state only
    /// <summary>The scene view's camera (Unity's controls; see <see cref="SceneCamera"/>).</summary>
    public SceneCamera Camera { get; } = new();
    public Vector3 Pivot { get => Camera.Pivot; set => Camera.Pivot = value; }
    Rect view;
    float screenW = 1280, screenH = 720;
    public int BottomTab;
    static readonly string[] BottomTabs = { "Project", "Console", "Changes", "History" };
    readonly HashSet<ObjectId> collapsed = new();
    public string Folder = "", File;
    string bar = "", addType = "";

    // the gizmo: which handles, how strongly they show, and a drag on one
    public GizmoTool Tool = GizmoTool.Move;
    float fade;
    /// <summary>How strongly the handles show now (0..1): they fade in as the pointer nears the selection.</summary>
    public float HandleFade => fade;
    /// <summary>The handles' length in metres at the selection (the same 80 points on screen at any distance).</summary>
    public float HandleLength => GizmoLength;
    int dragAxis = -1;                 // 0 x, 1 y, 2 z; 3 the ground plane (move) or every axis (scale)
    GizmoTool dragTool;
    ObjectId dragging;
    Vector2 dragStart;
    Vector3 dragOrigin, dragDelta;     // move: where it started (world), how far it's gone
    Vector3 dragEuler, dragScaleFrom, dragScale = Vector3.One;   // rotate, scale: the saved values at the start, the factors
    float dragTurn, lastAngle, turnSense = 1;                    // rotate: radians turned on screen so far
    static readonly string[] ToolLabels = { "Move", "Rotate", "Scale" };
    static readonly string[] ToolIds = { "gizmo move", "gizmo rotate", "gizmo scale" };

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
        chrome = new FocusChrome(kernel, Commands);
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
        screenW = c.Width;    // points: the canvas's layout space, whatever the UI scale
        screenH = c.Height;
        ui.Begin(c, input);
        if (Panels == PanelMode.Focus) { FocusFrame(input, c, renderer); ui.End(); return; }
        // docked edge to edge (Dark), or floating with the theme's margin round and between them (Frost)
        float m = Theme.Margin;
        var all = new Rect(0, 0, screenW, screenH).Inset(m);
        var top = all.TakeTop(40).top;
        var rest = all.Below(40, m);
        var right = rest.TakeRight(310).right;
        var main = new Rect(rest.X, rest.Y, Math.Max(0, rest.W - 310 - m), rest.H);
        float bh = Math.Min(240, main.H * 0.4f);
        var bottom = main.TakeBottom(bh).bottom;
        var upper = new Rect(main.X, main.Y, main.W, Math.Max(0, main.H - bh - m));
        var left = upper.TakeLeft(230).left;
        view = new Rect(upper.X + 230 + m, upper.Y, Math.Max(0, upper.W - 230 - m), upper.H);

        // the camera (Unity's scene view controls): view state, never commands
        if (!ui.Typing && input.Tapped(ViewKeys.F) && k.ActiveScene != null) Camera.FrameObjects(k.Scene, k.Selection.Selected);
        bool cameraBusy = dragAxis < 0 && Camera.Update(input, view, screenW, screenH, false, ui.Typing);
        if (renderer != null) renderer.SetView(Camera.View, Camera.Projection, Camera.Eye);
        if (!ui.Typing) Shortcuts(input);
        ToolKeys(input);

        SceneOverlay(c, input);
        ToolButtons(new Rect(view.X + 8, view.Y + 8, 0, 24));
        TopBar(top);
        Hierarchy(left);
        Inspector(right);
        Bottom(bottom);
        ViewToggle();
        if ((!ui.PointerOverUi || dragAxis >= 0) && !cameraBusy && !input.Is(ViewKeys.Alt)) ViewInput(input);
        AltPick(input);
        ui.End();
    }

    /// <summary>Only what's needed: the world and the top pill at rest; the inspector slides in on a selection or a
    /// chosen file, the hierarchy when the pointer reaches the left edge (or pinned from the pill), the project window
    /// and console from the pill; changes come as toasts.</summary>
    void FocusFrame(in ShellInput input, UiCanvas c, SceneRenderer renderer)
    {
        float m = FocusChrome.Margin, below = m + FocusChrome.PillHeight + m;
        view = new Rect(0, 0, screenW, screenH);
        bool selected = !Selected().IsNone;
        var p = input.Pointer;
        bool atEdge = p.X >= 0 && p.X < 10 && p.Y > below && dragAxis < 0 && !input.RightHeld && !input.MiddleHeld;
        bool overLeft = leftSlide.Visible && leftShown.Contains(p);
        leftSlide.Target = PinLeft || atEdge || (overLeft && leftSlide.Target);
        rightSlide.Target = PinRight || selected || File != null;
        bottomSlide.Target = PinBottom;
        leftSlide.Step(input.Dt); rightSlide.Step(input.Dt); bottomSlide.Step(input.Dt);

        if (!ui.Typing && input.Tapped(ViewKeys.F) && k.ActiveScene != null) Camera.FrameObjects(k.Scene, k.Selection.Selected);
        if (!ui.Typing && input.Key(ShellKeys.Escape))
        {
            if (k.Selection.Selected.Count > 0) Commands.Send("select none");
            File = null;
        }
        bool cameraBusy = dragAxis < 0 && Camera.Update(input, view, screenW, screenH, false, ui.Typing);
        if (renderer != null) renderer.SetView(Camera.View, Camera.Projection, Camera.Eye);
        if (!ui.Typing) Shortcuts(input);
        ToolKeys(input);
        SceneOverlay(c, input);
        ToolButtons(new Rect(m, m + 8, 0, 24));

        var labels = (k.Live?.Runtime.Paused ?? true) ? PillButtonsPaused : PillButtonsPlay;
        int lit = (PinLeft ? 1 : 0) | (PinBottom ? 2 : 0) | (PinRight ? 4 : 0);
        switch (chrome.Pill(ui, screenW, "studio", labels, PillSwitches, lit, out _))
        {
            case 0: Commands.Send(labels == PillButtonsPaused ? "resume" : "pause"); break;
            case 1: Commands.Send("step"); break;
            case 2: Commands.Send("restart scene"); break;
            case 3: Commands.Send("undo"); break;
            case 4: Commands.Send("redo"); break;
            case 5: Commands.Send("save"); break;
            case 6: PinLeft = !PinLeft; if (!PinLeft) leftSlide.Target = false; break;
            case 7: PinBottom = !PinBottom; break;
            case 8: PinRight = !PinRight; break;
        }

        // the panels, each sliding in from its own edge
        const float lw = 230, rw = 310;
        float bh = MathF.Min(240, screenH * 0.35f);
        float rightIn = rightSlide.Eased * (rw + m), bottomIn = bottomSlide.Eased * (bh + m);
        if (bottomSlide.Visible)
            Bottom(new Rect(m, screenH - bottomIn, Math.Max(0, screenW - 2 * m - rightIn), bh));
        if (rightSlide.Visible)
            Inspector(new Rect(screenW - rightIn, below, rw, Math.Max(0, screenH - below - m)));
        if (leftSlide.Visible)
        {
            leftShown = new Rect(m - (1 - leftSlide.Eased) * (lw + m + 24), below, lw, Math.Max(0, screenH - below - m - bottomIn));
            Hierarchy(leftShown);
        }
        var toggle = new Rect(screenW - m - 104, m + 8, 104, 24);
        Theme.DrawControl(c, toggle, Theme.Panel);
        if (ui.Button(toggle, Camera.TopDown ? "Perspective" : "Top-down", id: "view mode")) Camera.TopDown = !Camera.TopDown;
        chrome.DrawToasts(ui, input.Dt, screenW, screenH - bottomIn);

        if ((!ui.PointerOverUi || dragAxis >= 0) && !cameraBusy && !input.Is(ViewKeys.Alt)) ViewInput(input);
        AltPick(input);
    }

    void Shortcuts(in ShellInput input)
    {
        if (input.Key(ShellKeys.Ctrl | ShellKeys.Z)) Commands.Send(input.Key(ShellKeys.Shift) ? "redo" : "undo");
        else if (input.Key(ShellKeys.Ctrl | ShellKeys.Y)) Commands.Send("redo");
        else if (input.Key(ShellKeys.Ctrl | ShellKeys.S)) Commands.Send("save");
        else if (input.Key(ShellKeys.Delete) && Selected() is { IsNone: false } id) Commands.Send("delete " + Ref(id));
    }

    // ---- the camera ----

    public Vector2? ScreenOf(Vector3 w) => Camera.ScreenOf(w);
    (Vector3 from, Vector3 dir) Ray(Vector2 s) => Camera.Ray(s);
    static Vector3? OnPlane((Vector3 from, Vector3 dir) ray, float height) => SceneCamera.OnPlane(ray, height);
    public Vector3? WorldAt(Vector2 screen) => Camera.Ground(screen);

    /// <summary>The view's corner switch between the perspective scene view and the straight-down one.</summary>
    void ViewToggle()
    {
        var r = new Rect(view.Right - 112, view.Y + 8, 104, 24);
        // it sits on the world, so it gets the panels' glass under it (legible over sky or grass)
        if (Theme.Margin > 0) Theme.DrawControl(ui.Canvas, r, Theme.Panel);
        if (ui.Button(r, Camera.TopDown ? "Perspective" : "Top-down", id: "view mode")) Camera.TopDown = !Camera.TopDown;
    }

    // ---- what the scene view shows over the picture ----

    ObjectId Selected()
    {
        var sel = k.Selection.Selected;
        return sel.Count > 0 && k.ActiveScene != null && k.Scene.Contains(sel[0]) ? sel[0] : ObjectId.None;
    }

    // ---- picking: every object's place and size, worked out once per change to the scene, not per frame ----

    (ObjectId id, Vector3 at, float radius, int depth)[] picks = Array.Empty<(ObjectId, Vector3, float, int)>();
    int pickCount, pickSeen = -1;
    object pickScene;
    readonly Dictionary<ObjectId, Matrix4x4> worlds = new();

    /// <summary>Objects the view picks: anything at most 6 m across (grounds and suns are picked in the hierarchy).</summary>
    readonly Dictionary<ObjectId, int> pickAt = new();
    readonly List<ObjectId> pickMoved = new();
    /// <summary>How often the view's pick list was made from the whole scene (checks see that selecting and moving
    /// don't remake it).</summary>
    public int PickRebuilds { get; private set; }
    readonly Stack<ObjectId> pickStack = new();

    void RefreshPicks()
    {
        var scene = k.ActiveScene == null ? null : k.Scene;
        var change = Lines.Changes(k, k.ActiveScene, ref pickSeen, pickMoved);
        if (ReferenceEquals(scene, pickScene))
        {
            if (change == SceneChange.Nothing) return;
            // a move (a drag's end): only the moved objects and what they carry, not the whole scene
            if (change == SceneChange.Moves && pickMoved.TrueForAll(id => Repose(scene, id))) return;
        }
        pickScene = scene; pickCount = 0;
        PickRebuilds++;
        pickAt.Clear();
        if (scene == null) return;
        worlds.Clear();
        foreach (var o in scene.DepthFirst())   // parents come before their children
        {
            var world = Placement.Local(o) * (o.Parent.IsNone || !worlds.TryGetValue(o.Parent, out var pw) ? Matrix4x4.Identity : pw);
            worlds[o.Id] = world;
            if (!Pickable(o, world, out float radius)) continue;
            int depth = 0;
            for (var p = o.Parent; !p.IsNone; p = scene.Get(p).Parent) depth++;
            if (pickCount == picks.Length) Array.Resize(ref picks, Math.Max(64, picks.Length * 2));
            pickAt[o.Id] = pickCount;
            picks[pickCount++] = (o.Id, world.Translation, radius, depth);
        }
        BoundChunks();
    }

    /// <summary>Whether the view picks an object (not a sun or a camera, at most 6 m across), and its pick radius.</summary>
    static bool Pickable(ObjectData o, in Matrix4x4 world, out float radius)
    {
        radius = 0;
        if (o.GetComponent("Light") is { } l && l.Get("kind")?.ToJson() == "\"directional\"") return false;
        if (o.GetComponent("Camera") != null) return false;
        float size = MathF.Max(new Vector3(world.M11, world.M12, world.M13).Length(), MathF.Max(new Vector3(world.M21, world.M22, world.M23).Length(), new Vector3(world.M31, world.M32, world.M33).Length()));
        if (size > 6) return false;
        radius = Math.Clamp(size * 0.6f, 0.35f, 3);
        return true;
    }

    /// <summary>Follows a moved object and everything under it; false when the whole list must be made again (an
    /// object that starts or stops being pickable, or one the list doesn't know).</summary>
    bool Repose(SceneData scene, ObjectId id)
    {
        if (!worlds.ContainsKey(id) || !scene.Contains(id)) return false;
        pickStack.Clear();
        pickStack.Push(id);
        while (pickStack.Count > 0)
        {
            var o = scene.Get(pickStack.Pop());
            var world = Placement.Local(o) * (o.Parent.IsNone || !worlds.TryGetValue(o.Parent, out var pw) ? Matrix4x4.Identity : pw);
            worlds[o.Id] = world;
            bool pickable = Pickable(o, world, out float radius);
            if (pickAt.TryGetValue(o.Id, out int i))
            {
                if (!pickable) return false;
                picks[i] = (o.Id, world.Translation, radius, picks[i].depth);
                BoundChunk(i / PickChunk);
            }
            else if (pickable) return false;
            foreach (var child in o.Children) pickStack.Push(child);
        }
        return true;
    }

    Vector2 altFrom = new(-1, -1);

    /// <summary>Alt-click (press and let go without moving; Alt-drag orbits): the deepest object under the pointer.</summary>
    void AltPick(in ShellInput input)
    {
        if (!input.Is(ViewKeys.Alt)) return;
        if (input.Pressed) altFrom = input.Pointer;
        if (!input.Released || Vector2.Distance(altFrom, input.Pointer) > 4 || !view.Contains(input.Pointer) || ui.PointerOverUi) return;
        var hit = PickAt(input.Pointer);
        if (!hit.IsNone && (k.Selection.Selected.Count != 1 || k.Selection.Selected[0] != hit)) Commands.Send("select " + Ref(hit));
    }

    /// <summary>The open scene's data, or null with none open.</summary>
    SceneData OpenScene => k.ActiveScene == null ? null : k.Scene;

    ObjectId PickAt(Vector2 screen)
    {
        RefreshPicks();
        var (from, dir) = Ray(screen);
        static float Inv(float d) => 1 / (MathF.Abs(d) < 1e-8f ? 1e-8f : d);   // no infinities into the slab test
        var inv = new Vector3(Inv(dir.X), Inv(dir.Y), Inv(dir.Z));
        var best = ObjectId.None;
        float bestT = float.MaxValue;
        int bestDepth = -1;
        // whole chunks the ray misses (or meets only past the best hit) are skipped: a big scene costs what's under the pointer
        for (int ch = 0, chunks = (pickCount + PickChunk - 1) / PickChunk; ch < chunks; ch++)
        {
            if (!RayMeetsBox(from, inv, chunkMin[ch], chunkMax[ch], out float near) || near > bestT + 0.05f) continue;
            for (int i = ch * PickChunk, end = Math.Min(pickCount, i + PickChunk); i < end; i++)
            {
                var (id, at, radius, depth) = picks[i];
                var m = from - at;
                float b = Vector3.Dot(m, dir), c = m.LengthSquared() - radius * radius, disc = b * b - c;
                if (disc < 0) continue;
                float t = -b - MathF.Sqrt(disc);
                if (t < 0) continue;
                if (t < bestT - 0.05f || (t < bestT + 0.05f && depth > bestDepth)) { best = id; bestT = t; bestDepth = depth; }
            }
        }
        return best;
    }

    // the picks in runs of PickChunk (in hierarchy order, so a run is mostly one place) with the box round each
    const int PickChunk = 32;
    Vector3[] chunkMin = Array.Empty<Vector3>(), chunkMax = Array.Empty<Vector3>();

    void BoundChunk(int ch)
    {
        var lo = new Vector3(float.MaxValue);
        var hi = new Vector3(float.MinValue);
        for (int i = ch * PickChunk, end = Math.Min(pickCount, i + PickChunk); i < end; i++)
        {
            var r = new Vector3(picks[i].radius);
            lo = Vector3.Min(lo, picks[i].at - r);
            hi = Vector3.Max(hi, picks[i].at + r);
        }
        chunkMin[ch] = lo; chunkMax[ch] = hi;
    }

    void BoundChunks()
    {
        int chunks = (pickCount + PickChunk - 1) / PickChunk;
        if (chunkMin.Length < chunks) { chunkMin = new Vector3[chunks * 2]; chunkMax = new Vector3[chunks * 2]; }
        for (int ch = 0; ch < chunks; ch++) BoundChunk(ch);
    }

    /// <summary>The slab test: whether the ray meets the box, and how far along it first does (0 when it starts inside).</summary>
    static bool RayMeetsBox(Vector3 from, Vector3 inv, Vector3 lo, Vector3 hi, out float near)
    {
        var t1 = (lo - from) * inv;
        var t2 = (hi - from) * inv;
        var tmin = Vector3.Min(t1, t2);
        var tmax = Vector3.Max(t1, t2);
        near = MathF.Max(MathF.Max(tmin.X, tmin.Y), MathF.Max(tmin.Z, 0));
        float far = MathF.Min(MathF.Min(tmax.X, tmax.Y), tmax.Z);
        return near <= far;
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

    static Vector3[] Axes => Gizmo.Axes;
    /// <summary>The handles' length in metres at the selection, set each frame so they're the same size on screen
    /// (80 points) however near or far the camera is; held still while a handle is dragged.</summary>
    float GizmoLength = 1;
    const float GizmoPoints = 80;

    float LengthAt(Vector3 at)
    {
        if (Camera.TopDown) return GizmoPoints / Camera.Zoom2D;
        float depth = MathF.Max(0.1f, Vector3.Dot(at - Camera.Eye, Camera.Forward));
        return GizmoPoints * 2 * depth * MathF.Tan(SceneCamera.Fov * MathF.PI / 360) / MathF.Max(1, view.H);
    }

    void SceneOverlay(UiCanvas c, in ShellInput input)
    {
        c.Clip(view);
        if (k.ActiveScene == null) { c.Text(view.X + 12, view.Y + 12, "No scene open: open one from the Project window.", Theme.Dim); c.NoClip(); return; }
        // a metre grid on the ground around the pivot, then the axes
        GroundGrid.Draw(c, Camera, view, 1);

        // locks held by others, the object under the pointer, the selection
        // (from the session's locks, not by asking every object)
        if (k.Session is { } session && session.Locks.Count > 0)
            foreach (var (lockedId, _) in session.Locks)
                if (k.Scene.Contains(lockedId) && Lines.LockedBy(k, lockedId) is { } by && ScreenBox(lockedId) is { } lb)
                {
                    c.Outline(lb, Theme.Warn, 2);
                    c.Text(lb.X, lb.Y - 18, $"{k.Scene.Get(lockedId).Name}: {by}", Theme.Warn);
                }
        if (view.Contains(input.Pointer) && !ui.PointerOverUi && dragAxis < 0 && Picking.Unit(OpenScene, PickAt(input.Pointer)) is { IsNone: false } hover && ScreenBox(hover) is { } hb)
            c.Outline(hb, Theme.Hover, 1);
        var id = Selected();
        if (!id.IsNone)
        {
            var world = Placement.World(k.Scene, id);
            var origin = world.Translation;
            bool mine = dragAxis >= 0 && id == dragging;
            var at = origin + (mine && dragTool == GizmoTool.Move ? dragDelta : Vector3.Zero);
            if (ScreenBox(id) is { } sb) { c.Outline(sb, Theme.Accent, 2); c.Text(sb.X, sb.Bottom + 3, k.Scene.Get(id).Name, Theme.Text); }
            if (!mine) GizmoLength = LengthAt(at);
            if (ScreenOf(at) is { } o) Handles(c, input, world, at, o, mine);
        }
        c.NoClip();
    }

    // ---- clicks and drags in the view ----

    /// <summary>The selection's handles for the tool in use, faded by how near the pointer is (full while dragging).</summary>
    void Handles(UiCanvas c, in ShellInput input, Matrix4x4 world, Vector3 at, Vector2 o, bool mine)
    {
        float len = GizmoLength;
        float reach = ScreenOf(at + Vector3.UnitY * len) is { } up ? MathF.Max(70, Vector2.Distance(o, up) * 1.4f) : 90;
        fade = Gizmo.Fade(fade, input.Pointer, o, reach, input.Dt, mine);
        float a = fade;
        Color Tint(Color col) => col with { a = col.a * a };
        switch (Tool)
        {
            case GizmoTool.Move:
                for (int i = 0; i < 3; i++)
                {
                    if (ScreenOf(at + Axes[i] * len) is not { } e) continue;
                    var col = Tint(mine && dragAxis == i ? Gizmo.Active : Gizmo.AxisColors[i]);
                    c.Line(o, e, col, 3);
                    var handle = new Rect(e.X - 7, e.Y - 7, 14, 14);
                    c.Fill(handle, col);
                    ui.Place(Gizmo.MoveIds[i], handle);
                }
                var centre = new Rect(o.X - 8, o.Y - 8, 16, 16);
                c.Outline(centre, Tint(mine && dragAxis == 3 ? Gizmo.Active : Theme.Text), 2);
                ui.Place("move xz", centre);
                if (mine) c.Text(o.X + 14, o.Y + 10, $"{Lines.N(at.X)}, {Lines.N(at.Y)}, {Lines.N(at.Z)}", Theme.Text);
                break;
            case GizmoTool.Rotate:
                for (int i = 0; i < 3; i++)
                {
                    bool active = mine && dragAxis == i;
                    if (mine && !active) continue;   // while turning, only the ring in use
                    var col = Tint(active ? Gizmo.Active : Gizmo.AxisColors[i]);
                    if (Gizmo.Ring(c, Camera, at, Axes[i], len, col, active ? 3 : 2) is { } grab)
                        ui.Place(Gizmo.RotateIds[i], new Rect(grab.X - 7, grab.Y - 7, 14, 14));
                }
                if (mine)
                {
                    c.Line(o, input.Pointer, Gizmo.Active with { a = 0.6f }, 1);
                    c.Text(input.Pointer.X + 14, input.Pointer.Y + 10, Lines.N(TurnDegrees(input)) + " deg", Theme.Text);
                }
                break;
            case GizmoTool.Scale:
                for (int i = 0; i < 3; i++)
                {
                    float f = mine && (dragAxis == i || dragAxis == 3) ? (i == 0 ? dragScale.X : i == 1 ? dragScale.Y : dragScale.Z) : 1;
                    if (ScreenOf(at + Gizmo.LocalAxis(world, i) * len * f) is not { } e) continue;
                    var col = Tint(mine && (dragAxis == i || dragAxis == 3) ? Gizmo.Active : Gizmo.AxisColors[i]);
                    c.Line(o, e, col, 3);
                    var handle = new Rect(e.X - 6, e.Y - 6, 12, 12);
                    c.RoundFill(handle, 2, col);
                    ui.Place(Gizmo.ScaleIds[i], handle);
                }
                var all = new Rect(o.X - 7, o.Y - 7, 14, 14);
                c.RoundFill(all, 2, Tint(mine && dragAxis == 3 ? Gizmo.Active : Theme.Text));
                ui.Place("scale all", all);
                if (mine)
                {
                    var s = dragScaleFrom * dragScale;
                    c.Text(o.X + 14, o.Y + 10, $"{Lines.N(s.X)}, {Lines.N(s.Y)}, {Lines.N(s.Z)}", Theme.Text);
                }
                break;
        }
    }

    /// <summary>The handle under a screen point for the tool in use: an axis 0..2, 3 (the plane or every axis), or −1.</summary>
    int HandleAt(Vector2 p, ObjectId id)
    {
        string[] ids = Tool switch { GizmoTool.Rotate => Gizmo.RotateIds, GizmoTool.Scale => Gizmo.ScaleIds, _ => Gizmo.MoveIds };
        for (int i = 0; i < 3; i++) if (ui.Find(ids[i]) is { } h && h.Contains(p)) return i;
        if (Tool == GizmoTool.Move && ui.Find("move xz") is { } m && m.Contains(p)) return 3;
        if (Tool == GizmoTool.Scale && ui.Find("scale all") is { } a && a.Contains(p)) return 3;
        if (Tool == GizmoTool.Rotate)
        {
            var origin = Placement.World(k.Scene, id).Translation;
            int best = -1;
            float bestD = 7;
            for (int i = 0; i < 3; i++)
            {
                float d = Gizmo.RingDistance(Camera, origin, Axes[i], GizmoLength, p);
                if (d < bestD) { bestD = d; best = i; }
            }
            return best;
        }
        return -1;
    }

    /// <summary>The turn so far in degrees about the dragged ring's axis (Ctrl snaps to 15).</summary>
    float TurnDegrees(in ShellInput input)
    {
        float d = dragTurn * turnSense * 180 / MathF.PI;
        return input.Is(ViewKeys.Ctrl) ? MathF.Round(d / 15) * 15 : MathF.Round(d, 1);
    }

    void ViewInput(in ShellInput input)
    {
        var id = Selected();
        if (input.Pressed && view.Contains(input.Pointer))
        {
            // a gizmo handle first, then picking
            int axis = id.IsNone ? -1 : HandleAt(input.Pointer, id);
            if (axis >= 0 && Lines.LockedBy(k, id) is { } by) Commands.LastRefusal($"{k.Scene.Get(id).Name} is locked by {by}");
            else if (axis >= 0)
            {
                dragAxis = axis; dragTool = Tool; dragging = id; dragStart = input.Pointer; dragDelta = Vector3.Zero;
                dragOrigin = Placement.World(k.Scene, id).Translation;
                var t = k.Scene.Get(id).GetComponent("Transform");
                dragEuler = Vector3.Zero; dragScaleFrom = Vector3.One; dragScale = Vector3.One; dragTurn = 0;
                t?.Get("localRotation")?.TryVector3(out dragEuler);
                if (t?.Get("localScale") is { } sv) sv.TryVector3(out dragScaleFrom);
                if (ScreenOf(dragOrigin) is { } o) lastAngle = Gizmo.Angle(input.Pointer - o);
                if (dragTool == GizmoTool.Rotate) turnSense = Gizmo.ScreenSense(Camera, dragOrigin, Axes[axis], GizmoLength);
                Commands.Send("lock " + Ref(id));
            }
            else
            {
                // the unit holding what was hit; again on what holds the selection, one level deeper (see Picking)
                var hit = Picking.Choose(OpenScene, PickAt(input.Pointer), k.Selection.Selected);
                if (hit.IsNone) { if (k.Selection.Selected.Count > 0) Commands.Send("select none"); }
                else if (k.Selection.Selected.Count != 1 || k.Selection.Selected[0] != hit) Commands.Send("select " + Ref(hit));
            }
        }
        if (dragAxis < 0) return;
        if (!k.Scene.Contains(dragging)) { dragAxis = -1; return; }
        var origin = ScreenOf(dragOrigin);
        switch (dragTool)
        {
            case GizmoTool.Move:
                if (dragAxis == 3)
                {
                    if (OnPlane(Ray(dragStart), dragOrigin.Y) is { } a && OnPlane(Ray(input.Pointer), dragOrigin.Y) is { } b) dragDelta = b - a;
                }
                else if (origin is { } o && ScreenOf(dragOrigin + Axes[dragAxis] * GizmoLength) is { } e)
                {
                    var along = e - o;
                    float pixels = along.Length();
                    if (pixels > 2) dragDelta = Axes[dragAxis] * (Vector2.Dot(input.Pointer - dragStart, along / pixels) / pixels * GizmoLength);
                }
                break;
            case GizmoTool.Rotate:
                if (origin is { } ro && Vector2.Distance(input.Pointer, ro) > 3)
                {
                    float angle = Gizmo.Angle(input.Pointer - ro);
                    dragTurn += Gizmo.Wrap(angle - lastAngle);
                    lastAngle = angle;
                }
                break;
            case GizmoTool.Scale:
                if (dragAxis == 3)
                {
                    float f = MathF.Max(0.01f, 1 + ((input.Pointer.X - dragStart.X) - (input.Pointer.Y - dragStart.Y)) / 120);
                    dragScale = new Vector3(f);
                }
                else if (origin is { } so && ScreenOf(dragOrigin + Gizmo.LocalAxis(Placement.World(k.Scene, dragging), dragAxis) * GizmoLength) is { } se)
                {
                    var along = se - so;
                    float pixels = along.Length();
                    if (pixels > 2)
                    {
                        float f = MathF.Max(0.01f, 1 + Vector2.Dot(input.Pointer - dragStart, along / pixels) / pixels);
                        dragScale = dragAxis == 0 ? new Vector3(f, 1, 1) : dragAxis == 1 ? new Vector3(1, f, 1) : new Vector3(1, 1, f);
                    }
                }
                break;
        }
        if (!input.Released) return;
        // a click on the handle at the middle (no drag) is a click on the object: one level deeper (see Picking)
        bool click = dragAxis == 3 && Vector2.Distance(dragStart, input.Pointer) <= 4;
        // one command for the whole drag
        if (!click)
        switch (dragTool)
        {
            case GizmoTool.Move when dragDelta.Length() > 1e-3f:
            {
                // the new world position, into the parent's space
                Matrix4x4.Invert(Placement.ParentWorld(k.Scene, dragging), out var toLocal);
                var local = Vector3.Transform(dragOrigin + dragDelta, toLocal);
                local = new Vector3(MathF.Round(local.X, 2), MathF.Round(local.Y, 2), MathF.Round(local.Z, 2));
                Commands.Send($"set {Ref(dragging)}.Transform.localPosition {Lines.V(local)}");
                break;
            }
            case GizmoTool.Rotate when MathF.Abs(TurnDegrees(input)) > 0.05f:
            {
                var euler = Gizmo.Turned(dragEuler, Placement.ParentWorld(k.Scene, dragging), Axes[dragAxis], TurnDegrees(input));
                Commands.Send($"set {Ref(dragging)}.Transform.localRotation {Lines.V(euler)}");
                break;
            }
            case GizmoTool.Scale when Vector3.Distance(dragScale, Vector3.One) > 1e-3f:
            {
                var s = dragScaleFrom * dragScale;
                s = new Vector3(MathF.Round(s.X, 3), MathF.Round(s.Y, 3), MathF.Round(s.Z, 3));
                Commands.Send($"set {Ref(dragging)}.Transform.localScale {Lines.V(s)}");
                break;
            }
        }
        Commands.Send("unlock " + Ref(dragging));
        dragAxis = -1;
        dragging = ObjectId.None;
        if (click && Picking.Choose(OpenScene, PickAt(input.Pointer), k.Selection.Selected) is { IsNone: false } next
            && (k.Selection.Selected.Count != 1 || k.Selection.Selected[0] != next))
            Commands.Send("select " + Ref(next));
    }

    /// <summary>W, E and R pick move, rotate and scale (Unity's keys) when the right button isn't flying the camera;
    /// the view's corner has the same three as buttons.</summary>
    void ToolKeys(in ShellInput input)
    {
        if (ui.Typing || input.RightHeld || dragAxis >= 0) return;
        if (input.Tapped(ViewKeys.W)) Tool = GizmoTool.Move;
        else if (input.Tapped(ViewKeys.E)) Tool = GizmoTool.Rotate;
        else if (input.Tapped(ViewKeys.R)) Tool = GizmoTool.Scale;
    }

    void ToolButtons(Rect at)
    {
        var c = ui.Canvas;
        float x = at.X;
        for (int i = 0; i < 3; i++)
        {
            float w = MathF.Ceiling(c.Measure(ToolLabels[i])) + 20;
            var r = new Rect(x, at.Y, w, at.H);
            if (Theme.Margin > 0 || Panels == PanelMode.Focus) Theme.DrawControl(c, r, Theme.Panel);
            if (ui.Button(r, ToolLabels[i], (int)Tool == i, ToolIds[i])) Tool = (GizmoTool)i;
            x += w + Theme.Gap;
        }
    }

    // ---- panels ----

    /// <summary>Plays the game from the project's first scene (a converted game's menu), as the built game starts:
    /// the editor opens that scene and the game restarts in it.</summary>
    public void PlayFromStart()
    {
        string start = k.Project?.StartScene;
        if (start == null) { Commands.Send("restart game"); return; }
        if (k.ActiveScene != start) Commands.Send("open " + Lines.Quote(start));
        Commands.Send("restart game");
        Commands.Send("resume");
    }

    // the project's scenes as tabs over the hierarchy (names made once)
    string[] sceneTabs;
    IReadOnlyList<string> sceneTabsOf;

    void TopBar(Rect r)
    {
        ui.Panel(r);
        var c = ui.Canvas;
        float tx = r.X + 12 + Theme.Current.Radius / 2;
        tx += c.Text(tx, ui.TextY(r, TextSize.Large), Lines.Short(k.Project?.Name ?? "Kettle", 12), Theme.Text, TextSize.Large) + 10;
        c.Text(tx, ui.TextY(r), "studio", Theme.Dim);
        bool paused = k.Live?.Runtime.Paused ?? true;
        var labels = paused ? TopButtonsPaused : TopButtonsPlay;
        switch (ui.Buttons(new Rect(r.X + 190, r.Y + 7, 610, 26), labels))
        {
            case 0: Commands.Send(paused ? "resume" : "pause"); break;
            case 1: Commands.Send("step"); break;
            case 2: Commands.Send("restart scene"); break;
            case 3: PlayFromStart(); break;
            case 4: Commands.Send("undo"); break;
            case 5: Commands.Send("redo"); break;
            case 6: Commands.Send("save"); break;
        }
        float x = r.X + 820, ty = ui.TextY(r);
        long frame = k.Live?.Runtime.Frame ?? k.Frame;
        x += c.Text(x, ty, "frame " + frame.ToString(CultureInfo.InvariantCulture), Theme.Dim) + 14;
        if (k.Session is { } s) x += c.Text(x, ty, $"{s.Name} in a session of {s.People.Count(p => p.Value.online)}", Theme.Accent) + 14;
        if (Commands.LastAnswer.Length > 0)
            c.Text(x, ty, Lines.Short(Commands.LastAnswer.Replace('\n', ' '), Math.Max(8, (int)((r.Right - x) / 7))), Commands.LastOk ? Theme.Good : Theme.Warn);
    }

    // ---- the hierarchy: a flat list of the open rows, rebuilt when the scene or what's open changes; only the rows
    // on screen are drawn, so a scene of thousands costs what a screenful does ----

    sealed class TreeRow
    {
        public ObjectId Id;
        public int Depth;
        public bool HasChildren;
        public string Name, Path, Label, WidgetId;
    }

    readonly List<TreeRow> treeRows = new();
    readonly HashSet<ObjectId> expanded = new();
    int treeSeen = -1, openVersion, treeOpenSeen = -1;
    object treeScene;
    string treeSearch, search = "";
    ObjectId revealed;

    /// <summary>Over this many objects, the hierarchy starts with everything folded (as Unity's does); smaller scenes
    /// start open.</summary>
    public const int FoldedAbove = 300;
    bool Big => k.Scene.Count > FoldedAbove;
    bool Open(ObjectId id) => Big ? expanded.Contains(id) : !collapsed.Contains(id);
    void SetOpen(ObjectId id, bool open)
    {
        if (Big) { if (open) expanded.Add(id); else expanded.Remove(id); }
        else { if (open) collapsed.Remove(id); else collapsed.Add(id); }
        openVersion++;
    }

    /// <summary>The hierarchy's rows now (checks read how many there are).</summary>
    public int HierarchyRows { get { RefreshTree(); return treeRows.Count; } }

    void RefreshTree()
    {
        var scene = k.Scene;
        bool edited = Lines.Edited(k, ref treeSeen);
        if (ReferenceEquals(scene, treeScene) && !edited && openVersion == treeOpenSeen && search == treeSearch) return;
        treeScene = scene; treeOpenSeen = openVersion; treeSearch = search;
        treeRows.Clear();
        if (search.Length > 0)
        {
            // search: every object whose name has the text, flat, with where it is
            foreach (var o in scene.DepthFirst())
                if (o.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
                    treeRows.Add(new TreeRow { Id = o.Id, Depth = 0, Name = o.Name, Label = o.Name });
            return;
        }
        void Walk(ObjectId id, int depth)
        {
            var o = scene.Get(id);
            bool open = Open(id);
            treeRows.Add(new TreeRow { Id = id, Depth = depth, HasChildren = o.Children.Count > 0, Name = o.Name,
                Label = (o.Children.Count == 0 ? "  " : open ? "- " : "+ ") + o.Name });
            if (open) foreach (var child in o.Children) Walk(child, depth + 1);
        }
        foreach (var root in scene.Roots) Walk(root, 0);
    }

    /// <summary>A newly selected object's parents are opened, and its row scrolled into view.</summary>
    void Reveal(Rect area)
    {
        var id = Selected();
        if (id == revealed) return;
        revealed = id;
        if (id.IsNone || search.Length > 0) return;
        for (var p = k.Scene.Get(id).Parent; !p.IsNone; p = k.Scene.Get(p).Parent)
            if (!Open(p)) SetOpen(p, true);
        RefreshTree();
        int index = treeRows.FindIndex(t => t.Id == id);
        if (index < 0) return;
        float y = index * 22, scroll = ui.ScrollOf("hierarchy");
        if (y < scroll || y + 22 > scroll + area.H) ui.ScrollTo("hierarchy", y - area.H / 2);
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
        // the project's scenes: the open one marked, a click opens another (the game follows)
        var scenes = k.Project?.Scenes;
        if (scenes is { Count: > 1 })
        {
            if (!ReferenceEquals(sceneTabsOf, scenes)) { sceneTabsOf = scenes; sceneTabs = scenes.Select(Kettle.Runtime.SceneName).ToArray(); }
            int open = -1;
            for (int i = 0; i < scenes.Count; i++) if (scenes[i] == k.ActiveScene) open = i;
            var (tabs, below) = area.TakeTop(Theme.Row);
            area = below.TakeTop(Theme.Gap).rest;
            int chosen = ui.Tabs(tabs, sceneTabs, open, "scene ");
            if (chosen != open && chosen >= 0) Commands.Send("open " + Lines.Quote(scenes[chosen]));
        }
        if (k.ActiveScene == null) return;
        // search by name
        var (searchRow, list) = area.TakeTop(Theme.Row);
        area = list.TakeTop(Theme.Gap).rest;
        if (ui.TextField(searchRow, "hierarchy search", search, out var typed, "search objects")) { search = typed.Trim(); ui.ScrollTo("hierarchy", 0); }
        var c = ui.Canvas;
        Reveal(area);
        RefreshTree();
        var scene = k.Scene;
        var selected = k.Selection.Selected;
        float top = ui.BeginScroll(area, "hierarchy");
        int first = Math.Max(0, (int)((area.Y - top) / 22));
        int last = Math.Min(treeRows.Count, first + (int)(area.H / 22) + 2);
        for (int i = first; i < last; i++)
        {
            var t = treeRows[i];
            if (!scene.Contains(t.Id)) continue;
            var row = new Rect(area.X, top + i * 22, area.W - 6, 22);
            t.WidgetId ??= "hierarchy " + scene.PathOf(t.Id);
            string locked = Lines.LockedBy(k, t.Id);
            var toggle = new Rect(row.X + t.Depth * 14, row.Y, 16, row.H);
            if (t.HasChildren && search.Length == 0 && ui.Clicked(toggle)) SetOpen(t.Id, !Open(t.Id));
            else if (ui.Row(row, locked != null ? $"{t.Label} ({locked})" : t.Label, selected.Contains(t.Id), t.WidgetId, t.Depth * 14, locked != null ? Theme.Warn : null)
                     && (selected.Count != 1 || selected[0] != t.Id))
                Commands.Send("select " + Ref(t.Id));
            if (search.Length > 0)
            {
                // where a found object is: its parent's path, dim, at the right
                t.Path ??= scene.Get(t.Id).Parent.IsNone ? "" : scene.PathOf(scene.Get(t.Id).Parent);
                float pw = c.Measure(t.Path);
                if (pw < row.W - c.Measure(t.Name) - 30) c.Text(row.Right - pw - 6, ui.TextY(row), t.Path, Theme.Dim);
            }
        }
        if (search.Length > 0 && treeRows.Count == 0) c.Text(area.X + 4, area.Y + 4, "Nothing called that.", Theme.Dim);
        ui.EndScroll(area, "hierarchy", treeRows.Count * 22);
    }

    void c_EdgeRight(Rect r) { if (Theme.Margin <= 0) ui.Canvas.Fill(new Rect(r.Right - 1, r.Y, 1, r.H), Theme.PanelEdge); }

    static Vector3 Round(Vector3 v) => new(MathF.Round(v.X, 2), MathF.Round(v.Y, 2), MathF.Round(v.Z, 2));

    void Inspector(Rect r)
    {
        ui.Panel(r);
        if (Theme.Margin <= 0) ui.Canvas.Fill(new Rect(r.X, r.Y, 1, r.H), Theme.PanelEdge);
        var c = ui.Canvas;
        var area = r.Inset(Theme.Pad);
        ui.Heading(ref area, "Inspector");
        var id = Selected();
        if (id.IsNone) { FileInspector(area); return; }
        var o = k.Scene.Get(id);
        var model = Model(id);
        string me = model.Me;

        var (nameRow, rest) = area.TakeTop(Theme.Row);
        area = rest.TakeTop(Theme.Gap).rest;
        if (ui.TextField(nameRow, "inspector name", o.Name, out var name) && name.Trim().Length > 0) Commands.Send($"rename {me} {Lines.Quote(name.Trim())}");
        var (pathRow, rest2) = area.TakeTop(20);
        area = rest2;
        var was = c.ClipWithin(pathRow);
        c.Text(pathRow.X, pathRow.Y + 2, model.Path, Theme.Dim);
        c.Clip(was);
        if (Lines.LockedBy(k, id) is { } by)
        {
            var (lockRow, r3) = area.TakeTop(20);
            area = r3;
            c.Text(lockRow.X, lockRow.Y + 2, "locked by " + by, Theme.Warn);
        }
        var (parentRow, rest3) = area.TakeTop(Theme.Row);
        area = rest3.TakeTop(Theme.Gap).rest;
        c.Text(parentRow.X, ui.TextY(parentRow), "parent", Theme.Dim);
        if (ui.TextField(new Rect(parentRow.X + 70, parentRow.Y, parentRow.W - 70, parentRow.H), "inspector parent", model.Parent, out var newParent) && newParent.Trim().Length > 0)
            Commands.Send($"reparent {me} {(newParent.Trim() == "root" ? "root" : Lines.Quote(newParent.Trim()))}");

        // the bottom: add a component, delete
        var (deleteRow, body) = area.TakeBottom(Theme.Row);
        var (addRow, list) = body.TakeBottom(Theme.Row + Theme.Gap);
        if (ui.Button(deleteRow, "Delete", id: "inspector delete")) Commands.Send("delete " + me);
        var addField = new Rect(addRow.X, addRow.Y, addRow.W, Theme.Row);
        c.Text(addField.X, addField.Y - 18, "add component", Theme.Dim);
        if (ui.TextField(addField, "add component", addType, out var type) && type.Trim().Length > 0) Commands.Send($"add {me} {type.Trim()}");
        if (addType.Length == 0 && !ui.Typing) c.Text(addField.X + 8, ui.TextY(addField), "a type, such as Light or Collider", Theme.Dim with { a = Theme.Dim.a * 0.7f });
        list = list.TakeTop(list.H - 24).top;   // room for the "add component" label above its field

        // a filter, then each component as a card: its one-line summary when folded, its fields when open
        var (filterRow, cardArea) = list.TakeTop(Theme.Row);
        list = cardArea.TakeTop(Theme.Gap).rest;
        if (ui.TextField(filterRow, "inspector filter", filter, out var typed)) filter = typed.Trim();
        if (filter.Length == 0 && !ui.Typing) c.Text(filterRow.X + 8, ui.TextY(filterRow), "filter fields", Theme.Dim with { a = Theme.Dim.a * 0.7f });
        hoveredField = null;
        float top = ui.BeginScroll(list, "inspector");
        float y = top;
        bool filtering = filter.Length > 0;
        foreach (var card in model.Cards)
        {
            var comp = card.Comp;
            bool typeMatches = filtering && comp.Type.Contains(filter, StringComparison.OrdinalIgnoreCase);
            if (filtering && !typeMatches && !card.AnyField(filter)) continue;
            bool open = filtering || IsOpen(comp);
            var head = new Rect(list.X, y, list.W - 6, 22);
            y += 24;
            if (head.Bottom >= list.Y && head.Y <= list.Bottom)
            {
                Theme.DrawControl(c, head, Theme.Button);
                float hx = head.X + 6 + Theme.Current.ControlRadius / 2;
                c.Text(hx, ui.TextY(head), open ? "-" : "+", Theme.Dim);
                hx += 12;
                // the on/off switch (Unity's tick): "enabled": false in the file, a missing key is on
                var tick = new Rect(hx - 2, head.Y + 2, 18, 18);
                if (card.EnabledId != null)
                {
                    if (ui.Toggle(tick, card.EnabledId, card.On)) Commands.Send(card.On ? card.OffCommand : card.OnCommand);
                    hx += 20;
                }
                hx += c.Text(hx, ui.TextY(head), card.Title, card.On ? Theme.Text : Theme.Dim) + 8;
                float right = head.Right - (card.RemoveId != null ? 26 : 4);
                if (!open)
                {
                    var clip = c.ClipWithin(new Rect(hx, head.Y, Math.Max(0, right - hx), head.H));
                    c.Text(hx, ui.TextY(head), card.Summary, Theme.Dim);
                    c.Clip(clip);
                }
                var fold = new Rect(head.X, head.Y, right - head.X, head.H);
                ui.Place(card.FoldId, fold);
                if (ui.Clicked(fold) && (card.EnabledId == null || !tick.Contains(ui.Input.Pointer))) folded[comp.Id] = open;
                if (card.RemoveId != null && ui.Button(new Rect(head.Right - 22, head.Y, 22, head.H), "x", id: card.RemoveId)) Commands.Send("remove " + card.Address);
            }
            if (!open) { y += Theme.Gap; continue; }
            foreach (var f in card.Fields)
            {
                if (filtering && !typeMatches && !f.F.name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                var row = new Rect(list.X, y, list.W - 6, Theme.Row - 2);
                y += Theme.Row;
                if (f.F.range) y += 6;
                if (row.Bottom < list.Y || row.Y > list.Bottom) continue;
                // a copper dot: changed from the default (click it to put the default back)
                if (f.F.changed)
                {
                    var dot = new Rect(row.X + 1, row.Y + row.H / 2 - 4, 8, 8);
                    c.RoundFill(dot, 4, Theme.Accent);
                    var hit = new Rect(dot.X - 3, dot.Y - 3, 14, 14);
                    ui.Place(f.ResetId, hit);
                    if (ui.Clicked(hit)) Commands.Send(f.ClearCommand);
                }
                var nameCell = new Rect(row.X + 12, row.Y, 96, row.H);
                c.Text(nameCell.X, ui.TextY(row), f.ShortName, f.F.value == null ? Theme.Dim with { a = Theme.Dim.a * 0.8f } : Theme.Dim);
                if (nameCell.Contains(ui.Input.Pointer) && c.Clipped.Contains(ui.Input.Pointer)) { hoveredField = (comp, f.F.name, f.F.tooltip, f.F.fallback); hoveredAt = nameCell; }
                var edit = new Rect(row.X + 108, row.Y, row.W - 108, row.H);
                Field(edit, f);
                if (f.F.range && f.Value.Kind == ValueKind.Number) RangeBar(new Rect(edit.X, edit.Bottom + 2, edit.W, 3), (float)f.Value.AsNumber, f.F.min, f.F.max, f.F.fallback);
            }
            y += Theme.Gap;
        }
        ui.EndScroll(list, "inspector", y - top);
        if (hoveredField is { } hf) FieldCard(hf.comp, hf.field, hf.tooltip, hf.fallback, hoveredAt, r);
    }

    // ---- the inspector's model: every string a frame needs, made when the selection or the scene changes ----

    sealed class InspectorModel
    {
        public ObjectId Id;
        public int Seen;
        public object Scene;
        public string Me, Path, Parent;
        public readonly List<CardModel> Cards = new();
    }

    sealed class CardModel
    {
        public ComponentData Comp;
        public string Address, Title, Summary, FoldId, RemoveId, EnabledId, OffCommand, OnCommand;
        public bool On;
        public readonly List<FieldModel> Fields = new();
        public bool AnyField(string text) { foreach (var f in Fields) if (f.F.name.Contains(text, StringComparison.OrdinalIgnoreCase)) return true; return false; }
    }

    sealed class FieldModel
    {
        public CardField F;
        public Value Value;
        public string Id, Address, ResetId, ClearCommand, ShortName, Text;
        public string Asset, PingId;         // a text field naming one of the project's files (a sprite, a material)
        public string[] PartIds, PartText;   // a vector's three numbers
        public Vector3 Vector;
    }

    InspectorModel model;
    static readonly string[] Xyz = { "x", "y", "z" };

    InspectorModel Model(ObjectId id)
    {
        int seen = k.History.Timeline.Count;
        if (model != null && model.Id == id && model.Seen == seen && ReferenceEquals(model.Scene, k.Scene)) return model;
        var o = k.Scene.Get(id);
        var m = new InspectorModel { Id = id, Seen = seen, Scene = k.Scene, Me = Ref(id), Path = k.Scene.PathOf(id),
            Parent = o.Parent.IsNone ? "root" : k.Scene.PathOf(o.Parent) };
        var index = new Dictionary<string, int>();
        foreach (var comp in o.Components)
        {
            int i = index.GetValueOrDefault(comp.Type);
            index[comp.Type] = i + 1;
            string label = comp.Type + (i > 0 ? $"[{i}]" : "");
            string address = $"{m.Me}.{label}";
            var fields = CardFields(comp);
            var card = new CardModel
            {
                Comp = comp, Address = address, FoldId = "card " + label,
                Title = comp.Name != null ? $"{comp.Type} \"{comp.Name}\"" : comp.Type,
                On = comp.Get(LiveScene.EnabledKey) is not { Kind: ValueKind.Bool, AsBool: false },
                Summary = Summary(comp, fields),
            };
            if (comp.Type != "Transform")
            {
                card.RemoveId = "remove " + label;
                card.EnabledId = "enabled " + label;
                card.OffCommand = $"set {address}.{LiveScene.EnabledKey} false";
                card.OnCommand = $"clear {address}.{LiveScene.EnabledKey}";
            }
            foreach (var f in fields)
            {
                var value = f.value ?? f.fallback ?? Value.Null;
                var fm = new FieldModel
                {
                    F = f, Value = value, Id = $"field {label}.{f.name}", Address = $"{address}.{f.name}",
                    ResetId = $"reset {label}.{f.name}", ClearCommand = $"clear {address}.{f.name}", ShortName = Lines.Short(f.name, 13),
                };
                if (value.Kind == ValueKind.Array && value.TryVector3(out var v))
                {
                    fm.Vector = v;
                    fm.PartIds = new[] { fm.Id + ".x", fm.Id + ".y", fm.Id + ".z" };
                    fm.PartText = new[] { Lines.N(v.X), Lines.N(v.Y), Lines.N(v.Z) };
                }
                else if (value.Kind == ValueKind.Number) fm.Text = Lines.N((float)value.AsNumber);
                else if (value.Kind == ValueKind.String)
                {
                    fm.Text = value.AsString;
                    if (IsProjectFile(fm.Text)) { fm.Asset = fm.Text; fm.PingId = "show " + label + "." + f.name; }
                }
                else if (value.IsRef) fm.Text = "-> " + (value.RefPath ?? value.RefId.ToString());
                else if (value.Kind != ValueKind.Bool) fm.Text = value.ToJson();
                card.Fields.Add(fm);
            }
            m.Cards.Add(card);
        }
        return model = m;
    }

    // ---- the inspector's cards ----

    string filter = "";
    readonly Dictionary<ObjectId, bool> folded = new();          // a card's own choice; else Transform open, the rest folded
    (ComponentData comp, string field, string tooltip, Value fallback)? hoveredField;
    Rect hoveredAt;
    readonly Dictionary<ObjectId, (int seen, string text)> summaries = new();

    bool IsOpen(ComponentData comp) => folded.TryGetValue(comp.Id, out bool shut) ? !shut : comp.Type == "Transform" || comp.Fields.Count <= 2;

    record struct CardField(string name, Value value, Value fallback, bool changed, string tooltip, bool range, float min, float max);

    static readonly (string name, Value value)[] TransformDefaults =
    {
        ("localPosition", Value.Of(Vector3.Zero)), ("localRotation", Value.Of(Vector3.Zero)), ("localScale", Value.Of(Vector3.One)),
    };

    static readonly System.Reflection.Assembly[] EngineAssemblies = { typeof(Behaviour).Assembly, typeof(Kettle.Render.Renderer).Assembly };

    /// <summary>Whether a component's field comes from one of the engine's base classes rather than the component's own
    /// type (a game script's own base classes count as its own).</summary>
    static bool InheritedFromEngine(Type type, string name)
    {
        var members = type.GetMember(name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        if (members.Length == 0) return false;
        var declaring = members[0].DeclaringType;
        return declaring != null && declaring != type && Array.IndexOf(EngineAssemblies, declaring.Assembly) >= 0;
    }

    /// <summary>A card's fields: every field its type has (in the code's order, with the code's default where the file
    /// doesn't set one), then any the file has that the type doesn't know. Transform always shows position, rotation
    /// and scale.</summary>
    List<CardField> CardFields(ComponentData comp)
    {
        var list = new List<CardField>();
        if (comp.Type == "Transform")
        {
            foreach (var (name, d) in TransformDefaults)
            {
                var v = comp.Get(name);
                list.Add(new CardField(name, v, d, v != null && !Value.Same(v, d), null, false, 0, 0));
            }
        }
        else if (k.Live?.Runtime.Types.Get(comp.Type) is { } type)
        {
            foreach (var b in type.Fields)
            {
                if (b.Hidden || b.Name == LiveScene.EnabledKey) continue;
                var v = comp.Get(b.Name);
                // the engine's base classes' Unity-compatible settings (a renderer's sorting layers, probes...) only
                // when the file sets them: they are rarely what a card is about
                if (v == null && InheritedFromEngine(type.Type, b.Name)) continue;
                Value d;
                try { d = FieldBinding.ToValue(type.Default(b.Name), b.FieldType); }
                catch (Exception e) when (e is InvalidCastException or ArgumentException or NotSupportedException) { d = null; }
                bool changed = v != null && (d == null || !Value.Same(v, d) && !FieldBinding.Same(v, d));
                list.Add(new CardField(b.Name, v, d, changed, b.Tooltip, b.Min is not null && b.Max is not null, b.Min ?? 0, b.Max ?? 0));
            }
        }
        foreach (var (name, v) in comp.Fields)
        {
            if (name == LiveScene.EnabledKey) continue;   // the card's switch
            bool known = false;
            foreach (var f in list) if (f.name == name) { known = true; break; }
            // a field the type doesn't declare (or a type the runtime doesn't know): changed by being there
            if (!known) list.Add(new CardField(name, v, null, true, null, false, 0, 0));
        }
        return list;
    }

    /// <summary>A folded card's one line: what's set on it ("size 1, 4, 1 · kind directional"), made once per change.</summary>
    string Summary(ComponentData comp, List<CardField> fields)
    {
        int seen = k.History.Timeline.Count;
        if (summaries.TryGetValue(comp.Id, out var s) && s.seen == seen) return s.text;
        var sb = new System.Text.StringBuilder();
        foreach (var f in fields)
        {
            if (f.value == null) continue;
            if (sb.Length > 0) sb.Append(" - ");
            sb.Append(f.name).Append(' ').Append(Short(f.value));
            if (sb.Length > 60) break;
        }
        string text = sb.Length == 0 ? "all defaults" : sb.ToString();
        if (comp.Get(LiveScene.EnabledKey) is { Kind: ValueKind.Bool, AsBool: false }) text = "off - " + text;
        summaries[comp.Id] = (seen, text);
        return text;
    }

    static string Short(Value v) => Lines.Plain(v);

    /// <summary>A number's place in its designer range ([Range]), with the default marked.</summary>
    void RangeBar(Rect r, float value, float min, float max, Value fallback)
    {
        var c = ui.Canvas;
        if (max <= min) return;
        c.RoundFill(r, 1.5f, Theme.PanelEdge);
        float t = Math.Clamp((value - min) / (max - min), 0, 1);
        c.RoundFill(new Rect(r.X, r.Y, MathF.Max(3, r.W * t), r.H), 1.5f, Theme.Accent);
        if (fallback is { Kind: ValueKind.Number } d)
        {
            float dt = Math.Clamp(((float)d.AsNumber - min) / (max - min), 0, 1);
            c.Fill(new Rect(r.X + r.W * dt - 1, r.Y - 2, 2, r.H + 4), Theme.Text);
        }
    }

    /// <summary>Hovering a field's name: its tooltip, its default, and its last change (who, when, from what), from
    /// the kernel's history.</summary>
    void FieldCard(ComponentData comp, string field, string tooltip, Value fallback, Rect at, Rect panel)
    {
        var c = ui.Canvas;
        string tip = tooltip, def = fallback == null ? null : "default " + Short(fallback), last = null;
        var id = Selected();
        for (int i = k.History.Timeline.Count - 1; i >= 0 && last == null; i--)
        {
            var e = k.History.Timeline[i];
            if (e.Undone || e.Kind is EntryKind.Context or EntryKind.Playback) continue;
            foreach (var d in e.Deltas)
                if (d.Kind == DeltaKind.FieldSet && d.Object == id && d.Component == comp.Id && d.Field == field)
                {
                    var ago = DateTime.UtcNow - e.Time;
                    string when = ago.TotalSeconds < 60 ? "just now" : ago.TotalMinutes < 60 ? $"{(int)ago.TotalMinutes} min ago" : $"{(int)ago.TotalHours} h ago";
                    string verb = e.Kind == EntryKind.Undo ? "undone" : "changed";
                    last = $"{verb} by {e.Who.ToString().ToLowerInvariant()} {when}, was {(d.Old == null ? "the default" : Short(d.Old))}";
                    break;
                }
        }
        last ??= "not changed this session";
        float w = MathF.Min(panel.W - 16, 280);
        int lines = (tip != null ? 1 : 0) + (def != null ? 1 : 0) + 2;
        var card = new Rect(MathF.Max(8, panel.X - w - 8), at.Y - 4, w, 12 + lines * 18);
        if (card.X < 8) card = new Rect(panel.X + 8, at.Bottom + 4, w, card.H);
        Theme.DrawPanel(c, card);
        float ty = card.Y + 6;
        c.Text(card.X + 10, ty, Lines.Short(field, 34), Theme.Text);
        // the name's line, then the rest beside the panel's edge
        var clip = c.ClipWithin(card.Inset(6));
        if (tip != null) { ty += 18; c.Text(card.X + 10, ty, tip, Theme.Dim); }
        if (def != null) { ty += 18; c.Text(card.X + 10, ty, def, Theme.Dim); }
        ty += 18;
        c.Text(card.X + 10, ty, last, Theme.Dim);
        c.Clip(clip);
        ui.Place("field card", card);
    }

    /// <summary>One field's editor by its value: a toggle, three numbers for a vector, a number, else its text.
    /// Everything it shows was made with the model; only a commit makes a string.</summary>
    void Field(Rect r, FieldModel f)
    {
        var value = f.Value;
        if (value.Kind == ValueKind.Bool)
        {
            if (ui.Toggle(r, f.Id, value.AsBool)) Commands.Send($"set {f.Address} {(value.AsBool ? "false" : "true")}");
            ui.Canvas.Text(r.X + 20, r.Y + 4, value.AsBool ? "on" : "off", Theme.Dim);
            return;
        }
        if (f.PartIds != null)
        {
            float w = (r.W - 2 * Theme.Gap) / 3;
            for (int i = 0; i < 3; i++)
            {
                if (ui.TextField(new Rect(r.X + i * (w + Theme.Gap), r.Y, w, r.H), f.PartIds[i], f.PartText[i], out var t)
                    && float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out float n))
                {
                    var v = f.Vector;
                    var nv = i == 0 ? v with { X = n } : i == 1 ? v with { Y = n } : v with { Z = n };
                    Commands.Send($"set {f.Address} {Lines.V(nv)}");
                }
            }
            return;
        }
        if (value.Kind == ValueKind.Number)
        {
            if (ui.TextField(r, f.Id, f.Text, out var t))
            {
                if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) Commands.Send($"set {f.Address} {t.Trim()}");
                else Commands.LastRefusal($"\"{t}\" isn't a number");
            }
            return;
        }
        if (value.IsRef)
        {
            var was = ui.Canvas.ClipWithin(r);
            ui.Canvas.Text(r.X + 5, r.Y + 4, f.Text, Theme.Text);
            ui.Canvas.Clip(was);
            return;
        }
        if (f.Asset != null)
        {
            // the file's picture: a click shows it in the project window
            var pic = new Rect(r.X, r.Y, r.H, r.H);
            Theme.DrawControl(ui.Canvas, pic, Theme.Button);
            ui.Canvas.Picture(pic.Inset(2), f.Asset, Color.white);
            ui.Place(f.PingId, pic);
            if (ui.Clicked(pic)) ShowFile(f.Asset);
            r = new Rect(r.X + r.H + Theme.Gap, r.Y, r.W - r.H - Theme.Gap, r.H);
        }
        if (ui.TextField(r, f.Id, f.Text, out var text))
            Commands.Send($"set {f.Address} {(value.Kind == ValueKind.String ? "\"" + text.Replace("\"", "'") + "\"" : text)}");
    }

    /// <summary>Whether a text value names a file in the project (an asset field: a sprite, a material, a prefab).</summary>
    bool IsProjectFile(string text)
    {
        if (text.Length < 3 || text.IndexOf('.') < 0 || text.IndexOf('\n') >= 0) return false;
        foreach (var e in k.Workspace.Files.All) if (e.Path == text) return true;
        return false;
    }

    /// <summary>Shows a file in the project window: its folder open, the file picked, the Project tab in front.</summary>
    public void ShowFile(string path)
    {
        int slash = path.LastIndexOf('/');
        Folder = slash < 0 ? "" : path[..slash];
        File = path;
        BottomTab = 0;
    }

    void FileInspector(Rect area)
    {
        var c = ui.Canvas;
        if (File == null)
        {
            c.Text(area.X, area.Y + 4, "Nothing selected", Theme.Dim);
            c.Text(area.X, area.Y + 24, "Click an object in the scene or the hierarchy,", Theme.Dim);
            c.Text(area.X, area.Y + 42, "or a file in the project.", Theme.Dim);
            return;
        }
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
        if (Theme.Margin <= 0) ui.Canvas.Fill(new Rect(r.X, r.Y, r.W, 1), Theme.PanelEdge);
        var (tabs, body) = TabRow(r);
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

    // ---- the project window: its folders and files listed once per change, not per frame ----

    sealed class FileRow { public FileIndex.Entry E; public string Dir, Name, WidgetId, Type, Short; public float ShortFor; }
    sealed class FolderRow { public string Folder, Name, WidgetId; public int Depth; }
    readonly List<FileRow> fileRows = new();
    readonly List<FolderRow> folderRows = new();
    int filesSeen = -1, filesCount = -1;

    void RefreshFiles()
    {
        int seen = k.History.Timeline.Count;
        int count = k.Workspace.Files.All is ICollection<FileIndex.Entry> all ? all.Count : -2;
        if (seen == filesSeen && count == filesCount && count >= 0) return;
        filesSeen = seen; filesCount = count;
        fileRows.Clear(); folderRows.Clear();
        var folders = new SortedSet<string>(StringComparer.Ordinal) { "" };
        foreach (var f in k.Workspace.Files.All.Where(f => f.Path != null).OrderBy(f => f.Path, StringComparer.Ordinal))
        {
            for (int i = f.Path.IndexOf('/'); i >= 0; i = f.Path.IndexOf('/', i + 1)) folders.Add(f.Path[..i]);
            fileRows.Add(new FileRow { E = f, Dir = f.Path.Contains('/') ? f.Path[..f.Path.LastIndexOf('/')] : "", Name = Path.GetFileName(f.Path), WidgetId = "file " + f.Path, Type = f.Type ?? "" });
        }
        foreach (var folder in folders)
            folderRows.Add(new FolderRow
            {
                Folder = folder, Depth = folder.Length == 0 ? 0 : folder.Count(ch => ch == '/') + 1,
                Name = folder.Length == 0 ? k.Project?.Name ?? "Project" : folder[(folder.LastIndexOf('/') + 1)..],
                WidgetId = "folder " + (folder.Length == 0 ? "/" : folder),
            });
    }

    void ProjectWindow(Rect area)
    {
        var c = ui.Canvas;
        RefreshFiles();
        var (left, right) = area.TakeLeft(170);
        float top = ui.BeginScroll(left, "folders");
        float y = top;
        foreach (var folder in folderRows)
        {
            if (y + 20 >= left.Y && y <= left.Bottom && ui.Row(new Rect(left.X, y, left.W - 8, 20), folder.Name, folder.Folder == Folder, folder.WidgetId, folder.Depth * 12))
                Folder = folder.Folder;
            y += 20;
        }
        ui.EndScroll(left, "folders", y - top);

        // the selected file's actions, then the folder's files
        var (actions, list) = right.TakeTop(Theme.Row);
        list = list.TakeTop(Theme.Gap).rest;
        FileIndex.Entry chosen = null;
        if (File != null) foreach (var f in fileRows) if (f.E.Path == File) { chosen = f.E; break; }
        if (chosen != null)
        {
            float x = actions.X;
            var was = c.ClipWithin(new Rect(x, actions.Y, 244, actions.H));
            c.Text(x, actions.Y + 5, chosen.Path, Theme.Text);
            c.Clip(was);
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

        // the folder's files as tiles: a picture of each model, material, texture and prefab (made once, off-screen,
        // and cached by content), the file's kind for the rest
        float ftop = ui.BeginScroll(list, "files");
        int cols = Math.Max(1, (int)((list.W - 8) / TileW)), n = 0;
        foreach (var f in fileRows)
        {
            if (f.Dir != Folder) continue;
            int col = n % cols, row = n / cols;
            n++;
            var tile = new Rect(list.X + col * TileW, ftop + row * TileH, TileW - 6, TileH - 6);
            if (tile.Bottom < list.Y || tile.Y > list.Bottom) continue;
            ui.Place(f.WidgetId, tile);
            bool chosenOne = f.E.Path == File, hover = tile.Contains(ui.Input.Pointer) && c.Clipped.Contains(ui.Input.Pointer);
            if (chosenOne) Theme.DrawControl(c, tile, Theme.Selection);
            else if (hover) Theme.DrawControl(c, tile, Theme.ButtonHover);
            var pic = new Rect(tile.X + (tile.W - TilePicture) / 2, tile.Y + 5, TilePicture, TilePicture);
            if (!c.Picture(pic, f.E.Path, Color.white))
            {
                Theme.DrawControl(c, pic, Theme.Field);
                c.TextIn(pic, f.Type, Theme.Dim);
            }
            if (f.Short == null || f.ShortFor != tile.W) { f.Short = Fit(c, Bare(f.Name), tile.W - 6); f.ShortFor = tile.W; }
            c.Text(tile.X + MathF.Round((tile.W - c.Measure(f.Short)) / 2), pic.Bottom + 5, f.Short, Theme.Text);
            if (ui.Clicked(tile))
            {
                File = f.E.Path;
                if (k.Selection.Selected.Count > 0) Commands.Send("select none");
            }
        }
        ui.EndScroll(list, "files", (n + cols - 1) / cols * TileH);
    }

    const float TileW = 92, TileH = 100, TilePicture = 64;

    /// <summary>A file's name without the kind its tile already shows (".prefab.json", ".mat.json", ".scene.json").</summary>
    static string Bare(string name)
    {
        foreach (var end in KindEnds) if (name.EndsWith(end, StringComparison.OrdinalIgnoreCase) && name.Length > end.Length) return name[..^end.Length];
        return name;
    }
    static readonly string[] KindEnds = { ".prefab.json", ".mat.json", ".scene.json" };

    /// <summary>The name cut to fit a width, with ".." where it was cut (made when a tile's width changes, not per frame).</summary>
    static string Fit(UiCanvas c, string name, float width)
    {
        if (c.Measure(name) <= width) return name;
        for (int len = name.Length - 1; len > 1; len--)
        {
            string cut = name[..len] + "..";
            if (c.Measure(cut) <= width) return cut;
        }
        return name[..1];
    }

    void Console(Rect area)
    {
        var c = ui.Canvas;
        var (barRow, lines) = area.TakeBottom(Theme.Row);
        lines = lines.TakeBottom(lines.H - Theme.Gap).bottom;
        if (ui.TextField(barRow, "command bar", bar, out var line, "type a command (help lists them)"))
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
            var color = level == "error" ? Theme.Error : level == "warn" ? Theme.Warn : text.StartsWith("> ", StringComparison.Ordinal) ? Theme.Accent : Theme.Text;
            c.Text(lines.X + 4, y, Lines.Short(text.Replace('\n', ' '), (int)(lines.W / 7)), color);
        }
    }

    string Ref(ObjectId id) => Lines.Ref(k.Scene, id);

    public void Dispose()
    {
        Log.Written -= listen;
        chrome.Dispose();
    }
}
