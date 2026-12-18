using System;
using System.Collections.Generic;
using System.IO;
using ImGuiNET;
using Kettle.Compat;
using Kettle.Compat.Editing;
using Kettle.Input;
using Kettle.UI;
using UnityEngine;
using Kettle.World;
using Vector2 = System.Numerics.Vector2;
using Vector4 = System.Numerics.Vector4;

namespace Kettle.Editor
{
    // EditorLook step 9, first slice: the editor's chrome on Kettle.UI, the same UI system games use. The resting pill
    // (Play/Edit, the live dot, the workspace, the command bar and its results, unsaved, the menu button), the tool pill,
    // toasts, the status line and live mode's caption are declared here each frame and drawn by Kettle.UI under the
    // panels, which are still ImGui (they move next). In Play this is all there is: ImGui doesn't run at all.
    //
    // The editor feeds this layer's input itself: the pointer (ImGui's, so the VR ray works the same), typed text and the
    // editing keys, never WASD or Space as navigation (those fly the camera). Panels drawn over the chrome win the
    // pointer; the chrome under the pointer keeps it from the scene and the panels.
    public static partial class EditorApp
    {
        static UiSystem chrome;
        static bool chromeFailed, chromeLookDirty = true, chromeDeclared, themeHooked;
        static ChromeLook look;
        static readonly UiTextBuffer commandText = new UiTextBuffer { Hint = CommandHint, MaxLength = 255 };
        const string CommandHint = "Find, do, or ask…";
        static UiRect topRect, toolRect, hitsRect, fieldRect;
        static bool chromeHover;
        static string chromeTip;
        static Vector2 mainMenuAt, scenesMenuAt, workspacesMenuAt;

        /// <summary>Opens a menu by key and submenus by label (edit scripts, for shots and checks).</summary>
        static void OpenMenuPath(string path)
        {
            if (string.IsNullOrEmpty(path)) { EditorMenu.Close(); return; }
            var parts = path.Split('/');
            switch (parts[0])
            {
                case "main": EditorMenu.Show("main", mainMenuAt, true, MenuContents); break;
                case "scenes": EditorMenu.Show("scenes", scenesMenuAt, false, ScenesMenu); break;
                case "workspaces": EditorMenu.Show("workspaces", workspacesMenuAt, false, WorkspacesMenu); break;
                default: Log.Warn($"editor: no menu '{parts[0]}'"); return;
            }
            for (int d = 1; d < parts.Length; d++)
                if (!EditorMenu.OpenSub(d - 1, parts[d])) { Log.Warn($"editor: menu '{path}' has no '{parts[d]}'"); return; }
            Log.Info($"editor: menu {path} open");
        }

        static void WorkspacesMenu()
        {
            for (int i = 0; i < Workspaces.Count; i++)
                if (EditorMenu.Item(Workspaces[i].Name, i < 9 ? $"Ctrl+{i + 1}" : null, Workspaces[i] == CurrentWorkspace)) UseWorkspace(Workspaces[i].Name);
        }
        static readonly ChromeOverlay overlay = new ChromeOverlay();
        static readonly Dot liveDot = new Dot { Pulse = true }, workspaceDot = new Dot(), unsavedDot = new Dot();
        static readonly Chevron chevron = new Chevron();
        static readonly IconDraw menuIcon = new IconDraw { Icon = Icon.More };
        static readonly IconDraw[] toolIcons =
        {
            new IconDraw { Icon = Icon.Select }, new IconDraw { Icon = Icon.Move }, new IconDraw { Icon = Icon.Rotate },
            new IconDraw { Icon = Icon.Scale }, new IconDraw { Icon = Icon.Sculpt }, new IconDraw { Icon = Icon.Paint },
        };

        /// <summary>The chrome's own frame height (a control's), in UI units.</summary>
        static float ControlH => Theme.Current.FontSize + Theme.Current.Spacing * 2.5f;

        static bool EnsureChrome()
        {
            if (chrome != null) return true;
            if (chromeFailed || RenderBridge.Instance == null) return false;
            try
            {
                var t = Theme.Current;
                string sym = ImGuiBackend.FindFont(new[] { "seguisym.ttf", "DejaVuSans.ttf" });
                string[] Chain(string[] names) => ImGuiBackend.FindFont(names) is string f ? new[] { f } : Array.Empty<string>();
                UiFontFamily Family(string name, string[] names)
                {
                    var links = new List<string[]> { Chain(names) };
                    if (sym != null) links.Add(new[] { sym });
                    return UiFontFamily.FromFiles(name, links.ToArray());
                }
                UiFontFamily regular, bold;
                try { regular = Family("Editor", t.UiFonts); } catch { regular = UiFontFamily.SystemSans(); }
                try { bold = Family("Editor Bold", t.BoldFonts); } catch { bold = UiFontFamily.SystemSans(bold: true); }
                chrome = new UiSystem(HostSystems.Gpu, RenderBridge.Instance.Renderer.Uploads, regular, bold) { ReadInputHub = false };
                // menus and tooltips: their own layer, drawn after the panels (they open over them)
                UiFontFamily pr, pb;
                try { pr = Family("Editor", t.UiFonts); } catch { pr = UiFontFamily.SystemSans(); }
                try { pb = Family("Editor Bold", t.BoldFonts); } catch { pb = UiFontFamily.SystemSans(bold: true); }
                popups = new UiSystem(HostSystems.Gpu, RenderBridge.Instance.Renderer.Uploads, pr, pb) { ReadInputHub = false };
                popups.Ui.DebugName = "Editor menus"; popups.Ui.HoverFocuses = false;
                ImGuiBackend.PointerTaken = MenuUnderPixel;
                chrome.Ui.DebugName = "Editor chrome";
                chrome.Ui.HoverFocuses = false;
                chromeLookDirty = true;
                if (!themeHooked) { themeHooked = true; Theme.Changed += () => chromeLookDirty = true; }   // a theme switch restyles the chrome too
                Log.Info("editor: chrome on Kettle.UI");
                return true;
            }
            catch (Exception e) { Log.Exception(e, "editor chrome (Kettle.UI)"); chromeFailed = true; return false; }
        }

        /// <summary>Starts the chrome's frame: its input (pointer in display pixels, or none while a panel has it), then the
        /// declaration of everything it shows. <see cref="EndChrome"/> lays it out and draws it into its canvas.</summary>
        static void BeginChrome(Vector2 displayPx, Vector2 mousePx, bool mouseDown, float wheel, bool panelsHaveMouse, bool edit)
        {
            if (chromeLookDirty || look == null || look.Glass != (Theme.Current.Glass && !inVr))
            {
                if (Theme.FontsChanged && chrome != null) { chrome.Dispose(); chrome = null; popups?.Dispose(); popups = null; if (!EnsureChrome()) return; }
                look = new ChromeLook(Theme.Current, Theme.Current.Glass && !inVr, ControlH);
                chromeLookDirty = false;
            }
            float s = Scale;
            var input = chrome.Input;
            input.ClearPointers(); input.ClearButtons();
            // a panel over the chrome keeps the pointer (a press there still ends editing in the bar)
            var raw = mousePx / s;
            bool overMenu = mousePx.X > -1e5f && MenuContains(raw.X, raw.Y);
            chromeSize = displayPx / s;
            menuPointer = mousePx.X > -1e5f ? raw : new Vector2(-1e5f); menuDown = mouseDown;
            var m = panelsHaveMouse || overMenu ? new Vector2(-1e5f) : raw;
            if (mousePx.X > -1e5f) input.AddPointer(0, m.X, m.Y, mouseDown, wheel);
            UiInputFromHub.ReadTextKeys(input);
            if (!edit && !playBar) input.TextLength = 0;
            chromeHover = overMenu || (!panelsHaveMouse && mousePx.X > -1e5f && (topRect.Contains(m.X, m.Y) || toolRect.Contains(m.X, m.Y) || (commandOpen && hitsRect.Contains(m.X, m.Y))));
            chromeTip = null;
            var ui = chrome.Begin(displayPx.X, displayPx.Y, Math.Max(1e-4f, Time.unscaledDeltaTime), s);

            // Ctrl K: the bar takes the keyboard
            var k = InputHub.Keys;
            if (k.Pressed[14] && (k.Down[224] || k.Down[228])) { ui.Edit(commandText); commandOpen = true; if (!edit) playBar = true; }
            if (commandFocus) { ui.Edit(commandText, selectAll: false); commandFocus = false; commandOpen = true; }

            chromeDeclared = true;
            ui.Custom("overlay", -1, look.Overlay, overlay);
            if (edit) { TopPillUi(ui); ToolPillUi(ui); }
            else if (playBar) PlayBarUi(ui);
            else { topRect = default; toolRect = default; }
            if (!edit && EditorMenu.IsOpen) { EditorMenu.Close(); menuLevels = 0; }
        }

        static void EndChrome()
        {
            if (!chromeDeclared) return;
            chromeDeclared = false;
            chrome.Ui.EndFrame();
        }

        /// <summary>Draws the chrome's canvas (after the frost has been made, before the panels).</summary>
        static unsafe void RenderChrome(Kettle.Render.GpuTexture target)
        {
            if (chrome == null || target == null) return;
            chrome.Renderer.Render(HostSystems.Gpu.Cmd, target, chrome.Ui.Canvas);
        }

        /// <summary>Draws the menus and the tooltip (after the panels).</summary>
        static unsafe void RenderPopups(Kettle.Render.GpuTexture target)
        {
            if (popups == null || target == null || !popupsDrawn) return;
            popups.Renderer.Render(HostSystems.Gpu.Cmd, target, popups.Ui.Canvas);
        }

        // ------------------------------------------------------------------ the top pill

        static void TopPillUi(Ui ui)
        {
            var t = Theme.Current;
            ui.Begin("top", look.Pill);
            // Play | Edit
            ui.Begin("mode", look.Seg);
            if (ui.Button("play", "Play", look.SegOff)) SetMode(false);
            ui.Button("edit", "Edit", look.SegOn);
            ui.End();
            // the open scene: a click lists the project's scenes
            bool sceneHit = ui.BeginButton("scene", -1, look.Chip);
            ui.Label("text", OpenSceneName, look.SceneLabel);
            ui.Custom("chevron", -1, look.Chevron, chevron);
            ui.End();
            {
                var r = ui.State.Rect;
                scenesMenuAt = new Vector2(r.X, r.Bottom + 6);
                if (sceneHit) EditorMenu.Toggle("scenes", scenesMenuAt, false, ScenesMenu);
                if (ui.State.Hovered && !EditorMenu.IsShowing("scenes")) chromeTip = SceneTip();
            }
            // the live dot: the game runs (click pauses), amber when paused
            bool paused = PlayerLoop.Paused;
            liveDot.Color = Col(paused ? t.Waiting : t.Live); liveDot.Pulse = !paused;
            if (ui.BeginButton("live", -1, look.Flat))
            {
                PlayerLoop.Paused = !paused;
            }
            ui.Custom("dot", -1, look.DotBox, liveDot);
            ui.Label("text", paused ? "Paused" : "Live", look.Label);
            ui.End();
            if (ui.State.Hovered) chromeTip = paused ? "Paused: click to run (Step in the menu)" : "The game is running: click to pause";
            // the workspace (when the project has more than one)
            if (Workspaces.Count > 1)
            {
                workspaceDot.Color = Col(t.TextDim);
                bool wsHit = ui.BeginButton("workspace", -1, look.Chip);
                ui.Custom("dot", -1, look.SmallDot, workspaceDot);
                ui.Label("text", CurrentWorkspace.Name, look.Label);
                ui.End();
                var r = ui.State.Rect;
                workspacesMenuAt = new Vector2(r.X, r.Bottom + 6);
                if (wsHit) EditorMenu.Toggle("workspaces", workspacesMenuAt, false, WorkspacesMenu);
                if (ui.State.Hovered) chromeTip = "Workspace: what's offered (Ctrl 1–9)";
            }
            CommandBarUi(ui, 300);
            // unsaved changes
            int dirty = EditCommands.DirtyCount;
            if (dirty > 0)
            {
                unsavedDot.Color = Col(t.Waiting);
                if (ui.BeginButton("unsaved", -1, look.Chip)) Save();
                ui.Custom("dot", -1, look.SmallDot, unsavedDot);
                ui.Label("text", UnsavedText(dirty), look.Label);
                ui.End();
                if (ui.State.Hovered) chromeTip = "Save into the edit layer (Ctrl+S)";
            }
            // everything else: the menu
            bool menuHit = ui.Custom("menu", -1, look.IconBtn, menuIcon);
            if (ui.State.Hovered && !EditorMenu.IsShowing("main")) chromeTip = "Menu";
            ui.End();
            topRect = ui.State.Rect;
            topPillBottom = topRect.Bottom * Scale;
            mainMenuAt = new Vector2(topRect.Right, topRect.Bottom + 6);
            if (menuHit) EditorMenu.Toggle("main", mainMenuAt, true, MenuContents);
            HitsUi(ui);
        }

        static string unsavedText; static int unsavedFor = -1;
        static string UnsavedText(int n) { if (n != unsavedFor) { unsavedFor = n; unsavedText = n + " unsaved"; } return unsavedText; }

        /// <summary>The command bar: Kettle.UI's text field, with the mic inside its right end.</summary>
        static void CommandBarUi(Ui ui, float width)
        {
            var t = Theme.Current;
            if (look.CmdBox.Width.Value != width) { look.CmdBox.Width = width; look.CmdBox.Changed(); }
            ui.Begin("command", look.CmdBox);
            commandText.CaretColor = Col(t.Text); commandText.HintColor = Col(Theme.WithAlpha(t.TextDim, 0.9f)); commandText.SelectionColor = Col(Theme.WithAlpha(t.Accent, 0.35f));
            var r = ui.TextField("field", commandText, look.CmdField);
            ui.End();
            fieldRect = ui.State.Rect;

            string text = CommandText();
            if (r.Editing || r.Submitted || commandForced)
            {
                if (r.Editing) commandOpen = true;
                if (text != commandLast || commandHits.Count == 0) { commandLast = text; FindCommands(text); }
            }
            if (r.Cancelled) { CloseCommand(); return; }
            if (r.Down) commandPick = Math.Min(commandPick + 1, commandHits.Count - 1);
            if (r.Up) commandPick = Math.Max(commandPick - 1, 0);
            if (r.Submitted && commandHits.Count > 0) { RunCommand(Math.Clamp(commandPick, 0, commandHits.Count - 1)); return; }
            // nothing matched: the words go to the agents as an ask, as they are (no parsing on our side)
            if (r.Submitted && text.Length > 0) { CloseCommand(); var a = Asks.Post(text, "typed"); Notify($"Asked #{a.Id}: the answer shows here and in Activity"); return; }
            // a press anywhere but the bar and its list closes the list
            if (!r.Editing && !commandForced && commandOpen && InputHub.MouseButtons.Pressed[(int)MouseButton.Left] && !chromeHover) commandOpen = false;
        }

        /// <summary>The bar's results under it: grouped, the letters that matched lit, the keys at the foot.</summary>
        static void HitsUi(Ui ui)
        {
            if (!commandOpen || commandHits.Count == 0) { hitsRect = default; return; }
            // under the field, but clear of the panels docked at either side (moved over, narrowed if it must be)
            float w = Math.Max(fieldRect.W, 470), gap = 12;
            float left = LeftDockRight > 0 ? LeftDockRight + gap : gap, right = RightDockLeft(ImGui.GetIO().DisplaySize.X) - gap;
            w = Math.Min(w, Math.Max(280, right - left));
            float x = Math.Clamp(fieldRect.CenterX - w * 0.5f, left, Math.Max(left, right - w));
            look.Hits.Offset = new Vector2(x, fieldRect.Bottom + 10);
            look.Hits.Width = w;
            look.Hits.Changed();
            ui.Begin("hits", look.Hits);
            string q = CommandText();
            HitGroup? group = null;
            for (int i = 0; i < commandHits.Count; i++)
            {
                var hit = commandHits[i];
                if (hit.Group != group)
                {
                    group = hit.Group;
                    ui.Label("group", (int)hit.Group, GroupHeads[(int)hit.Group], look.HitGroup);
                }
                bool sel = i == commandPick;
                if (ui.BeginButton("hit", i, sel ? look.HitRowOn : look.HitRow)) { ui.End(); ui.End(); RunCommand(i); hitsRect = default; return; }
                if (ui.State.Hovered && chrome.Input.PointerCount > 0 && commandPick != i && PointerMoved()) commandPick = i;
                if (sel) { ui.Begin("bar", look.SelBar); ui.End(); }
                ui.Label("label", RichOf(hit, hit.Group == HitGroup.Recent || hit.Group == HitGroup.Ask ? "" : q), look.HitLabel);
                if (!string.IsNullOrEmpty(hit.Detail)) ui.Label("detail", hit.Detail, look.HitDetail);
                ui.End();
            }
            ui.Label("keys", "↑↓ pick · Enter run · Esc close", look.HitFoot);
            ui.End();
            hitsRect = ui.State.Rect;
        }

        static readonly string[] GroupHeads = { "RECENT", "VALUES", "OBJECTS", "DO", "ASSETS", "ASK" };
        static Vector2 lastPointer;
        static bool PointerMoved()
        {
            var p = chrome.Input.Pointers[0];
            bool moved = Math.Abs(p.X - lastPointer.X) + Math.Abs(p.Y - lastPointer.Y) > 0.5f;
            lastPointer = new Vector2(p.X, p.Y);
            return moved;
        }

        /// <summary>The label with the letters that matched in the accent (rich text), made once per hit and query.</summary>
        static string RichOf(Hit hit, string q)
        {
            if (hit.Rich != null && hit.RichQuery == q) return hit.Rich;
            hit.RichQuery = q;
            var label = hit.Label;
            if (q.Length == 0) return hit.Rich = label;
            Span<bool> mark = label.Length <= 256 ? stackalloc bool[label.Length] : new bool[label.Length];
            Matches(label, q, mark);
            var sb = new System.Text.StringBuilder(label.Length + 32);
            for (int i = 0; i < label.Length; i++)
            {
                if (mark[i] && (i == 0 || !mark[i - 1])) sb.Append("<c=").Append(look.AccentHex).Append('>');
                sb.Append(label[i]);
                if (mark[i] && (i == label.Length - 1 || !mark[i + 1])) sb.Append("</c>");
            }
            return hit.Rich = sb.ToString();
        }

        // ------------------------------------------------------------------ the tool pill

        static void ToolPillUi(Ui ui)
        {
            ui.Begin("tools", look.ToolPill);
            bool objectTools = !terrainMode;
            if (Offers("select") && ToolButton(ui, 0, objectTools && gizmo == GizmoMode.Select, "Select (Q)")) { SetTerrainMode(false); gizmo = GizmoMode.Select; }
            if (Offers("move") && ToolButton(ui, 1, objectTools && gizmo == GizmoMode.Move, "Move (W)")) { SetTerrainMode(false); gizmo = GizmoMode.Move; }
            if (Offers("rotate") && ToolButton(ui, 2, objectTools && gizmo == GizmoMode.Rotate, "Rotate (E)")) { SetTerrainMode(false); gizmo = GizmoMode.Rotate; }
            if (Offers("scale") && ToolButton(ui, 3, objectTools && gizmo == GizmoMode.Scale, "Scale (R)")) { SetTerrainMode(false); gizmo = GizmoMode.Scale; }
            bool any = Offers("select") || Offers("move") || Offers("rotate") || Offers("scale");
            if ((Offers("sculpt") || Offers("paint")) && any) { ui.Begin("sep", look.ToolSep); ui.End(); }
            if (Offers("sculpt"))
            {
                bool sculpt = terrainMode && Brush != null && Brush.Tool != TerrainTool.Paint && Brush.Tool != TerrainTool.Scatter;
                if (ToolButton(ui, 4, sculpt, "Sculpt the terrain (T)")) { SetTerrainMode(true); if (Brush != null && !sculpt) Brush.Tool = TerrainTool.Raise; }
            }
            if (Offers("paint"))
            {
                bool paint = terrainMode && Brush != null && Brush.Tool == TerrainTool.Paint;
                if (ToolButton(ui, 5, paint, "Paint the ground")) { SetTerrainMode(true); if (Brush != null) Brush.Tool = TerrainTool.Paint; }
            }
            for (int i = 0; i < HostTools.Count; i++)
            {
                var (name, glyph, active, pick) = HostTools[i];
                if (!Offers(name)) continue;
                bool on = active();
                if (ui.Button("host", i, glyph, on ? look.ToolGlyphOn : look.ToolGlyph)) pick();
                if (ui.State.Hovered) chromeTip = name;
            }
            ui.End();
            toolRect = ui.State.Rect;
        }

        static bool ToolButton(Ui ui, int i, bool active, string tip)
        {
            toolIcons[i].Active = active;
            bool r = ui.Custom("tool", i, active ? look.ToolBtnOn : look.ToolBtn, toolIcons[i]);
            if (ui.State.Hovered) chromeTip = tip;
            return r;
        }

        // ------------------------------------------------------------------ Play

        /// <summary>Play mode's command bar: Ctrl K shows it alone at the top, over the game; Esc or running something closes it.</summary>
        static void PlayBarUi(Ui ui)
        {
            ui.Begin("top", look.Pill);
            CommandBarUi(ui, 420);
            ui.End();
            topRect = ui.State.Rect;
            toolRect = default;
            HitsUi(ui);
            if (!commandOpen && !chrome.Ui.TextEditing) playBar = false;
        }

        // ------------------------------------------------------------------ menus and tooltips (EditorMenu, on Kettle.UI)

        static string sceneTip, sceneTipFor;
        static string SceneTip()
        {
            var p = SceneRegistry.Active?.Path;
            if (!ReferenceEquals(p, sceneTipFor)) { sceneTipFor = p; sceneTip = $"Scene: {p ?? "none"} · click to open another"; }
            return sceneTip;
        }

        static UiSystem popups;
        static bool popupsDrawn;
        static Vector2 chromeSize, menuPointer = new Vector2(-1e5f);
        static bool menuDown;

        /// <summary>The menus and the tooltip, last in the editor's frame (so a menu's action runs where ImGui's did).</summary>
        static void ChromePopups()
        {
            popupsDrawn = false;
            if (popups == null || chrome == null) return;
            float s = Scale;
            var input = popups.Input;
            input.ClearPointers(); input.ClearButtons();
            if (menuPointer.X > -1e4f) input.AddPointer(0, menuPointer.X, menuPointer.Y, menuDown, 0);
            var ui = popups.Begin(chromeSize.X * s, chromeSize.Y * s, Math.Max(1e-4f, Time.unscaledDeltaTime), s);
            MenusUi(ui);
            TooltipUi(ui);
            ui.EndFrame();
            popupsDrawn = true;
        }

        static readonly UiRect[] menuRects = new UiRect[8], openerRects = new UiRect[8];
        static int menuLevels;

        /// <summary>True where an open menu is (chrome units, last frame's layout): the chrome has the pointer there and
        /// the panels under it don't.</summary>
        internal static bool MenuContains(float x, float y)
        {
            for (int i = 0; i < menuLevels; i++) if (menuRects[i].Contains(x, y)) return true;
            return false;
        }

        /// <summary>Whether a display-pixel point is over an open menu (ImGui then gets no mouse there).</summary>
        static bool MenuUnderPixel(float x, float y) { float s = Scale; return menuLevels > 0 && MenuContains(x / s, y / s); }

        static void MenusUi(Ui ui)
        {
            if (!EditorMenu.IsOpen) { menuLevels = 0; return; }
            // Esc, or a press outside the menus and the pills (their buttons open and close menus themselves), closes
            var p = menuPointer;
            if (InputHub.Keys.Pressed[41] || (InputHub.MouseButtons.Pressed[(int)MouseButton.Left] && !MenuContains(p.X, p.Y) && !topRect.Contains(p.X, p.Y) && !toolRect.Contains(p.X, p.Y)))
            { EditorMenu.Close(); menuLevels = 0; return; }
            EditorMenu.Build();
            if (EditorMenu.Clicked || !EditorMenu.IsOpen) { EditorMenu.Close(); menuLevels = 0; return; }
            var entries = EditorMenu.Entries;
            EditorMenu.HoveredId = 0;
            int levels = Math.Min(EditorMenu.OpenDepth + 1, look.MenuPanels.Length);
            float screenW = chromeSize.X;
            for (int L = 0; L < levels; L++)
            {
                var st = look.MenuPanels[L];
                Vector2 off, pivot;
                if (L == 0) { off = EditorMenu.At; pivot = new Vector2(EditorMenu.RightAligned ? 1 : 0, 0); }
                else
                {
                    var prev = menuRects[L - 1]; var opener = openerRects[L];
                    bool left = EditorMenu.RightAligned || prev.Right + 4 + Math.Max(220, menuRects[L].W) > screenW;
                    off = new Vector2(left ? prev.X - 4 : prev.Right + 4, opener.Y - 6);
                    pivot = new Vector2(left ? 1 : 0, 0);
                }
                if (st.Offset != off || st.Pivot != pivot) { st.Offset = off; st.Pivot = pivot; st.Changed(); }
                ui.Begin("menu", L, st);
                int row = 0;
                for (int i = 0; i < entries.Count; i++)
                {
                    var e = entries[i];
                    if (e.Level != L) continue;
                    switch (e.Kind)
                    {
                        case EditorMenu.Kind.Separator: ui.Begin("sep", row++, look.MenuSep); ui.End(); continue;
                        case EditorMenu.Kind.Heading: ui.Label("head", row++, e.Label, look.MenuHead); continue;
                    }
                    bool hit = ui.BeginButton("row", row++, e.Enabled ? look.MenuRow : look.MenuRowOff, disabled: !e.Enabled);
                    ui.Label("check", 0, e.Selected ? "✓" : "", look.MenuCheck);
                    ui.Label("label", 0, e.Label, e.Enabled ? look.MenuLabel : look.MenuLabelOff);
                    if (e.Shortcut != null) ui.Label("key", 0, e.Shortcut, look.MenuKey);
                    if (e.Kind == EditorMenu.Kind.Sub) ui.Label("more", 0, "›", look.MenuKey);
                    ui.End();
                    var rs = ui.State;
                    bool isOpenSub = e.Kind == EditorMenu.Kind.Sub && EditorMenu.OpenDepth > L && EditorMenu.OpenPath[L] == e.Id;
                    if (isOpenSub && L + 1 < openerRects.Length) openerRects[L + 1] = rs.Rect;
                    if (rs.Hovered)
                    {
                        EditorMenu.HoveredId = e.Id;
                        if (e.Tip != null) chromeTip = e.Tip;
                        if (e.Kind == EditorMenu.Kind.Sub && e.Enabled) { EditorMenu.OpenPath[L] = e.Id; EditorMenu.OpenDepth = L + 1; if (L + 1 < openerRects.Length) openerRects[L + 1] = rs.Rect; }
                        else if (EditorMenu.OpenDepth > L) EditorMenu.OpenDepth = L;
                    }
                    if (hit && e.Enabled)
                    {
                        if (e.Kind == EditorMenu.Kind.Item) { EditorMenu.PendingClick = e.Id; Log.Info($"editor: menu {EditorMenu.Key}: {e.Label}"); }
                        else { EditorMenu.OpenPath[L] = e.Id; EditorMenu.OpenDepth = L + 1; }
                    }
                }
                ui.End();
                menuRects[L] = ui.State.Rect;
            }
            menuLevels = levels;
        }

        /// <summary>The tooltip of what the pointer is on (pills, menus), near the pointer, after a short rest.</summary>
        static float tipSince; static string tipShown;
        static void TooltipUi(Ui ui)
        {
            if (chromeTip == null || menuPointer.X < -1e4f) { tipShown = null; return; }
            float now = Time.unscaledTime;
            if (!ReferenceEquals(chromeTip, tipShown)) { tipShown = chromeTip; tipSince = now; }
            if (now - tipSince < 0.35f) return;
            var st = look.Tooltip;
            var off = new Vector2(menuPointer.X + 14, menuPointer.Y + 20);
            float screenW = chromeSize.X, screenH = chromeSize.Y;
            var pivot = new Vector2(off.X + 300 > screenW ? 1 : 0, off.Y + 60 > screenH ? 1 : 0);
            if (pivot.X > 0) off.X = menuPointer.X - 8;
            if (pivot.Y > 0) off.Y = menuPointer.Y - 8;
            if (st.Offset != off || st.Pivot != pivot) { st.Offset = off; st.Pivot = pivot; st.Changed(); }
            ui.Label("tooltip", chromeTip, st);
        }

        // ------------------------------------------------------------------ the overlay: toasts, the status line, live mode's caption

        sealed class ChromeOverlay : IUiDrawable
        {
            public void Draw(UiCanvas cv, in UiDrawContext ctx) => DrawOverlay(cv, ctx.Rect, ctx.Time);
        }

        static void DrawOverlay(UiCanvas cv, UiRect screen, float time)
        {
            var te = cv.TextEngine;
            var t = Theme.Current;
            var ts = look.OverlayText;
            float now = Time.realtimeSinceStartup;
            // toasts: the newest lowest, each a small pill that fades in its last 0.6 s, beside the left column
            for (int i = toasts.Count - 1; i >= 0; i--) if (now - toasts[i].Born > ToastLife) toasts.RemoveAt(i);
            float y = screen.Bottom - 26;
            float left = (Open ? LeftDockRight / Scale : 0) + 24;
            // never under the tool pill: wrap before it
            float maxW = toolRect.W > 0 && toolRect.X > left ? Math.Max(160, toolRect.X - 16 - left - 34) : 560;
            for (int i = toasts.Count - 1; i >= 0; i--)
            {
                var to = toasts[i];
                float age = now - to.Born, a = Mathf.Clamp01((ToastLife - age) / 0.6f) * Mathf.Clamp01(age / 0.12f);
                var shaped = te.Shape(to.Shown, ts, maxW);
                float h = shaped.Height + 12;
                var r = new UiRect(left, y - h, shaped.Width + 34, h);
                cv.RoundRect(r, Math.Min(h * 0.5f, 15), Col(Theme.WithAlpha(t.PanelSolid, 0.85f * a)));
                cv.Circle(r.X + 13, r.Y + Math.Min(h * 0.5f, 15), 3.5f, Col(Theme.WithAlpha(to.Color.W > 0 ? to.Color : t.Accent, a)));
                cv.Text(shaped, r.X + 23, MathF.Round(r.Y + 6), ts, Col(Theme.WithAlpha(t.Text, a)));
                y -= h + 6;
            }
            if (!Open) return;
            StatusLineUi(cv, screen);
        }

        static void StatusLineUi(UiCanvas cv, UiRect screen)
        {
            if (string.IsNullOrEmpty(status) || Time.realtimeSinceStartup > statusUntil) return;
            var t = Theme.Current;
            var ts = look.OverlayText;
            float a = Mathf.Clamp01((statusUntil - Time.realtimeSinceStartup) / 0.6f);
            var shaped = cv.TextEngine.Shape(status, ts, 0);
            float h = shaped.Height + 14;
            var r = new UiRect(screen.CenterX - shaped.Width * 0.5f - 14, screen.Bottom - (20 + 54 + 22) - shaped.Height - 7, shaped.Width + 28, h);
            cv.RoundRect(r, h * 0.5f, Col(Theme.WithAlpha(t.PanelSolid, 0.85f * a)));
            cv.Text(shaped, r.X + 14, MathF.Round(r.Y + 7), ts, Col(Theme.WithAlpha(t.Text, a)));
        }

        // ------------------------------------------------------------------ small drawings

        static UiColor Col(Vector4 c) => UiColor.Rgba(c.X, c.Y, c.Z, c.W);

        sealed class Dot : IUiDrawable
        {
            public UiColor Color; public bool Pulse;
            public void Draw(UiCanvas cv, in UiDrawContext ctx)
            {
                var r = ctx.Rect;
                float rad = Math.Min(r.W, r.H) * 0.5f;
                if (Pulse)
                {
                    float p = 0.75f + 0.25f * MathF.Sin(ctx.Time * 3f);
                    var halo = new UiColor(Color.R, Color.G, Color.Bl, (byte)(Color.A * 0.3f));
                    cv.Circle(r.CenterX, r.CenterY, rad * p, halo);
                    cv.Circle(r.CenterX, r.CenterY, rad * 0.57f, Color);
                }
                else cv.Circle(r.CenterX, r.CenterY, rad, Color);
            }
        }

        sealed class Chevron : IUiDrawable
        {
            public void Draw(UiCanvas cv, in UiDrawContext ctx)
            {
                var r = ctx.Rect; var c = Col(Theme.Current.TextDim);
                float cx = r.CenterX, cy = r.CenterY + 1, w = r.W * 0.32f;
                cv.Line(cx - w, cy - w * 0.5f, cx, cy + w * 0.5f, 1.4f, c);
                cv.Line(cx, cy + w * 0.5f, cx + w, cy - w * 0.5f, 1.4f, c);
            }
        }

        sealed class IconDraw : IUiDrawable
        {
            public Icon Icon; public bool Active, Mic;
            public void Draw(UiCanvas cv, in UiDrawContext ctx)
            {
                var t = Theme.Current;
                var r = ctx.Rect;
                var c = new Vector2(r.CenterX, r.CenterY);
                if (Mic)
                {
                    if (Active)
                    {
                        float pulse = 0.5f + 0.5f * MathF.Sin(ctx.Time * 6f);
                        cv.Circle(c.X, c.Y, r.H * (0.42f + 0.08f * pulse), Col(Theme.WithAlpha(t.Live, 0.25f + 0.2f * pulse)));
                    }
                    Icons.Draw(cv, Icon, c, r.H * 0.32f, Col(Active ? t.Live : ctx.Hovered ? t.Text : t.TextDim));
                    return;
                }
                // glyphs about half the button: room around them, one weight across the set
                Icons.Draw(cv, Icon, c, Math.Min(r.W, r.H) * (Icon == Icon.More ? 0.3f : 0.27f), Col(Active ? t.TextOnLight : t.Text));
            }
        }

        /// <summary>The chrome's styles, made from the theme (again when it changes).</summary>
        sealed class ChromeLook
        {
            public readonly bool Glass;
            public readonly string AccentHex;
            public readonly UiStyle Pill, ToolPill, Seg, SegOn, SegOff, Flat, Chip, DotBox, SmallDot, Label, CmdBox, CmdField, Mic, IconBtn,
                SceneLabel, Chevron, ToolBtn, ToolBtnOn, ToolGlyph, ToolGlyphOn, ToolSep, Hits, HitGroup, HitRow, HitRowOn, SelBar, HitLabel, HitDetail, HitFoot, Overlay,
                MenuRow, MenuRowOff, MenuCheck, MenuLabel, MenuLabelOff, MenuKey, MenuSep, MenuHead, Tooltip;
            public readonly UiStyle[] MenuPanels = new UiStyle[7];
            public readonly UiTextStyle OverlayText;

            public ChromeLook(Theme t, bool glass, float h)
            {
                Glass = glass;
                var a = t.Accent;
                AccentHex = $"#{(int)(Math.Clamp(a.X, 0, 1) * 255):X2}{(int)(Math.Clamp(a.Y, 0, 1) * 255):X2}{(int)(Math.Clamp(a.Z, 0, 1) * 255):X2}";
                UiTextStyle Text(Vector4 c, bool bold = false, float size = 0) => new UiTextStyle
                {
                    FontName = bold ? "Editor Bold" : "Editor", Size = size > 0 ? size : t.FontSize, Color = Col(c), Wrap = false, MaxLines = 1, Ellipsis = true,
                };
                var text = Text(t.Text);
                OverlayText = text;
                UiStyle Panel(UiStyle s, float radius, Vector4 tint)
                {
                    s.Radius = radius;
                    if (glass)
                    {
                        s.Glass = true;
                        s.GlassLook = new UiGlass { Saturation = t.Saturate, Brightness = 1f, Grain = 0.015f, Refraction = 0f, Tint = Col(tint), Opacity = 1f };
                    }
                    else s.Background = Col(new Vector4(tint.X, tint.Y, tint.Z, t.Glass ? Math.Max(tint.W, 0.88f) : tint.W));
                    s.BorderWidth = 1; s.BorderColor = Col(Theme.WithAlpha(t.Highlight, 0.45f));
                    if (t.Shadow.W > 0) { s.ShadowColor = Col(Theme.WithAlpha(t.Shadow, 0.55f)); s.ShadowBlur = 26; s.ShadowOffset = new Vector2(0, 7); }
                    return s;
                }
                var none = new UiTransition { Duration = 0.08f, Ease = UiEase.OutCubic };
                Pill = Panel(new UiStyle
                {
                    Name = "editor pill", Position = UiPosition.Anchored, Anchor = new Vector2(0.5f, 0), Pivot = new Vector2(0.5f, 0), Offset = new Vector2(0, 20),
                    Direction = UiDirection.Row, AlignItems = UiAlign.Center, Padding = 8, Gap = 10,
                }, h * 0.5f + 8, t.Panel);
                ToolPill = Panel(new UiStyle
                {
                    Name = "editor tools", Position = UiPosition.Anchored, Anchor = new Vector2(0.5f, 1), Pivot = new Vector2(0.5f, 1), Offset = new Vector2(0, -20),
                    Direction = UiDirection.Row, AlignItems = UiAlign.Center, Padding = 6, Gap = 4,
                }, t.ControlRadius * 1.15f + 6, t.Panel);
                Seg = new UiStyle { Direction = UiDirection.Row, AlignItems = UiAlign.Center, Height = h, Padding = 2, Background = Col(t.Control), Radius = h * 0.5f };
                SegOff = new UiStyle
                {
                    Height = h - 4, Padding = new UiEdges(14, 0, 14, 0), AlignItems = UiAlign.Center, Radius = (h - 4) * 0.5f, Text = text,
                    Hover = new UiStateStyle { Background = Col(t.ControlHover) }, Transition = none,
                };
                SegOn = new UiStyle
                {
                    Height = h - 4, Padding = new UiEdges(14, 0, 14, 0), AlignItems = UiAlign.Center, Radius = (h - 4) * 0.5f, Text = Text(t.TextOnLight, bold: true),
                    Background = Col(t.ControlActive), Transition = none,
                };
                Flat = new UiStyle
                {
                    Direction = UiDirection.Row, AlignItems = UiAlign.Center, Height = h, Padding = new UiEdges(4, 0, 8, 0), Gap = 5, Radius = h * 0.5f,
                    Hover = new UiStateStyle { Background = Col(t.ControlHover) }, Transition = none,
                };
                Chip = new UiStyle
                {
                    Direction = UiDirection.Row, AlignItems = UiAlign.Center, Height = h, Padding = new UiEdges(9, 0, 12, 0), Gap = 7, Radius = h * 0.5f,
                    Background = Col(t.Control), Hover = new UiStateStyle { Background = Col(t.ControlHover) }, Transition = none,
                };
                DotBox = new UiStyle { Width = 14, Height = 14, PointerTransparent = true };
                SmallDot = new UiStyle { Width = 7, Height = 7, PointerTransparent = true };
                Label = new UiStyle { Text = text, PointerTransparent = true };
                SceneLabel = new UiStyle { Text = Text(t.Text, bold: true), MaxWidth = 150, PointerTransparent = true };
                Chevron = new UiStyle { Width = 12, Height = 12, PointerTransparent = true };
                CmdBox = new UiStyle { Direction = UiDirection.Row, AlignItems = UiAlign.Center, Width = 300, Height = h, Background = Col(t.Control), Radius = h * 0.5f, Padding = new UiEdges(0, 0, 2, 0) };
                CmdField = new UiStyle { Width = UiSize.Grow(), Height = h, Padding = new UiEdges(14, 0, 4, 0), Text = text };
                Mic = new UiStyle { Width = h, Height = h, Focusable = true, Radius = h * 0.5f };
                IconBtn = new UiStyle { Width = h, Height = h, Focusable = true, Radius = Math.Min(t.ControlRadius * 1.15f, h * 0.5f), Hover = new UiStateStyle { Background = Col(t.ControlHover) }, Transition = none };
                float b = 42, rad = t.ControlRadius * 1.15f;
                ToolBtn = new UiStyle { Width = b, Height = b, Focusable = true, Radius = rad, Hover = new UiStateStyle { Background = Col(t.ControlHover) }, Transition = none };
                ToolBtnOn = new UiStyle { Width = b, Height = b, Focusable = true, Radius = rad, Background = Col(t.ControlActive), Transition = none };
                ToolGlyph = new UiStyle { Width = b, Height = b, Radius = rad, AlignItems = UiAlign.Center, Justify = UiJustify.Center, Text = Text(t.Text, size: t.FontSize * 1.2f), Hover = new UiStateStyle { Background = Col(t.ControlHover) }, Transition = none };
                ToolGlyphOn = new UiStyle { Width = b, Height = b, Radius = rad, AlignItems = UiAlign.Center, Justify = UiJustify.Center, Text = Text(t.TextOnLight, size: t.FontSize * 1.2f), Background = Col(t.ControlActive), Transition = none };
                ToolSep = new UiStyle { Width = 1, Height = b * 0.56f, Background = Col(t.Separator), PointerTransparent = true };
                Hits = Panel(new UiStyle
                {
                    Name = "editor command hits", Position = UiPosition.Anchored, Direction = UiDirection.Column, Padding = 8, Gap = 2, Width = 470,
                }, t.ControlRadius + 8, t.PanelBright);
                HitGroup = new UiStyle { Padding = new UiEdges(6, 4, 6, 1), Text = Text(t.TextDim, size: t.FontSize * 0.86f), PointerTransparent = true };
                HitRow = new UiStyle
                {
                    Direction = UiDirection.Row, AlignItems = UiAlign.Center, Width = UiSize.Grow(), Height = t.FontSize + 10, Padding = new UiEdges(10, 0, 10, 0), Gap = 12,
                    Radius = t.ControlRadius, Hover = new UiStateStyle { Background = Col(t.ControlHover) }, Transition = none,
                };
                HitRowOn = new UiStyle
                {
                    Direction = UiDirection.Row, AlignItems = UiAlign.Center, Width = UiSize.Grow(), Height = t.FontSize + 10, Padding = new UiEdges(10, 0, 10, 0), Gap = 12,
                    Radius = t.ControlRadius, Background = Col(t.ControlActive with { W = 0.16f }), Transition = none,
                };
                // the copper bar at the selected row's left edge
                SelBar = new UiStyle { Position = UiPosition.Anchored, Anchor = new Vector2(0, 0.5f), Pivot = new Vector2(0, 0.5f), Offset = new Vector2(2, 0), Width = 3, Height = t.FontSize - 2, Background = Col(t.Accent), Radius = 1.5f, PointerTransparent = true };
                var rich = Text(t.Text); rich.RichText = true;
                HitLabel = new UiStyle { Width = UiSize.Grow(), Text = rich, PointerTransparent = true };
                HitDetail = new UiStyle { MaxWidth = 210, Shrink = 1, Text = Text(t.TextDim), PointerTransparent = true };
                HitFoot = new UiStyle { Padding = new UiEdges(6, 4, 6, 0), Text = Text(Theme.WithAlpha(t.TextDim, 0.7f), size: t.FontSize * 0.86f), PointerTransparent = true };
                Overlay = new UiStyle { Position = UiPosition.Anchored, Width = UiSize.Percent(1), Height = UiSize.Percent(1), PointerTransparent = true };
                // menus (EditorMenu): one panel style per level (each has its own place)
                for (int i = 0; i < MenuPanels.Length; i++)
                    MenuPanels[i] = Panel(new UiStyle
                    {
                        Name = "editor menu", Position = UiPosition.Anchored, Direction = UiDirection.Column, Padding = 6, Gap = 1, MinWidth = 200,
                    }, t.ControlRadius + 6, t.PanelBright);
                float rowH = t.FontSize + 12;
                MenuRow = new UiStyle
                {
                    Direction = UiDirection.Row, AlignItems = UiAlign.Center, Width = UiSize.Grow(), Height = rowH, Padding = new UiEdges(6, 0, 10, 0), Gap = 8,
                    Radius = t.ControlRadius, Hover = new UiStateStyle { Background = Col(t.ControlHover) }, Transition = none,
                };
                MenuRowOff = new UiStyle { Direction = UiDirection.Row, AlignItems = UiAlign.Center, Width = UiSize.Grow(), Height = rowH, Padding = new UiEdges(6, 0, 10, 0), Gap = 8 };
                MenuCheck = new UiStyle { Width = 14, Text = Text(t.Accent, bold: true), PointerTransparent = true };
                MenuLabel = new UiStyle { Width = UiSize.Grow(), Text = text, PointerTransparent = true };
                MenuLabelOff = new UiStyle { Width = UiSize.Grow(), Text = Text(Theme.WithAlpha(t.TextDim, 0.6f)), PointerTransparent = true };
                MenuKey = new UiStyle { Text = Text(t.TextDim, size: t.FontSize * 0.9f), PointerTransparent = true };
                MenuSep = new UiStyle { Width = UiSize.Grow(), Height = 1, Background = Col(t.Separator), PointerTransparent = true };
                MenuHead = new UiStyle { Padding = new UiEdges(10, 4, 10, 2), Text = Text(t.TextDim, size: t.FontSize * 0.86f), PointerTransparent = true };
                Tooltip = Panel(new UiStyle
                {
                    Name = "editor tooltip", Position = UiPosition.Anchored, Padding = new UiEdges(10, 6, 10, 6), MaxWidth = 420, PointerTransparent = true,
                    Text = Text(t.Text, size: t.FontSize * 0.93f),
                }, t.ControlRadius, t.PanelSolid);
                Tooltip.Text.Wrap = true; Tooltip.Text.MaxLines = 0; Tooltip.Text.Ellipsis = false;
            }
        }
    }
}
