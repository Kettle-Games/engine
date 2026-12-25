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
public sealed partial class StudioShell : IShell
{
    public string Name => "studio";
    readonly K k;
    public CommandSender Commands { get; }
    readonly Widgets ui = new();
    readonly HistoryPanel history;
    /// <summary>The History panel (checks read its rows).</summary>
    public HistoryPanel History => history;
    readonly ChangesPanel changesPanel;
    /// <summary>The bottom panel's Changes tab (its pictures, for checks).</summary>
    public ChangesPanel ChangesTab => changesPanel;
    string answerShownFor, answerShown;
    int answerShownFit;
    // focus mode: the hierarchy shows when asked for (the pill, or the pointer at the left edge), the inspector
    // slides in on a selection or a chosen file, the project window and console open from the pill
    public PanelMode Panels { get; set; }
    readonly FocusChrome chrome;
    Slide leftSlide, rightSlide, bottomSlide;
    public bool PinLeft, PinRight, PinBottom;
    Rect leftShown;
    public Toasts Toasts => chrome.Toasts;
    // the docked top bar (no Restart: Stop, then Play); stopped, it has Play and no Pause or Step
    // no Save: every change is kept as it's made; Checkpoint names this version to come back to
    static readonly string[] TopButtonsPlay = { "Stop", "Pause", "Step", "From start", "Undo", "Redo", "Checkpoint" };
    static readonly string[] TopButtonsPaused = { "Stop", "Resume", "Step", "From start", "Undo", "Redo", "Checkpoint" };
    static readonly string[] TopButtonsStopped = { "Play", "From start", "Undo", "Redo", "Checkpoint" };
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
    bool dragNow;                      // running: the drag moves the running object (`now`; with Live edit, `set` too)
    int dragAxis = -1;                 // 0 x, 1 y, 2 z; 3 the ground plane (move) or every axis (scale)
    GizmoTool dragTool;
    ObjectId dragging;
    Vector2 dragStart;
    Vector3 dragOrigin, dragDelta;     // move: where it started (world), how far it's gone
    Vector3 dragEuler, dragScaleFrom, dragScale = Vector3.One;   // rotate, scale: the saved values at the start, the factors
    float dragTurn, lastAngle, turnSense = 1;                    // rotate: radians turned on screen so far
    static readonly string[] ToolLabels = { "Move", "Rotate", "Scale" };
    static readonly string[] ToolIds = { "gizmo move", "gizmo rotate", "gizmo scale" };

    // the console (StudioConsole.cs): what the log wrote and the changes made
    readonly object consoleGate = new();
    readonly Action<string, string> listen;
    readonly Action<Entry> listenFeed;

    public StudioShell(K kernel)
    {
        k = kernel;
        Commands = new CommandSender(kernel);
        history = new HistoryPanel(kernel, Commands);
        changesPanel = new ChangesPanel(kernel, Commands);
        chrome = new FocusChrome(kernel, Commands);
        Versions = new Versions(kernel, Commands);
        Versions.CheckpointLine = CheckpointLine;
        Versions.OpenPictures = () => OpenChanges();
        People = new People(kernel);
        Versions.People = People;
        Camera.BoxOf = RendererBox;
        // running, what you make or take away is for the run unless the run saves edits (Stop lists them)
        Commands.ForNow = () => Running && !SavesByDefault;
        Commands.SentForNow += SaidForNow;
        // edits never toast (EditorSpec 4.10): you see them where you made them; Stop's toast keeps the unsaved ones
        chrome.Toasts.Quiet = e => e.Kind == EntryKind.Do && e.Who is not (Who.Peer or Who.Agent);   // edits never toast (EditorSpec 4.10): only someone else's
        listen = ConsoleLogged;
        Log.Written += listen;
        listenFeed = FeedChanged;
        k.Feed.Changed += listenFeed;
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
        LetGo(input);
        FollowSessionPlay();
        FollowSceneView();
        FollowItem();
        ItemGhost(input, renderer);
        TimeFrame();
        if (MeasureFrame(input)) { ui.End(); return; }   // Measure without the editor: nothing of it drawn
        // F4 (or the run pill's Game) in the developer layout too: its Game view is the focus layout's, only the game
        viewKeyTaken = false;
        if (Panels != PanelMode.Focus && !ui.Typing && input.Tapped(ViewKeys.F4)) { SetGameView(!GameView); viewKeyTaken = true; }
        if (Panels == PanelMode.Focus || GameView) { FocusFrame(input, c, renderer); DragChip(); chrome.DrawTip(ui, c.Width); ui.End(); return; }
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
        if (!ui.Typing && input.Tapped(ViewKeys.F) && k.ActiveScene != null && !FrameItem()) Camera.FrameObjects(k.Scene, k.Selection.Selected);
        bool cameraBusy = dragAxis < 0 && Camera.Update(input, view, screenW, screenH, false, ui.Typing);
        if (renderer != null) renderer.SetView(Camera.View, Camera.Projection, Camera.Eye);
        if (!ui.Typing) Shortcuts(input);
        ToolKeys(input);
        BrushKeys(input);

        SceneOverlay(c, input);
        BrushRing(input);
        // the run pill, top centre, in both views: over the world's gizmos and labels (R5StopToast)
        RunPill();
        ToolButtons(new Rect(view.X + 8, view.Y + 8, 0, 24));
        TopBar(top);
        Hierarchy(left);
        Inspector(right);
        Bottom(bottom);
        ViewToggle();
        // toasts as in the focus layout, centred over the view, above the bottom panel
        chrome.DrawToasts(ui, input.Dt, 2 * (view.X + view.W / 2), bottom.Y - PanelGap);
        // in a session, others (and an attached tool) see where you look, what you've selected and what you edit, as in
        // the focus layout
        People.Sync();
        People.Share(Camera, view.Contains(input.Pointer) && !ui.PointerOverUi ? Camera.Ground(input.Pointer) : null,
                     dragAxis >= 0 ? DragWord : null, Selected(), default, null, false);
        if ((!ui.PointerOverUi || dragAxis >= 0) && !cameraBusy && !input.Is(ViewKeys.Alt)) ViewOrBrush(input);
        else BrushIdle(input);
        AltPick(input);
        ui.End();
    }

    /// <summary>Drops a drag whose release was never seen (its panel closed, the view changed under it) or whose frame
    /// broke off in an exception: nothing goes on following a pointer that has let go.</summary>
    void LetGo(in ShellInput input)
    {
        if (ui.Recovering) chrome.Forget();
        else if (input.Held || input.Pressed || input.Released) return;
        dragScene = null; rowDragging = false;
        if (dragAxis >= 0)
        {
            dragAxis = -1;
            if (k.ActiveScene != null && k.Scene.Contains(dragging)) Commands.Send("unlock " + Ref(dragging));
            dragging = ObjectId.None;
        }
        if (k.Terrain.Drawing) EndStroke();
    }

    // ---- focus mode: the shell of docs/EditorLook.md "The shell (decided 2026-12-19)" ----

    /// <summary>The Game view (F4, the run pill's Game): only the game through its own camera, and the run pill.
    /// Play goes to it, Stop back to the Editor (EditorSpec 4.2).</summary>
    public bool GameView { get; private set; }
    bool viewKeyTaken;   // F4 already handled this frame (the developer layout's)
    /// <summary>Q: picking only, no handles (W, E and R pick the gizmo's tool).</summary>
    public bool SelectOnly;
    /// <summary>X: the handles along the selection's own axes instead of the world's.</summary>
    public bool LocalAxes;
    /// <summary>Snap: moves in steps of a quarter metre, turns of 15 degrees, scales of a tenth (as Ctrl held).</summary>
    public bool Snap;
    public enum Menu { None, Kettle, Scenes, Search, History, Tools, Add, People, Camera, Preferences }
    /// <summary>The menu open under the pills (one at a time).</summary>
    public Menu Showing { get; set; }
    /// <summary>The inspector was put away for this selection (it comes back with the next one).</summary>
    ObjectId inspectorAwayFor = ObjectId.None;
    bool inspectorAway;
    public FocusChrome Chrome => chrome;

    public const float PanelGap = 8, HierarchyW = 290, InspectorW = 340, ProjectH = 250;

    /// <summary>What the tool pill holds (the host loads and saves the user's choice).</summary>
    public PillTools Tools { get; } = new(GameTools);
    string ToolId => Brush != null ? "terrain" : (SelectOnly ? "select" : Tool switch { GizmoTool.Rotate => "rotate", GizmoTool.Scale => "scale", _ => "move" });

    /// <summary>The search's own things to do: (label, a command line or a '!' action, icon).</summary>
    static readonly (string, string, Icon)[] SearchActions =
    {
        ("Pause or resume", "!pause", Icon.Pause), ("Play or stop", "!play", Icon.Play),
        ("Play from the start", "!from start", Icon.Play), ("Undo yours", "!undo", Icon.ChevronLeft), ("Redo yours", "!redo", Icon.ChevronRight),
        ("Show hierarchy", "!hierarchy", Icon.PanelLeft), ("Show inspector", "!inspector", Icon.PanelRight), ("Show project", "!project", Icon.Library),
        ("Show console", "!console", Icon.Library), ("Measure without the editor", "!measure", Icon.History), ("Show changes", "!changes", Icon.History),
        ("Top-down view", "!top-down", Icon.FieldOfView), ("Frame selection", "!frame", Icon.FieldOfView), ("Name this version", "!checkpoint", Icon.History),
        ("Fullscreen", "!fullscreen", Icon.EditorView),
    };

    /// <summary>Only what's needed: the world, the two corners and the tool pill. The scene corner grows into the
    /// scene panel (H), the session corner into the inspector (I, or a selection); Library (P) opens over the middle;
    /// changes come as toasts. In Play only the game and the session corner's compact pill show.</summary>
    void FocusFrame(in ShellInput input, UiCanvas c, SceneRenderer renderer)
    {
        float m = FocusChrome.Margin, below = m + FocusChrome.Head + PanelGap;
        view = new Rect(0, 0, screenW, screenH);
        frameRenderer = renderer;
        if (k.Live != null && k.Live.SaveEditsByDefault != saveEditsByDefault) k.Live.SaveEditsByDefault = saveEditsByDefault;
        People.Sync();
        if (inviteWaiting && People.Link != null) Invite();
        if (inviteFor != null) InviteArrived();
        editingNow = default;
        // Escape closes an open menu first (its own field too), then the library
        bool escaped = false;
        if (input.Key(ShellKeys.Escape) && Showing != Menu.None && (!ui.Typing || ui.Focused is "search field" or "scenes filter" or "add filter"))
        {
            Showing = Menu.None;
            ui.Unfocus();
            escaped = true;
        }
        if (!escaped && input.Key(ShellKeys.Escape) && ShortcutsOpen) { ShortcutsOpen = false; escaped = true; }
        if (!escaped && input.Key(ShellKeys.Escape) && ConsoleOpen && (!ui.Typing || ui.Focused is "console search" or "console command")) { ToggleConsole(false); escaped = true; }
        if (!escaped && input.Key(ShellKeys.Escape) && ChangesOpen && !ui.Typing) { CloseChanges(); escaped = true; }
        if (!escaped && input.Key(ShellKeys.Escape) && placing != null) { placing = null; escaped = true; }
        if (!PinBottom && large != null) CloseLarge(false);
        // an asset's field open large goes back to the asset's pane first
        if (!escaped && input.Key(ShellKeys.Escape) && large?.SetPrefix != null && !ui.Typing) { CloseLarge(true); escaped = true; }
        if (!escaped && input.Key(ShellKeys.Escape) && PinBottom && (!ui.Typing || ui.Focused == "library search")) { PinBottom = false; ui.Unfocus(); escaped = true; }
        if (!escaped && input.Key(ShellKeys.Escape) && People.Following != null && !ui.Typing) { People.Following = null; escaped = true; }
        bool keys = !ui.Typing;
        // Ctrl P: play or stop; F2: pause (before Play too); F3: one frame; F4: Editor | Game
        if (keys && input.Tapped(ViewKeys.P) && input.Is(ViewKeys.Ctrl)) { PlayStop(); keys = false; }
        if (keys && input.Tapped(ViewKeys.L) && input.Is(ViewKeys.Ctrl)) { ToggleSaveEdits(); keys = false; }
        if (keys && !viewKeyTaken && input.Tapped(ViewKeys.F4)) SetGameView(!GameView);
        // the run stopped (or someone in the session stopped it) in the Game view: back to the Editor
        if (GameView && ranLastFrame && !Running) SetGameView(false);
        ranLastFrame = Running;
        if (keys && input.Tapped(ViewKeys.F2)) Pause();
        if (keys && input.Tapped(ViewKeys.F3)) StepFrame();
        if (keys && Quit != null && input.Tapped(ViewKeys.Q) && input.Is(ViewKeys.Ctrl)) { Quit(); keys = false; }
        if (keys && input.Tapped(ViewKeys.K) && input.Is(ViewKeys.Ctrl)) { Showing = Menu.Search; chrome.OpenSearch(ui); keys = false; }
        if (keys && !GameView && input.Tapped(ViewKeys.N) && input.Is(ViewKeys.Ctrl | ViewKeys.Shift)) { OpenAdd(); keys = false; }
        // Alt held 0.4 s: every control shows its key
        altHeld = input.Is(ViewKeys.Alt) && !input.Held ? altHeld + input.Dt : 0;
        chrome.ShowKeys = altHeld >= 0.4f;
        if (GameView)
        {
            RunPill();
            if (Showing == Menu.Search) SearchMenu(new Rect(m, m, 0, 0));
            chrome.DrawToasts(ui, input.Dt, screenW, screenH - 72 + 16);
            ConsoleFrame(input, keys);
            ErrorToast(input, screenH - m);
            People.Share(Camera, null, null, default, default, null, true);
            return;
        }

        var selected = Selected();
        if (selected != inspectorAwayFor) inspectorAway = false;
        // a spawned object selected while running opens it too (its live inspector)
        bool spawnedPicked = selected.IsNone && Running && k.Selection.Selected.Count == 1 && k.ActiveScene != null && !k.Scene.Contains(k.Selection.Selected[0]);
        bool inspectorOpen = PinRight || Brush != null || (!selected.IsNone || spawnedPicked || File != null) && !inspectorAway;
        // H, I: the corners' panels; P: the library; Q W E R: the tools; X: local or world
        if (keys && !input.RightHeld && !input.Is(ViewKeys.Ctrl))
        {
            if (input.Tapped(ViewKeys.H)) PinLeft = !PinLeft;
            if (input.Tapped(ViewKeys.I)) SetInspector(!inspectorOpen, selected, ref inspectorOpen);
            if (input.Tapped(ViewKeys.P)) { PinBottom = !PinBottom; ConsoleOpen = false; }
            if (input.Tapped(ViewKeys.Q)) SelectOnly = true;
            if (input.Tapped(ViewKeys.X) && !selected.IsNone) LocalAxes = !LocalAxes;
        }
        leftSlide.Target = PinLeft;
        rightSlide.Target = inspectorOpen;
        bottomSlide.Target = PinBottom;
        leftSlide.Step(input.Dt); rightSlide.Step(input.Dt); bottomSlide.Step(input.Dt);

        if (keys && input.Tapped(ViewKeys.F) && k.ActiveScene != null && !FrameItem()) Camera.FrameObjects(k.Scene, k.Selection.Selected);
        if (keys && !escaped && input.Key(ShellKeys.Escape))
        {
            if (k.Selection.Selected.Count > 0) Commands.Send("select none");
            File = null;
        }
        if (People.Following is { HasView: true } followed)
        {
            Camera.Pivot = followed.Pivot; Camera.Yaw = followed.Yaw; Camera.Pitch = followed.Pitch;
            if (followed.Distance > 0) Camera.Distance = followed.Distance;
        }
        bool cameraBusy = dragAxis < 0 && Camera.Update(input, view, screenW, screenH, false, ui.Typing);
        // moving your own camera stops following, and looking through a scene camera
        if (cameraBusy && People.Following != null && Camera.Active != SceneCamera.Gesture.None) People.Following = null;
        if (cameraBusy && !LookThrough.IsNone && Camera.Active != SceneCamera.Gesture.None) LookThrough = ObjectId.None;
        if (renderer != null && !LookThroughView(renderer)) renderer.SetView(Camera.View, Camera.Projection, Camera.Eye);
        if (keys) Shortcuts(input);
        ToolKeys(input);
        BrushKeys(input);
        SceneOverlay(c, input);
        BrushRing(input);
        // the run pill, top centre, in both views: over the world's gizmos and labels (R5StopToast)
        RunPill();

        // the two corners, each growing down from its header into its panel
        float head = FocusChrome.Head, tall = screenH - 2 * m;
        var left = new Rect(m, m, FocusChrome.Corner, head + (tall - head) * leftSlide.Eased);
        leftShown = left;
        switch (chrome.SceneCorner(ui, left, PinLeft, Showing == Menu.Kettle, Showing == Menu.Scenes, out _))
        {
            case FocusChrome.SceneAction.Menu: OpenKettleMenu(); break;
            case FocusChrome.SceneAction.Scenes: Showing = Showing == Menu.Scenes ? Menu.None : Menu.Scenes; break;
            case FocusChrome.SceneAction.Panel: PinLeft = !PinLeft; break;
        }
        if (leftSlide.Visible) Grown(left, head, true);
        var right = new Rect(screenW - m - FocusChrome.Corner, m, FocusChrome.Corner, head + (tall - head) * rightSlide.Eased);
        switch (chrome.SessionCorner(ui, right, People, inspectorOpen, Showing == Menu.People, Showing == Menu.History, out var sessionHead))
        {
            case FocusChrome.SessionAction.Panel: SetInspector(!inspectorOpen, selected, ref inspectorOpen); break;
            case FocusChrome.SessionAction.People:
                Showing = Showing == Menu.People ? Menu.None : Menu.People;
                break;
            case FocusChrome.SessionAction.Invite: Invite(); break;
            case FocusChrome.SessionAction.History: Showing = Showing == Menu.History ? Menu.None : Menu.History; break;
            case FocusChrome.SessionAction.Share: Showing = Showing == Menu.People ? Menu.None : Menu.People; break;
        }
        if (rightSlide.Visible) Grown(right, head, false);

        // the library over the middle, the game dimmed behind it
        if (bottomSlide.Visible) Library(bottomSlide.Eased, input);
        ConsoleFrame(input, keys);
        if (ShortcutsOpen) ShortcutsWindow();

        // the tool pill at the bottom centre
        chrome.ExtraRowW = Brush != null ? BrushRowW : 0;
        chrome.CameraOpen = Showing == Menu.Camera;
        string tool = chrome.ToolPill(ui, screenW, screenH - 16, PillMain(), ToolId, selected.IsNone || Brush != null ? Array.Empty<PillTools.Tool>() : Tools.WithSelection,
                                      LocalAxes, Snap, Showing == Menu.Tools, PinBottom, out var toolPill, Tools.Always, ConsoleErrors, ConsoleOpen,
                                      pillWords, pillLit);
        if (Brush != null) BrushRow(chrome.ExtraRow);
        BrushWheel(input);
        if (Showing == Menu.Tools) chrome.ToolsMenu(ui, Tools, toolPill);
        else if (Showing == Menu.Camera) CameraMenu();
        else BrushMore(screenW, screenH);
        if (tool is "select" or "move" or "rotate" or "scale" && Brush != null) PutBrushDown();
        switch (tool)
        {
            case "terrain": ToggleTerrain(); break;
            case "library": PinBottom = !PinBottom; ConsoleOpen = false; break;
            case "console": ToggleConsole(); break;
            case "select": SelectOnly = true; break;
            case "move": SelectOnly = false; Tool = GizmoTool.Move; break;
            case "rotate": SelectOnly = false; Tool = GizmoTool.Rotate; break;
            case "scale": SelectOnly = false; Tool = GizmoTool.Scale; break;
            case "local": LocalAxes = !LocalAxes; break;
            case "snap": Snap = !Snap; break;
            case "more": Showing = Showing == Menu.Tools ? Menu.None : Menu.Tools; break;
            case "camera": Showing = Showing == Menu.Camera ? Menu.None : Menu.Camera; break;
            case "frame": if (k.ActiveScene != null) Camera.FrameObjects(k.Scene, k.Selection.Selected); break;
            case "rect" or "measure" or "navmesh" or "wireframe": NotYet(tool); break;
            case "colliders": ShowColliders = !ShowColliders; break;
            case "game cost": MeasureWithoutEditor(); break;
            case "gizmos": HideGizmos = !HideGizmos; break;
            case "speed": NextSpeed(); break;
            case "fov": NextFov(); break;
            case { } other when other.Length > 0: GameTool?.Invoke(other); break;
        }
        if (People.Following is { } following && chrome.FollowBar(ui, screenW, screenH, m + 4, following)) People.Following = null;
        var under = new Rect(m, below, 0, 0);
        switch (Showing)
        {
            case Menu.Scenes:
                switch (chrome.SceneMenu(ui, new Rect(m + 40, m + FocusChrome.Head + 4, 0, 0), OpenScenes, out var scenePath))
                {
                    case FocusChrome.ScenePick.GoTo: Showing = Menu.None; GoToScene(scenePath); break;
                    case FocusChrome.ScenePick.Add: AddScene(scenePath); break;
                    case FocusChrome.ScenePick.Remove: RemoveScene(scenePath); break;
                    case FocusChrome.ScenePick.New: Showing = Menu.None; OpenSceneFile("+new"); break;
                }
                break;
            case Menu.Search: SearchMenu(under); break;
            case Menu.Kettle: KettleMenu(under); break;
            case Menu.Preferences: PreferencesPanel(under); break;
            case Menu.Add: AddMenu(leftSlide.Visible ? new Rect(leftShown.Right + PanelGap, below + 12, 0, 0) : under); break;
            case Menu.History:
                if (versionsTitle == null || !ReferenceEquals(versionsOf, k.ActiveScene)) { versionsOf = k.ActiveScene; versionsTitle = FocusChrome.SceneTitle(k.ActiveScene); }
                Versions.Draw(ui, new Rect(screenW - m - Kettle.Shells.Versions.Width, 62, 0, 0), screenH - below - 70, versionsTitle);
                break;
            case Menu.People:
                switch (chrome.PeopleMenu(ui, sessionHead, People, out var who, out var inviteName))
                {
                    case FocusChrome.PersonAction.Follow or FocusChrome.PersonAction.Watch:
                        People.Following = ReferenceEquals(People.Following, who) ? null : who;
                        Showing = Menu.None;
                        break;
                    case FocusChrome.PersonAction.GoTo:
                        Showing = Menu.None;
                        GoTo(who);
                        break;
                    case FocusChrome.PersonAction.CopyLink: Invite(); break;
                    case FocusChrome.PersonAction.InviteByName: InviteByName(inviteName); break;
                    case FocusChrome.PersonAction.FollowSomeone: FollowSomeone(); break;
                }
                break;
        }
        // a press outside an open menu closes it (and does nothing else: it doesn't deselect)
        if (input.Pressed && Showing is Menu.Kettle or Menu.Scenes or Menu.Search or Menu.History or Menu.Tools or Menu.Add or Menu.People or Menu.Camera or Menu.Preferences && !ui.PointerOverUi) { Showing = Menu.None; menuClosedAt = input.Pointer; }
        bool closing = menuClosedAt.X >= 0;
        if (Showing != Menu.History && Versions.Chosen != 0) Versions.Choose(0);
        if (input.Released || !input.Held) menuClosedAt = new(-1, -1);
        chrome.DrawToasts(ui, input.Dt, screenW, toolPill.Y - 16);
        ErrorToast(input, toolPill.Y - 10);
        PeerNote(input.Dt, leftSlide.Visible ? left.Right + PanelGap : m, screenH - m);
        People.Share(Camera, view.Contains(input.Pointer) && !ui.PointerOverUi ? Camera.Ground(input.Pointer) : null,
                     dragAxis >= 0 ? DragWord : editingNow.field != null ? "editing" : null, Selected(), editingNow.comp, editingNow.field, false);

        if ((!ui.PointerOverUi || dragAxis >= 0) && !cameraBusy && !input.Is(ViewKeys.Alt) && !closing && !PinBottom && !ShortcutsOpen && !ConsoleOpen && !ChangesOpen) ViewOrBrush(input);
        else BrushIdle(input);
        AltPick(input);
    }

    /// <summary>A corner grown into its panel: below the header, a rule, then the scene panel or the inspector,
    /// clipped to what's grown so far.</summary>
    void Grown(Rect panel, float head, bool scene)
    {
        var c = ui.Canvas;
        var body = new Rect(panel.X, panel.Y + head, panel.W, Math.Max(0, panel.H - head));
        if (body.H < 2) return;
        c.Fill(new Rect(body.X + 10, body.Y, body.W - 20, 1), FocusChrome.Separator with { a = 0.16f });
        var was = c.ClipWithin(body);
        ui.Covered = bottomSlide.Visible && placing == null ? LibraryRect(bottomSlide.Eased) : default;   // the library is drawn over the panels
        if (scene) Hierarchy(body); else if (Brush != null) BrushInspector(body); else Inspector(body);
        ui.Covered = default;
        c.Clip(was);
    }

    /// <summary>F2: pause or go on. Before Play it arms the run to start paused (it holds on its first frame).</summary>
    void Pause()
    {
        if (k.Live == null) return;
        bool paused = k.Live.Paused;
        if (k.Session is { Connected: true } s) { if (paused) s.Resume(); else s.Pause(); }
        else Commands.Send(paused ? "resume" : "pause");
    }

    /// <summary>F3: one frame. Stopped, it starts the run paused (Play holds on the first frame); running, it pauses
    /// first, then steps.</summary>
    void StepFrame()
    {
        if (k.Live == null || k.ActiveScene == null) return;
        var shared = k.Session is { Connected: true } s ? s : null;
        if (!Running)
        {
            if (!k.Live.Paused) { if (shared != null) shared.Pause(); else Commands.Send("pause"); }
            PlayStop();
            return;
        }
        if (shared != null) shared.Step(); else Commands.Send("step");
    }

    /// <summary>Running (Play) or stopped: the kernel's (docs/EditorLook.md, fifth round).</summary>
    public bool Running => k.Live?.Running ?? false;

    /// <summary>Ctrl P: Play starts the scene from its base and goes to the Game view; Stop puts it back as it starts
    /// and goes back to the Editor.</summary>
    public void PlayStop()
    {
        if (k.Live == null || k.ActiveScene == null) return;
        // in a shared session Play and Stop are everyone's: the session client runs them on each member's kernel
        var shared = k.Session is { Connected: true } s ? s : null;
        if (!Running)
        {
            if (shared != null) shared.PlayGame(); else Commands.Send("play");
            if (Running || shared != null) SetGameView(true);
            return;
        }
        SetGameView(false);
        NoteUnkept();   // your changes that only reached the run, before Stop throws the run away
        if (shared != null) { shared.StopGame(); OfferUnkept(); }
        else if (Commands.Send("stop")) OfferUnkept();
    }

    /// <summary>History with nothing to save (the clock in the scene selector).</summary>
    public Versions Versions { get; private set; }
    string versionsOf, versionsTitle;

    // ---- presence: the people in the session ----

    /// <summary>Who's here, where they are and what they're doing (from the session, or set by checks).</summary>
    public People People { get; }
    /// <summary>The value you're editing this frame (the inspector sets it).</summary>
    (ObjectId comp, string field) editingNow;
    string DragWord => dragTool switch { GizmoTool.Rotate => "rotating", GizmoTool.Scale => "scaling", _ => "moving" };

    /// <summary>Invite: copies the session's link (once a host gives one).</summary>
    void Invite()
    {
        if (People.Link == null && k.Session is { Role: Role.Owner } owner)
        {
            // an owner in a secure session asks it for an invite; the link is copied once it comes
            owner.RequestInvite();
            inviteWaiting = true;
            chrome.Toasts.Say("Making a link to invite someone...");
            return;
        }
        inviteWaiting = false;
        if (People.Link == null) { NotYet("invite links"); return; }
        Clipboard?.Invoke(People.Link);
        chrome.Toasts.Say("Link copied: anyone with it can join and edit");
    }

    bool inviteWaiting;

    // ---- Invite by name: the session's owner asks it for a link made for that name; it's copied once it comes ----
    string inviteFor;
    int inviteLinksBefore, inviteMessagesBefore;

    void InviteByName(string name)
    {
        if (k.Session is not { } session) { NotYet("inviting by name outside a shared session (Copy invite link shares this one)"); return; }
        if (session.Role != Role.Owner) { chrome.Toasts.Say("Only the session's owner invites people by name"); return; }
        inviteFor = name;
        inviteLinksBefore = session.InviteLinks.Count;
        inviteMessagesBefore = session.Messages.Count;
        session.RequestInvite(Role.Editor, name);
        chrome.Toasts.Say($"Making a link for {name}...");
    }

    /// <summary>Each frame while an invite by name is on its way: copies its link when it comes, or says why not.</summary>
    void InviteArrived()
    {
        if (inviteFor == null || k.Session is not { } session) { inviteFor = null; return; }
        if (session.InviteLinks.Count > inviteLinksBefore)
        {
            Clipboard?.Invoke(session.InviteLinks[^1]);
            chrome.Toasts.Say($"Link for {inviteFor} copied: send it to them");
            inviteFor = null;
        }
        else if (session.Messages.Count > inviteMessagesBefore && session.Messages[^1].Contains("invite", StringComparison.OrdinalIgnoreCase))
        {
            chrome.Toasts.Say(session.Messages[^1]);
            inviteFor = null;
        }
    }

    /// <summary>Follow…: the one other person here, or (several) a word to pick someone from the list.</summary>
    void FollowSomeone()
    {
        Person only = null;
        int others = 0;
        foreach (var p in People.All)
            if (!p.You && !p.Agent && (p.Scene == null || p.Scene == k.ActiveScene)) { only = p; others++; }
        if (others == 1) { People.Following = only; Showing = Menu.None; return; }
        chrome.Toasts.Say(others == 0 ? "Nobody else is in this scene to follow" : "Click someone above to follow them");
    }

    /// <summary>Puts text on the system clipboard (the host sets it).</summary>
    public Action<string> Clipboard;

    /// <summary>The window as borderless fullscreen, or back (the host sets it; F11 does the same).</summary>
    public Action ToggleFullscreen;

    /// <summary>Go to: opens the scene someone is in and frames what they have selected.</summary>
    void GoTo(Person p)
    {
        if (p.Scene != null && p.Scene != k.ActiveScene) OpenSceneFile(p.Scene);
        if (k.ActiveScene != null && p.Selection.Count > 0) Camera.FrameObjects(k.Scene, p.Selection);
        else if (p.HasView) { Camera.Pivot = p.Pivot; Camera.Yaw = p.Yaw; Camera.Pitch = p.Pitch; }
    }

    // someone else's latest change, bottom left, with Put back
    long noteSeq, noteSeen;
    float noteAge;
    string noteText;
    Person noteBy = new();

    void PeerNote(float dt, float m, float bottom)
    {
        var t = k.History.Timeline;
        if (t.Count > 0 && t[^1].Seq != noteSeen)
        {
            var e = t[^1];
            noteSeen = e.Seq;
            if (e.Who == Who.Peer && e.Kind is EntryKind.Shared or EntryKind.Do && e.Deltas.Count > 0)
            {
                var (who, colour, line) = Versions.Describe(e);
                // in a session, revert takes the session's number for the edit: the latest one, as it's just come in
                noteSeq = k.Session?.Seq ?? e.Seq; noteText = line; noteAge = 0;
                noteBy = People.Find(who) ?? new Person { Name = who, Initials = who.Length >= 2 ? who[..2].ToUpperInvariant() : who, Colour = colour };
            }
        }
        if (noteText == null) return;
        noteAge += dt;
        if (noteAge > 8) { noteText = null; return; }
        var c = ui.Canvas;
        float tw = MathF.Ceiling(c.Measure(noteText));
        var r = new Rect(m, bottom - 44, 6 + 28 + 10 + tw + 12 + 84 + 6, 44);
        ui.Panel(r, 18);
        FocusChrome.Avatar(c, new Vector2(r.X + 6 + 14, r.Center.Y), noteBy);
        c.Text(r.X + 44, ui.TextY(r), noteText, Theme.Text);
        var back = new Rect(r.Right - 6 - 84, r.Y + 7, 84, 30);
        ui.Place("put back", back);
        c.RoundFill(back, 10, new Color(1, 1, 1, back.Contains(ui.Input.Pointer) ? 0.24f : 0.14f));
        c.Text(back.X + (back.W - c.Measure("Put back")) / 2, ui.TextY(back), "Put back", Theme.Text);
        if (ui.Clicked(back)) { Commands.Send("revert #" + noteSeq.ToString(CultureInfo.InvariantCulture)); noteText = null; }
    }

    // ---- adding an object: the hierarchy's + (Ctrl Shift N) ----

    static readonly (string label, Icon icon, string with)[] Basics =
    {
        ("Empty", Icon.Empty, ""), ("Cube", Icon.Object, " Shape mesh=cube"), ("Sphere", Icon.Sphere, " Shape mesh=sphere"),
        ("Plane", Icon.Plane, " Shape mesh=plane"), ("Light", Icon.Light, " Light"), ("Camera", Icon.Camera, " Camera"),
        ("Sound", Icon.Sound, " AudioSource"),
    };
    static readonly string[] BasicIds = Basics.Select(b => "add " + b.label).ToArray();
    readonly List<(string path, string name, int uses, string id, string note)> prefabs = new();
    readonly List<int> addBasics = new();
    readonly List<int> addPrefabs = new();
    string addFor, addFilter = "", addWhere, allPrefabs;
    int addPick, prefabCount;
    ObjectId addParent;

    void OpenAdd()
    {
        Showing = Menu.Add;
        addFor = null;
        addWhere = null;
        addPick = 0;
        addFilter = "";
        ui.Focus("add filter");
        // the project's prefabs, the most used in this scene first (an object named as the prefab counts as a use)
        prefabs.Clear();
        if (k.Workspace == null) return;
        var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (k.ActiveScene != null)
            foreach (var o in k.Scene.DepthFirst()) names[Bare(o.Name)] = names.GetValueOrDefault(Bare(o.Name)) + 1;
        foreach (var f in k.Workspace.Files.All)
        {
            if (f.Type != "prefab") continue;
            string file = f.Path[(f.Path.LastIndexOf('/') + 1)..];
            string name = file.EndsWith(".prefab.json", StringComparison.OrdinalIgnoreCase) ? file[..^".prefab.json".Length] : file;
            int uses = names.GetValueOrDefault(name);
            prefabs.Add((f.Path, name, uses, "add " + f.Path, uses > 1 ? $"used {uses}×" : "prefab"));
        }
        prefabs.Sort((a, b) => a.uses != b.uses ? b.uses.CompareTo(a.uses) : string.Compare(a.name, b.name, StringComparison.OrdinalIgnoreCase));
        prefabCount = prefabs.Count;
        allPrefabs = $"All {prefabCount} prefabs...";
    }

    /// <summary>The add menu: a filter, where the object goes, Basic, then From this project (the most used prefabs,
    /// then All prefabs…). Up, Down and Enter work as in search.</summary>
    void AddMenu(Rect at)
    {
        var c = ui.Canvas;
        var input = ui.Input;
        string query = ui.Focused == "add filter" ? ui.Draft : addFilter;
        if (!ReferenceEquals(query, addFor))
        {
            addFor = query;
            addBasics.Clear(); addPrefabs.Clear();
            for (int i = 0; i < Basics.Length; i++) if (query.Length == 0 || Basics[i].label.Contains(query, StringComparison.OrdinalIgnoreCase)) addBasics.Add(i);
            for (int i = 0; i < prefabs.Count && addPrefabs.Count < (query.Length == 0 ? 3 : 6); i++)
                if (query.Length == 0 || prefabs[i].name.Contains(query, StringComparison.OrdinalIgnoreCase)) addPrefabs.Add(i);
            addPick = 0;
        }
        // where it goes: inside the selection, in front of the camera
        var parent = Selected();
        if (parent != addParent || addWhere == null)
        {
            addParent = parent;
            addWhere = parent.IsNone ? "Adds to the scene, in front of the camera" : $"Adds inside {k.Scene.Get(parent).Name}, in front of the camera";
        }
        int rows = addBasics.Count + addPrefabs.Count + (prefabCount > 0 ? 1 : 0);
        if (input.Key(ShellKeys.Down) && rows > 0) addPick = (addPick + 1) % rows;
        if (input.Key(ShellKeys.Up) && rows > 0) addPick = (addPick + rows - 1) % rows;
        const float w = 350, rowH = 35;
        float h = 10 + 36 + 30 + (addBasics.Count > 0 ? 24 + addBasics.Count * rowH : 0)
                  + (prefabCount > 0 ? 24 + (addPrefabs.Count + 1) * rowH : 0) + 8;
        var panel = new Rect(at.X, at.Y, w, MathF.Min(h, screenH - at.Y - 12));
        ui.Panel(panel, 20);
        bool enter = input.Key(ShellKeys.Enter) && ui.Focused == "add filter";
        if (ui.TextField(new Rect(panel.X + 10, panel.Y + 10, w - 20, 36), "add filter", addFilter, out var typed, "Find something to add..."))
            addFilter = typed ?? "";
        else if (typed != null) addFilter = typed;
        var was = c.ClipWithin(panel);
        c.Text(panel.X + 20, panel.Y + 54, addWhere, Theme.Dim);
        float y = panel.Y + 10 + 36 + 30;
        int row = 0, chosen = -1;
        if (addBasics.Count > 0)
        {
            c.Text(panel.X + 20, y + 5, "BASIC", Theme.Dim);
            y += 24;
            foreach (int i in addBasics)
            {
                var r = new Rect(panel.X + 10, y, w - 20, rowH - 2);
                if (FocusChrome.ItemRow(ui, r, Basics[i].icon, Basics[i].label, i == 0 && query.Length == 0 ? "Ctrl Shift N" : null, BasicIds[i], row == addPick)) chosen = row;
                y += rowH; row++;
            }
        }
        if (prefabCount > 0)
        {
            c.Text(panel.X + 20, y + 5, "FROM THIS PROJECT", Theme.Dim);
            y += 24;
            foreach (int i in addPrefabs)
            {
                var r = new Rect(panel.X + 10, y, w - 20, rowH - 2);
                var p = prefabs[i];
                if (FocusChrome.ItemRow(ui, r, Icon.Object, p.name, p.note, p.id, row == addPick)) chosen = row;
                y += rowH; row++;
            }
            if (FocusChrome.ItemRow(ui, new Rect(panel.X + 10, y, w - 20, rowH - 2), Icon.Library, allPrefabs, "P", "add all prefabs", row == addPick)) chosen = row;
        }
        c.Clip(was);
        if (enter && chosen < 0 && rows > 0) chosen = Math.Clamp(addPick, 0, rows - 1);
        if (chosen < 0) return;
        Showing = Menu.None;
        ui.Unfocus();
        if (chosen < addBasics.Count) AddObject(Basics[addBasics[chosen]].label, Basics[addBasics[chosen]].with, null);
        else if (chosen - addBasics.Count < addPrefabs.Count) AddObject(null, null, prefabs[addPrefabs[chosen - addBasics.Count]].path);
        else
        {
            // all prefabs: the project window, at the prefabs' folder
            PinBottom = true; BottomTab = 0; LibraryCategory = 1; LibraryFolder = null;
            if (prefabs.Count > 0) { var first = prefabs[0].path; int slash = first.LastIndexOf('/'); Folder = slash < 0 ? "" : first[..slash]; }
        }
    }

    /// <summary>Adds a basic object (<paramref name="name"/> with <paramref name="with"/>'s components) or places a
    /// prefab, inside the selection, in front of the camera; then selects it.</summary>
    void AddObject(string name, string with, string prefab)
    {
        if (k.ActiveScene == null) return;
        var parent = Selected();
        // in front of the camera: where the view's middle meets the ground, if near, else 6 m ahead
        var at = Camera.Eye + Camera.Forward * 6;
        if (WorldAt(new Vector2(screenW / 2, screenH / 2)) is { } g && Vector3.Distance(g, Camera.Eye) < 40) at = g;
        var local = at;
        if (!parent.IsNone && Matrix4x4.Invert(Placement.World(k.Scene, parent), out var toParent)) local = Vector3.Transform(at, toParent);
        local = Round(local);
        string inside = parent.IsNone ? "" : " in " + Ref(parent);
        bool ok = prefab != null
            ? Commands.Send($"place {Lines.Quote(prefab)}{inside} at {Lines.V(local)}")
            : Commands.Send($"create {name}{inside} with Transform localPosition={Lines.V(local)}{with}");
        if (!ok) return;
        string answer = Commands.LastAnswer;
        int hash = answer.IndexOf('#');
        if (hash >= 0)
        {
            int end = answer.IndexOf(' ', hash);
            Commands.Send("select " + (end < 0 ? answer[hash..] : answer[hash..end]));
        }
    }
    Vector2 menuClosedAt = new(-1, -1);

    /// <summary>A host's own tool chosen in the pill (From this game: Sculpt terrain, Paint and scatter …).</summary>
    public event Action<string> GameTool;

    readonly HashSet<string> notYet = new();
    void NotYet(string what)
    {
        Toasts.Say($"{what}: not yet");
        if (notYet.Add(what)) Log.Info($"not yet: the {what} tool");
    }

    void SetInspector(bool open, ObjectId selected, ref bool inspectorOpen)
    {
        if (open) { inspectorAway = false; if (selected.IsNone && File == null) PinRight = true; }
        else { PinRight = false; inspectorAway = true; inspectorAwayFor = selected; }
        inspectorOpen = open;
    }

    bool ranLastFrame;
    float altHeld;

    SceneRenderer frameRenderer;

    void SetGameView(bool game)
    {
        if (game == GameView) return;
        GameView = game;
        Showing = Menu.None;
        if (game) frameRenderer?.UseSceneCamera();
    }

    void SearchMenu(Rect under)
    {
        if (chrome.Search(ui, under, SearchActions) is not { } f) return;
        Showing = Menu.None;
        switch (f.Kind)
        {
            case FoundKind.Object:
                if (k.ActiveScene != null && k.Scene.Contains(f.Object))
                {
                    Commands.Send("select " + Ref(f.Object));
                    Camera.FrameObjects(k.Scene, k.Selection.Selected);
                }
                break;
            case FoundKind.Asset:
                if (f.Target.EndsWith(".scene.json", StringComparison.OrdinalIgnoreCase)) OpenSceneFile(f.Target);
                else { ShowFile(f.Target); PinBottom = true; }
                break;
            default: Do(f.Target); break;
        }
    }

    /// <summary>A search's Do: a command line, or one of the shell's own '!' actions.</summary>
    void Do(string line)
    {
        switch (line)
        {
            case "!pause": Commands.Send(k.Live?.Paused ?? true ? "resume" : "pause"); break;
            case "!from start": PlayFromStart(); break;
            case "!hierarchy": PinLeft = true; break;
            case "!inspector": PinRight = true; inspectorAway = false; break;
            case "!project": PinBottom = true; BottomTab = 0; break;
            case "!console": ToggleConsole(true); break;
            case "!play": PlayStop(); break;
            case "!undo": UndoMine(redo: false); break;
            case "!measure": MeasureWithoutEditor(); break;
            case "!redo": UndoMine(redo: true); break;
            case "!changes": if (Panels == PanelMode.Focus) OpenChanges(); else { PinBottom = true; BottomTab = 2; } break;
            case "!top-down": Camera.TopDown = !Camera.TopDown; break;
            case "!frame": if (k.ActiveScene != null) Camera.FrameObjects(k.Scene, k.Selection.Selected); break;
            case "!checkpoint": Showing = Menu.History; break;
            case "!fullscreen": ToggleFullscreen?.Invoke(); break;
            default: chrome.Run(line); break;
        }
    }

    /// <summary>Opens a scene from the selector (the game follows), or makes a new one ("+new").</summary>
    // ---- the open scenes (EditorSpec 4.1; the kernel's set): one goes alone, + adds one alongside, − takes one out ----

    static readonly List<string> noScenes = new();

    /// <summary>The scenes open in the hierarchy, in the order they opened; the active one (where edits go) among them.</summary>
    public IReadOnlyList<string> OpenScenes => k.Workspace?.OpenScenes ?? noScenes;

    /// <summary>A scene's name clicked: it opens alone, closing the others.</summary>
    public void GoToScene(string path)
    {
        if (path != k.ActiveScene && !Commands.Send("open " + Lines.Quote(path))) return;
        foreach (var other in OpenScenes.ToArray()) if (other != path) Commands.Send("close " + Lines.Quote(other));
    }

    /// <summary>+: the scene joins the open ones (its objects listed under its own header).</summary>
    public void AddScene(string path)
    {
        if (!OpenScenes.Contains(path)) Commands.Send($"open {Lines.Quote(path)} additive");
    }

    /// <summary>−: the scene leaves the open ones (not the last one). The active one hands over to the first left.</summary>
    public void RemoveScene(string path)
    {
        var open = OpenScenes;
        if (open.Count <= 1 || !open.Contains(path)) return;
        if (path == k.ActiveScene && !Commands.Send("open " + Lines.Quote(open[0] == path ? open[1] : open[0]))) return;
        Commands.Send("close " + Lines.Quote(path));
    }

    void OpenSceneFile(string path)
    {
        if (path == "+new")
        {
            string name = "scenes/New scene.scene.json";
            for (int i = 2; k.Workspace?.Files.Get(name) != null; i++) name = $"scenes/New scene {i}.scene.json";
            string json = SceneFormat.Write(new SceneData());
            if (!Commands.Send($"file create {Lines.Quote(name)} {System.Text.Json.JsonSerializer.Serialize(json)}")) return;
            path = name;
        }
        GoToScene(path);
    }

    void Shortcuts(in ShellInput input)
    {
        if (input.Key(ShellKeys.Ctrl | ShellKeys.Z)) UndoMine(redo: input.Key(ShellKeys.Shift));
        else if (input.Key(ShellKeys.Ctrl | ShellKeys.Y)) UndoMine(redo: true);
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

    /// <summary>Shift-click: adds the object to the selection, or takes it out.</summary>
    void ToggleSelected(ObjectId id)
    {
        var sel = k.Selection.Selected;
        var sb = new System.Text.StringBuilder("select");
        bool had = false;
        foreach (var s in sel) { if (s == id) { had = true; continue; } if (k.Scene.Contains(s)) sb.Append(' ').Append(Ref(s)); }
        if (!had) sb.Append(' ').Append(Ref(id));
        Commands.Send(sb.Length == "select".Length ? "select none" : sb.ToString());
    }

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
            if (change == SceneChange.Moves && ReposeAll(scene)) return;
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

    /// <summary>Follows every moved object (a loop, not a lambda: a captured scene would cost a closure on every call).</summary>
    bool ReposeAll(SceneData scene)
    {
        foreach (var id in pickMoved) if (!Repose(scene, id)) return false;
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
        if (BrushAltPick(input.Pointer)) return;   // Set height: Alt-click picks the height under it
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
        lastPickT = bestT;
        return best;
    }

    /// <summary>How far along the ray the last <see cref="PickAt"/> hit (MaxValue: nothing).</summary>
    float lastPickT = float.MaxValue;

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
    /// <summary>An object's box on screen: for a group (a pine: an empty root with a trunk and a crown) the union of
    /// its parts, so the box covers all of it, not only the root's unit cube at its base.</summary>
    public Rect? BoxOnScreen(ObjectId id) => ScreenBox(id);

    Rect? ScreenBox(ObjectId id)
    {
        var o = k.Scene.Get(id);
        Rect box = default; bool any = false;
        // while running, what the game built under it (a horse's rig, made at Start) counts as part of it
        bool built = Running && k.Live is { } lv0 && lv0.Exists(id) && SpawnedUnder(id, ref box, ref any);
        if (built)
        {
            // its own renderer if it has one (not the unit cube standing in for nothing drawn)
            if (RendererBox(id) is { } rb && ScreenBoxOf(rb) is { } own) Add(ref box, ref any, own);
        }
        else if (o == null || o.Children.Count == 0) return ScreenBoxOf(OwnBox(id));
        else if (o.Components.Count > 1) { if (ScreenBoxOf(OwnBox(id)) is not { } own) return null; Add(ref box, ref any, own); }
        if (o != null)
            foreach (var child in o.Children)
                if (ScreenBox(child) is { } part) Add(ref box, ref any, part);
        return any ? box : ScreenBoxOf(OwnBox(id));
    }

    static void Add(ref Rect box, ref bool any, Rect part) { box = any ? Union(box, part) : part; any = true; }

    /// <summary>Adds the screen boxes of what the game spawned under a running object (and under those, all the way
    /// down) that draws something; whether any did.</summary>
    bool SpawnedUnder(ObjectId id, ref Rect box, ref bool any, int depth = 0)
    {
        if (depth >= 32) return false;
        while (spawnedKids.Count <= depth) spawnedKids.Add(new List<ObjectId>());
        var kids = spawnedKids[depth];
        k.Live.SpawnedChildren(id, kids);
        bool found = false;
        foreach (var child in kids)
        {
            if (!k.Live.ActiveSelf(child)) continue;
            // a part drawn so small it is nothing (a line not drawn yet, its points all at one place) doesn't count
            if (RendererBox(child, enabledOnly: true) is { } rb && Vector3.Transform(Vector3.One, rb) - Vector3.Transform(Vector3.Zero, rb) is var d && d.Length() > 0.05f
                && ScreenBoxOf(rb) is { } part) { Add(ref box, ref any, part); found = true; }
            if (SpawnedUnder(child, ref box, ref any, depth + 1)) found = true;
        }
        return found;
    }
    /// <summary>Each depth's spawned children while <see cref="SpawnedUnder"/> walks (no allocation once grown).</summary>
    readonly List<List<ObjectId>> spawnedKids = new();

    /// <summary>The selected spawned object's dashed box and tag as last drawn in the view (null: none drawn).</summary>
    public (Rect box, string tag)? SpawnedShown { get; private set; }
    /// <summary>The inspector's subtitle as last built ("Bard.prefab · Overworld › Player", "spawned at 01:52 by Bard").</summary>
    public string InspectorSubtitle => model?.Where;

    /// <summary>The selection in the world (EditorSpec 4.8): a 2 px `accent` outline, radius 10, with a soft glow
    /// (0 0 14px accent at 53 %) around it.</summary>
    static void SelectionOutline(UiCanvas c, Rect box)
    {
        var accent = Theme.Accent;
        for (int i = 1; i <= 6; i++)
        {
            float g = i * 2;
            c.RoundOutline(new Rect(box.X - g, box.Y - g, box.W + 2 * g, box.H + 2 * g), 10 + g, accent with { a = 0.53f * 0.32f * (1 - i / 7f) }, 2);
        }
        c.RoundOutline(box, 10, accent, 2);
    }

    void RunPill()
    {
        switch (chrome.RunPill(ui, screenW, FocusChrome.Margin, GameView, out runPillRect))
        {
            case FocusChrome.SessionAction.Pause: Pause(); break;
            case FocusChrome.SessionAction.Play or FocusChrome.SessionAction.Stop: PlayStop(); break;
            case FocusChrome.SessionAction.Step: StepFrame(); break;
            case FocusChrome.SessionAction.Editor: SetGameView(false); break;
            case FocusChrome.SessionAction.Game: SetGameView(true); break;
        }
    }
    Rect runPillRect;
    ObjectId spawnedTagOf;
    string spawnedTag;

    /// <summary>A spawned object's box on screen (from its renderer), and its tag made once per selection; null when it
    /// isn't one or has nothing drawn.</summary>
    Rect? SpawnedBox(ObjectId id)
    {
        if (!Running || k.Scene.Contains(id) || k.Live?.Spawned(id) != true) return null;
        Rect sb;
        if (RendererBox(id) is { } box && ScreenBoxOf(box) is { } fits) sb = fits;
        else if (k.Live.TryWorld(id, out var at) && ScreenOf(at.Translation) is { } p) sb = new Rect(p.X - 14, p.Y - 14, 28, 28);   // nothing drawn to box (a particle effect): a small box at its place
        else return null;
        if (id != spawnedTagOf) { spawnedTagOf = id; spawnedTag = k.Live.Name(id) + " · spawned"; }
        return sb;
    }

    /// <summary>An object's own box: what its renderer draws (the running game's Renderer.localBounds: a wall's mesh
    /// is metres long at scale 1), else its Transform's unit cube.</summary>
    Matrix4x4 OwnBox(ObjectId id) => RendererBox(id) ?? Placement.World(k.Scene, id);

    /// <summary>The unit cube's matrix onto the box its renderer draws, in the world; null without a renderer with
    /// bounds (an empty, a light, the game not built yet).</summary>
    Matrix4x4? RendererBox(ObjectId id) => RendererBox(id, false);
    Matrix4x4? RendererBox(ObjectId id, bool enabledOnly)
    {
        if (k.Live is not { } lv || !lv.TryLocalBounds(id, enabledOnly, out var center, out var bsize)) return null;
        if (bsize.X <= 0 && bsize.Y <= 0 && bsize.Z <= 0) return null;
        // a flat thing (a plane, a quad) still gets a thin box
        var size = Vector3.Max(bsize, new Vector3(0.01f));
        // where it is: the scene's place for its own objects (as edited), the running game's for what it spawned
        var world = Placement.World(k.Scene, id);
        if (!k.Scene.Contains(id) && lv.TryWorld(id, out var w)) world = w;
        return Matrix4x4.CreateScale(size) * Matrix4x4.CreateTranslation(center) * world;
    }

    Rect? ScreenBoxOf(Matrix4x4 m)
    {
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        for (int i = 0; i < 8; i++)
        {
            var corner = new Vector3((i & 1) == 0 ? -0.5f : 0.5f, (i & 2) == 0 ? -0.5f : 0.5f, (i & 4) == 0 ? -0.5f : 0.5f);
            if (ScreenOf(Vector3.Transform(corner, m)) is not { } s) return null;
            x0 = MathF.Min(x0, s.X); y0 = MathF.Min(y0, s.Y); x1 = MathF.Max(x1, s.X); y1 = MathF.Max(y1, s.Y);
        }
        return new Rect(x0, y0, x1 - x0, y1 - y0);
    }

    readonly Vector3[] axesNow = (Vector3[])Gizmo.Axes.Clone();
    /// <summary>The handles' axes: the world's, or with <see cref="LocalAxes"/> the selection's own (held while a
    /// handle is dragged).</summary>
    Vector3[] Axes => axesNow;

    void AimAxes(ObjectId id)
    {
        if (dragAxis >= 0) return;
        bool local = LocalAxes && Panels == PanelMode.Focus && !id.IsNone;
        var world = local ? HandleWorld(id) : Matrix4x4.Identity;
        for (int i = 0; i < 3; i++)
            axesNow[i] = local && Gizmo.LocalAxis(world, i) is var a && a.LengthSquared() > 1e-8f ? Vector3.Normalize(a) : Gizmo.Axes[i];
    }
    /// <summary>The handles' length in metres at the selection, set each frame so they're the same size on screen
    /// (80 points) however near or far the camera is; held still while a handle is dragged.</summary>
    float GizmoLength = 1;
    const float GizmoPoints = 80;

    float LengthAt(Vector3 at)
    {
        if (Camera.TopDown) return GizmoPoints / Camera.Zoom2D;
        float depth = MathF.Max(0.1f, Vector3.Dot(at - Camera.Eye, Camera.Forward));
        return GizmoPoints * 2 * depth * MathF.Tan(Camera.Fov * MathF.PI / 360) / MathF.Max(1, view.H);
    }

    void SceneOverlay(UiCanvas c, in ShellInput input)
    {
        c.Clip(view);
        if (k.ActiveScene == null) { c.Text(view.X + 12, view.Y + 12, "No scene open: open one from the Project window.", Theme.Dim); c.NoClip(); return; }
        // a metre grid on the ground around the pivot, then the axes
        if (!HideGizmos && !OwnGround) GroundGrid.Draw(c, Camera, view, 1);
        if (ShowColliders) Colliders(c);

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
        {
            // hover (EditorSpec 4.8): a 1.5 px dashed white outline and a plain white label
            FocusChrome.Dashed(c, hb, Color.white with { a = 0.9f }, 5, 4, 1.5f);
            if (Selected() != hover && k.Scene.Contains(hover)) c.Text(hb.X, hb.Bottom + 6, k.Scene.Get(hover).Name, Theme.Text);
        }
        var id = Selected();
        SpawnedShown = null;
        // a spawned object selected (EditorSpec 4.8, R10Spawned): its outline dashed, its tag "Arrow · spawned"
        if (id.IsNone && k.Selection.Selected.Count == 1 && SpawnedBox(k.Selection.Selected[0]) is { } spawnedBox)
        {
            FocusChrome.Dashed(c, spawnedBox, Theme.Accent, 7, 5, 2);
            FocusChrome.Tag(c, spawnedBox.X, spawnedBox.Bottom + 6, spawnedTag, Theme.Accent);
            SpawnedShown = (spawnedBox, spawnedTag);
        }
        if (!id.IsNone)
        {
            var world = HandleWorld(id);
            var origin = world.Translation;
            bool mine = dragAxis >= 0 && id == dragging;
            var at = origin + (mine && dragTool == GizmoTool.Move ? dragDelta : Vector3.Zero);
            if (ItemOf(id) && ItemScreenBox(input) is { } ib)
            {
                c.Outline(ib, Theme.Accent, 2);
                c.Text(ib.X, ib.Bottom + 3, item.Label, Theme.Text);
            }
            else if (ScreenBox(id) is { } sb)
            {
                SelectionOutline(c, sb);
                if (People.Shared) FocusChrome.Tag(c, sb.X, sb.Bottom + 6, People.You.SelectionTag(id, k.Scene.Get(id).Name), People.You.Colour);
                else FocusChrome.Tag(c, sb.X, sb.Bottom + 6, k.Scene.Get(id).Name, Theme.Accent);
            }
            if (!mine) GizmoLength = LengthAt(at);
            AimAxes(id);
            if (!NoHandles && ScreenOf(at) is { } o) Handles(c, input, world, at, o, mine);
        }
        // the rest of several selected: outlined too (the handles stay on the first)
        var all = k.Selection.Selected;
        for (int i = 1; i < all.Count; i++)
            if (k.Scene.Contains(all[i]) && ScreenBox(all[i]) is { } ob) SelectionOutline(c, ob);
        if (People.Shared) Others(c);
        // History's chosen row: what changed since then, outlined in your colour
        if (Showing == Menu.History && Versions.Chosen != 0)
            foreach (var since in Versions.Since)
            {
                var now = k.Scene.Contains(since) ? ScreenBox(since) : null;
                if (now is { } box) c.Outline(box, Kettle.Shells.Versions.You with { a = 0.8f }, 1.5f);
                // the preview: where it was then, a dashed ghost (and a line to where it is now)
                if (Versions.Past?.Get(since) == null) continue;
                var then = Placement.World(Versions.Past, since).Translation;
                if (ScreenOf(then) is not { } ts) continue;
                if (now is { } nb && ScreenOf(Placement.World(k.Scene, since).Translation) is { } ns)
                {
                    var d = ts - ns;
                    if (d.LengthSquared() < 4) continue;
                    var ghost = new Rect(nb.X + d.X, nb.Y + d.Y, nb.W, nb.H);
                    FocusChrome.Dashed(c, ghost, new Color(1, 1, 1, 0.85f));
                    c.Line(ghost.Center, nb.Center, new Color(1, 1, 1, 0.5f), 1);
                }
                else FocusChrome.Dashed(c, new Rect(ts.X - 18, ts.Y - 18, 36, 36), new Color(1, 1, 1, 0.85f));
            }
        c.NoClip();
    }

    /// <summary>The others in this scene: their selections outlined in their colour and tagged, an agent's area
    /// dashed with what it's doing, and their pointers.</summary>
    void Others(UiCanvas c)
    {
        for (int i = 1; i < People.All.Count; i++)
        {
            var p = People.All[i];
            if (!p.Online || p.Scene != null && p.Scene != k.ActiveScene) continue;
            if (p.Agent)
            {
                // its area: what it said it works on (objects, or a box in the world), else round everything it has in hand
                Rect area = default;
                bool any = false;
                if (p.HasBox)
                    for (int corner = 0; corner < 8; corner++)
                    {
                        var w = new Vector3((corner & 1) == 0 ? p.BoxMin.X : p.BoxMax.X, (corner & 2) == 0 ? p.BoxMin.Y : p.BoxMax.Y, (corner & 4) == 0 ? p.BoxMin.Z : p.BoxMax.Z);
                        if (ScreenOf(w) is not { } sc) continue;
                        var pt = new Rect(sc.X, sc.Y, 0, 0);
                        area = any ? Union(area, pt) : pt; any = true;
                    }
                foreach (var a in p.Area.Count > 0 ? p.Area : p.Selection)
                    if (k.Scene.Contains(a) && ScreenBox(a) is { } ab) { area = any ? Union(area, ab) : ab; any = true; }
                if (any)
                {
                    area = new Rect(area.X - 8, area.Y - 8, area.W + 16, area.H + 16);
                    c.RoundFill(area, 10, p.Colour with { a = 0.08f });
                    FocusChrome.Dashed(c, area, p.Colour);
                    AgentBar(c, p, area.X, area.Bottom + 8);
                }
            }
            else
                foreach (var s in p.Selection)
                    if (k.Scene.Contains(s) && ScreenBox(s) is { } box)
                    {
                        c.Outline(box, p.Colour, 2);
                        FocusChrome.Tag(c, box.X, box.Bottom + 4, p.SelectionTag(s, k.Scene.Get(s).Name), p.Colour);
                        break;
                    }
            if (p.Pointer is { } at && ScreenOf(at) is { } sp && view.Contains(sp)) FocusChrome.Cursor(c, sp, p);
        }
    }

    static Rect Union(Rect a, Rect b)
    {
        float x = MathF.Min(a.X, b.X), y = MathF.Min(a.Y, b.Y);
        return new Rect(x, y, MathF.Max(a.Right, b.Right) - x, MathF.Max(a.Bottom, b.Bottom) - y);
    }

    string agentLine, agentLineFor;
    float agentProgressFor = -2;

    /// <summary>"Agent · scattering flowers 62% · Stop" under an agent's area.</summary>
    void AgentBar(UiCanvas c, Person p, float x, float y)
    {
        if (!ReferenceEquals(agentLineFor, p.Doing) || agentProgressFor != p.Progress)
        {
            agentLineFor = p.Doing; agentProgressFor = p.Progress;
            agentLine = p.Name + (p.Doing != null ? " · " + p.Doing : "") + (p.Progress >= 0 ? $"  {(int)(p.Progress * 100)}%" : "");
        }
        float tw = MathF.Ceiling(c.Measure(agentLine));
        var bar = new Rect(x, y, 6 + 22 + 8 + tw + 10 + 50 + 4, 34);
        ui.Panel(bar, 14);
        FocusChrome.Avatar(c, new Vector2(bar.X + 6 + 11, bar.Center.Y), p, 10);
        c.Text(bar.X + 36, ui.TextY(bar), agentLine, Theme.Text);
        var stop = new Rect(bar.Right - 4 - 50, bar.Y + 4, 50, 26);
        ui.Place("stop agent", stop);
        c.RoundFill(stop, 9, new Color(1, 1, 1, stop.Contains(ui.Input.Pointer) ? 0.24f : 0.14f));
        c.Text(stop.X + (stop.W - c.Measure("Stop")) / 2, ui.TextY(stop), "Stop", Theme.Text);
        if (ui.Clicked(stop))
        {
            if (k.Session is { Role: Role.Owner } s) { s.Stop(p.Name); chrome.Toasts.Say($"Stopped {p.Name}"); }
            else NotYet("stopping an agent (owners stop agents)");
        }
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
            var origin = HandleWorld(id).Translation;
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
        return Snapping(input) ? MathF.Round(d / 15) * 15 : MathF.Round(d, 1);
    }

    /// <summary>Whether a drag snaps: Ctrl held, or Snap on in the tool pill.</summary>
    bool Snapping(in ShellInput input) => input.Is(ViewKeys.Ctrl) || Snap && Panels == PanelMode.Focus;
    /// <summary>The Select tool in focus mode: picking only.</summary>
    bool NoHandles => SelectOnly && Panels == PanelMode.Focus;
    const float SnapStep = 0.25f;

    /// <summary>What the pointer has hold of (checks read it): a gizmo handle ("dragging"), a hierarchy row ("row"), or nothing ("").</summary>
    public string DragState => dragAxis >= 0 ? "dragging" : rowDragging ? "row" : "";

    void ViewInput(in ShellInput input)
    {
        var id = Selected();
        if (input.Pressed && view.Contains(input.Pointer))
        {
            // a gizmo handle first, then picking
            int axis = id.IsNone || NoHandles ? -1 : HandleAt(input.Pointer, id);
            if (axis >= 0 && Lines.LockedBy(k, id) is { } by) Commands.LastRefusal($"{k.Scene.Get(id).Name} is locked by {by}");
            else if (axis >= 0)
            {
                dragAxis = axis; dragTool = Tool; dragging = id; dragStart = input.Pointer; dragDelta = Vector3.Zero;
                dragOrigin = HandleWorld(id).Translation;
                var t = k.Scene.Get(id).GetComponent("Transform");
                dragEuler = Vector3.Zero; dragScaleFrom = Vector3.One; dragScale = Vector3.One; dragTurn = 0;
                dragNow = HandleLive(id) && k.Live.TryLocal(id, out dragEuler, out dragScaleFrom);
                if (!dragNow)
                {
                    t?.Get("localRotation")?.TryVector3(out dragEuler);
                    if (t?.Get("localScale") is { } sv) sv.TryVector3(out dragScaleFrom);
                }
                if (ItemOf(id)) { dragScaleFrom = new Vector3(item.Scale); dragNow = false; }
                if (ScreenOf(dragOrigin) is { } o) lastAngle = Gizmo.Angle(input.Pointer - o);
                if (dragTool == GizmoTool.Rotate) turnSense = Gizmo.ScreenSense(Camera, dragOrigin, Axes[axis], GizmoLength);
                Commands.Send("lock " + Ref(id));
            }
            else
            {
                // the unit holding what was hit; again on what holds the selection, one level deeper (see Picking)
                var picked = PickAt(input.Pointer);
                // a scattered item (a tree of a ScatterField) nearer than any object: that item
                if (!input.Is(ViewKeys.Shift) && PickItem(input.Pointer)) return;
                var hit = Picking.Choose(OpenScene, picked, k.Selection.Selected);
                if (hit.IsNone) { if (k.Selection.Selected.Count > 0 && !input.Is(ViewKeys.Shift)) Commands.Send("select none"); }
                else if (input.Is(ViewKeys.Shift)) ToggleSelected(hit);
                else if (k.Selection.Selected.Count != 1 || k.Selection.Selected[0] != hit) Commands.Send("select " + Ref(hit));
            }
        }
        if (dragAxis < 0) return;
        if (k.ActiveScene == null || !k.Scene.Contains(dragging)) { dragAxis = -1; return; }
        var origin = ScreenOf(dragOrigin);
        switch (dragTool)
        {
            case GizmoTool.Move:
                if (dragAxis == 3)
                {
                    if (OnPlane(Ray(dragStart), dragOrigin.Y) is { } a && OnPlane(Ray(input.Pointer), dragOrigin.Y) is { } b) dragDelta = b - a;
                    if (Snapping(input)) dragDelta = new Vector3(MathF.Round(dragDelta.X / SnapStep) * SnapStep, 0, MathF.Round(dragDelta.Z / SnapStep) * SnapStep);
                }
                else if (origin is { } o && ScreenOf(dragOrigin + Axes[dragAxis] * GizmoLength) is { } e)
                {
                    var along = e - o;
                    float pixels = along.Length();
                    if (pixels > 2)
                    {
                        float dist = Vector2.Dot(input.Pointer - dragStart, along / pixels) / pixels * GizmoLength;
                        if (Snapping(input)) dist = MathF.Round(dist / SnapStep) * SnapStep;
                        dragDelta = Axes[dragAxis] * dist;
                    }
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
                    if (Snapping(input)) f = MathF.Max(0.1f, MathF.Round(f * 10) / 10);
                    dragScale = new Vector3(f);
                }
                else if (origin is { } so && ScreenOf(dragOrigin + Gizmo.LocalAxis(HandleWorld(dragging), dragAxis) * GizmoLength) is { } se)
                {
                    var along = se - so;
                    float pixels = along.Length();
                    if (pixels > 2)
                    {
                        float f = MathF.Max(0.01f, 1 + Vector2.Dot(input.Pointer - dragStart, along / pixels) / pixels);
                        if (Snapping(input)) f = MathF.Max(0.1f, MathF.Round(f * 10) / 10);
                        dragScale = dragAxis == 0 ? new Vector3(f, 1, 1) : dragAxis == 1 ? new Vector3(1, f, 1) : new Vector3(1, 1, f);
                    }
                }
                break;
        }
        if (!input.Released) return;
        // a click on the handle at the middle (no drag) is a click on the object: one level deeper (see Picking)
        bool click = dragAxis == 3 && Vector2.Distance(dragStart, input.Pointer) <= 4;
        // one command for the whole drag
        if (!click && ItemOf(dragging)) CommitItem(input);   // the ghost drawn while dragging becomes the field's one change
        else if (!click)
        switch (dragTool)
        {
            case GizmoTool.Move when dragDelta.Length() > 1e-3f:
            {
                // the new world position, into the parent's space
                Matrix4x4.Invert(HandleParentWorld(dragging), out var toLocal);
                var local = Vector3.Transform(dragOrigin + dragDelta, toLocal);
                local = new Vector3(MathF.Round(local.X, 2), MathF.Round(local.Y, 2), MathF.Round(local.Z, 2));
                if (dragNow && Saves(dragging))
                {
                    // saving its edits: the scene keeps your move (its own place moved as far), not where the game had taken it
                    Matrix4x4.Invert(Placement.ParentWorld(k.Scene, dragging), out var baseToLocal);
                    var kept = Vector3.Transform(Placement.World(k.Scene, dragging).Translation + dragDelta, baseToLocal);
                    Commands.Send($"set {Ref(dragging)}.Transform.localPosition {Lines.V(new Vector3(MathF.Round(kept.X, 2), MathF.Round(kept.Y, 2), MathF.Round(kept.Z, 2)))}");
                }
                SendEdit(dragNow ? "now" : "set", $"{Ref(dragging)}.Transform.localPosition", Lines.V(local));
                break;
            }
            case GizmoTool.Rotate when MathF.Abs(TurnDegrees(input)) > 0.05f:
            {
                var euler = Gizmo.Turned(dragEuler, HandleParentWorld(dragging), Axes[dragAxis], TurnDegrees(input));
                if (dragNow && Saves(dragging))
                {
                    var t = k.Scene.Get(dragging).GetComponent("Transform");
                    var baseEuler = t?.Get("localRotation") is { } rv && rv.TryVector3(out var be) ? be : Vector3.Zero;
                    Commands.Send($"set {Ref(dragging)}.Transform.localRotation {Lines.V(Gizmo.Turned(baseEuler, Placement.ParentWorld(k.Scene, dragging), Axes[dragAxis], TurnDegrees(input)))}");
                }
                SendEdit(dragNow ? "now" : "set", $"{Ref(dragging)}.Transform.localRotation", Lines.V(euler));
                break;
            }
            case GizmoTool.Scale when Vector3.Distance(dragScale, Vector3.One) > 1e-3f:
            {
                var s = dragScaleFrom * dragScale;
                s = new Vector3(MathF.Round(s.X, 3), MathF.Round(s.Y, 3), MathF.Round(s.Z, 3));
                if (dragNow && Saves(dragging))
                {
                    var t = k.Scene.Get(dragging).GetComponent("Transform");
                    var baseScale = t?.Get("localScale") is { } sv && sv.TryVector3(out var bs) ? bs : Vector3.One;
                    var ks = baseScale * dragScale;
                    Commands.Send($"set {Ref(dragging)}.Transform.localScale {Lines.V(new Vector3(MathF.Round(ks.X, 3), MathF.Round(ks.Y, 3), MathF.Round(ks.Z, 3)))}");
                }
                SendEdit(dragNow ? "now" : "set", $"{Ref(dragging)}.Transform.localScale", Lines.V(s));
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
        if (ui.Typing || input.RightHeld || dragAxis >= 0 || input.Is(ViewKeys.Ctrl)) return;
        if (input.Tapped(ViewKeys.W)) { Tool = GizmoTool.Move; SelectOnly = false; }
        else if (input.Tapped(ViewKeys.E)) { Tool = GizmoTool.Rotate; SelectOnly = false; }
        else if (input.Tapped(ViewKeys.R)) { Tool = GizmoTool.Scale; SelectOnly = false; }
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
        bool paused = k.Live?.Paused ?? true;
        var labels = !Running ? TopButtonsStopped : paused ? TopButtonsPaused : TopButtonsPlay;
        int pick = ui.Buttons(new Rect(r.X + 190, r.Y + 7, 610, 26), labels);
        if (!Running && pick >= 1) pick += 2;   // stopped: no Pause or Step
        switch (pick)
        {
            case 0: PlayStop(); break;
            case 1: Commands.Send(paused ? "resume" : "pause"); break;
            case 2: Commands.Send("step"); break;
            case 3: PlayFromStart(); break;
            case 4: UndoMine(redo: false); break;
            case 5: UndoMine(redo: true); break;
            case 6: Commands.Send($"checkpoint \"Checkpoint {(k.History.Checkpoints.Count + 1).ToString(CultureInfo.InvariantCulture)}\""); break;
        }
        float x = r.X + 932, ty = ui.TextY(r);
        long frame = k.Live?.Frame ?? k.Frame;
        x += c.Text(x, ty, "frame " + frame.ToString(CultureInfo.InvariantCulture), Theme.Dim) + 14;
        if (k.Session is { } s) x += c.Text(x, ty, $"{s.Name} in a session of {s.People.Count(p => p.Value.online)}", Theme.Accent) + 14;
        if (Commands.LastAnswer.Length > 0)
        {
            // made again only when the answer or the room for it changes, not every frame
            int fit = Math.Max(8, (int)((r.Right - x) / 7));
            if (!ReferenceEquals(answerShownFor, Commands.LastAnswer) || answerShownFit != fit)
            {
                answerShownFor = Commands.LastAnswer; answerShownFit = fit;
                answerShown = Lines.Short(Commands.LastAnswer.Replace('\n', ' '), fit);
            }
            c.Text(x, ty, answerShown, Commands.LastOk ? Theme.Text : Theme.Warn);
        }
    }

    // ---- the hierarchy: a flat list of the open rows, rebuilt when the scene or what's open changes; only the rows
    // on screen are drawn, so a scene of thousands costs what a screenful does ----

    sealed class TreeRow
    {
        public ObjectId Id;
        public int Depth;
        public bool HasChildren;
        /// <summary>A spawned object's row: its index in <see cref="RuntimeObjects"/>; -1 for the scene's own.</summary>
        public int Spawn = -1;
        public string Name, Path, Label, WidgetId;
        public Icon Icon;
    }

    /// <summary>A row's icon in the scene panel: what the object is (a light, a camera, a sound, a shape; Kettle's and
    /// Unity's own types, then the game's as its project names them in "icons"), a folder for a group with nothing on it
    /// but its place, else a cube.</summary>
    Icon IconOf(ObjectData o)
    {
        foreach (var comp in o.Components)
            switch (comp.Type)
            {
                case "Light":
                    return comp.Get("kind")?.AsString is { } kind && kind.Equals("directional", StringComparison.OrdinalIgnoreCase) ? Icon.Sun : Icon.Light;
                case "Camera": return Icon.Camera;
                case "AudioSource": return Icon.Music;
                case "Terrain": return Icon.Terrain;
                case "Fog" or "Volume" or "Skybox": return Icon.Sky;
                case "ParticleSystem" or "VisualEffect" or "TrailRenderer": return Icon.Effect;
            }
        if (k.Project?.Icons is { Count: > 0 } icons)
            foreach (var comp in o.Components)
                if (icons.TryGetValue(comp.Type, out var named) && ProjectIcon(named) is var icon && icon != Icon.None) return icon;
        if (o.GetComponent("Shape")?.Get("mesh")?.AsString is { } mesh)
            return mesh switch { "sphere" => Icon.Sphere, "plane" => Icon.Plane, _ => Icon.Object };
        bool bare = true;
        foreach (var comp in o.Components) if (comp.Type != "Transform") bare = false;
        return bare && o.Children.Count > 0 ? Icon.Folder : Icon.Object;
    }

    readonly Dictionary<string, Icon> projectIcons = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>An icon the project names ("sky", "music", "water", "scatter"): the editor's own by that name, or none.</summary>
    Icon ProjectIcon(string name)
    {
        if (projectIcons.TryGetValue(name, out var icon)) return icon;
        if (!Enum.TryParse(name, true, out icon) || icon == Icon.None) { icon = Icon.None; Log.Warn($"the project's icons: no icon \"{name}\" (the editor's are {string.Join(", ", Enum.GetNames<Icon>().Skip(1)).ToLowerInvariant()})"); }
        return projectIcons[name] = icon;
    }

    /// <summary>A hierarchy row's height: 28 in the scene panel, 22 docked.</summary>
    float TreeRowH => Panels == PanelMode.Focus ? 28 : 22;

    readonly List<TreeRow> treeRows = new();
    readonly HashSet<ObjectId> expanded = new();
    int treeSeen = -1, openVersion, treeOpenSeen = -1, treeRuntimeSeen = -1;
    readonly Dictionary<ObjectId, List<int>> spawnedUnder = new();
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
        var spawned = RuntimeObjects();
        if (ReferenceEquals(scene, treeScene) && !edited && openVersion == treeOpenSeen && search == treeSearch && runtimeVersion == treeRuntimeSeen) return;
        treeScene = scene; treeOpenSeen = openVersion; treeSearch = search; treeRuntimeSeen = runtimeVersion;
        treeRows.Clear();
        TreeRow SpawnRow(int i, int depth) => new() { Id = spawned[i].id, Depth = depth, Name = spawned[i].name, Label = "  " + spawned[i].name, Icon = Icon.Object, Spawn = i };
        if (search.Length > 0)
        {
            // search: every object whose name has the text, flat, with where it is; what the game spawned too
            foreach (var o in scene.DepthFirst())
                if (o.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
                    treeRows.Add(new TreeRow { Id = o.Id, Depth = 0, Name = o.Name, Label = o.Name, Icon = IconOf(o) });
            for (int i = 0; i < spawned.Count; i++)
                if (spawned[i].name.Contains(search, StringComparison.OrdinalIgnoreCase)) treeRows.Add(SpawnRow(i, 0));
            return;
        }
        // spawned objects go under their parent, after its own children (R10RunEditor); those with none, after the roots
        foreach (var list in spawnedUnder.Values) list.Clear();
        for (int i = 0; i < spawned.Count; i++)
        {
            var under = spawned[i].parent is var parent && parent != ObjectId.None && scene.Contains(parent) ? parent : ObjectId.None;
            if (!spawnedUnder.TryGetValue(under, out var list)) spawnedUnder[under] = list = new List<int>();
            list.Add(i);
        }
        void Walk(ObjectId id, int depth)
        {
            var o = scene.Get(id);
            bool open = Open(id);
            var kids = spawnedUnder.TryGetValue(id, out var l) && l.Count > 0 ? l : null;
            bool hasChildren = o.Children.Count > 0 || kids != null;
            treeRows.Add(new TreeRow { Id = id, Depth = depth, HasChildren = hasChildren, Name = o.Name, Icon = IconOf(o),
                Label = (!hasChildren ? "  " : open ? "- " : "+ ") + o.Name });
            if (!open) return;
            foreach (var child in o.Children) Walk(child, depth + 1);
            if (kids != null) foreach (int i in kids) treeRows.Add(SpawnRow(i, depth + 1));
        }
        foreach (var root in scene.Roots) Walk(root, 0);
        if (spawnedUnder.TryGetValue(ObjectId.None, out var top)) foreach (int i in top) treeRows.Add(SpawnRow(i, 0));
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
        int index = -1;   // a loop, not FindIndex: its lambda's closure would be made on every call, before the early return
        for (int i = 0; i < treeRows.Count && index < 0; i++) if (treeRows[i].Id == id) index = i;
        if (index < 0) return;
        float rowH = TreeRowH, y = index * rowH, scroll = ui.ScrollOf("hierarchy");
        if (y < scroll || y + rowH > scroll + area.H) ui.ScrollTo("hierarchy", y - area.H / 2);
    }

    void Hierarchy(Rect r)
    {
        bool focus = Panels == PanelMode.Focus;
        if (!focus) { ui.Panel(r); c_EdgeRight(r); }
        var area = r.Inset(Theme.Pad);
        bool add;
        if (focus) { ScenePanel(r); return; }
        {
            var (head, rest) = area.TakeTop(Theme.Row);
            ui.Canvas.Text(head.X, head.Y + 5, "Hierarchy", Theme.Dim);
            add = ui.Button(new Rect(head.Right - 80, head.Y, 80, head.H), "+ Object", id: "new object");
            area = rest.TakeTop(Theme.Gap).rest;
        }
        if (add && k.ActiveScene != null)
            Commands.Send("create Object" + (Pivot != Vector3.Zero ? $" with Transform localPosition={Lines.V(Round(Pivot))}" : ""));
        // the project's scenes: the open one marked, a click opens another (the game follows); in focus mode the
        // scene selector has them
        var scenes = k.Project?.Scenes;
        if (scenes is { Count: > 1 } && !focus)
        {
            if (!ReferenceEquals(sceneTabsOf, scenes)) { sceneTabsOf = scenes; sceneTabs = scenes.Select(FocusChrome.SceneTitle).ToArray(); }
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
            var row = new Rect(area.X, top + i * 22, area.W - 6, 22);
            if (t.Spawn >= 0)
            {
                if (t.Spawn < runtimeTexts.Count && ui.Row(row, t.Label + "  · spawned", selected.Count == 1 && selected[0] == t.Id, runtimeTexts[t.Spawn].rowId, t.Depth * 14) && (selected.Count != 1 || selected[0] != t.Id))
                    Commands.Send("select #" + t.Id);
                continue;
            }
            if (!scene.Contains(t.Id)) continue;
            t.WidgetId ??= "hierarchy " + scene.PathOf(t.Id);
            string locked = Lines.LockedBy(k, t.Id);
            var toggle = new Rect(row.X + t.Depth * 14, row.Y, 16, row.H);
            if (t.HasChildren && search.Length == 0 && ui.Clicked(toggle)) SetOpen(t.Id, !Open(t.Id));
            else if (ui.Row(row, locked != null ? $"{t.Label} ({locked})" : t.Label, selected.Contains(t.Id), t.WidgetId, t.Depth * 14, locked != null ? Theme.Warn : null)
                     && (selected.Count != 1 || selected[0] != t.Id))
                Commands.Send("select " + Ref(t.Id));
            if (People.Shared && People.SelectedBy(t.Id) is { } by)
                FocusChrome.Avatar(c, new Vector2(row.Right - 12, row.Center.Y), by, 8);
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

    // ---- the scene panel: the scene corner grown down (round 3) ----

    readonly List<(string path, string name, string id, string count)> sceneRows = new();
    int sceneRowsHash;
    string sceneRowsActive;
    string keptCount;
    int sceneRowsLoaded = -1, sceneRowsEdits = -1;
    readonly List<(string name, Icon icon)> keptRows = new();
    int keptSeen = -1;
    public const float PanelRowH = 28;

    /// <summary>The scene panel (EditorSpec 4.1): "Hierarchy" (+ adds an object), a filter, then one list of every open
    /// scene in load order, each under its header row (▾, its name, its count), the game's spawned objects with the
    /// active scene's, then what the game keeps between scenes.</summary>
    void ScenePanel(Rect r)
    {
        var c = ui.Canvas;
        float y = r.Y + 6;
        if (FocusChrome.Section(ui, new Rect(r.X + 8, y, r.W - 16, 30), "Hierarchy", "new object", Showing == Menu.Add))
        {
            if (Showing == Menu.Add) Showing = Menu.None; else OpenAdd();
        }
        y += 32;
        if (k.ActiveScene == null) return;
        var filterRow = new Rect(r.X + 10, y, r.W - 20, 28);
        if (ui.TextField(filterRow, "hierarchy search", search, out var typed, "Filter…", Icon.Search)) { search = typed.Trim(); ui.ScrollTo("hierarchy", 0); }
        y = filterRow.Bottom + 4;
        var area = new Rect(r.X + 6, y, r.W - 12, Math.Max(0, r.Bottom - 8 - y));
        Reveal(area);
        RefreshTree();
        RefreshSceneRows();
        RefreshKept();
        var scene = k.Scene;
        var selected = k.Selection.Selected;
        float top = ui.BeginScroll(area, "hierarchy");
        var was = c.ClipWithin(area);
        float cy = top;
        dropScene = null;
        const float rowH = PanelRowH, gap = 2;
        foreach (var (path, name, id, count) in sceneRows)
        {
            bool active = path == k.ActiveScene, folded = foldedScenes.Contains(path);
            float headY = cy;
            if (search.Length == 0 || !active)
            {
                var head = new Rect(area.X, cy, area.W - 4, rowH);
                if (head.Bottom >= area.Y && head.Y <= area.Bottom)
                    if (SceneHeader(head, name, count, id, folded) != 0) { if (folded) foldedScenes.Remove(path); else foldedScenes.Add(path); }
                cy += rowH + gap;
            }
            if (folded && search.Length == 0) continue;
            if (active)
            {
                int first = Math.Max(0, (int)((area.Y - cy) / rowH));
                int last = Math.Min(treeRows.Count, first + (int)(area.H / rowH) + 2);
                for (int i = first; i < last; i++)
                {
                    var t = treeRows[i];
                    var row = new Rect(area.X, cy + i * rowH, area.W - 4, rowH);
                    if (t.Spawn >= 0) { RuntimeRow(row, t.Depth + 1, t.Spawn); continue; }
                    if (scene.Get(t.Id) is not { } o) continue;
                    t.WidgetId ??= "hierarchy " + scene.PathOf(t.Id);
                    bool on = selected.Contains(t.Id);
                    bool open = t.HasChildren && search.Length == 0 && Open(t.Id);
                    int hit = ObjectRow(row, t.Depth + 1, t.HasChildren && search.Length == 0, open, t.Icon, t.Name, on, o.Active && !Dragged(t.Id),
                                        Lines.LockedBy(k, t.Id) != null, t.WidgetId, People.Shared ? People.SelectedBy(t.Id) : null, null);
                    if (hit != 3) RowDrag(row, path, scene, t.Id, t.Name);
                    if (hit == 1) SetOpen(t.Id, !open);
                    else if (hit == 3) Commands.Send($"active {Ref(t.Id)} {(o.Active ? "off" : "on")}");
                    else if (hit == 2 && ui.Input.Is(ViewKeys.Shift)) ToggleSelected(t.Id);
                    else if (hit == 2 && (selected.Count != 1 || selected[0] != t.Id)) Commands.Send("select " + Ref(t.Id));
                    if (search.Length > 0 && hit == 0)
                    {
                        // where a found object is: its parent's path, dim, at the right
                        t.Path ??= o.Parent.IsNone ? "" : scene.PathOf(o.Parent);
                        float pw = c.Measure(t.Path, TextSize.Small);
                        if (pw < row.W - c.Measure(t.Name) - 60) c.Text(row.Right - pw - 8, row.Y + MathF.Round((row.H - c.LineHeight(TextSize.Small)) / 2), t.Path, on ? Theme.OnAccent : Theme.Dim, TextSize.Small);
                    }
                }
                cy += treeRows.Count * rowH;
                if (search.Length > 0 && treeRows.Count == 0) { c.Text(area.X + 10, cy + 4, "Nothing called that.", Theme.Dim); cy += rowH; }
                cy += gap;
            }
            else if (k.Workspace != null && k.Workspace.Scenes.TryGetValue(path, out var doc))
            {
                // another open scene: its whole tree (a click makes it the scene edits go to, and selects)
                cy = OtherTree(area, path, doc.Data, doc.Data.Roots, 1, cy);
                cy += gap;
            }
            if (rowDragging && search.Length == 0)
            {
                // a drop on the header (or the scene's empty end) puts the object at the scene's root, last
                var head = new Rect(area.X, headY, area.W - 4, cy - headY);
                if (head.Contains(ui.Input.Pointer) && dropScene == null) { dropScene = path; dropUnder = ObjectId.None; dropAt = -1; dropLine = new Rect(area.X + 8, cy - gap - 1, area.W - 20, 2); }
            }
        }
        EndRowDrag(area);
        // what the game keeps between scenes (Unity's DontDestroyOnLoad), last
        if (keptRows.Count > 0 && search.Length == 0)
        {
            var head = new Rect(area.X, cy, area.W - 4, rowH);
            if (SceneHeader(head, "Kept between scenes", keptCount, "scene kept", keptFolded) == 1) keptFolded = !keptFolded;
            cy += rowH + gap;
            if (!keptFolded)
                foreach (var (name, icon) in keptRows)
                {
                    var row = new Rect(area.X, cy, area.W - 4, rowH);
                    if (row.Bottom >= area.Y && row.Y <= area.Bottom) ObjectRow(row, 1, false, false, icon, name, false, true, false, null, null, null);
                    cy += rowH;
                }
        }
        c.Clip(was);
        ui.EndScroll(area, "hierarchy", cy - top);
    }

    readonly HashSet<(string, ObjectId)> otherOpen = new();

    /// <summary>Another open scene's objects, depth first, folded ones closed (EditorSpec 4.1: every open scene shows its tree).</summary>
    float OtherTree(Rect area, string path, SceneData data, List<ObjectId> ids, int depth, float cy)
    {
        const float rowH = PanelRowH;
        for (int i = 0; i < ids.Count; i++)
        {
            if (data.Get(ids[i]) is not { } o) continue;
            bool match = search.Length == 0 || o.Name.Contains(search, StringComparison.OrdinalIgnoreCase);
            bool open = search.Length == 0 && o.Children.Count > 0 && otherOpen.Contains((path, o.Id));
            if (match)
            {
                var row = new Rect(area.X, cy, area.W - 4, rowH);
                cy += rowH;
                if (row.Bottom >= area.Y && row.Y <= area.Bottom)
                {
                    int hit = ObjectRow(row, search.Length == 0 ? depth : 1, o.Children.Count > 0 && search.Length == 0, open, IconOf(o), o.Name, false, o.Active && !Dragged(o.Id), false, null, null, null);
                    if (hit != 3) RowDrag(row, path, data, o.Id, o.Name);
                    if (hit == 1) { if (open) otherOpen.Remove((path, o.Id)); else otherOpen.Add((path, o.Id)); }
                    else if (hit == 3) { if (Commands.Send("open " + Lines.Quote(path))) Commands.Send($"active {Lines.Ref(k.Scene, o.Id)} {(o.Active ? "off" : "on")}"); }
                    else if (hit == 2 && Commands.Send("open " + Lines.Quote(path))) Commands.Send("select " + Lines.Ref(k.Scene, o.Id));
                }
            }
            if (open || search.Length > 0) cy = OtherTree(area, path, data, o.Children, depth + 1, cy);
        }
        return cy;
    }

    // ---- dragging a row to another open scene (EditorSpec 4.1: a glass chip follows, the row dims, a 2 px accent line shows where it lands) ----

    string dragScene, dragName, dropScene;
    ObjectId dragId, dropUnder;
    Vector2 dragFrom;
    bool rowDragging;
    int dropAt;
    Rect dropLine;

    bool Dragged(ObjectId id) => rowDragging && dragId == id;   // the dragged row draws at .45, as an inactive one

    /// <summary>One drawn row: a press starts a drag; while dragging, the row under the pointer is where it would land.</summary>
    void RowDrag(Rect row, string path, SceneData data, ObjectId id, string name)
    {
        var input = ui.Input;
        if (input.Pressed && row.Contains(input.Pointer) && !ui.Covered.Contains(input.Pointer)) { dragScene = path; dragId = id; dragName = name; dragFrom = input.Pointer; rowDragging = false; }
        if (!rowDragging || !row.Contains(input.Pointer) || dropScene != null) return;
        dropScene = path;
        var o = data.Get(id);
        float t = (input.Pointer.Y - row.Y) / row.H;
        if (t is > 0.3f and < 0.7f) { dropUnder = id; dropAt = -1; dropLine = new Rect(row.X + 22, row.Bottom - 1, row.W - 22, 2); return; }
        dropUnder = o.Parent;
        int index = data.SiblingsOf(o.Parent).IndexOf(id) + (t >= 0.7f ? 1 : 0);
        dropAt = index;
        dropLine = new Rect(row.X + 22, (t >= 0.7f ? row.Bottom : row.Y) - 1, row.W - 22, 2);
    }

    /// <summary>After the rows: the drop line and chip, and on release the move (another scene only; within a scene, nothing yet).</summary>
    void EndRowDrag(Rect area)
    {
        var input = ui.Input;
        if (dragScene == null) return;
        if (!rowDragging && input.Held && Vector2.Distance(input.Pointer, dragFrom) > 4) rowDragging = true;
        bool lands = rowDragging && dropScene != null && dropScene != dragScene;
        var c = ui.Canvas;
        if (rowDragging)
        {
            if (lands) c.RoundFill(dropLine, 1, Theme.Accent);
            ui.Over(area);
        }
        if (input.Released)
        {
            if (lands)
            {
                string line = $"move #{dragId} to scene {Lines.Quote(dropScene)}";
                if (!dropUnder.IsNone) line += $" under #{dropUnder}";
                if (dropAt >= 0) line += " at " + dropAt.ToString(CultureInfo.InvariantCulture);
                Commands.Send(line);
            }
            dragScene = null; rowDragging = false;
        }
    }

    /// <summary>The glass chip under the pointer while a row drags (drawn over everything, after the panels).</summary>
    void DragChip()
    {
        if (!rowDragging || dragName == null) return;
        var c = ui.Canvas;
        var p = ui.Input.Pointer;
        float w = MathF.Ceiling(c.Measure(dragName)) + 16 + 13 + 8;
        var chip = new Rect(p.X - 12, p.Y - 13, w, 26);
        c.RoundFill(chip, 8, new Color(0.08f, 0.09f, 0.1f, 0.72f), backdrop: Theme.Current.Glassy);
        Icons.Draw(c, Icon.Object, new Vector2(chip.X + 8 + 6.5f, chip.Center.Y), 13, Theme.Text);
        c.Text(chip.X + 8 + 13 + 8, ui.TextY(chip), dragName, Theme.Text);
    }

    readonly HashSet<string> foldedScenes = new();
    bool keptFolded;

    /// <summary>A scene's header row: ▾/▸, the scene icon, its name (600), its count (11, .7). 1: the twisty; 2: the row.</summary>
    int SceneHeader(Rect row, string name, string count, string id, bool folded)
    {
        var c = ui.Canvas;
        ui.Place(id, row);
        bool hover = row.Contains(ui.Input.Pointer);
        if (hover) { ui.Over(row); c.RoundFill(row, 9, new Color(1, 1, 1, 0.08f)); }
        var twisty = new Rect(row.X + 4, row.Y, 18, row.H);
        FocusChrome.Twisty(c, new Vector2(row.X + 15, row.Center.Y), !folded, Theme.Text with { a = 0.85f });
        Icons.Draw(c, Icon.Scene, new Vector2(row.X + 15 + 5 + 8 + 6.5f, row.Center.Y), 13, Theme.Text);
        float nx = row.X + 15 + 5 + 8 + 13 + 8;
        float cw = count != null ? c.Measure(count, TextSize.Small) : 0;
        var clip = c.ClipWithin(new Rect(nx, row.Y, row.Right - 10 - cw - 8 - nx, row.H));
        c.Text(nx, ui.TextY(row), name, Theme.Text, TextSize.Bold);
        c.Clip(clip);
        if (count != null) c.Text(row.Right - 10 - cw, row.Y + MathF.Round((row.H - c.LineHeight(TextSize.Small)) / 2), count, Theme.Text with { a = 0.7f }, TextSize.Small);
        if (ui.Clicked(twisty)) return 1;
        return ui.Clicked(row) ? 2 : 0;
    }

    /// <summary>An object's row (EditorSpec 4.1): twisty, type icon, name, indented by <paramref name="depth"/>; selected
    /// on the accent; inactive at .45; under the pointer, the Active switch at its right end (when it has a
    /// <paramref name="widgetId"/>); a tag ("spawned") or someone's avatar at the right. 1: the twisty; 2: the row;
    /// 3: the switch.</summary>
    int ObjectRow(Rect row, int depth, bool hasChildren, bool open, Icon icon, string name, bool selected, bool active, bool locked,
                  string widgetId, Person by, string tag)
    {
        var c = ui.Canvas;
        if (widgetId != null) ui.Place(widgetId, row);
        bool hover = row.Contains(ui.Input.Pointer) && !rowDragging;   // a row dragging over others lights none (the drop line says where)
        if (hover) ui.Over(row);
        if (selected) c.RoundFill(row, 9, Theme.Accent);
        else if (hover) c.RoundFill(row, 9, new Color(1, 1, 1, 0.1f));
        float a = active ? 1 : 0.45f;
        var ink = (selected ? Theme.OnAccent : locked ? Theme.Warn : Theme.Text) with { a = a };
        float x = row.X + 10 + depth * 16;
        var twisty = new Rect(x - 4, row.Y, 18, row.H);
        if (hasChildren) FocusChrome.Twisty(c, new Vector2(x + 5, row.Center.Y), open, ink with { a = a * 0.85f });
        Icons.Draw(c, icon, new Vector2(x + 10 + 8 + 6.5f, row.Center.Y), 13, ink);
        float nx = x + 10 + 8 + 13 + 8;
        // the right end: the Active switch under the pointer, else a tag or whoever has it selected
        float right = row.Right - 8;
        var sw = new Rect(right - 24, row.Center.Y - 7, 24, 14);
        bool showSwitch = hover && widgetId != null && tag == null;
        if (showSwitch) right = sw.X - 6;
        else if (tag != null)
        {
            float tw = c.Measure(tag, TextSize.Small) + 12;
            var t = new Rect(right - tw, row.Center.Y - 8, tw, 16);
            c.RoundFill(t, 5, new Color(1, 1, 1, 0.14f));
            c.Text(t.X + 6, ui.TextY(t, TextSize.Small), tag, selected ? Theme.OnAccent : Theme.Text, TextSize.Small);
            right = t.X - 6;
        }
        else if (by != null) { FocusChrome.Avatar(c, new Vector2(right - 9, row.Center.Y), by, 9); right -= 24; }
        var shadow = c.TextShadow;
        if (selected) c.TextShadow = default;
        var clip = c.ClipWithin(new Rect(nx, row.Y, Math.Max(0, right - nx), row.H));
        c.TextFit(nx, ui.TextY(row), right - nx, name, ink, selected ? TextSize.Bold : TextSize.Normal);
        c.Clip(clip);
        c.TextShadow = shadow;
        if (showSwitch && FocusChrome.Switch(ui, sw, "row active", active)) return 3;
        if (hasChildren && ui.Clicked(twisty)) return 1;
        return ui.Clicked(row) ? 2 : 0;
    }

    void RefreshSceneRows()
    {
        var open = OpenScenes;
        int hash = open.Count;
        for (int i = 0; i < open.Count; i++) hash = hash * 31 + open[i].GetHashCode();
        int loaded = k.Workspace?.Scenes.Count ?? 0;
        int edits = k.History.Timeline.Count;
        if (hash == sceneRowsHash && sceneRowsActive == k.ActiveScene && loaded == sceneRowsLoaded && edits == sceneRowsEdits) return;
        sceneRowsHash = hash; sceneRowsActive = k.ActiveScene; sceneRowsLoaded = loaded; sceneRowsEdits = edits;
        sceneRows.Clear();
        for (int i = 0; i < open.Count; i++)
        {
            string path = open[i];
            string count = k.Workspace != null && k.Workspace.Scenes.TryGetValue(path, out var doc) ? doc.Data.Count.ToString("N0", CultureInfo.InvariantCulture) : null;
            sceneRows.Add((path, FocusChrome.SceneTitle(path), "scene " + FocusChrome.SceneTitle(path), count));
        }
    }

    /// <summary>The game's kept objects (Unity's DontDestroyOnLoad), read from the running game when its count changes.</summary>
    void RefreshKept()
    {
        int n = k.Live?.KeptCount ?? 0;
        if (n == keptSeen) return;
        keptSeen = n;
        keptRows.Clear();
        for (int i = 0; i < n; i++) keptRows.Add((k.Live.KeptName(i), Icon.Object));
        keptCount = n.ToString(CultureInfo.InvariantCulture);
    }

    void c_Chevron(Rect r)
    {
        var c = ui.Canvas;
        c.RoundFill(r, 10, r.Contains(ui.Input.Pointer) ? new Color(1, 1, 1, 0.2f) : new Color(1, 1, 1, 0.1f));
        Icons.Draw(c, Icon.ChevronDown, r.Center, 13, Theme.Text);
        ui.Over(r);
    }

    void c_EdgeRight(Rect r) { if (Theme.Margin <= 0) ui.Canvas.Fill(new Rect(r.Right - 1, r.Y, 1, r.H), Theme.PanelEdge); }

    static Vector3 Round(Vector3 v) => new(MathF.Round(v.X, 2), MathF.Round(v.Y, 2), MathF.Round(v.Z, 2));

    void Inspector(Rect r)
    {
        if (Panels == PanelMode.Focus) { FocusInspector(r); return; }
        var c = ui.Canvas;
        var area = r.Inset(Theme.Pad);
        {
            ui.Panel(r);
            if (Theme.Margin <= 0) c.Fill(new Rect(r.X, r.Y, 1, r.H), Theme.PanelEdge);
            ui.Heading(ref area, "Inspector");
        }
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

        // a filter, then each component as a card: its title and switch when folded, its fields when open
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
                hx += c.Text(hx, ui.TextY(head), card.Title, card.On ? Theme.Text : Theme.Dim, TextSize.Bold) + 8;
                if (People.Shared && People.EditingIn(model.Id, comp.Id) is { } inHere)
                    FocusChrome.Avatar(c, new Vector2(hx + 6, head.Center.Y), inHere, 8);
                float right = head.Right - (card.RemoveId != null ? 26 : 4);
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
                if (ui.Focused is { } focused && (focused == f.Id || f.PartIds != null && Array.IndexOf(f.PartIds, focused) >= 0)) editingNow = (comp.Id, f.F.name);
                if (People.Shared && People.EditingAt(model.Id, comp.Id, f.F.name) is { } editor)
                {
                    c.Outline(new Rect(edit.X - 2, edit.Y - 2, edit.W + 4, edit.H + 4), editor.Colour, 2);
                    var tag = editor.EditTag;
                    FocusChrome.Tag(c, edit.Right - FocusChrome.TagWidth(c, tag, Icon.LiveEdit) - 4, edit.Y - 14, tag, editor.Colour, Icon.LiveEdit);
                }
                if (f.F.range && f.Value.Kind == ValueKind.Number) RangeBar(new Rect(edit.X, edit.Bottom + 2, edit.W, 3), (float)f.Value.AsNumber, f.F.min, f.F.max, f.F.fallback);
            }
            y += Theme.Gap;
        }
        ui.EndScroll(list, "inspector", y - top);
        if (hoveredField is { } hf) FieldCard(hf.comp, hf.field, hf.tooltip, hf.fallback, hoveredAt, r);
    }

    /// <summary>"walkSpeed" → "Walk speed"; a type's name keeps its capitals ("PlayerMovement" → "Player Movement").</summary>
    static string Words(string name, bool title)
    {
        var sb = new System.Text.StringBuilder(name.Length + 4);
        for (int i = 0; i < name.Length; i++)
        {
            char ch = name[i];
            if (ch == '_') { if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' '); continue; }
            bool boundary = i > 0 && char.IsUpper(ch) && (char.IsLower(name[i - 1]) || i + 1 < name.Length && char.IsLower(name[i + 1]) && char.IsUpper(name[i - 1]));
            if (boundary && sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
            sb.Append(sb.Length == 0 ? char.ToUpperInvariant(ch) : title || !boundary ? ch : char.ToLowerInvariant(ch));
        }
        return sb.ToString();
    }

    // ---- the inspector, round 3: the session corner grown down ----

    bool addingBehaviour;
    // round 4: each field is a small label with its value across the width under it; two short ones share a line
    const float FieldLabelH = 17, FieldValueH = 26, FieldLineH = FieldLabelH + FieldValueH + 7, FieldPairGap = 8;

    /// <summary>The inspector inside the session corner: the object's name with its switch and where it is; Transform
    /// (Position, Rotation, Scale); each component as a card (▸/▾, its name and switch; nothing else when folded); + Add
    /// component at the bottom. With nothing selected, the scene's own settings.</summary>
    void FocusInspector(Rect r)
    {
        var c = ui.Canvas;
        var id = Selected();
        // something the game spawned, selected while it runs (R10Spawned): its live components, edits for the run only
        ObjectData spawned = null;
        if (id.IsNone && Running && k.Selection.Selected.Count == 1 && k.Live?.LiveObject(k.Selection.Selected[0]) is { } lo)
        {
            spawned = lo;
            id = k.Selection.Selected[0];
        }
        if (id.IsNone)
        {
            if (File != null) FileInspector(new Rect(r.X + 14, r.Y + 12, r.W - 28, r.H - 24));
            else SceneSettings(r);
            return;
        }
        if (k.Selection.Selected.Count > 1) { MultiInspector(r); return; }
        if (ItemOf(id)) { ItemInspector(r); return; }   // a scattered tree picked: that tree, not its field's object
        var o = spawned ?? k.Scene.Get(id);
        if (spawned == null) RefreshNow(id, ui.Input.Dt); else RefreshSpawnedNow(id, spawned);
        var model = Model(id, spawned);
        string me = model.Me;
        float x = r.X + 14, w = r.W - 28, y = r.Y + 10;
        // running, an object the scene has: Save play mode edits (EditorSpec 4.6), its own setting for the run
        if (k.Live is { } live && live.CanSaveEdits(id))
        {
            var box = new Rect(r.X + 6, r.Y + 6, r.W - 12, 34);
            bool on = live.SavesEdits(id), over = box.Contains(ui.Input.Pointer);
            ui.Place("save edits", box);
            if (over) { ui.Over(box); chrome.Tip(box, "Save play mode edits", "Ctrl L"); }
            c.RoundFill(box, 11, on ? Theme.Accent : new Color(1, 1, 1, over ? 0.14f : 0.08f));
            var shadow = c.TextShadow;
            if (on) c.TextShadow = default;
            c.Text(box.X + 10, ui.TextY(box, TextSize.Bold), "Save play mode edits", on ? Theme.OnAccent : Theme.Text, TextSize.Bold);
            c.TextShadow = shadow;
            var sw = new Rect(box.Right - 10 - 24, box.Center.Y - 7, 24, 14);
            bool flip = FocusChrome.Switch(ui, sw, "save edits switch", on);
            if (flip || ui.Clicked(box)) ToggleSaveEdits();
            chrome.Key(box, "Ctrl L");
            y = box.Bottom + 4 + 6;
        }
        // the name (click to rename); nothing beside it (Delete deletes, the hierarchy has Active)
        var nameRow = new Rect(x - 4, y - 3, w + 4, 26);
        if (ui.Focused == "inspector name" && spawned == null)
        {
            if (ui.TextField(nameRow, "inspector name", o.Name, out var name) && name.Trim().Length > 0) Commands.Send($"rename {me} {Lines.Quote(name.Trim())}");
        }
        else
        {
            ui.Place("inspector name", nameRow);
            var was = c.ClipWithin(nameRow);
            c.Text(x, y, o.Name, Theme.Text, TextSize.LargeBold);
            c.Clip(was);
            if (nameRow.Contains(ui.Input.Pointer)) ui.Over(nameRow);
            if (ui.Clicked(nameRow) && spawned == null) ui.Focus("inspector name");
        }
        y += c.LineHeight(TextSize.Large) + 1;
        var clip = c.ClipWithin(new Rect(x, y, w, 18));
        c.Text(x, y, model.Where, Theme.Dim, TextSize.Small);
        c.Clip(clip);
        y += c.LineHeight(TextSize.Small) + 2;
        if (Lines.LockedBy(k, id) is { } lockedBy) { c.Text(x, y, "locked by " + lockedBy, Theme.Warn, TextSize.Small); y += 16; }
        y += 8;
        Rule(r, y);
        // + Add component at the bottom (or its field, once clicked)
        var addRow = new Rect(r.X + 6, r.Bottom - 6 - 32, r.W - 12, 32);
        if (addingBehaviour || ui.Focused == "add component")
        {
            if (ui.TextField(addRow, "add component", addType, out var type) && type.Trim().Length > 0) { Commands.Send($"add {me} {type.Trim()}"); addingBehaviour = false; }
            if (ui.Focused != "add component") addingBehaviour = false;
            if (!ui.Typing && addType.Length == 0) { }
        }
        else
        {
            ui.Place("add component button", addRow);
            bool hover = addRow.Contains(ui.Input.Pointer);
            if (hover) ui.Over(addRow);
            c.RoundFill(addRow, 10, new Color(1, 1, 1, hover ? 0.16f : 0.09f));
            float tw = 20 + c.Measure("Add component");
            float tx = addRow.X + (addRow.W - tw) / 2;
            Icons.Draw(c, Icon.Add, new Vector2(tx + 6, addRow.Center.Y), 12, Theme.Text);
            c.Text(tx + 20, ui.TextY(addRow), "Add component", Theme.Text);
            if (ui.Clicked(addRow)) { addingBehaviour = true; ui.Focus("add component"); }
        }
        // the cards, scrolled
        var list = new Rect(r.X, y + 1, r.W, Math.Max(0, addRow.Y - 6 - y - 1));
        float top = ui.BeginScroll(list, "inspector");
        var was2 = c.ClipWithin(list);
        float cy = Cards(r, list, top + 4, model.Id, model.Cards);
        c.Clip(was2);
        ui.EndScroll(list, "inspector", cy - top);
        if (hoveredField is { } hf) FieldCard(hf.comp, hf.field, hf.tooltip, hf.fallback, hoveredAt, r);
        hoveredField = null;
    }

    /// <summary>The inspector's cards from <paramref name="cy"/> down: each component's header (▸/▾, its name, the
    /// avatar of whoever edits in it, its switch and, under the pointer, ×), then its fields or its one-line summary.</summary>
    float Cards(Rect r, Rect list, float cy, ObjectId id, List<CardModel> cards)
    {
        var c = ui.Canvas;
        foreach (var card in cards)
        {
            var comp = card.Comp;
            bool transform = comp.Type == "Transform";
            bool open = transform || IsOpen(comp);
            var head = new Rect(r.X + 6, cy, r.W - 12, 30);
            if (head.Bottom >= list.Y && head.Y <= list.Bottom)
            {
                float hx = head.X + 8;
                if (!transform)
                {
                    FocusChrome.Twisty(c, new Vector2(hx + 4, head.Center.Y), open, Theme.Text with { a = 0.85f });
                    hx += 16;
                }
                hx += c.Text(hx, ui.TextY(head), card.Nice, card.On ? Theme.Text : Theme.Dim, TextSize.Bold) + 8;
                if (People.Shared && People.EditingIn(id, comp.Id) is { } inHere)
                    FocusChrome.Avatar(c, new Vector2(hx + 6, head.Center.Y), inHere, 8);
                float right = head.Right - 6;
                if (card.EnabledId != null)
                {
                    var tick = new Rect(right - 26, head.Center.Y - 7.5f, 26, 15);
                    if (FocusChrome.Switch(ui, tick, card.EnabledId, card.On))
                    {
                        if (card.OffAll == null) Commands.Send(card.On ? card.OffCommand : card.OnCommand);
                        else
                        {
                            Commands.Send($"begin {Lines.Quote($"switch {card.Nice} {(card.On ? "off" : "on")} on {card.OffAll.Length} objects")}");
                            foreach (var line in card.On ? card.OffAll : card.OnAll) Commands.Send(line);
                            Commands.Send("end");
                        }
                    }
                    right = tick.X - 6;
                    // remove: only under the pointer, beside the switch
                    var rm = new Rect(right - 20, head.Center.Y - 10, 20, 20);
                    if (card.OffAll == null && card.RemoveId != null && head.Contains(ui.Input.Pointer) && FocusChrome.IconButton(ui, rm, Icon.Close, card.RemoveId)) Commands.Send("remove " + card.Address);
                    right = rm.X - 4;
                }
                if (!transform)
                {
                    var fold = new Rect(head.X, head.Y, right - head.X, head.H);
                    ui.Place(card.FoldId, fold);
                    if (fold.Contains(ui.Input.Pointer)) ui.Over(fold);
                    if (ui.Clicked(fold)) folded[comp.Id] = open;
                }
            }
            cy += 30;
            if (open) cy = FieldLines(new Rect(r.X + 14, cy, r.W - 28, 0), list, id, comp, card.Lines);
            cy += 8;
            Rule(r, cy);
            cy += 4;
        }
        return cy;
    }

    void Rule(Rect panel, float y) => ui.Canvas.Fill(new Rect(panel.X + 8, y, panel.W - 16, 1), new Color(1, 1, 1, 0.1f));

    /// <summary>A card's fields, line by line from <paramref name="at"/>'s top: one field across the width, or two
    /// short ones side by side. Returns where the next thing goes.</summary>
    float FieldLines(Rect at, Rect visible, ObjectId obj, ComponentData comp, List<(FieldModel a, FieldModel b)> lines)
    {
        float y = at.Y;
        foreach (var (a, b) in lines)
        {
            var line = new Rect(at.X, y, at.W, FieldLabelH + FieldValueH);
            y += FieldLineH + (a.F.range || b != null && b.F.range ? 4 : 0) + (DrivenLine(comp, a) || DrivenLine(comp, b) ? DriverLineH : 0);
            if (line.Bottom < visible.Y || line.Y > visible.Bottom) continue;
            if (b == null) { FieldBlock(line, obj, comp, a); continue; }
            float half = MathF.Floor((line.W - FieldPairGap) / 2);
            FieldBlock(new Rect(line.X, line.Y, half, line.H), obj, comp, a);
            FieldBlock(new Rect(line.Right - half, line.Y, half, line.H), obj, comp, b);
        }
        return y;
    }

    /// <summary>Two short fields (a number, a switch, a word) share a line; anything longer, a vector, or a long name
    /// gets its own.</summary>
    static void PairFields(List<FieldModel> fields, List<(FieldModel a, FieldModel b)> lines)
    {
        lines.Clear();
        static bool Short(FieldModel f) => f.Label.Length <= 14 && (f.One || f.PartIds == null && (f.Value.Kind is ValueKind.Bool or ValueKind.Number
            || f.Value.Kind == ValueKind.String && f.Asset == null && f.Text is { Length: <= 10 }));
        for (int i = 0; i < fields.Count; i++)
        {
            if (Short(fields[i]) && i + 1 < fields.Count && Short(fields[i + 1])) { lines.Add((fields[i], fields[i + 1])); i++; }
            else lines.Add((fields[i], null));
        }
    }

    static readonly Color[] AxisColours = { ThemeData.ParseColor("#F08A8A", "axisX"), ThemeData.ParseColor("#9BD98A", "axisY"), ThemeData.ParseColor("#8AB8F5", "axisZ") };   // EditorSpec 2: the letters only
    static readonly string[] AxisLetters = { "X", "Y", "Z" };

    /// <summary>One field: its label (with the changed dot) and its value under it. While someone else edits it, the
    /// whole block is lit in their colour with their name on a tab at its top left; nothing in it moves.</summary>
    void FieldBlock(Rect block, ObjectId obj, ComponentData comp, FieldModel f)
    {
        var c = ui.Canvas;
        var edit = new Rect(block.X, block.Y + FieldLabelH, block.W, FieldValueH);
        if (People.Shared && People.EditingAt(obj, comp.Id, f.F.name) is { } editor)
        {
            // EditorSpec 4.7: radius 9, a 1.5 px ring in their colour over 20 % of it; their name on a tab at the top
            // left, 12 high, radius 5 5 0 0, 10/700 white
            var lit = new Rect(block.X - 5, block.Y - 1, block.W + 10, block.H + 2);
            c.RoundFill(lit, 9, editor.Colour with { a = 0.2f });
            c.RoundOutline(lit, 9, editor.Colour, 1.5f);
            var tag = editor.EditTag;
            float tw = MathF.Ceiling(c.Measure(tag, TextSize.Small)) + 10;
            var tab = new Rect(lit.X + 9, lit.Y - 12, tw, 12);
            c.RoundFill(tab, 5, editor.Colour);
            c.Fill(new Rect(tab.X, tab.Y + 6, tab.W, 6), editor.Colour);
            var shadow = c.TextShadow;
            c.TextShadow = default;
            c.Text(tab.X + 5, tab.Y + MathF.Round((tab.H - c.LineHeight(TextSize.Small)) / 2), tag, new Color(1, 1, 1, 1), TextSize.Small);
            c.TextShadow = shadow;
        }
        // the blue dot: changed from the default (click it to put the default back)
        float ly = block.Y + MathF.Round((FieldLabelH - 2 - c.LineHeight(TextSize.Small)) / 2);
        var nameCell = new Rect(block.X, block.Y, block.W, FieldLabelH);
        DriverLine(edit, comp, f);
        if (f.F.changed)
        {
            var dot = new Rect(block.X - 9, ly + MathF.Round(c.LineHeight(TextSize.Small) / 2) - 3, 6, 6);
            c.RoundFill(dot, 3, Theme.Accent);
            var hit = new Rect(dot.X - 4, dot.Y - 4, 14, 14);
            ui.Place(f.ResetId, hit);
            if (ui.Clicked(hit)) ClearField(f);
        }
        var cut = c.ClipWithin(nameCell);
        c.Text(nameCell.X, ly, f.Label, f.F.value == null ? Theme.Dim : Theme.Text with { a = Theme.Text.a * 0.8f }, TextSize.Small);
        c.Clip(cut);
        if (nameCell.Contains(ui.Input.Pointer) && c.Clipped.Contains(ui.Input.Pointer)) { hoveredField = (comp, f.F.name, f.F.tooltip, f.F.fallback); hoveredAt = nameCell; }
        if (f.Value.Kind == ValueKind.Bool)
        {
            // a monochrome switch, as the cards' own
            if (FocusChrome.Switch(ui, new Rect(edit.X, edit.Center.Y - 7.5f, 26, 15), f.Id, f.Value.AsBool && !f.Mixed))
                SetValue(f, f.Value.AsBool && !f.Mixed ? "false" : "true");
            if (f.Mixed) c.Text(edit.X + 34, ui.TextY(edit), "\u2014", Theme.Dim);
        }
        else if (f.One)
        {
            // Rotation and Scale as one number
            if (ui.TextField(edit, f.Id, f.OneText, out var t, size: TextSize.Mono) && float.TryParse(t.Trim().TrimEnd('°'), NumberStyles.Float, CultureInfo.InvariantCulture, out float n))
                SetVector(f, f.F.name == "localScale" ? 3 : 1, n);
        }
        else if (f.PartIds != null)
        {
            // three chips, each with its axis letter in the axis colour
            float w = MathF.Floor((edit.W - 2 * 5) / 3);
            for (int i = 0; i < 3; i++)
            {
                var chip = new Rect(edit.X + i * (w + 5), edit.Y, w, edit.H);
                // one chip: its axis letter (10/700, the axis colour) inside it, then the number
                bool typed = ui.TextField(chip, f.PartIds[i], f.PartText[i], out var t, size: TextSize.Mono, lead: 12);
                float axisY = chip.Y + MathF.Round((chip.H - c.LineHeight(TextSize.Small)) / 2);
                c.Text(chip.X + 7, axisY, AxisLetters[i], AxisColours[i], TextSize.Small);
                c.Text(chip.X + 7.5f, axisY, AxisLetters[i], AxisColours[i], TextSize.Small);
                if (typed && float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out float n)) SetVector(f, i, n);
            }
        }
        else Field(edit, f);
        if (ui.Focused is { } focused && (focused == f.Id || f.PartIds != null && Array.IndexOf(f.PartIds, focused) >= 0)) editingNow = (comp.Id, f.F.name);
        if (f.F.range && f.Value.Kind == ValueKind.Number) RangeBar(new Rect(edit.X, edit.Bottom + 1, edit.W, 3), (float)f.Value.AsNumber, f.F.min, f.F.max, f.F.fallback);
    }

    // ---- nothing selected: the scene's own settings ----

    sealed class SettingsSection
    {
        public string Title;
        public ObjectId Object;
        public ComponentData Comp;
        public List<FieldModel> Fields;
        public readonly List<(FieldModel a, FieldModel b)> Lines = new();
    }

    readonly List<SettingsSection> settings = new();
    int settingsSeen = -1;
    object settingsOf;
    string settingsTitle;

    /// <summary>With nothing selected: the scene's name and its settings, gathered from what holds them in the scene:
    /// the sun (the first directional light), the fog (a Fog component), the sky, and the music (a looping sound).</summary>
    void SceneSettings(Rect r)
    {
        var c = ui.Canvas;
        float x = r.X + 14, y = r.Y + 10;
        RefreshSettings();
        c.Text(x, y, settingsTitle, Theme.Text, TextSize.LargeBold);
        y += c.LineHeight(TextSize.Large) + 1;
        int sub = c.TextWrap(x, y, r.W - 28, "Nothing selected · the scene's own settings", Theme.Dim, TextSize.Small);
        y += sub * c.LineHeight(TextSize.Small) + 10;
        Rule(r, y);
        y += 6;
        var hint = "Click something in the world, or press Ctrl K";
        float bottom = r.Bottom - 46;
        var list = new Rect(r.X, y, r.W, Math.Max(0, bottom - y));
        var was = c.ClipWithin(list);
        // EditorSpec 4.6, R3NothingSelected: label/value rows (the label 88 wide, 12; a chip, 26 high, with a 14 × 14
        // swatch where it's a colour)
        foreach (var sec in settings)
        {
            c.Text(x, y + 6, sec.Title, Theme.Text, TextSize.Bold);
            y += 30;
            foreach (var f in sec.Fields)
            {
                var row = new Rect(x, y, r.W - 28, 30);
                if (row.Bottom > list.Y && row.Y < list.Bottom) SettingsRow(row, sec.Comp, f);
                y += 30;
            }
            y += 4;
            Rule(r, y);
            y += 6;
        }
        if (settings.Count == 0) c.Text(x, y + 4, "This scene has no sun, fog or music yet.", Theme.Dim);
        c.Clip(was);
        float hintH = c.LineHeight(TextSize.Small);
        int hintLines = c.Measure(hint, TextSize.Small) > r.W - 28 ? 2 : 1;
        c.TextWrap(x, r.Bottom - 12 - hintLines * hintH, r.W - 28, hint, Theme.Dim, TextSize.Small);
    }

    /// <summary>One of the scene's settings: its label at the left (88 wide), its value in a chip filling the rest.</summary>
    void SettingsRow(Rect row, ComponentData comp, FieldModel f)
    {
        var c = ui.Canvas;
        var labelCell = new Rect(row.X + 6, row.Y, 88, row.H);
        c.TextFit(labelCell.X, ui.TextY(labelCell), labelCell.W, f.Label, Theme.Text with { a = 0.88f });
        if (labelCell.Contains(ui.Input.Pointer)) { hoveredField = (comp, f.F.name, f.F.tooltip, f.F.fallback); hoveredAt = labelCell; }
        var edit = new Rect(row.X + 102, row.Y + 2, row.W - 102, 26);
        if (f.Value.Kind == ValueKind.Bool)
        {
            if (FocusChrome.Switch(ui, new Rect(edit.X, edit.Center.Y - 7.5f, 26, 15), f.Id, f.Value.AsBool)) SetValue(f, f.Value.AsBool ? "false" : "true");
        }
        else if (f.Swatch.a > 0)
        {
            if (ui.TextField(edit, f.Id, f.Text, out var t, size: TextSize.Mono, lead: 20)) SetValue(f, Lines.Text(t.Trim().Replace("\"", "")));
            c.RoundFill(new Rect(edit.X + 7, edit.Center.Y - 7, 14, 14), 4, f.Swatch);
        }
        else Field(edit, f);
        if (ui.Focused is { } focused && (focused == f.Id || f.PartIds != null && Array.IndexOf(f.PartIds, focused) >= 0)) editingNow = (comp.Id, f.F.name);
    }

    void RefreshSettings()
    {
        int seen = k.History.Timeline.Count;
        if (seen == settingsSeen && ReferenceEquals(settingsOf, OpenScene)) return;
        settingsSeen = seen; settingsOf = OpenScene;
        settingsTitle = FocusChrome.SceneTitle(k.ActiveScene);
        settings.Clear();
        if (k.ActiveScene == null) return;
        ObjectData sun = null, fog = null, music = null, sky = null;
        foreach (var o in k.Scene.DepthFirst())
        {
            if (sun == null && o.GetComponent("Light") is { } light && (light.Get("type")?.AsString ?? light.Get("kind")?.AsString ?? "Directional").Equals("Directional", StringComparison.OrdinalIgnoreCase)) sun = o;
            if (fog == null && o.GetComponent("Fog") != null) fog = o;
            if (sky == null && o.GetComponent("Sky") != null) sky = o;
            if (music == null && o.GetComponent("AudioSource") is { } a && a.Get("loop") is { Kind: ValueKind.Bool, AsBool: true }) music = o;
        }
        void Add(string title, ObjectData o, string type, params string[] only)
        {
            if (o == null) return;
            var m = Model(o.Id);
            foreach (var card in m.Cards)
                if (card.Comp.Type == type)
                {
                    var sec = new SettingsSection { Title = title, Object = o.Id, Comp = card.Comp,
                        Fields = only.Length == 0 ? card.Fields : card.Fields.Where(f => Array.IndexOf(only, f.F.name) >= 0).ToList() };
                    PairFields(sec.Fields, sec.Lines);
                    settings.Add(sec);
                }
        }
        Add("Sky and light", sun, "Light", "color", "intensity");
        Add("Sky", sky, "Sky");
        Add("Fog", fog, "Fog", "color", "start", "end", "density");
        Add("Music", music, "AudioSource", "clip", "volume");
        model = null;   // the inspector's own model is for the selection
    }

    // ---- the inspector's model: every string a frame needs, made when the selection or the scene changes ----

    sealed class InspectorModel
    {
        public ObjectId Id;
        public int Seen, Now;
        public object Scene;
        public string Me, Path, Parent;
        /// <summary>Round 3's header: "Bard.prefab · Overworld › Player", and the object's switch.</summary>
        public string Where, ActiveCommand;
        public bool Active;
        public readonly List<CardModel> Cards = new();
    }

    sealed class CardModel
    {
        public ComponentData Comp;
        public string Address, Title, FoldId, RemoveId, EnabledId, OffCommand, OnCommand, Nice;
        public bool On;
        /// <summary>Several selected: the switch's commands for each of them (no remove).</summary>
        public string[] OffAll, OnAll;
        public readonly List<FieldModel> Fields = new();
        /// <summary>The fields as the inspector lays them out: one a line, or two short ones side by side.</summary>
        public readonly List<(FieldModel a, FieldModel b)> Lines = new();
        public bool AnyField(string text) { foreach (var f in Fields) if (f.F.name.Contains(text, StringComparison.OrdinalIgnoreCase)) return true; return false; }
    }

    sealed class FieldModel
    {
        public CardField F;
        public Value Value;
        public string Id, Address, ResetId, ClearCommand, ShortName, Text, Label;
        /// <summary>Rotation and Scale as one number when they can be ("184°", "1"): the text, and whether it applies.</summary>
        public string OneText;
        public bool One;
        public string Asset, PingId;         // a text field naming one of the project's files (a sprite, a material)
        public string[] PartIds, PartText;   // a vector's three numbers
        /// <summary>A colour written as "#RRGGBB" (or with alpha): its swatch (alpha 0: not a colour).</summary>
        public Color Swatch;
        public Vector3 Vector;
        /// <summary>Several selected: each one's address and vector; Mixed when their values differ (shown as —).</summary>
        public string[] Addresses;
        public Vector3[] Vectors;
        public bool Mixed;
        /// <summary>A list or a nested class: a summary in the card and Open large (<see cref="LargeId"/>).</summary>
        public bool Large;
        public string LargeId, Where;
        /// <summary>A file's field (an asset's, from the library's pane): the <c>file set</c> it commits with.</summary>
        public string SetPrefix;
    }

    InspectorModel model;
    static readonly string[] Xyz = { "x", "y", "z" };

    /// <param name="spawned">A running object the scene doesn't have (<see cref="LiveBridge.LiveObject"/>): read again as the game moves.</param>
    InspectorModel Model(ObjectId id, ObjectData spawned = null)
    {
        int seen = k.History.Timeline.Count, now = spawned != null ? -2 - k.Live.LiveObjectVersion : Running ? nowStamp : -1;
        if (model != null && model.Id == id && model.Seen == seen && model.Now == now && ReferenceEquals(model.Scene, k.Scene)) return model;
        var o = spawned ?? (Running ? LiveCopy(id) : null) ?? k.Scene.Get(id);
        var m = new InspectorModel { Id = id, Seen = seen, Now = now, Scene = k.Scene, Me = spawned != null ? "#" + id : Ref(id), Path = spawned != null ? o.Name : k.Scene.PathOf(id),
            Parent = o.Parent.IsNone ? "root" : k.Scene.Contains(o.Parent) ? k.Scene.PathOf(o.Parent) : "#" + o.Parent, Active = o.Active };
        m.ActiveCommand = $"active {m.Me} {(o.Active ? "off" : "on")}";
        string prefab = null;
        foreach (var x in o.Extra) if (x.Key == "prefab" && x.Value.Kind == ValueKind.String) prefab = x.Value.AsString;
        if (prefab != null) { prefab = prefab[(prefab.LastIndexOf('/') + 1)..]; if (prefab.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) prefab = prefab[..^5]; }
        m.Where = spawned != null ? (prefab != null ? prefab + " · " : "") + SpawnedWords()
            : (prefab != null ? prefab + " · " : "") + FocusChrome.SceneTitle(k.ActiveScene) + (o.Parent.IsNone ? "" : " › " + k.Scene.Get(o.Parent)?.Name);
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
                Nice = Words(comp.Type, true) + (comp.Name != null ? $" \"{comp.Name}\"" : ""),
                On = comp.Get(LiveScene.EnabledKey) is not { Kind: ValueKind.Bool, AsBool: false },
            };
            if (comp.Type != "Transform" && spawned != null)
            {
                // spawned: on and off for the run (nothing to remove: it all goes at Stop)
                card.EnabledId = "enabled " + label;
                card.OffCommand = $"now {address}.{LiveScene.EnabledKey} false";
                card.OnCommand = $"now {address}.{LiveScene.EnabledKey} true";
            }
            else if (comp.Type != "Transform")
            {
                card.RemoveId = "remove " + label;
                card.EnabledId = "enabled " + label;
                card.OffCommand = $"set {address}.{LiveScene.EnabledKey} false";
                card.OnCommand = $"clear {address}.{LiveScene.EnabledKey}";
            }
            foreach (var f in fields) { var fm = MakeField(comp, label, address, f); if (spawned != null) fm.One = false; card.Fields.Add(fm); }
            PairFields(card.Fields, card.Lines);
            m.Cards.Add(card);
        }
        return model = m;
    }

    /// <summary>"spawned at 01:52 by Bard" (after a <see cref="LiveBridge.LiveObject"/> read; the time in play seconds).</summary>
    string SpawnedWords()
    {
        double at = k.Live.LiveObjectSpawnedAt;
        string by = k.Live.LiveObjectSpawnedByName;
        string words = "spawned";
        if (at >= 0) { int sec = (int)at; words += $" at {sec / 60:00}:{sec % 60:00}"; }
        if (!string.IsNullOrEmpty(by)) words += " by " + by;
        return words;
    }

    /// <summary>A field's model: its widget IDs, address, label and the texts its value shows.</summary>
    FieldModel MakeField(ComponentData comp, string label, string address, CardField f)
    {
        var value = f.value ?? f.fallback ?? Value.Null;
        var fm = new FieldModel
        {
            F = f, Value = value, Id = $"field {label}.{f.name}", Address = $"{address}.{f.name}",
            ResetId = $"reset {label}.{f.name}", ClearCommand = $"clear {address}.{f.name}", ShortName = Lines.Short(f.name, 13),
            Label = comp.Type == "Transform" ? f.name switch { "localPosition" => "Position", "localRotation" => "Rotation", "localScale" => "Scale", _ => f.name } : Lines.Short(Words(f.name, false), 34),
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
            if (fm.Text is { Length: 7 or 9 } hex && hex[0] == '#')
                try { fm.Swatch = ThemeData.ParseColor(hex, "colour") with { a = 1 }; } catch (FormatException) { }
            if (IsProjectFile(fm.Text))
            {
                // the asset by its name ("Golden Afternoon"), not its whole path; its picture shows it in the library
                fm.Asset = fm.Text; fm.PingId = "show " + label + "." + f.name;
                fm.Text = AssetName(fm.Asset);
            }
        }
        else if (value.IsRef) fm.Text = "-> " + (value.RefPath ?? value.RefId.ToString());
        else if (value.IsNull) fm.Text = "";   // shown as a dim "None", Unity's word for an empty reference
        else if (value.Kind != ValueKind.Bool) fm.Text = value.ToJson();
        fm.Where = Words(comp.Type, true);
        if (NeedsRoom(value, fm.PartIds)) { fm.Large = true; fm.LargeId = $"open large {label}.{f.name}"; fm.Text = RoomSummary(value); }
        return fm;
    }

    // ---- setting a field: on the one object, or on each of several selected as one undo step ----

    void SetValue(FieldModel f, string value)
    {
        if (f.SetPrefix != null) { SendFileEdit(f.SetPrefix, value); return; }
        if (HalfTyped(value)) return;
        if (f.Addresses == null) { SendEdit(SetVerb, f.Address, value); return; }
        Commands.Send($"begin {Lines.Quote($"set {f.Label} on {f.Addresses.Length} objects")}");
        foreach (var a in f.Addresses) Commands.Send($"set {a} {value}");
        Commands.Send("end");
    }

    /// <summary>The vector in get's answer ("(1, 2, 3)" or "[1, 2, 3]", maybe with words around it).</summary>
    static bool AnsweredVector(string text, out Vector3 v)
    {
        v = default;
        int open = text.IndexOfAny(new[] { '(', '[' });
        if (open < 0) return false;
        int close = text.IndexOfAny(new[] { ')', ']' }, open + 1);
        if (close < 0) return false;
        var parts = text[(open + 1)..close].Split(',');
        if (parts.Length != 3) return false;
        Span<float> n = stackalloc float[3];
        for (int i = 0; i < 3; i++)
            if (!float.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out n[i])) return false;
        v = new Vector3(n[0], n[1], n[2]);
        return true;
    }

    /// <summary>A vector changed in part (one axis, Rotation's Y, a uniform Scale): each object keeps its own other parts.</summary>
    void SetVector(FieldModel f, int axis, float n)
    {
        static Vector3 With(Vector3 v, int axis, float n) => axis switch { 0 => v with { X = n }, 1 => v with { Y = n }, 2 => v with { Z = n }, _ => new Vector3(n) };
        if (f.Addresses == null)
        {
            if (Running && Saves(Selected()) && axis < 3 && k.Run("get " + f.Address, Who.Check) is { Ok: true } got && AnsweredVector(got.Text, out var kept))
            {
                // saving its edits while running: the scene keeps the axis you typed on its own value (the others as they were
                // in the scene, not where the game has them); the running game gets it on the running value
                Commands.Send($"set {f.Address} {Lines.V(With(kept, axis, n))}");
                SendEdit("now", f.Address, Lines.V(With(f.Vector, axis, n)));
                return;
            }
            SendEdit(SetVerb, f.Address, Lines.V(With(f.Vector, axis, n)));
            return;
        }
        Commands.Send($"begin {Lines.Quote($"set {f.Label} on {f.Addresses.Length} objects")}");
        for (int i = 0; i < f.Addresses.Length; i++) Commands.Send($"set {f.Addresses[i]} {Lines.V(With(f.Vectors[i], axis, n))}");
        Commands.Send("end");
    }

    void ClearField(FieldModel f)
    {
        if (f.Addresses == null) { Commands.Send(SetVerb == "now" ? "reset " + f.Address : f.ClearCommand); return; }
        Commands.Send($"begin {Lines.Quote($"reset {f.Label} on {f.Addresses.Length} objects")}");
        foreach (var a in f.Addresses) Commands.Send($"clear {a}");
        Commands.Send("end");
    }

    // ---- the inspector's cards ----

    string filter = "";
    readonly Dictionary<ObjectId, bool> folded = new();          // a card's own choice; else Transform open, the rest folded
    (ComponentData comp, string field, string tooltip, Value fallback)? hoveredField;
    Rect hoveredAt;

    bool IsOpen(ComponentData comp) => folded.TryGetValue(comp.Id, out bool shut) ? !shut : comp.Type == "Transform" || comp.Fields.Count <= 2;

    record struct CardField(string name, Value value, Value fallback, bool changed, string tooltip, bool range, float min, float max);

    static readonly (string name, Value value)[] TransformDefaults =
    {
        ("localPosition", Value.Of(Vector3.Zero)), ("localRotation", Value.Of(Vector3.Zero)), ("localScale", Value.Of(Vector3.One)),
    };

    // the renderer's base classes count as the engine's too (a renderer's sorting layers)
    static readonly System.Reflection.Assembly[] RenderAssembly = { typeof(Kettle.Render.SceneRenderer).Assembly };

    /// <summary>A card's fields: every field its type has (in the code's order, with the code's default where the file
    /// doesn't set one), then any the file has that the type doesn't know. Transform always shows position, rotation
    /// and scale.</summary>
    readonly List<LiveBridge.TypeField> typeFields = new();
    List<CardField> CardFields(ComponentData comp)
    {
        var list = new List<CardField>();
        if (comp.Type == "Transform")
        {
            foreach (var (name, d) in TransformDefaults)
            {
                var v = comp.Get(name);
                list.Add(new CardField(name, v, d, false, null, false, 0, 0));   // where it sits is never "changed" (R3Both)
            }
        }
        else if (k.Live is { } lv && lv.FieldsOf(comp.Type, typeFields))
        {
            foreach (var b in typeFields)
            {
                var v = comp.Get(b.Name);
                // a switch Unity saved as 0 or 1 (the converter keeps the file's numbers): shown and set as a switch
                if (v is { Kind: ValueKind.Number } && b.Switch) v = Value.Of(v.AsNumber != 0);
                // the engine's base classes' Unity-compatible settings (a renderer's sorting layers, probes...) only
                // when the file sets them: they are rarely what a card is about
                if (v == null && lv.FromEngine(comp.Type, b.Name, RenderAssembly)) continue;
                var d = lv.DefaultOf(comp.Type, b.Name);
                bool changed = v != null && (d == null || !Value.Same(v, d) && !LiveBridge.SameAsHeld(v, d));
                list.Add(new CardField(b.Name, v, d, changed, b.Tooltip, b.Min is not null && b.Max is not null, b.Min ?? 0, b.Max ?? 0));
            }
        }
        foreach (var (name, v) in comp.Fields)
        {
            if (name == LiveScene.EnabledKey) continue;   // the card's switch
            bool known = false;
            foreach (var f in list) if (f.name == name) { known = true; break; }
            // a field the type doesn't declare (or a type the runtime doesn't know): changed by being there
            if (!known) list.Add(new CardField(name, v, null, false, null, false, 0, 0));   // no default known: no dot
        }
        return list;
    }

    /// <summary>A value said in a line (a default, a tooltip): a list or nested class by its size ("17736 items"), the rest plainly.</summary>
    static string Short(Value v) => NeedsRoom(v, null) && !(v.Kind == ValueKind.Array && v.TryVector3(out _)) ? RoomSummary(v).ToLowerInvariant() : Lines.Plain(v);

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
            if (ui.Toggle(r, f.Id, value.AsBool)) SetValue(f, value.AsBool ? "false" : "true");
            ui.Canvas.Text(r.X + 20, r.Y + 4, value.AsBool ? "on" : "off", Theme.Dim);
            return;
        }
        if (f.Large) { RoomField(r, f); return; }
        if (f.PartIds != null)
        {
            float w = (r.W - 2 * Theme.Gap) / 3;
            for (int i = 0; i < 3; i++)
            {
                if (ui.TextField(new Rect(r.X + i * (w + Theme.Gap), r.Y, w, r.H), f.PartIds[i], f.PartText[i], out var t, size: TextSize.Mono)
                    && float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out float n))
                    SetVector(f, i, n);
            }
            return;
        }
        if (value.Kind == ValueKind.Number)
        {
            if (ui.TextField(r, f.Id, f.Text, out var t, size: TextSize.Mono))
            {
                if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) SetValue(f, t.Trim());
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
            // its picture (a texture, model, material or prefab), else its kind's icon (a data asset: Sliders)
            if (!ui.Canvas.Picture(pic.Inset(2), f.Asset, Color.white))
                Icons.Draw(ui.Canvas, IconOfFile(k.Workspace.Files.Get(f.Asset)?.Type), pic.Center, 14, Theme.Dim);
            ui.Place(f.PingId, pic);
            if (ui.Clicked(pic)) { ShowFile(f.Asset); PinBottom = true; ConsoleOpen = false; }   // open it in the library's pane
            r = new Rect(r.X + r.H + Theme.Gap, r.Y, r.W - r.H - Theme.Gap, r.H);
        }
        if (ui.TextField(r, f.Id, f.Text, out var text, value.IsNull ? "None" : null) && !(value.IsNull && string.IsNullOrWhiteSpace(text)))
        {
            if (f.Asset != null) text = AssetPath(text.Trim(), f.Asset);   // a name typed for an asset: the file with that name
            SetValue(f, value.Kind == ValueKind.String ? Lines.Text(text) : text);
        }
    }

    /// <summary>A list, an object or a quoted text typed only half: refused here (the shell says why), never sent.</summary>
    bool HalfTyped(string value)
    {
        if (value.TrimStart() is not ['[' or '{' or '"', ..]) return false;
        try { Value.ParseJson(value); return false; }
        catch (Exception e) when (e is FormatException or System.Text.Json.JsonException or InvalidOperationException)
        {
            Commands.LastRefusal($"\"{value}\" isn't JSON");
            return true;
        }
    }

    /// <summary>An asset's name as a person says it: the file's name without its folder or kind ("Golden Afternoon").</summary>
    static string AssetName(string path)
    {
        string name = Bare(Path.GetFileName(path));
        int dot = name.LastIndexOf('.');
        return dot > 0 ? name[..dot] : name;
    }

    /// <summary>What was typed in an asset field: a path as it is, else the project's file with that name (one of the
    /// same kind as before first), else the text as typed.</summary>
    string AssetPath(string typed, string was)
    {
        if (typed.IndexOf('/') >= 0 || IsProjectFile(typed)) return typed;
        string kind = Path.GetExtension(was), found = null;
        foreach (var e in k.Workspace.Files.All)
            if (string.Equals(AssetName(e.Path), typed, StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(Path.GetExtension(e.Path), kind, StringComparison.OrdinalIgnoreCase)) return e.Path;
                found ??= e.Path;
            }
        return found ?? typed;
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
        LibraryAsset = path; LibraryCategory = 0; LibraryFolder = null; libQuery = ""; libReveal = true;   // among all, scrolled to
    }

    void FileInspector(Rect area)
    {
        var c = ui.Canvas;
        if (File == null)
        {
            c.Text(area.X, area.Y + 4, "Nothing selected", Theme.Dim);
            return;
        }
        var e = k.Workspace.Files.Get(File);
        if (e == null) { File = null; return; }
        if (fileWordsFor != e || fileWordsW != area.W)
        {
            // made once per file shown (and width), not per frame
            fileWordsFor = e; fileWordsW = area.W;
            fileWords[0] = Path.GetFileName(e.Path);
            fileWords[1] = Lines.Short(e.Path, (int)(area.W / 7));
            fileWords[2] = e.Labels.Count > 0 ? "labels: " + string.Join(", ", e.Labels) : null;
        }
        c.Text(area.X, area.Y, fileWords[0], Theme.Text, TextSize.Large);
        c.Text(area.X, area.Y + 30, e.Type, Theme.Dim);
        c.Text(area.X, area.Y + 50, fileWords[1], Theme.Dim);
        if (fileWords[2] != null) c.Text(area.X, area.Y + 70, fileWords[2], Theme.Dim);
    }
    FileIndex.Entry fileWordsFor;
    float fileWordsW;
    readonly string[] fileWords = new string[3];

    void Bottom(Rect r)
    {
        ui.Panel(r);
        if (Theme.Margin <= 0) ui.Canvas.Fill(new Rect(r.X, r.Y, r.W, 1), Theme.PanelEdge);
        var (tabs, body) = TabRow(r);
        if (Panels == PanelMode.Focus)
        {
            // the chevron back to the bottom edge, at the tab row's end
            var chev = new Rect(tabs.Right - 30, tabs.Y + (tabs.H - 30) / 2, 30, 30);
            ui.Place("project away", chev);
            c_Chevron(chev);
            if (ui.Clicked(chev)) PinBottom = false;
            tabs = new Rect(tabs.X, tabs.Y, Math.Min(tabs.W - 40, 460), tabs.H);
        }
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
        return name.Length > 1 ? name[..1] : name;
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
        // the log's lines (not the changes), newest at the bottom
        (ConsoleEntry.Kinds kind, string text)[] shown;
        lock (consoleGate)
            shown = consoleLog.Where(e => e.Kind != ConsoleEntry.Kinds.Change).TakeLast(60).Select(e => (e.Kind, e.Text)).ToArray();
        float h = 18;
        int fit = (int)(lines.H / h);
        int from = Math.Max(0, shown.Length - fit);
        float y = lines.Bottom - (shown.Length - from) * h;
        for (int i = from; i < shown.Length; i++, y += h)
        {
            var (kind, text) = shown[i];
            var color = kind == ConsoleEntry.Kinds.Error ? Theme.Error : kind == ConsoleEntry.Kinds.Warning ? Theme.Warn : text.StartsWith("> ", StringComparison.Ordinal) ? Theme.Accent : Theme.Text;
            c.Text(lines.X + 4, y, Lines.Short(text.Replace('\n', ' '), (int)(lines.W / 7)), color);
        }
    }

    string Ref(ObjectId id) => Lines.Ref(k.Scene, id);

    public void Dispose()
    {
        Log.Written -= listen;
        k.Feed.Changed -= listenFeed;
        if (playSession != null) playSession.PlayChanged -= onPlay;
        chrome.Dispose();
    }
}
