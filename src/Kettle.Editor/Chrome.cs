using System;
using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;
using Kettle.Compat;
using Kettle.Compat.Editing;
using UnityEngine;
using Object = UnityEngine.Object;
using Vector2 = System.Numerics.Vector2;
using Vector4 = System.Numerics.Vector4;

namespace Kettle.Editor
{
    // Show only what's needed (docs/EditorLook.md): the top pill (Play/Edit, the live dot, the command bar, the menu), the
    // tool pill, the inspector sliding in on a selection, the hierarchy on demand from the left edge, key hints, toasts.
    public static partial class EditorApp
    {
        const ImGuiWindowFlags ChromeFlags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings
            | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoBringToFrontOnFocus;

        static float topPillBottom;
        static float inspT, hierT, terrT;      // slide-in, 0 = out, 1 = in
        static bool hierPeek;
        static byte[] commandBuf = new byte[256];
        static bool commandOpen; static int commandPick;
        static readonly List<(string label, string detail, Action run)> commandHits = new List<(string, string, Action)>();

        /// <summary>The game's own tools on the tool pill, after the engine's (a name, a one-letter glyph, whether it is
        /// the tool in use, and what picking it does).</summary>
        public static readonly List<(string name, string glyph, Func<bool> active, Action pick)> HostTools = new List<(string, string, Func<bool>, Action)>();

        static float Ease(float cur, bool target)
        {
            float ms = Theme.Current.MotionMs;
            float step = ms <= 0 ? 1f : Time.unscaledDeltaTime * 1000f / ms;
            return Mathf.Clamp01(cur + (target ? step : -step));
        }
        static float Smooth(float t) => t * t * (3 - 2 * t);

        // ------------------------------------------------------------------ top pill

        static void TopPill()
        {
            var io = ImGui.GetIO();
            var t = Theme.Current;
            float s = Scale;
            ImGui.SetNextWindowPos(new Vector2(io.DisplaySize.X * 0.5f, 20 * s), ImGuiCond.Always, new Vector2(0.5f, 0));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8, 8) * s);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, t.PanelRadius * s);
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(10, 6) * s);
            bool vis = ImGui.Begin("##toppill", ChromeFlags);
            ImGui.PopStyleVar(3);
            if (vis)
            {
                var p = ImGui.GetWindowPos(); var sz = ImGui.GetWindowSize();
                Frost.Panel(ImGui.GetWindowDrawList(), p, p + sz, t.PanelRadius * s);
                topPillBottom = p.Y + sz.Y;

                // Play | Edit
                int seg = Segmented("mode", Open ? 1 : 0, "Play", "Edit");
                if (seg == 0) SetMode(false);

                // live dot: the game runs (click pauses), amber when paused
                ImGui.SameLine();
                bool paused = PlayerLoop.Paused;
                var dotCol = paused ? t.Waiting : t.Live;
                var cp = ImGui.GetCursorScreenPos();
                float h = ImGui.GetFrameHeight();
                string live = paused ? "Paused" : "Live";
                var lsz = new Vector2(ImGui.CalcTextSize(live).X + 22 * s, h);
                if (ImGui.InvisibleButton("##live", lsz)) PlayerLoop.Paused = !paused;
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(paused ? "Paused: click to run (Step in the menu)" : "The game is running: click to pause");
                var dl = ImGui.GetWindowDrawList();
                float pulse = paused ? 1f : 0.75f + 0.25f * MathF.Sin(Time.realtimeSinceStartup * 3f);
                dl.AddCircleFilled(cp + new Vector2(7 * s, h * 0.5f), 7 * s * pulse, Theme.U32(Theme.WithAlpha(dotCol, 0.3f)));
                dl.AddCircleFilled(cp + new Vector2(7 * s, h * 0.5f), 4 * s, Theme.U32(dotCol));
                dl.AddText(cp + new Vector2(18 * s, (h - ImGui.GetTextLineHeight()) * 0.5f), Theme.U32(t.Text), live);

                // command bar
                ImGui.SameLine();
                CommandBar();

                // unsaved changes
                int dirty = EditCommands.DirtyCount;
                if (dirty > 0)
                {
                    ImGui.SameLine();
                    if (Chip($"{dirty} unsaved", t.Waiting)) Save();
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("Save into the edit layer (Ctrl+S)");
                }

                // everything else: the menu
                ImGui.SameLine();
                if (IconButton("##menu", Icon.More, h)) ImGui.OpenPopup("##mainmenu");
                if (ImGui.IsItemHovered() && !ImGui.IsPopupOpen("##mainmenu")) ImGui.SetTooltip("Menu");
                ImGui.SetNextWindowPos(new Vector2(p.X + sz.X, p.Y + sz.Y + 6 * s), ImGuiCond.Always, new Vector2(1, 0));
                if (ImGui.BeginPopup("##mainmenu")) { MenuContents(); ImGui.EndPopup(); }
            }
            ImGui.End();
        }

        /// <summary>A pill of segments; returns the index clicked this frame, or -1.</summary>
        static int Segmented(string id, int active, params string[] labels)
        {
            var t = Theme.Current;
            float s = Scale, h = ImGui.GetFrameHeight();
            var dl = ImGui.GetWindowDrawList();
            var start = ImGui.GetCursorScreenPos();
            float pad = 14 * s, total = 0;
            for (int i = 0; i < labels.Length; i++) total += ImGui.CalcTextSize(labels[i]).X + pad * 2;
            dl.AddRectFilled(start, start + new Vector2(total, h), Theme.U32(t.Control), h * 0.5f);
            int clicked = -1;
            float x = start.X;
            for (int i = 0; i < labels.Length; i++)
            {
                float w = ImGui.CalcTextSize(labels[i]).X + pad * 2;
                ImGui.SetCursorScreenPos(new Vector2(x, start.Y));
                if (ImGui.InvisibleButton("##" + id + i, new Vector2(w, h))) clicked = i;
                bool hov = ImGui.IsItemHovered();
                var a = new Vector2(x, start.Y); var b = new Vector2(x + w, start.Y + h);
                if (i == active) dl.AddRectFilled(a + new Vector2(2, 2) * s, b - new Vector2(2, 2) * s, Theme.U32(t.ControlActive), h * 0.5f);
                else if (hov) dl.AddRectFilled(a + new Vector2(2, 2) * s, b - new Vector2(2, 2) * s, Theme.U32(t.ControlHover), h * 0.5f);
                var ts = ImGui.CalcTextSize(labels[i]);
                if (i == active) ImGui.PushFont(ImGuiBackend.BoldFont);
                dl.AddText(new Vector2(x + (w - ts.X) * 0.5f, start.Y + (h - ImGui.GetTextLineHeight()) * 0.5f), Theme.U32(i == active ? t.TextOnLight : t.Text), labels[i]);
                if (i == active) ImGui.PopFont();
                x += w;
            }
            ImGui.SetCursorScreenPos(start);
            ImGui.Dummy(new Vector2(total, h));
            return clicked == active ? -1 : clicked;
        }

        /// <summary>A small rounded chip with a coloured dot; true when clicked.</summary>
        static bool Chip(string text, Vector4 dot)
        {
            var t = Theme.Current;
            float s = Scale, h = ImGui.GetFrameHeight();
            var p = ImGui.GetCursorScreenPos();
            var size = new Vector2(ImGui.CalcTextSize(text).X + 28 * s, h);
            bool r = ImGui.InvisibleButton("##chip" + text, size);
            var dl = ImGui.GetWindowDrawList();
            dl.AddRectFilled(p, p + size, Theme.U32(ImGui.IsItemHovered() ? t.ControlHover : t.Control), h * 0.5f);
            dl.AddCircleFilled(p + new Vector2(12 * s, h * 0.5f), 3.5f * s, Theme.U32(dot));
            dl.AddText(p + new Vector2(20 * s, (h - ImGui.GetTextLineHeight()) * 0.5f), Theme.U32(t.Text), text);
            return r;
        }

        static bool IconButton(string id, Icon icon, float size, bool active = false, string tip = null)
        {
            var t = Theme.Current;
            var p = ImGui.GetCursorScreenPos();
            bool r = ImGui.InvisibleButton(id, new Vector2(size, size));
            bool hov = ImGui.IsItemHovered();
            var dl = ImGui.GetWindowDrawList();
            float rad = Math.Min(t.ControlRadius * Scale * 1.15f, size * 0.5f);
            if (active) dl.AddRectFilled(p, p + new Vector2(size), Theme.U32(t.ControlActive), rad);
            else if (hov) dl.AddRectFilled(p, p + new Vector2(size), Theme.U32(t.ControlHover), rad);
            Icons.Draw(dl, icon, p + new Vector2(size * 0.5f), size * 0.42f, Theme.U32(active ? t.TextOnLight : t.Text));
            if (hov && tip != null) ImGui.SetTooltip(tip);
            return r;
        }

        // ------------------------------------------------------------------ command bar

        static readonly byte[] DefaultHint = System.Text.Encoding.UTF8.GetBytes("Find, do, or say it…\0");

        static void CommandBar()
        {
            var t = Theme.Current;
            float s = Scale, h = ImGui.GetFrameHeight();
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, h * 0.5f);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(14 * s, ImGui.GetStyle().FramePadding.Y));
            ImGui.SetNextItemWidth(300 * s);
            var flags = ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll;
            bool enter;
            // while listening the hint shows what is being heard (M12: voice and typing share this box)
            byte[] hintBytes = Voice.Listening ? System.Text.Encoding.UTF8.GetBytes("Listening… " + (Voice.Partial ?? "") + "\0") : null;
            unsafe { fixed (byte* hint = hintBytes ?? DefaultHint) fixed (byte* lbl = "##command\0"u8) fixed (byte* buf = commandBuf) enter = ImGuiNative.igInputTextWithHint(lbl, hint, buf, (uint)commandBuf.Length, flags, null, null) != 0; }
            bool active = ImGui.IsItemActive();
            var fmin = ImGui.GetItemRectMin(); var fmax = ImGui.GetItemRectMax();
            ImGui.PopStyleVar(2);
            // the mic: lit and pulsing while listening; a click turns always-listening on or off
            var mic = new Vector2(fmax.X - h * 0.5f - 2 * s, (fmin.Y + fmax.Y) * 0.5f);
            var mdl = ImGui.GetWindowDrawList();
            if (Voice.Listening)
            {
                float pulse = 0.5f + 0.5f * MathF.Sin(Time.realtimeSinceStartup * 6f);
                mdl.AddCircleFilled(mic, h * (0.42f + 0.08f * pulse), Theme.U32(Theme.WithAlpha(t.Live, 0.25f + 0.2f * pulse)));
            }
            Icons.Draw(mdl, Icon.Mic, mic, h * 0.32f, Theme.U32(Voice.Listening ? t.Live : t.TextDim));
            var mouse = ImGui.GetIO().MousePos;
            if (Vector2.Distance(mouse, mic) < h * 0.5f)
            {
                ImGui.SetTooltip(Voice.Provider == null ? "Voice: no speech provider yet; type a sentence and press Enter" : Voice.Mode == VoiceMode.AlwaysListening ? "Listening: click to stop (V pushes to talk)" : "Hold V to talk, or click to keep listening");
                if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && Voice.Provider != null)
                    Voice.SetMode(Voice.Mode == VoiceMode.AlwaysListening ? VoiceMode.PushToTalk : VoiceMode.AlwaysListening);
            }
            if (ImGui.IsKeyPressed(ImGuiKey.K) && ImGui.GetIO().KeyCtrl) ImGui.SetKeyboardFocusHere(-1);

            string text = CommandText();
            if (active || enter) { commandOpen = true; FindCommands(text); }
            if (active && ImGui.IsKeyPressed(ImGuiKey.DownArrow)) commandPick = Math.Min(commandPick + 1, commandHits.Count - 1);
            if (active && ImGui.IsKeyPressed(ImGuiKey.UpArrow)) commandPick = Math.Max(commandPick - 1, 0);
            if (enter && commandHits.Count > 0) { RunCommand(Math.Clamp(commandPick, 0, commandHits.Count - 1)); return; }
            if (enter && text.Length > 0) { Array.Clear(commandBuf); commandOpen = false; Voice.Submit(text, "typed"); return; }
            if (!commandOpen || text.Length == 0 || commandHits.Count == 0) return;
            // the list under the bar
            ImGui.SetNextWindowPos(new Vector2(fmin.X, fmax.Y + 10 * s));
            ImGui.SetNextWindowSize(new Vector2(fmax.X - fmin.X, 0));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(6, 6) * s);
            if (ImGui.Begin("##commandhits", ChromeFlags | ImGuiWindowFlags.Tooltip))
            {
                var p = ImGui.GetWindowPos();
                Frost.Panel(ImGui.GetWindowDrawList(), p, p + ImGui.GetWindowSize(), t.ControlRadius * 1.4f * s, t.PanelBright);
                for (int i = 0; i < commandHits.Count; i++)
                {
                    var (label, detail, _) = commandHits[i];
                    bool sel = i == commandPick;
                    if (ImGui.Selectable(label + "##hit" + i, sel)) { RunCommand(i); break; }
                    if (detail != null) { ImGui.SameLine(ImGui.GetWindowWidth() - ImGui.CalcTextSize(detail).X - 14 * s); ImGui.TextDisabled(detail); }
                }
            }
            ImGui.End();
            ImGui.PopStyleVar();
            if (!active && !ImGui.IsWindowHovered(ImGuiHoveredFlags.AnyWindow) && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) commandOpen = false;
        }

        static string CommandText()
        {
            int n = Array.IndexOf(commandBuf, (byte)0);
            return System.Text.Encoding.UTF8.GetString(commandBuf, 0, n < 0 ? commandBuf.Length : n).Trim();
        }

        static void RunCommand(int i)
        {
            var run = commandHits[i].run;
            Array.Clear(commandBuf);
            commandOpen = false; commandPick = 0; commandHits.Clear();
            run();
        }

        /// <summary>What the command bar offers for some text: the editor's own commands, then objects by name.</summary>
        static void FindCommands(string q)
        {
            commandHits.Clear();
            if (q.Length == 0) { commandPick = 0; return; }
            void Cmd(string label, string detail, Action a) { if (label.Contains(q, StringComparison.OrdinalIgnoreCase) && commandHits.Count < 9) commandHits.Add((label, detail, a)); }
            // a sentence ("move it up 2 metres") or a command line ("set Horse Rigidbody.m_Mass 300") goes first
            if (q.Contains(' ') && Intents.ToCommand(q) is string line) { var said = q; commandHits.Add(("Do: " + q, line.Length > 34 ? line.Substring(0, 33) + "…" : line, () => Voice.Submit(said, "typed"))); }
            Cmd("Save", "Ctrl+S", Save);
            Cmd("Undo", "Ctrl+Z", Undo);
            Cmd("Redo", "Ctrl+Y", Redo);
            Cmd(PlayerLoop.Paused ? "Resume the game" : "Pause the game", null, () => PlayerLoop.Paused = !PlayerLoop.Paused);
            Cmd("Play", "F1", () => SetMode(false));
            Cmd("Show the hierarchy", "H", () => showHierarchy = true);
            Cmd("Sculpt the terrain", "T", () => SetTerrainMode(true));
            Cmd("Frame the selection", "F", FrameSelected);
            foreach (var name in Theme.Available()) { var n = name; Cmd("Theme: " + n, null, () => Theme.Use(n)); }
            // objects by name, in the loaded scenes
            for (int si = 0; si < UnityEngine.SceneManagement.SceneManager.sceneCount && commandHits.Count < 9; si++)
            {
                var scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(si);
                foreach (var root in scene.GetRootGameObjects()) FindObjects(root.transform, q);
            }
            commandPick = Math.Clamp(commandPick, 0, Math.Max(0, commandHits.Count - 1));
        }

        static void FindObjects(Transform t, string q)
        {
            if (commandHits.Count >= 9 || t == null) return;
            var go = t.gameObject;
            if (go.name.Contains(q, StringComparison.OrdinalIgnoreCase)) { var g = go; commandHits.Add((go.name, "select", () => { Select(g); FrameSelected(); })); }
            for (int i = 0; i < t.childCount; i++) FindObjects(t.GetChild(i), q);
        }

        // ------------------------------------------------------------------ tool pill

        static void ToolPill()
        {
            var io = ImGui.GetIO();
            var t = Theme.Current;
            float s = Scale, b = 42 * s;
            ImGui.SetNextWindowPos(new Vector2(io.DisplaySize.X * 0.5f, io.DisplaySize.Y - 20 * s), ImGuiCond.Always, new Vector2(0.5f, 1));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(6, 6) * s);
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(4, 4) * s);
            bool vis = ImGui.Begin("##toolpill", ChromeFlags);
            ImGui.PopStyleVar(2);
            if (vis)
            {
                var p = ImGui.GetWindowPos();
                var dl = ImGui.GetWindowDrawList();
                Frost.Panel(dl, p, p + ImGui.GetWindowSize(), t.PanelRadius * s);
                bool objectTools = !terrainMode;
                if (IconButton("##tsel", Icon.Select, b, objectTools && gizmo == GizmoMode.Select, "Select (Q)")) { SetTerrainMode(false); gizmo = GizmoMode.Select; }
                ImGui.SameLine();
                if (IconButton("##tmove", Icon.Move, b, objectTools && gizmo == GizmoMode.Move, "Move (W)")) { SetTerrainMode(false); gizmo = GizmoMode.Move; }
                ImGui.SameLine();
                if (IconButton("##trot", Icon.Rotate, b, objectTools && gizmo == GizmoMode.Rotate, "Rotate (E)")) { SetTerrainMode(false); gizmo = GizmoMode.Rotate; }
                ImGui.SameLine();
                if (IconButton("##tscale", Icon.Scale, b, objectTools && gizmo == GizmoMode.Scale, "Scale (R)")) { SetTerrainMode(false); gizmo = GizmoMode.Scale; }
                ImGui.SameLine();
                var c = ImGui.GetCursorScreenPos();
                dl.AddLine(c + new Vector2(2 * s, b * 0.22f), c + new Vector2(2 * s, b * 0.78f), Theme.U32(t.Separator), 1f);
                ImGui.Dummy(new Vector2(4 * s, b));
                ImGui.SameLine();
                bool sculpt = terrainMode && Brush != null && Brush.Tool != TerrainTool.Paint && Brush.Tool != TerrainTool.Scatter;
                if (IconButton("##tsculpt", Icon.Sculpt, b, sculpt, "Sculpt the terrain (T)"))
                {
                    SetTerrainMode(true);
                    if (Brush != null && !sculpt) Brush.Tool = TerrainTool.Raise;
                }
                ImGui.SameLine();
                bool paint = terrainMode && Brush != null && Brush.Tool == TerrainTool.Paint;
                if (IconButton("##tpaint", Icon.Paint, b, paint, "Paint the ground"))
                {
                    SetTerrainMode(true);
                    if (Brush != null) Brush.Tool = TerrainTool.Paint;
                }
                foreach (var (name, glyph, active, pick) in HostTools)
                {
                    ImGui.SameLine();
                    var at = ImGui.GetCursorScreenPos();
                    bool on = active();
                    if (ImGui.InvisibleButton("##host" + name, new Vector2(b, b))) pick();
                    bool hov = ImGui.IsItemHovered();
                    if (on) dl.AddRectFilled(at, at + new Vector2(b), Theme.U32(t.ControlActive), t.ControlRadius * s * 1.15f);
                    else if (hov) dl.AddRectFilled(at, at + new Vector2(b), Theme.U32(t.ControlHover), t.ControlRadius * s * 1.15f);
                    var gs = ImGui.CalcTextSize(glyph);
                    dl.AddText(at + (new Vector2(b) - gs) * 0.5f, Theme.U32(on ? t.TextOnLight : t.Text), glyph);
                    if (hov) ImGui.SetTooltip(name);
                }
            }
            ImGui.End();
        }

        // ------------------------------------------------------------------ hierarchy edge, key hints

        static void HierarchyEdge()
        {
            var io = ImGui.GetIO();
            var t = Theme.Current;
            float s = Scale;
            bool shown = showHierarchy || hierPeek;
            var dl = ImGui.GetBackgroundDrawList();
            float cy = io.DisplaySize.Y * 0.5f;
            // the hint bar on the left edge; hovering the edge peeks, clicking it pins
            if (!shown || hierT < 0.99f)
            {
                float a = 1f - hierT;
                var min = new Vector2(8 * s, cy - 45 * s); var max = new Vector2(14 * s, cy + 45 * s);
                dl.AddRectFilled(min, max, Theme.U32(Theme.WithAlpha(new Vector4(1, 1, 1, 0.45f), a)), 3 * s);
            }
            var m = io.MousePos;
            bool atEdge = m.X >= 0 && m.X < 22 * s && m.Y > cy - 120 * s && m.Y < cy + 120 * s && !flying && !orbiting && !panning && dragAxis < 0;
            if (atEdge && !io.WantCaptureMouse) { hierPeek = true; if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) showHierarchy = true; }
            else if (hierPeek && !hierHovered && m.X > 360 * s) hierPeek = false;
        }
        static bool hierHovered;

        static void KeyHints()
        {
            if (!freeCamera || flying || orbiting || panning || dragAxis >= 0) return;
            var io = ImGui.GetIO();
            var t = Theme.Current;
            float s = Scale;
            string hint = terrainMode ? "Left-drag paint · Shift lowers · [ ] size · Right-drag look · T done"
                : "Right-drag look · WASD fly · Alt-drag orbit · F frame · F1 play";
            var size = ImGui.CalcTextSize(hint);
            var pos = new Vector2(io.DisplaySize.X - size.X - 24 * s, io.DisplaySize.Y - size.Y - 26 * s);
            var dl = ImGui.GetBackgroundDrawList();
            dl.AddText(pos + new Vector2(0, 1) * s, Theme.U32(new Vector4(0, 0, 0, 0.45f)), hint);
            dl.AddText(pos, Theme.U32(Theme.WithAlpha(new Vector4(1, 1, 1, 1), 0.8f)), hint);
        }

        // ------------------------------------------------------------------ toasts

        struct Toast { public string Text; public float Born; public int Count; }
        static readonly List<Toast> toasts = new List<Toast>();
        const float ToastLife = 3f;

        /// <summary>A short note that fades (a change made, by whom): the newest at the bottom, the same note again
        /// refreshes the one shown.</summary>
        public static void Notify(string text)
        {
            float now = Time.realtimeSinceStartup;
            if (toasts.Count > 0 && toasts[^1].Text == text) { var last = toasts[^1]; last.Born = now; last.Count++; toasts[^1] = last; return; }
            toasts.Add(new Toast { Text = text, Born = now, Count = 1 });
            if (toasts.Count > 5) toasts.RemoveAt(0);
        }

        static void OnChanged(Object o, string path)
        {
            if (!Open) return;
            string who = o is Component c ? (c.gameObject != null ? c.gameObject.name : c.GetType().Name) : o != null ? o.name : "";
            if (who.Length == 0) { Notify(path == "structure" ? "Objects added or removed" : NicePath(path ?? "")); return; }
            Notify(string.IsNullOrEmpty(path) ? who : $"{who} · {NicePath(path)}");
        }

        static string NicePath(string path) => path switch
        {
            "m_LocalPosition" => "position", "m_LocalRotation" => "rotation", "m_LocalScale" => "scale",
            "m_IsActive" => "on/off", "m_Name" => "name", "m_Enabled" => "on/off",
            _ => path.StartsWith("m_") ? path.Substring(2) : path,
        };

        static void Toasts()
        {
            float now = Time.realtimeSinceStartup;
            for (int i = toasts.Count - 1; i >= 0; i--) if (now - toasts[i].Born > ToastLife) toasts.RemoveAt(i);
            var io = ImGui.GetIO();
            var t = Theme.Current;
            float s = Scale;
            var dl = ImGui.GetForegroundDrawList();
            float y = io.DisplaySize.Y - 26 * s;
            // the newest is lowest; each a small frost pill that fades in its last 0.6 s
            for (int i = toasts.Count - 1; i >= 0; i--)
            {
                var to = toasts[i];
                float age = now - to.Born, a = Mathf.Clamp01((ToastLife - age) / 0.6f) * Mathf.Clamp01(age / 0.12f);
                string text = to.Count > 1 ? $"{to.Text}  ×{to.Count}" : to.Text;
                var ts = ImGui.CalcTextSize(text);
                float h = ts.Y + 12 * s;
                float left = Math.Max(hierT > 0 ? 20 * s + 300 * s * Smooth(hierT) : 0, Math.Max(histT, jobsT) > 0 ? LeftColumnX + 360 * s * Smooth(Math.Max(histT, jobsT)) : 0);
                var min = new Vector2(left + 24 * s, y - h); var max = min + new Vector2(ts.X + 34 * s, h);
                dl.AddRectFilled(min, max, Theme.U32(Theme.WithAlpha(t.PanelSolid, 0.85f * a)), h * 0.5f);
                dl.AddCircleFilled(min + new Vector2(13 * s, h * 0.5f), 3.5f * s, Theme.U32(Theme.WithAlpha(t.Accent, a)));
                dl.AddText(min + new Vector2(23 * s, 6 * s), Theme.U32(Theme.WithAlpha(t.Text, a)), text);
                y -= h + 6 * s;
            }
        }
    }
}
