using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using ImGuiNET;
using Kettle.Compat;
using Kettle.Compat.Editing;
using Kettle.Input;
using UnityEngine;
using Kettle.World;
using Object = UnityEngine.Object;
using Vector2 = System.Numerics.Vector2;
using Vector4 = System.Numerics.Vector4;

namespace Kettle.Editor
{
    /// <summary>The in-game editor: the game keeps running; F1 shows a hierarchy, an inspector over serialized fields,
    /// scene gizmos and a free camera on top of it. Every change goes through <see cref="EditCommands"/> (undo, and Save
    /// into the edit layer). Nothing runs (and nothing is allocated) while it is closed.</summary>
    public static partial class EditorApp
    {
        /// <summary>Edit mode (the editor's panels, the free camera); false is Play (just the game). F1 flips them and the
        /// game keeps running in both (docs/EditorLook.md, "Two modes").</summary>
        public static bool Open;
        /// <summary>Edit keeps the game's own camera instead of flying a free one (tuning a HUD, framing).</summary>
        public static bool EditWithGameCamera;

        /// <summary>Switches Play and Edit. Edit starts the free camera where the game camera is; Play eases it back.</summary>
        public static void SetMode(bool edit)
        {
            if (edit == Open) return;
            Open = edit;
            if (edit)
            {
                returning = false;
                if (!EditWithGameCamera && !VrTools.Running && RenderBridge.Instance != null) EnterFreeCamera();
                Flash("Edit · F1 to play");
            }
            else { BeginReturn(); Flash(""); }
            Log.Info("editor: " + (edit ? "Edit" : "Play"));
        }
        /// <summary>Mouse and keys go to the game (the panels still take what they hover).</summary>
        public static bool GameInput;
        static ImGuiBackend ui;
        static EngineOptions options;
        /// <summary>The editor was installed in this process (a shipped build leaves it out unless asked).</summary>
        public static bool Installed => options != null;
        static string status = "";
        static float statusUntil;
        static bool layoutDone;
        public static float Scale = 1f;

        public static GameObject Selected;
        public static Object SelectedAsset;     // a ScriptableObject or other asset shown in the inspector
        static bool revealSelection;

        public static void Install(EngineOptions o)
        {
            Kettle.Compat.HotReload.Applied += _ => { fieldCache.Clear(); Flash($"Code reloaded (#{Kettle.Compat.HotReload.Count})"); };
            options = o;
            startInEdit = o.EditorOpen || o.Extra.ContainsKey("editor");
            Theme.Changed += () => themeDirty = true;
            Theme.Use(o.Extra.TryGetValue("editor-theme", out var th) && !string.IsNullOrEmpty(th) ? th : "Frost");
            Theme.FontsChanged = false;   // the backend builds its fonts from the theme when it starts
            HostSystems.BeforeGameInput += OnInput;
            HostSystems.Overlay += OnOverlay;
            EditScript.Extension += Command;
            EditCommands.Changed += OnChanged;
            InstallM12();
            RegisterEditorPanels();
            InstallActivity();
            InstallScenes();
            VrTools.ToggleEditor = () => { SetMode(!Open); if (Open) vrScreen?.Show(true, recentre: true); };
            VrTools.WorldClick = ray => { if (Open) { var go = Pick(ray); Select(go); Flash(go != null ? "Selected " + go.name : "Nothing there"); } };
            Log.Info($"editor: F1 toggles it{(Open ? " (open from the start)" : "")}");
        }

        static bool startInEdit;
        static bool themeDirty;
        static bool scriptedDrag;   // an edit script holds a drag open (drag / drag-to / drop)

        static bool EnsureUi()
        {
            if (ui != null) return true;
            var bridge = RenderBridge.Instance;
            if (bridge == null) return false;
            var gpu = HostSystems.Gpu;
            unsafe { if (gpu.Window != null) { float s = SDL.SDL3.SDL_GetWindowDisplayScale(gpu.Window); if (s > 0.5f) Scale = s; } }
            if (options.Extra.TryGetValue("editor-scale", out var es) && float.TryParse(es, NumberStyles.Float, CultureInfo.InvariantCulture, out var sv)) Scale = sv;
            ui = new ImGuiBackend(gpu, bridge.Renderer.Uploads, Scale);
            return true;
        }

        static void OnInput()
        {
            // after the first rendered frame, so the free camera starts where the game camera looked (not at the origin)
            if (startInEdit && RenderBridge.Instance != null && Camera.main != null && RenderBridge.Instance.ScreenCamera != null) { startInEdit = false; SetMode(true); }
            if (InputHub.Keys.Pressed[58]) SetMode(!Open);   // F1
            if (!Open)
            {
                if (InputHub.CursorOverride) { InputHub.CursorOverride = false; InputHub.GameMouseBlocked = InputHub.GameKeyboardBlocked = false; }
                if (returning) StepReturn(); else if (freeCamera) LeaveFreeCamera();
                RenderBridge.HideGameUi = returning;
                if (vrScreen != null && vrScreen.Visible) vrScreen.Show(false);
                PlayUi();
                return;
            }
            playUi = false;
            if (!EnsureUi()) return;
            Theme.Poll(Time.realtimeSinceStartup);
            if (themeDirty)
            {
                themeDirty = false;
                if (Theme.FontsChanged) { Theme.FontsChanged = false; ui.RebuildFonts(); }
                Theme.Current.ApplyStyle(Scale);
            }
            if (InputHub.Keys.Pressed[59]) GameInput = !GameInput;   // F2
            // in VR the editor is a floating screen: it lays out at the screen's size and the right controller is its mouse
            inVr = VrTools.Running;
            if (inVr)
            {
                vrScreen ??= new VrScreen("VR Editor", VrScreenW, VrScreenH, 1.4f, transparent: true);
                if (!vrScreen.Visible) vrScreen.Show(true);
                ui.DisplayOverride = new System.Numerics.Vector2(VrScreenW, VrScreenH);
                ui.UseVrPointer = true;
                ui.VrPointerOn = vrScreen.PointerOn; ui.VrDown = vrScreen.PointerDown;
                ui.VrPointer = new System.Numerics.Vector2(vrScreen.PointerX, vrScreen.PointerY); ui.VrScroll = vrScreen.Scroll;
            }
            else { ui.DisplayOverride = null; ui.UseVrPointer = false; }
            // while something is being dragged the panels step back (docs/EditorLook.md)
            {
                var st = ImGui.GetStyle();
                float ms = Math.Max(1f, Theme.Current.MotionMs);
                st.Alpha = Mathf.MoveTowards(st.Alpha, dragAxis >= 0 ? 0.25f : 1f, Time.unscaledDeltaTime * 1000f / ms);
            }
            ui.NewFrame(Time.unscaledDeltaTime, true);
            var io = ImGui.GetIO();
            bool chromeOn = EnsureChrome();
            try
            {
                if (chromeOn)
                {
                    // the chrome (Kettle.UI) first: under the pointer it keeps the mouse from the scene and the panels;
                    // a panel over it (ImGui's hover, from last frame) keeps the mouse from it
                    // the real pointer (ImGui's is hidden over the menus, which are the chrome's)
                    var pointerPx = ui.UseVrPointer ? io.MousePos : new Vector2(InputHub.MouseX, InputHub.MouseY);
                    BeginChrome(io.DisplaySize, pointerPx, io.MouseDown[0], io.MouseWheel, io.WantCaptureMouse, edit: true);
                    if (chromeHover) io.WantCaptureMouse = true;
                    if (chrome.Ui.TextEditing) { io.WantTextInput = true; io.WantCaptureKeyboard = true; }
                }
                UpdateContext(io);
                UpdateActivity();
                Shortcuts(io);
                WorkspaceKeys(io);
                HierarchyEdge();
                Layout();
                HierarchyWindow();
                HistoryWindow();
                JobsWindow();
                FrameWindow();
                InspectorWindow();
                TerrainWindow();
                UiInspectorWindow();
                HostWindows?.Invoke();
                if (!inVr) SceneTools(io);   // gizmos and screen picking need the desktop view; in VR the ray picks
                if (!inVr) KeyHints();
                ChromePopups();
            }
            catch (Exception e) { Log.Exception(e, "editor"); }
            if (chromeOn) try { EndChrome(); } catch (Exception e) { Log.Exception(e, "editor chrome"); chromeFailed = true; chrome = null; }
            // who gets the input this frame
            bool overUi = io.WantCaptureMouse;
            if (inVr && vrScreen != null) vrScreen.PassThrough = !overUi;   // the ray goes on into the world where no window is
            RenderBridge.HideGameUi = freeCamera;   // the scene view shows the world, not the game's HUD
            bool camDrag = flying || orbiting || panning;
            InputHub.GameMouseBlocked = !GameInput || overUi || camDrag;
            // in Edit with the free camera the keys are the editor's (WASD flies); the game gets them with F2 (game input)
            InputHub.GameKeyboardBlocked = io.WantTextInput || camDrag || (!GameInput && (io.WantCaptureKeyboard || freeCamera));
            InputHub.CursorOverride = !GameInput || camDrag;
            InputHub.OverrideLocked = flying;
            InputHub.OverrideVisible = !flying;
        }

        static bool playUi;   // Play mode drawing its little UI this frame (the Ctrl K bar, toasts)

        /// <summary>Play has no editor UI, but Ctrl K opens the command bar over the game and toasts still show: the
        /// chrome alone, on Kettle.UI (ImGui doesn't run in Play).</summary>
        static bool closingHold;

        static void PlayUi()
        {
            var k = InputHub.Keys;
            bool ctrlK = k.Pressed[14] && (k.Down[224] || k.Down[228]);
            // the key that closed the bar (Esc, Enter) stays the bar's until it's let go, so the game doesn't see it pressed
            if (closingHold && !(k.Down[41] || k.Down[40] || k.Down[88])) { closingHold = false; InputHub.GameKeyboardBlocked = false; }
            bool wasActive = playBar || (chrome != null && chrome.Ui.TextEditing);
            playUi = (playBar || ctrlK || toasts.Count > 0) && !inVr;
            if (!playUi) return;
            if (!EnsureChrome()) { playUi = false; return; }
            var gpu = HostSystems.Gpu;
            bool pointer = !InputHub.CursorLocked || playBar;
            try
            {
                BeginChrome(new Vector2(gpu.Width, gpu.Height), pointer ? new Vector2(InputHub.MouseX, InputHub.MouseY) : new Vector2(-1e6f),
                    InputHub.MouseButtons.Down[(int)MouseButton.Left], InputHub.ScrollY, false, edit: false);
                EndChrome();
            }
            catch (Exception e) { Log.Exception(e, "editor (play)"); playBar = false; }
            bool editing = chrome != null && chrome.Ui.TextEditing;
            if (wasActive && !playBar && !editing) closingHold = true;
            InputHub.GameKeyboardBlocked = playBar || editing || closingHold;
            InputHub.GameMouseBlocked = playBar && chromeHover;
            InputHub.CursorOverride = playBar;
            InputHub.OverrideLocked = false;
            InputHub.OverrideVisible = true;
        }

        static void OnOverlay(Kettle.Render.GpuDevice gpu)
        {
            if (!Open)
            {
                // Play: just the chrome (the Ctrl K bar, toasts), on Kettle.UI
                if (!playUi) return;
                try { RenderChrome(gpu.Backbuffer); }
                catch (Exception e) { Log.Exception(e, "editor draw (play)"); playBar = false; playUi = false; }
                return;
            }
            if (ui == null || ImGui.GetCurrentContext() == IntPtr.Zero) return;
            try
            {
                if (!inVr) DrawOutlines(gpu);
                Frost.Prepare(gpu, RenderBridge.Instance.Renderer.Uploads, ui, !inVr || vrScreen == null);
                // the chrome under the panels (panels and their popups win where they overlap); menus and tooltips over them
                if (!inVr || vrScreen == null) { RenderChrome(gpu.Backbuffer); ui.Render(); RenderPopups(gpu.Backbuffer); return; }
                bool panels = ui.Prepare();
                var target = RenderBridge.Instance?.Res.RenderTarget(vrScreen.Texture);
                if (target != null) { if (panels) ui.Draw(target, true, transparent: true); RenderChrome(target); RenderPopups(target); }
                if (panels) ui.Draw(gpu.Backbuffer, false);   // the mirror shows it too
                RenderChrome(gpu.Backbuffer); RenderPopups(gpu.Backbuffer);
            }
            catch (Exception e) { Log.Exception(e, "editor draw"); SetMode(false); }
        }

        static void Shortcuts(ImGuiIOPtr io)
        {
            if (io.WantTextInput || EditorMenu.IsOpen) return;   // an open menu has the keys (Esc closes it, nothing else)
            bool ctrl = io.KeyCtrl;
            if (ctrl && ImGui.IsKeyPressed(ImGuiKey.S, false)) Save();
            if (ctrl && ImGui.IsKeyPressed(ImGuiKey.Z, false)) { if (io.KeyShift) Redo(); else Undo(); }
            if (ctrl && ImGui.IsKeyPressed(ImGuiKey.Y, false)) Redo();
            if (ctrl && ImGui.IsKeyPressed(ImGuiKey.H, false) && Offers("Activity")) showHistory = !showHistory;
            if (ctrl && ImGui.IsKeyPressed(ImGuiKey.D, false) && Selected) DuplicateSelected();
            if (!ctrl && ImGui.IsKeyPressed(ImGuiKey.Delete, false) && Selected && !GameInput) DeleteSelected();
            if (!flying && !ctrl)
            {
                if (ImGui.IsKeyPressed(ImGuiKey.Q, false) && !GameInput) { gizmo = GizmoMode.Select; SetTerrainMode(false); }
                if (ImGui.IsKeyPressed(ImGuiKey.H, false) && !GameInput && Offers("Hierarchy")) showHierarchy = !showHierarchy;
                if (Handles != HandleStyle.Keys)   // with Blender's keys, R and S start turning and sizing instead
                {
                    if (ImGui.IsKeyPressed(ImGuiKey.W, false) && !GameInput) gizmo = GizmoMode.Move;
                    if (ImGui.IsKeyPressed(ImGuiKey.E, false) && !GameInput) gizmo = GizmoMode.Rotate;
                    if (ImGui.IsKeyPressed(ImGuiKey.R, false) && !GameInput) gizmo = GizmoMode.Scale;
                }
                if (ImGui.IsKeyPressed(ImGuiKey.F, false) && !GameInput) FrameSelected();
                if (ImGui.IsKeyPressed(ImGuiKey.T, false) && !GameInput && (Offers("sculpt") || Offers("paint"))) SetTerrainMode(!terrainMode);
                if (ImGui.IsKeyPressed(ImGuiKey.Escape, false) && !modal && dragAxis < 0) Select(null);
            }
        }

        static void Save()
        {
            int pending = EditCommands.DirtyCount;
            var files = EditCommands.SaveAll();
            Flash(files.Count > 0 ? $"Saved {string.Join(", ", files.ConvertAll(System.IO.Path.GetFileName))} into the edit layer" : pending > 0 ? "Nothing could be saved (see the log)" : "Nothing to save");
        }
        static void Undo() => Flash(EditCommands.UndoLabel is string u && EditCommands.Undo() ? "Undo " + u : "Nothing to undo");
        static void Redo() => Flash(EditCommands.RedoLabel is string r && EditCommands.Redo() ? "Redo " + r : "Nothing to redo");

        static void Flash(string s) { status = s; statusUntil = Time.realtimeSinceStartup + 4f; }

        /// <summary>The game's own editor windows (drawn inside the editor's ImGui frame, after its own).</summary>
        public static event Action HostWindows;
        /// <summary>The game's own entries at the end of the View menu.</summary>
        public static event Action HostViewMenu;
        /// <summary>The host's entries at the end of the File menu (Build…, projects).</summary>
        public static event Action HostFileMenu;
        /// <summary>The host's entries for the command bar (Ctrl K): called with (label, keys, action) to offer each.</summary>
        public static event Action<Action<string, string, Action>> HostActs;
        internal static void OfferHostActs(Action<string, string, Action> act) => HostActs?.Invoke(act);
        /// <summary>Opens the command bar with <paramref name="text"/> typed (e.g. "new-project " for the rest).</summary>
        public static void Prompt(string text) { if (!Open) SetMode(true); SetCommandText(text); commandFocus = true; commandOpen = true; }
        /// <summary>The game's own scene tool, asked before the gizmos and picking (not in terrain mode): gets whether the
        /// mouse is over a window; returns true when it took the mouse this frame (a handle hovered or dragged).</summary>
        public static Func<bool, bool> HostSceneTool;
        /// <summary>A world point on the editor's screen (false when behind the camera).</summary>
        public static bool WorldToScreen(UnityEngine.Vector3 world, out System.Numerics.Vector2 screen) => Project(world, out screen);
        /// <summary>The ray under a screen point.</summary>
        public static Ray ScreenRay(System.Numerics.Vector2 screen) => MouseRay(screen);
        /// <summary>Shows a message on the status line for a few seconds.</summary>
        public static void Status(string message) => Flash(message);

        public static void Select(GameObject go)
        {
            Selected = go; SelectedAsset = null; revealSelection = go != null;
        }
        public static void Inspect(Object asset) { SelectedAsset = asset; Selected = null; }

        // ------------------------------------------------------------------ menu bar

        const int VrScreenW = 1120, VrScreenH = 700;
        static VrScreen vrScreen;
        static bool inVr;

        /// <summary>The menu behind the top pill's "⋯": everything that has no place on screen.</summary>
        static readonly float[] Speeds = { 0.1f, 0.25f, 0.5f, 1f, 1.5f, 2f };
        static readonly string[] SpeedNames = { "0.1x", "0.25x", "0.5x", "1x (normal)", "1.5x", "2x" };
        static string speedLabel; static float speedFor = -1;
        static string SpeedLabel()
        {
            float v = HostSystems.TimeScale;
            if (v != speedFor) { speedFor = v; speedLabel = Math.Abs(v - 1f) < 1e-3f ? "Speed" : $"Speed ({v:0.##}x)"; }
            return speedLabel;
        }
        static string fpsText; static int fpsFor = -1;
        static string FpsText()
        {
            int f = (int)MathF.Round(1f / Math.Max(1e-4f, Time.unscaledDeltaTime));
            if (f != fpsFor) { fpsFor = f; fpsText = f + " fps"; }
            return fpsText;
        }

        static void MenuContents()
        {
            var t = Theme.Current;
            if (EditorMenu.BeginMenu("File"))
            {
                if (EditorMenu.Item("Save", "Ctrl+S", false, EditCommands.DirtyCount > 0)) Save();
                var active = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
                if (EditorMenu.Item("Reload scene", null, false, !string.IsNullOrEmpty(active.path)))
                {
                    if (EditCommands.DirtyCount > 0) Flash("Save or undo your changes first: reloading would drop them");
                    else { Log.Info($"editor: reloading {active.path}"); UnityEngine.SceneManagement.SceneManager.LoadScene(active.path); }
                }
                if (HostFileMenu != null) { EditorMenu.Separator(); HostFileMenu(); }
                EditorMenu.EndMenu();
            }
            if (EditorMenu.BeginMenu("Edit"))
            {
                if (EditorMenu.Item(EditCommands.UndoLabel != null ? "Undo " + EditCommands.UndoLabel : "Undo", "Ctrl+Z", false, EditCommands.UndoCount > 0)) Undo();
                if (EditorMenu.Item(EditCommands.RedoLabel != null ? "Redo " + EditCommands.RedoLabel : "Redo", "Ctrl+Y", false, EditCommands.RedoCount > 0)) Redo();
                EditorMenu.EndMenu();
            }
            if (EditorMenu.BeginMenu("Game"))
            {
                // the game always runs; pause stops its time, step advances one frame
                bool paused = PlayerLoop.Paused;
                if (EditorMenu.Item(paused ? "Resume" : "Pause", null, false)) PlayerLoop.Paused = !paused;
                if (EditorMenu.Item("Step one frame", null, false, paused)) PlayerLoop.StepFrames = 1;
                if (EditorMenu.BeginMenu(SpeedLabel()))
                {
                    for (int i = 0; i < Speeds.Length; i++)
                        if (EditorMenu.Item(SpeedNames[i], null, Math.Abs(HostSystems.TimeScale - Speeds[i]) < 1e-3f)) HostSystems.TimeScale = Speeds[i];
                    EditorMenu.EndMenu();
                }
                EditorMenu.Separator();
                if (EditorMenu.Item("Game input", "F2", GameInput)) GameInput = !GameInput;
                if (EditorMenu.Item("Play", "F1")) SetMode(false);
                if (EditorMenu.Item("Edit with the game camera", null, EditWithGameCamera))
                {
                    EditWithGameCamera = !EditWithGameCamera;
                    if (EditWithGameCamera) LeaveFreeCamera(); else EnterFreeCamera();
                }
                EditorMenu.EndMenu();
            }
            if (EditorMenu.BeginMenu("View"))
            {
                if (EditorMenu.Item("Free camera", "RMB drag", freeCamera)) { if (freeCamera) LeaveFreeCamera(); else EnterFreeCamera(); }
                if (EditorMenu.Item("Frame selected", "F", false, Selected != null)) FrameSelected();
                EditorMenu.Separator();
                if (EditorMenu.Item("Select", "Q", gizmo == GizmoMode.Select)) gizmo = GizmoMode.Select;
                if (EditorMenu.Item("Move", "W", gizmo == GizmoMode.Move)) gizmo = GizmoMode.Move;
                if (EditorMenu.Item("Rotate", "E", gizmo == GizmoMode.Rotate)) gizmo = GizmoMode.Rotate;
                if (EditorMenu.Item("Scale", "R", gizmo == GizmoMode.Scale)) gizmo = GizmoMode.Scale;
                if (EditorMenu.Item("Local axes", null, localAxes)) localAxes = !localAxes;
                if (EditorMenu.BeginMenu("Handles"))
                {
                    if (EditorMenu.Item("Near the cursor", null, Handles == HandleStyle.NearCursor)) Handles = HandleStyle.NearCursor;
                    if (EditorMenu.Item("Always, W / E / R pick", null, Handles == HandleStyle.Always)) Handles = HandleStyle.Always;
                    if (EditorMenu.Item("None, G / R / S + X / Y / Z (Blender)", null, Handles == HandleStyle.Keys)) Handles = HandleStyle.Keys;
                    EditorMenu.EndMenu();
                }
                EditorMenu.Separator();
                if (Workspaces.Count > 1 && EditorMenu.BeginMenu("Workspace"))
                {
                    for (int i = 0; i < Workspaces.Count; i++)
                        if (EditorMenu.Item(Workspaces[i].Name, i < 9 ? $"Ctrl+{i + 1}" : null, Workspaces[i] == CurrentWorkspace)) UseWorkspace(Workspaces[i].Name);
                    EditorMenu.EndMenu();
                }
                if (Offers("Hierarchy") && EditorMenu.Item("Hierarchy", "H", showHierarchy)) showHierarchy = !showHierarchy;
                if (Offers("Activity") && EditorMenu.Item("Activity and checkpoints", "Ctrl+H", showHistory)) showHistory = !showHistory;
                if (Offers("Jobs") && EditorMenu.Item("Jobs (background agents)", null, showJobs)) showJobs = !showJobs;
                if (Offers("Frame") && EditorMenu.Item("Frame time", null, showFrame)) showFrame = !showFrame;
                if ((Offers("sculpt") || Offers("paint")) && EditorMenu.Item("Terrain sculpting", "T", terrainMode)) SetTerrainMode(!terrainMode);
                if (Offers("UI inspector") && EditorMenu.Item("UI inspector", null, showUiInspector)) showUiInspector = !showUiInspector;
                if (EditorMenu.BeginMenu("Theme"))
                {
                    foreach (var name in Theme.Available())
                        if (EditorMenu.Item(name, null, t.File != null && System.IO.Path.GetFileNameWithoutExtension(t.File) == name)) Theme.Use(name);
                    EditorMenu.EndMenu();
                }
                HostViewMenu?.Invoke();
                EditorMenu.EndMenu();
            }
            EditorMenu.Separator();
            EditorMenu.Heading(FpsText());
        }

        static string GizmoName() => terrainMode ? $"Terrain: {Brush?.Tool} {Brush?.Radius:0.#} m (T)" : gizmo switch { GizmoMode.Rotate => "Rotate (E)", GizmoMode.Scale => "Scale (R)", _ => "Move (W)" } + (localAxes ? " local" : " global");

        static bool showHierarchy, showInspector = true;   // the hierarchy is on demand (H, or the left edge)
        static float panelTop => topPillBottom > 0 ? topPillBottom + 14 * Scale : 80 * Scale;

        static void Layout()
        {
            LayoutPanels();
            SaveWorkspacesIfDue();
            if (layoutDone) return;
            layoutDone = true;
        }

        // ------------------------------------------------------------------ headless commands

        /// <summary>{"do":"editor", "open":true, "select":"Path/To/Object", "inspect":"Assets/....asset", "camera":"x,y,z,yaw,pitch",
        /// "gizmo":"move|rotate|scale", "expand":"ComponentType", "game-input":false, "save":true}</summary>
        static bool Command(string op, JsonElement c)
        {
            if (op != "editor") return false;
            string S(string k) => c.TryGetProperty(k, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText()) : null;
            if (S("open") is string o) SetMode(o != "false");
            if (S("mode") is string md) SetMode(md == "edit");
            if (S("theme") is string thn) Theme.Use(thn);
            if (S("hierarchy") is string hs) showHierarchy = hs == "true";
            if ((S("activity") ?? S("history")) is string hy) showHistory = hy == "true";
            if (S("jobs") is string jb) showJobs = jb == "true";
            if (S("handles") is string hst) Handles = hst switch { "always" => HandleStyle.Always, "keys" => HandleStyle.Keys, _ => HandleStyle.NearCursor };
            if (S("drag") is string dg && Selected)
            {
                // a drag held open by the script: "ground" | "move" | "rotate" | "scale"; Alt copies when "copy" is true
                gizmo = dg switch { "rotate" => GizmoMode.Rotate, "scale" => GizmoMode.Scale, _ => GizmoMode.Move };
                Project(Selected.transform.position, out var at);
                BeginDrag(dg == "ground" ? 3 : 0, at, S("copy") == "true");
                scriptedDrag = true;
            }
            if (S("drag-to") is string dt && Selected && dragAxis >= 0)
            {
                var q = Array.ConvertAll(dt.Split(','), x => float.Parse(x, CultureInfo.InvariantCulture));
                var tr = Selected.transform;
                if (dragOp == GizmoMode.Rotate) tr.rotation = UnityEngine.Quaternion.Euler(q[0], q[1], q[2]) * dragStartRot;
                else if (dragOp == GizmoMode.Scale) tr.localScale = UnityEngine.Vector3.Scale(dragStartScale, new UnityEngine.Vector3(q[0], q[1], q[2]));
                else tr.position = dragStartPos + new UnityEngine.Vector3(q[0], q[1], q[2]);
            }
            if (S("drop") == "true" && dragAxis >= 0) EndDrag();
            if (S("new-behaviour") is string nb) { var cls = NewScripts.ClassName(nb); Log.Info("editor: " + (cls != null ? NewScripts.Create(cls, Selected) : $"'{nb}' is not a class name")); }
            if (S("tool") is string tl) { switch (tl) { case "select": gizmo = GizmoMode.Select; break; case "move": gizmo = GizmoMode.Move; break; case "rotate": gizmo = GizmoMode.Rotate; break; case "scale": gizmo = GizmoMode.Scale; break; } }
            if (S("game-camera") is string gc) { EditWithGameCamera = gc == "true"; if (Open) { if (EditWithGameCamera) LeaveFreeCamera(); else EnterFreeCamera(); } }
            if (S("fly") is string fl)
            {
                // a scripted flight: "dx,dy,dz[,dyaw,dpitch]" in the camera's own axes (what WASD/QE and a right-drag do)
                var q = Array.ConvertAll(fl.Split(','), x => float.Parse(x, CultureInfo.InvariantCulture));
                EnterFreeCamera();
                camYaw += q.Length > 3 ? q[3] : 0; camPitch = Mathf.Clamp(camPitch + (q.Length > 4 ? q[4] : 0), -89f, 89f);
                camPos += CamRotation * new UnityEngine.Vector3(q[0], q[1], q[2]);
                ApplyCamera();
            }
            if (S("orbit") is string ob)
            {
                var q = Array.ConvertAll(ob.Split(','), x => float.Parse(x, CultureInfo.InvariantCulture));
                EnterFreeCamera();
                var pivot = camPos + CamRotation * UnityEngine.Vector3.forward * orbitDist;
                camYaw += q[0]; camPitch = Mathf.Clamp(camPitch + (q.Length > 1 ? q[1] : 0), -89f, 89f);
                camPos = pivot - CamRotation * UnityEngine.Vector3.forward * orbitDist;
                ApplyCamera();
            }
            if (S("game-input") is string gi) GameInput = gi == "true";
            // a menu shown open: "main", "scenes", "workspaces", then submenus by label ("main/View/Theme"); "" closes
            if (S("menu") is string mp) OpenMenuPath(mp);
            // the command bar (E6): text typed into it and shown open, a row picked, Enter
            if (S("command") is string ct)
            {
                SetCommandText(ct); commandOpen = commandForced = ct.Length > 0 || S("command-open") == "true";
                if (!Open) playBar = commandForced;
                FindCommands(ct); commandLast = ct;
                Log.Info($"editor: command bar \"{ct}\": " + string.Join(" | ", commandHits.ConvertAll(h => $"{GroupNames[(int)h.Group]}: {h.Label}" + (string.IsNullOrEmpty(h.Detail) ? "" : $" ({h.Detail})"))));
            }
            if (S("command-pick") is string cp) commandPick = int.Parse(cp, CultureInfo.InvariantCulture);
            if (S("command-enter") == "true" && commandHits.Count > 0) RunCommand(Math.Clamp(commandPick, 0, commandHits.Count - 1));
            if (S("filter") is string ifl) inspectorFilter = ifl;
            // E8: "workspace": name; "dock": "Panel:left|right|float[:x,y,w,h]"; "pin": "Panel" or "Panel:false"; "frame-panel": true
            if (S("workspace") is string wsn) UseWorkspace(wsn);
            if (S("dock") is string dk)
            {
                var parts = dk.Split(':');
                var p = panelDefs.Find(x => x.Id == parts[0]);
                if (p != null && parts.Length > 1 && Enum.TryParse<PanelDock>(parts[1], true, out var d))
                {
                    EnsureWorkspaces();
                    var pl = Place(p);
                    if (d == PanelDock.Float && parts.Length > 2)
                    {
                        var q = Array.ConvertAll(parts[2].Split(','), x => float.Parse(x, CultureInfo.InvariantCulture));
                        pl.Pos = new System.Numerics.Vector2(q[0], q[1]) * Scale;
                        if (q.Length > 3) pl.Size = new System.Numerics.Vector2(q[2], q[3]) * Scale;
                    }
                    if (d == PanelDock.Float) { pl.Dock = d; pl.Apply = true; pl.Custom = true; SaveWorkspacesSoon(); } else DockPanel(p, d);
                    Log.Info($"editor: {p.Id} {d.ToString().ToLowerInvariant()}");
                }
            }
            if (S("pin") is string pn) { var parts = pn.Split(':'); EnsureWorkspaces(); PinPanel(parts[0], parts.Length < 2 || parts[1] != "false"); }
            if (S("frame-panel") is string fp) showFrame = fp == "true";
            if (S("value-history") is string vh) forceHistoryOf = vh;
            if (S("select") is string sel)
            {
                var go = GameObject.Find(sel) ?? FindByName(sel);
                Select(go);
                Log.Info(go != null ? $"editor: selected '{go.name}' ({EditCommands.SaveTarget(go) ?? "made at run time"})" : $"editor: no object '{sel}'");
            }
            if (S("inspect") is string asset) { var a = Kettle.Compat.Loading.AssetLoader.LoadMain(asset, typeof(Object)); Inspect(a); Log.Info($"editor: inspecting {a?.name ?? "(missing) " + asset}"); }
            if (S("camera") is string cam)
            {
                var p = Array.ConvertAll(cam.Split(','), x => float.Parse(x, CultureInfo.InvariantCulture));
                EnterFreeCamera();
                camPos = new UnityEngine.Vector3(p[0], p[1], p[2]); camYaw = p.Length > 3 ? p[3] : 0; camPitch = p.Length > 4 ? p[4] : 0;
                ApplyCamera();
            }
            if (S("frame") == "true") FrameSelected();
            if (S("gizmo") is string g) gizmo = g == "rotate" ? GizmoMode.Rotate : g == "scale" ? GizmoMode.Scale : GizmoMode.Move;
            if (S("expand") is string ex) expandComponent = ex;
            if (S("open-list") is string ol) forceOpenList = ol;
            if (S("add-component-menu") == "true") forceAddComponent = true;
            if (S("pick") is string pk) forcePick = pk;
            if (S("pick-filter") is string pf) pickerFilter = pf;
            if (S("terrain") is string tm) SetTerrainMode(tm != "false");
            if (S("brush-at") is string ba) { var q = Array.ConvertAll(ba.Split(','), x => float.Parse(x, CultureInfo.InvariantCulture)); forcedBrushScreen = new System.Numerics.Vector2(q[0], q[1]); }
            if (S("brush-radius") is string br && Brush != null) Brush.Radius = float.Parse(br, CultureInfo.InvariantCulture);
            if (S("brush-tool") is string bt && Brush != null) Brush.Tool = Enum.Parse<TerrainTool>(bt, true);
            if (S("brush-strength") is string bs && Brush != null) Brush.Strength = float.Parse(bs, CultureInfo.InvariantCulture);
            if (S("wheel") is string wh)
            {
                // the tool wheel shown open at a screen point ("x,y" or "false"), "wheel-hover" lighting a tool
                forcedWheel = wh != "false";
                if (forcedWheel) { var q = Array.ConvertAll(wh.Split(','), x => float.Parse(x, CultureInfo.InvariantCulture)); wheelOpen = true; wheelCentre = new System.Numerics.Vector2(q[0], q[1]); }
            }
            if (S("wheel-hover") is string wv) wheelHover = Array.IndexOf(TerrainBrush.Tools, Enum.Parse<TerrainTool>(wv, true));
            if (S("ui-inspector") is string uin) showUiInspector = uin != "false";
            if (S("ui-pick") is string up)
            {
                // select the node under a screen point of the first on-screen UI (scripts: what a click in Pick mode does)
                var q = Array.ConvertAll(up.Split(','), x => float.Parse(x, CultureInfo.InvariantCulture));
                lock (Kettle.UI.Ui.Live)
                    foreach (var w in Kettle.UI.Ui.Live)
                        if (w.TryGetTarget(out var u) && u.OnScreen)
                        {
                            var n = u.Pick(q[0] / u.Scale, q[1] / u.Scale);
                            uiSelected = n.Id;
                            Log.Info($"editor: UI node '{n.Name ?? "(none)"}' picked");
                            break;
                        }
            }
            if (S("save") == "true") Save();
            return true;
        }

        static void SetTerrainMode(bool on)
        {
            if (on && TerrainEdits.Instance == null) { Flash("Terrain edits are off (no edit layer)"); return; }
            terrainMode = on; showTerrain |= on;
            if (!on) Brush?.End();
            Flash(on ? "Terrain sculpting (T leaves)" : "");
        }

        static GameObject FindByName(string name)
        {
            foreach (var s in SceneRegistry.Loaded)
                foreach (var r in s.Roots)
                {
                    var t = FindIn(r.transform, name);
                    if (t != null) return t.gameObject;
                }
            return null;
        }
        static Transform FindIn(Transform t, string name)
        {
            if (t.name == name) return t;
            for (int i = 0; i < t.childCount; i++) { var r = FindIn(t.GetChild(i), name); if (r != null) return r; }
            return null;
        }
    }
}
