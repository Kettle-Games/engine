using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text.Json;
using ImGuiNET;
using Kettle.Compat;
using Kettle.Compat.Editing;
using UnityEngine;
using Vector2 = System.Numerics.Vector2;

namespace Kettle.Editor
{
    /// <summary>Where a panel sits: stacked in the left or right column, or floating where it was put.</summary>
    public enum PanelDock { Left, Right, Float }

    // E8, panels and workspaces (docs/EditorLook.md): every panel can be summoned, pinned or dismissed; it docks into the
    // left or right column (the panels there share its height) or floats; drag its top band to undock it and drop it at
    // an edge to dock it again (the edge lights up). Workspaces are per project (a host names its own; the engine's one is
    // "Edit"): each decides which panels and tools are *offered*, not which are shown, and remembers its pinned panels
    // and where every panel was. The user's part (pins and places) is kept in the edit layer, .kettle/workspaces.json.
    public static partial class EditorApp
    {
        internal sealed class PanelPlace
        {
            public PanelDock Dock;
            public Vector2 Pos, Size;   // floating: where and how big
            public bool Apply = true;   // the next frame sets the window to Pos/Size
            public bool Custom;         // moved, docked or sized by the user (only these are kept)
        }

        sealed class PanelDef
        {
            public string Id;
            public PanelDock Default;
            public float Width, Weight;
            public bool AutoHeight, Pinnable;
            public Func<bool> Shown;
            public Action<bool> Show;
            // this frame
            public bool Wanted;
            public float T;
            public Vector2 Cur, CurSize, Target, TargetSize;
            public bool Placed;
            public float Measured;   // auto-height panels: last frame's height
        }

        /// <summary>One way of working: the panels and tools it offers (null = all) and, kept per project, its pinned panels and
        /// the panels' places.</summary>
        public sealed class Workspace
        {
            public string Name;
            public string[] Panels, Tools;
            public readonly HashSet<string> Pinned = new HashSet<string>();
            internal readonly Dictionary<string, PanelPlace> Places = new Dictionary<string, PanelPlace>();
            internal readonly string[] DefaultPins;
            public Workspace(string name, string[] panels, string[] tools, string[] pinned) { Name = name; Panels = panels; Tools = tools; DefaultPins = pinned ?? Array.Empty<string>(); Pinned.UnionWith(DefaultPins); }
        }

        static readonly List<PanelDef> panelDefs = new List<PanelDef>();
        public static readonly List<Workspace> Workspaces = new List<Workspace>();
        public static Workspace CurrentWorkspace { get; private set; }
        static string dragPanel;
        static Vector2 dragFrom;
        static bool dragMoved;
        static float workspacesSaveAt = -1;
        static bool workspacesLoaded;

        /// <summary>Adds a panel to the layout (the editor's own, and a host's windows): its id (the window's name), where it
        /// docks first, its width, whether it's showing and how to show or hide it.</summary>
        public static void RegisterPanel(string id, PanelDock dock, float width, Func<bool> shown, Action<bool> show, float weight = 1, bool autoHeight = false, bool pinnable = true)
        {
            panelDefs.RemoveAll(p => p.Id == id);
            panelDefs.Add(new PanelDef { Id = id, Default = dock, Width = width, Weight = weight, AutoHeight = autoHeight, Pinnable = pinnable, Shown = shown, Show = show });
        }

        /// <summary>A host names its workspaces (the first is where it starts): which panels and tools each offers (null =
        /// all; tool ids: select, move, rotate, scale, sculpt, paint, or a host tool's name), and the panels pinned at first.</summary>
        public static Workspace DefineWorkspace(string name, string[] panels = null, string[] tools = null, string[] pinned = null)
        {
            Workspaces.RemoveAll(w => w.Name == name);
            var ws = new Workspace(name, panels, tools, pinned);
            Workspaces.Add(ws);
            CurrentWorkspace ??= ws;
            return ws;
        }

        static void EnsureWorkspaces()
        {
            if (Workspaces.Count == 0) DefineWorkspace("Edit");
            CurrentWorkspace ??= Workspaces[0];
            if (!workspacesLoaded) { workspacesLoaded = true; LoadWorkspaces(); ApplyPins(hideOthers: false); }
        }

        /// <summary>Whether the workspace offers a panel or tool.</summary>
        public static bool Offers(string id)
        {
            var ws = CurrentWorkspace;
            if (ws == null) return true;
            if (ws.Panels != null && Array.IndexOf(ws.Panels, id) >= 0 || ws.Tools != null && Array.IndexOf(ws.Tools, id) >= 0) return true;
            return PanelById(id) != null ? ws.Panels == null : ws.Tools == null;
        }

        public static void UseWorkspace(string name)
        {
            EnsureWorkspaces();
            var ws = Workspaces.Find(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase));
            if (ws == null || ws == CurrentWorkspace) return;
            CurrentWorkspace = ws;
            foreach (var p in panelDefs) if (Place(p).Dock == PanelDock.Float) Place(p).Apply = true;
            ApplyPins();
            if (terrainMode && !Offers("sculpt") && !Offers("paint")) SetTerrainMode(false);
            Notify("Workspace: " + ws.Name);
            Log.Info("editor: workspace " + ws.Name);
            SaveWorkspacesSoon();
        }

        /// <summary>Shows the workspace's pinned panels and hides the others (summoned panels don't follow you between workspaces).</summary>
        static void ApplyPins(bool hideOthers = true)
        {
            foreach (var p in panelDefs)
            {
                if (!p.Pinnable) continue;
                bool pin = CurrentWorkspace.Pinned.Contains(p.Id);
                if (pin || hideOthers) p.Show?.Invoke(pin);
            }
        }

        static PanelPlace Place(PanelDef p)
        {
            var ws = CurrentWorkspace;
            if (!ws.Places.TryGetValue(p.Id, out var pl)) ws.Places[p.Id] = pl = new PanelPlace { Dock = p.Default, Size = new Vector2(p.Width * Scale, 420 * Scale), Pos = new Vector2(ImGui.GetIO().DisplaySize.X * 0.5f - p.Width * Scale * 0.5f, 90 * Scale) };
            return pl;
        }

        /// <summary>Works out every panel's place for this frame (before the panels draw).</summary>
        static void LayoutPanels()
        {
            EnsureWorkspaces();
            var io = ImGui.GetIO();
            float s = Scale, top = panelTop, bottom = io.DisplaySize.Y - 20 * s, gap = 14 * s;
            // offered decides the menus, keys and tools; a panel summoned anyway (a script, a command) still shows
            foreach (var p in panelDefs) { p.Wanted = p.Shown(); p.T = Ease(p.T, p.Wanted); }
            for (int side = 0; side < 2; side++)
            {
                var dock = side == 0 ? PanelDock.Left : PanelDock.Right;
                float total = 0, fixedH = 0; int n = 0;
                foreach (var p in panelDefs)
                {
                    if (!p.Wanted || Place(p).Dock != dock) continue;
                    n++;
                    if (p.AutoHeight) fixedH += Math.Min(p.Measured > 0 ? p.Measured : 300 * s, (bottom - top) * 0.7f); else total += p.Weight;
                }
                float free = Math.Max(120 * s, bottom - top - fixedH - gap * Math.Max(0, n - 1));
                float y = top;
                foreach (var p in panelDefs)
                {
                    if (Place(p).Dock != dock) continue;
                    if (!p.Wanted) continue;   // sliding out: it keeps its last place
                    float w = p.Width * s;
                    float h = p.AutoHeight ? Math.Min(p.Measured > 0 ? p.Measured : 300 * s, (bottom - top) * 0.7f) : free * p.Weight / Math.Max(1e-3f, total);
                    p.Target = new Vector2(side == 0 ? 20 * s : io.DisplaySize.X - 20 * s - w, y);
                    p.TargetSize = new Vector2(w, h);
                    y += h + gap;
                }
            }
            foreach (var p in panelDefs)
            {
                var pl = Place(p);
                if (pl.Dock == PanelDock.Float)
                {
                    // keep it on the screen
                    pl.Pos = Vector2.Clamp(pl.Pos, Vector2.Zero, Vector2.Max(Vector2.Zero, io.DisplaySize - new Vector2(80 * s, 40 * s)));
                    p.Target = pl.Pos; p.TargetSize = pl.Size;
                }
                if (!p.Placed || pl.Dock == PanelDock.Float) { p.Cur = p.Target; p.CurSize = p.TargetSize; p.Placed = p.Wanted; }
                else
                {
                    // the stack eases when a neighbour comes or goes
                    float k = Math.Clamp(Time.unscaledDeltaTime * 1000f / Math.Max(1f, Theme.Current.MotionMs) * 1.5f, 0f, 1f);
                    p.Cur = Vector2.Lerp(p.Cur, p.Target, k); p.CurSize = Vector2.Lerp(p.CurSize, p.TargetSize, k);
                }
                if (!p.Wanted && p.T <= 0) p.Placed = false;
            }
        }

        /// <summary>The right edge of the left column (what's docked there), for things that sit beside it (toasts).</summary>
        static float LeftDockRight
        {
            get
            {
                float r = 0;
                foreach (var p in panelDefs) if (p.T > 0 && CurrentWorkspace != null && Place(p).Dock == PanelDock.Left) r = Math.Max(r, p.Cur.X + p.CurSize.X * Smooth(p.T));
                return r;
            }
        }

        static float PanelT(string id) => PanelById(id)?.T ?? 0;

        static PanelDef PanelById(string id)
        {
            for (int i = 0; i < panelDefs.Count; i++) if (panelDefs[i].Id == id) return panelDefs[i];
            return null;
        }

        /// <summary>Begins a registered panel's window in its place (false: it's away; End is still called by the caller, as
        /// with ImGui.Begin). The top band drags it (undock, move, dock at an edge); right-click it, or the ⋯, for its menu.</summary>
        public static bool BeginDockPanel(string id, ref bool open, string subtitle = null, bool titled = true, ImGuiWindowFlags extra = 0)
        {
            var p = PanelById(id);
            if (p == null || CurrentWorkspace == null) return Frost.BeginPanel(id, ref open, extra, subtitle, titled);
            var pl = Place(p);
            float s = Scale, k = Smooth(p.T);
            var io = ImGui.GetIO();
            var flags = extra | ImGuiWindowFlags.NoMove;
            if (pl.Dock == PanelDock.Float)
            {
                if (pl.Apply) { ImGui.SetNextWindowPos(pl.Pos, ImGuiCond.Always); if (!p.AutoHeight) ImGui.SetNextWindowSize(pl.Size, ImGuiCond.Always); pl.Apply = false; }
                else ImGui.SetNextWindowPos(pl.Pos, ImGuiCond.Always);
                if (p.AutoHeight) { ImGui.SetNextWindowSize(new Vector2(pl.Size.X, 0), ImGuiCond.Always); flags |= ImGuiWindowFlags.AlwaysAutoResize; }
            }
            else
            {
                float slide = (1 - k) * (p.CurSize.X + 40 * s) * (pl.Dock == PanelDock.Left ? -1 : 1);
                ImGui.SetNextWindowPos(p.Cur + new Vector2(slide, 0), ImGuiCond.Always);
                ImGui.SetNextWindowSize(p.AutoHeight ? new Vector2(p.CurSize.X, 0) : p.CurSize, ImGuiCond.Always);
                flags |= ImGuiWindowFlags.NoResize;
                if (p.AutoHeight) flags |= ImGuiWindowFlags.AlwaysAutoResize;
            }
            ImGui.PushStyleVar(ImGuiStyleVar.Alpha, ImGui.GetStyle().Alpha * k);
            bool vis = Frost.BeginPanel(id, ref open, flags, subtitle, titled, menu: true);
            ImGui.PopStyleVar();
            var wpos = ImGui.GetWindowPos(); var wsize = ImGui.GetWindowSize();
            if (p.AutoHeight) p.Measured = wsize.Y;
            if (pl.Dock == PanelDock.Float && !p.AutoHeight && wsize != pl.Size && !pl.Apply) { pl.Size = wsize; pl.Custom = true; SaveWorkspacesSoon(); }
            if (pl.Dock == PanelDock.Float && p.AutoHeight) pl.Size = new Vector2(wsize.X, pl.Size.Y);
            if (!open && p.Pinnable && CurrentWorkspace.Pinned.Remove(id)) SaveWorkspacesSoon();

            // the top band: drag to move (undocking first), right-click for the menu
            var m = io.MousePos;
            bool inBand = m.X >= wpos.X && m.X <= wpos.X + wsize.X - 60 * s && m.Y >= wpos.Y && m.Y <= wpos.Y + 30 * s
                          && ImGui.IsWindowHovered(ImGuiHoveredFlags.RootAndChildWindows);
            if (inBand && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !ImGui.IsAnyItemHovered()) { dragPanel = id; dragFrom = m; dragMoved = false; }
            if (inBand && ImGui.IsMouseClicked(ImGuiMouseButton.Right)) ImGui.OpenPopup("##panelmenu");
            if (Frost.MenuClicked) ImGui.OpenPopup("##panelmenu");
            if (dragPanel == id) DragPanel(p, pl, wpos);
            PanelMenu(p, pl, wpos);
            return vis;
        }

        static void DragPanel(PanelDef p, PanelPlace pl, Vector2 wpos)
        {
            var io = ImGui.GetIO();
            float s = Scale;
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                // dropped: at an edge it docks there
                if (dragMoved)
                {
                    var m = io.MousePos;
                    if (m.X < 48 * s) DockPanel(p, PanelDock.Left);
                    else if (m.X > io.DisplaySize.X - 48 * s) DockPanel(p, PanelDock.Right);
                    SaveWorkspacesSoon();
                }
                dragPanel = null;
                return;
            }
            var d = io.MousePos - dragFrom;
            if (!dragMoved && d.Length() < 6 * s) return;
            if (!dragMoved)
            {
                dragMoved = true;
                if (pl.Dock != PanelDock.Float) { pl.Dock = PanelDock.Float; pl.Pos = wpos; pl.Size = p.CurSize; pl.Apply = true; }
                pl.Custom = true;
            }
            pl.Pos += io.MouseDelta;
            // light the edge it would dock to
            var fg = ImGui.GetForegroundDrawList();
            var th = Theme.Current;
            if (io.MousePos.X < 48 * s) fg.AddRectFilled(new Vector2(8 * s, panelTop), new Vector2(14 * s, io.DisplaySize.Y - 20 * s), Theme.U32(th.Accent), 3 * s);
            else if (io.MousePos.X > io.DisplaySize.X - 48 * s) fg.AddRectFilled(new Vector2(io.DisplaySize.X - 14 * s, panelTop), new Vector2(io.DisplaySize.X - 8 * s, io.DisplaySize.Y - 20 * s), Theme.U32(th.Accent), 3 * s);
        }

        static void DockPanel(PanelDef p, PanelDock dock)
        {
            var pl = Place(p);
            if (pl.Dock == dock) return;
            pl.Dock = dock; pl.Apply = true; pl.Custom = true;
            p.Placed = false;   // it goes straight to its slot, the rest of the stack eases
            Log.Info($"editor: panel {p.Id} → {dock}");
            SaveWorkspacesSoon();
        }

        static void PanelMenu(PanelDef p, PanelPlace pl, Vector2 wpos)
        {
            if (!ImGui.BeginPopup("##panelmenu")) return;
            var ws = CurrentWorkspace;
            bool pinned = ws.Pinned.Contains(p.Id);
            if (p.Pinnable && ImGui.MenuItem($"Keep open in {ws.Name}", null, pinned)) PinPanel(p.Id, !pinned);
            ImGui.Separator();
            if (ImGui.MenuItem("Dock left", null, pl.Dock == PanelDock.Left)) DockPanel(p, PanelDock.Left);
            if (ImGui.MenuItem("Dock right", null, pl.Dock == PanelDock.Right)) DockPanel(p, PanelDock.Right);
            if (ImGui.MenuItem("Float", null, pl.Dock == PanelDock.Float) && pl.Dock != PanelDock.Float)
            { pl.Pos = wpos + new Vector2(pl.Dock == PanelDock.Left ? 40 : -40, 20) * Scale; pl.Dock = PanelDock.Float; pl.Size = p.CurSize; pl.Apply = true; pl.Custom = true; SaveWorkspacesSoon(); }
            if (ImGui.MenuItem("Put back where it was")) { ws.Places.Remove(p.Id); p.Placed = false; SaveWorkspacesSoon(); }
            ImGui.Separator();
            ImGui.TextDisabled("Drag the top to move it; drop it at an edge to dock.");
            ImGui.EndPopup();
        }

        static void PinPanel(string id, bool pin)
        {
            var ws = CurrentWorkspace;
            if (pin) { ws.Pinned.Add(id); panelDefs.Find(x => x.Id == id)?.Show?.Invoke(true); } else ws.Pinned.Remove(id);
            Notify(pin ? $"{id}: kept open in {ws.Name}" : $"{id}: no longer kept open");
            SaveWorkspacesSoon();
        }

        // ------------------------------------------------------------------ the switcher

        /// <summary>The workspace chip in the top pill (only when the project has more than one).</summary>
        static void WorkspaceChip()
        {
            if (Workspaces.Count < 2) return;
            ImGui.SameLine();
            if (Chip(CurrentWorkspace.Name, Theme.Current.TextDim)) ImGui.OpenPopup("##workspaces");
            if (ImGui.IsItemHovered() && !ImGui.IsPopupOpen("##workspaces")) ImGui.SetTooltip("Workspace: what's offered (Ctrl 1–9)");
            if (ImGui.BeginPopup("##workspaces"))
            {
                for (int i = 0; i < Workspaces.Count; i++)
                    if (ImGui.MenuItem(Workspaces[i].Name, i < 9 ? $"Ctrl+{i + 1}" : null, Workspaces[i] == CurrentWorkspace)) UseWorkspace(Workspaces[i].Name);
                ImGui.EndPopup();
            }
        }

        static void WorkspaceKeys(ImGuiIOPtr io)
        {
            if (!io.KeyCtrl || io.WantTextInput) return;
            for (int i = 0; i < Math.Min(9, Workspaces.Count); i++)
                if (ImGui.IsKeyPressed(ImGuiKey._1 + i, false)) UseWorkspace(Workspaces[i].Name);
        }

        // ------------------------------------------------------------------ kept per project

        static string WorkspacesFile()
        {
            var root = Kettle.Compat.Loading.AssetLoader.Db?.EditRoot;
            return root != null ? Path.Combine(root, ".kettle", "workspaces.json") : null;
        }

        static void SaveWorkspacesSoon() => workspacesSaveAt = Time.realtimeSinceStartup + 1f;

        static void SaveWorkspacesIfDue()
        {
            if (workspacesSaveAt < 0 || Time.realtimeSinceStartup < workspacesSaveAt) return;
            workspacesSaveAt = -1;
            var file = WorkspacesFile();
            if (file == null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                using var st = File.Create(file);
                using var w = new Utf8JsonWriter(st, new JsonWriterOptions { Indented = true });
                w.WriteStartObject();
                w.WriteString("current", CurrentWorkspace.Name);
                w.WriteStartObject("workspaces");
                foreach (var ws in Workspaces)
                {
                    w.WriteStartObject(ws.Name);
                    w.WriteStartArray("pinned"); foreach (var id in ws.Pinned) w.WriteStringValue(id); w.WriteEndArray();
                    w.WriteStartObject("places");
                    foreach (var (id, pl) in ws.Places)
                    {
                        if (!pl.Custom) continue;
                        w.WriteStartObject(id);
                        w.WriteString("dock", pl.Dock.ToString().ToLowerInvariant());
                        if (pl.Dock == PanelDock.Float) { w.WriteNumber("x", MathF.Round(pl.Pos.X)); w.WriteNumber("y", MathF.Round(pl.Pos.Y)); w.WriteNumber("w", MathF.Round(pl.Size.X)); w.WriteNumber("h", MathF.Round(pl.Size.Y)); }
                        w.WriteEndObject();
                    }
                    w.WriteEndObject();
                    w.WriteEndObject();
                }
                w.WriteEndObject();
                w.WriteEndObject();
            }
            catch (Exception e) { Log.Warn("editor: workspaces not saved: " + e.Message); }
        }

        static void LoadWorkspaces()
        {
            var file = WorkspacesFile();
            if (file == null || !File.Exists(file)) return;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                var root = doc.RootElement;
                if (root.TryGetProperty("workspaces", out var all))
                    foreach (var wp in all.EnumerateObject())
                    {
                        var ws = Workspaces.Find(x => x.Name == wp.Name);
                        if (ws == null) continue;   // the host no longer names it
                        if (wp.Value.TryGetProperty("pinned", out var pins)) { ws.Pinned.Clear(); foreach (var pin in pins.EnumerateArray()) ws.Pinned.Add(pin.GetString()); }
                        if (wp.Value.TryGetProperty("places", out var places))
                            foreach (var pp in places.EnumerateObject())
                            {
                                var pl = new PanelPlace { Custom = true, Dock = Enum.TryParse<PanelDock>(pp.Value.GetProperty("dock").GetString(), true, out var d) ? d : PanelDock.Float };
                                if (pp.Value.TryGetProperty("x", out var x)) pl.Pos = new Vector2(x.GetSingle(), pp.Value.GetProperty("y").GetSingle());
                                if (pp.Value.TryGetProperty("w", out var ww)) pl.Size = new Vector2(ww.GetSingle(), pp.Value.GetProperty("h").GetSingle());
                                ws.Places[pp.Name] = pl;
                            }
                    }
                if (root.TryGetProperty("current", out var cur) && Workspaces.Find(x => x.Name == cur.GetString()) is Workspace c) CurrentWorkspace = c;
                Log.Info($"editor: workspaces from {file} ({CurrentWorkspace.Name})");
            }
            catch (Exception e) { Log.Warn($"editor: {file}: {e.Message}"); }
        }
    }
}

namespace Kettle.Editor
{
    public static partial class EditorApp
    {
        static bool showFrame;
        static readonly float[] frameHistory = new float[120];
        static int frameHistoryAt;
        // its words change four times a second (so the panel that counts GCs doesn't cause them every frame)
        static readonly string[] frameLines = new string[(int)FrameTimes.Section.Count];
        static string frameSubtitle = "", frameFooter = "";
        static float frameTextAt = -1;

        /// <summary>The editor's own panels, in the order they stack.</summary>
        static void RegisterEditorPanels()
        {
            RegisterPanel("Hierarchy", PanelDock.Left, 300, () => showHierarchy || hierPeek, v => { showHierarchy = v; if (!v) hierPeek = false; }, weight: 1.2f);
            RegisterPanel("History", PanelDock.Left, 360, () => showHistory, v => showHistory = v);
            RegisterPanel("Jobs", PanelDock.Left, 360, () => showJobs, v => showJobs = v, weight: 0.8f);
            RegisterPanel("Inspector", PanelDock.Right, 350, () => (Selected || SelectedAsset) && !terrainMode, v => { if (!v) { Select(null); SelectedAsset = null; } }, weight: 1.6f, pinnable: false);
            RegisterPanel("Terrain", PanelDock.Right, 330, () => terrainMode && showTerrain && Brush != null, v => showTerrain = v, autoHeight: true, pinnable: false);
            RegisterPanel("Frame", PanelDock.Right, 380, () => showFrame, v => showFrame = v, weight: 0.7f);
            RegisterPanel("UI inspector", PanelDock.Float, 420, () => showUiInspector, v => showUiInspector = v);
        }

        /// <summary>Where the frame's time goes, by system (M12's frame times), with the last two seconds drawn.</summary>
        static void FrameWindow()
        {
            frameHistory[frameHistoryAt] = FrameTimes.LastFrameMs; frameHistoryAt = (frameHistoryAt + 1) % frameHistory.Length;
            if (PanelT("Frame") <= 0) return;
            bool open = true;
            float now = Time.realtimeSinceStartup;
            if (now - frameTextAt >= 0.25f || frameTextAt < 0)
            {
                frameTextAt = now;
                float avg = FrameTimes.AverageFrameMs;
                frameSubtitle = $"{avg:0.0} ms · {1000f / Math.Max(0.01f, avg):0} fps";
                for (int i = 0; i < frameLines.Length; i++) frameLines[i] = $"{FrameTimes.Ms((FrameTimes.Section)i),5:0.0} ms  {FrameTimes.Names[i]}";
                frameFooter = $"{RenderBridge.Instance?.Renderer?.DrawCallsLastFrame ?? 0} draws · {GC.CollectionCount(0)} gen-0 GCs so far";
            }
            bool vis = BeginDockPanel("Frame", ref open, frameSubtitle);
            if (!open) showFrame = false;
            if (!vis) { ImGui.End(); return; }
            var th = Theme.Current;
            float s = Scale, w = ImGui.GetContentRegionAvail().X;
            // the last two seconds: one bar a frame, the 16.7 ms line marked
            var p = ImGui.GetCursorScreenPos();
            float gh = 54 * s, top = 0;
            foreach (var v in frameHistory) top = Math.Max(top, v);
            top = Math.Max(top, 20f);
            var dl = ImGui.GetWindowDrawList();
            dl.AddRectFilled(p, p + new Vector2(w, gh), Theme.U32(th.Control), 4 * s);
            float bw = w / frameHistory.Length;
            for (int i = 0; i < frameHistory.Length; i++)
            {
                float v = frameHistory[(frameHistoryAt + i) % frameHistory.Length];
                float h = v / top * (gh - 4 * s);
                dl.AddRectFilled(new Vector2(p.X + i * bw, p.Y + gh - h), new Vector2(p.X + (i + 1) * bw - 1, p.Y + gh), Theme.U32(v > 33.4f ? th.Waiting : th.Live));
            }
            float y60 = p.Y + gh - 16.7f / top * (gh - 4 * s);
            dl.AddLine(new Vector2(p.X, y60), new Vector2(p.X + w, y60), Theme.U32(Theme.WithAlpha(th.Text, 0.4f)), 1f);
            ImGui.Dummy(new Vector2(w, gh + 6 * s));
            // each system's share
            float total = 0;
            for (int i = 0; i < (int)FrameTimes.Section.Count; i++) total += FrameTimes.Ms((FrameTimes.Section)i);
            for (int i = 0; i < (int)FrameTimes.Section.Count; i++)
            {
                float ms = FrameTimes.Ms((FrameTimes.Section)i);
                var rp = ImGui.GetCursorScreenPos();
                float bar = total > 0 ? ms / total * w * 0.45f : 0;
                dl.AddRectFilled(rp + new Vector2(0, 3 * s), rp + new Vector2(Math.Max(2 * s, bar), ImGui.GetTextLineHeight() - 1 * s), Theme.U32(Theme.WithAlpha(th.Accent, 0.8f)), 2 * s);
                ImGui.SetCursorScreenPos(rp + new Vector2(w * 0.47f, 0));
                ImGui.TextUnformatted(frameLines[i]);
            }
            ImGui.TextDisabled(frameFooter);
            ImGui.End();
        }
    }
}
