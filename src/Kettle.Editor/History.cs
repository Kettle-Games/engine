using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
    // M12 in the editor: the activity feed with the undo timeline and its checkpoints (Activity: every change, whoever
    // or whatever made it, filtered by source), the background jobs (Jobs) and the context hooks
    public static partial class EditorApp
    {
        static bool showHistory, showJobs;
        static float histT, jobsT;
        static string checkpointName = "";
        static readonly Dictionary<string, (IntPtr id, float aspect)> thumbs = new Dictionary<string, (IntPtr, float)>();

        /// <summary>Which sources the Activity panel shows (a bit per ActivitySource; all by default).</summary>
        static int activityFilter = ~0;

        static float LeftColumnX => Math.Max(20 * Scale, LeftDockRight + 14 * Scale);

        static void HistoryWindow()
        {
            histT = PanelT("Activity");
            if (histT <= 0) return;
            var io = ImGui.GetIO();
            float s = Scale;
            bool open = true;
            bool vis = BeginDockPanel("Activity", ref open, $"{EditCommands.Feed.Count} changes · {EditCommands.UndoCount} steps · {EditCommands.Checkpoints.Count} checkpoints");
            if (!open) showHistory = false;
            if (!vis) { ImGui.End(); return; }
            Timeline();
            ImGui.Spacing();
            ImGui.SetNextItemWidth(-90 * s);
            ImGui.InputTextWithHint("##cpname", "Name a checkpoint", ref checkpointName, 64);
            ImGui.SameLine();
            if (ImGui.Button("Checkpoint", new Vector2(-1, 0)))
            {
                var n = string.IsNullOrWhiteSpace(checkpointName) ? $"checkpoint {EditCommands.Checkpoints.Count + 1}" : checkpointName.Trim();
                Commands.Run($"checkpoint {n}", "mouse"); checkpointName = "";
            }
            // filters by source: a chip each (click shows only that one; click it again for all)
            ImGui.Separator();
            for (int k = 0; k < ActivitySourceNames.Length; k++)
            {
                float bw = ImGui.CalcTextSize(ActivitySourceNames[k]).X + ImGui.GetStyle().FramePadding.X * 2;
                if (k > 0) { ImGui.SameLine(0, 4 * s); if (ImGui.GetContentRegionAvail().X < bw) ImGui.NewLine(); }
                bool on = (activityFilter & (1 << k)) != 0, all = activityFilter == ~0;
                var col = k switch { 0 => Theme.Current.Text, 1 => Theme.Current.Accent, 2 => Theme.Current.Agent, 3 => Theme.Current.TextDim, 4 => Theme.Current.Waiting, 5 => Theme.Current.Live, _ => Theme.Current.Danger };
                ImGui.PushStyleColor(ImGuiCol.Text, on && !all ? Theme.Current.TextOnLight : Theme.Current.Text);
                ImGui.PushStyleColor(ImGuiCol.Button, on && !all ? Theme.WithAlpha(col, 0.95f) : Theme.Current.Control);
                if (ImGui.SmallButton(ActivitySourceNames[k])) activityFilter = all || !on ? 1 << k : ~0;
                ImGui.PopStyleColor(2);
            }
            ImGui.Spacing();
            ImGui.BeginChild("feed");
            var feed = EditCommands.Feed;
            if (feed.Count == 0) ImGui.TextDisabled("Nothing has changed yet. Every change — by hand, the command bar, an agent, a script, a file changed on disk or a peer — shows here.");
            int shown = 0;
            for (int i = feed.Count - 1; i >= 0 && shown < 200; i--)
            {
                if ((activityFilter & (1 << (int)SourceOf(feed[i].Who))) == 0) continue;
                FeedRow(feed[i]); shown++;
            }
            ImGui.EndChild();
            ImGui.End();
        }

        /// <summary>The undo history as a strip: a tick per step (dim when undone), checkpoints as flags you can go back to.</summary>
        static void Timeline()
        {
            var t = Theme.Current;
            float s = Scale;
            var dl = ImGui.GetWindowDrawList();
            var p = ImGui.GetCursorScreenPos();
            float w = ImGui.GetContentRegionAvail().X, h = 34 * s;
            ImGui.InvisibleButton("##timeline", new Vector2(w, h));
            dl.AddRectFilled(p, p + new Vector2(w, h), Theme.U32(t.Control), t.ControlRadius * s);
            int done = EditCommands.UndoCount, total = done + EditCommands.RedoCount;
            float x0 = p.X + 10 * s, x1 = p.X + w - 10 * s, y = p.Y + h * 0.62f;
            float X(int pos) => total == 0 ? x0 : x0 + (x1 - x0) * pos / Math.Max(1, total);
            dl.AddLine(new Vector2(x0, y), new Vector2(X(done), y), Theme.U32(t.Accent), 2 * s);
            dl.AddLine(new Vector2(X(done), y), new Vector2(x1, y), Theme.U32(Theme.WithAlpha(t.TextDim, 0.4f)), 2 * s);
            for (int i = 1; i <= total; i++) dl.AddLine(new Vector2(X(i), y - 4 * s), new Vector2(X(i), y + 4 * s), Theme.U32(i <= done ? t.Text : Theme.WithAlpha(t.TextDim, 0.5f)), 1.2f * s);
            dl.AddCircleFilled(new Vector2(X(done), y), 5 * s, Theme.U32(t.Accent));
            foreach (var cp in EditCommands.Checkpoints)
            {
                float cx = X(Math.Min(cp.Position, total));
                var a = new Vector2(cx, y - 13 * s);
                dl.AddLine(a, new Vector2(cx, y), Theme.U32(t.Waiting), 1.5f * s);
                dl.AddTriangleFilled(a, a + new Vector2(9 * s, 3.5f * s), a + new Vector2(0, 7 * s), Theme.U32(t.Waiting));
                var mouse = ImGui.GetIO().MousePos;
                if (Math.Abs(mouse.X - cx) < 7 * s && mouse.Y >= p.Y && mouse.Y <= p.Y + h)
                {
                    ImGui.SetTooltip($"{cp.Name}\nclick to go back to it");
                    if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) Commands.Run("goto " + cp.Name, "mouse");
                }
            }
            if (total == 0) dl.AddText(p + new Vector2(12 * s, 4 * s), Theme.U32(t.TextDim), "no steps yet");
        }

        static void FeedRow(EditCommands.FeedEntry e)
        {
            var t = Theme.Current;
            float s = Scale;
            ImGui.PushID(e.Id);
            var dl = ImGui.GetWindowDrawList();
            var p = ImGui.GetCursorScreenPos();
            float lh = ImGui.GetTextLineHeight();
            bool undone = e.Undone || e.Reverted;
            // who: a coloured pill with the name
            var wc = WhoColor(e.Who);
            var ws = ImGui.CalcTextSize(e.Who);
            dl.AddRectFilled(p + new Vector2(0, 1 * s), p + new Vector2(ws.X + 12 * s, lh + 3 * s), Theme.U32(Theme.WithAlpha(wc, 0.18f)), lh);
            dl.AddText(p + new Vector2(6 * s, 2 * s), Theme.U32(wc), e.Who);
            ImGui.Dummy(new Vector2(ws.X + 14 * s, lh + 4 * s));
            ImGui.SameLine();
            string label = e.Kind switch { "checkpoint" => "Checkpoint · " + e.Label, "note" => "• " + e.Label, _ => e.Label };
            if (e.New != null && e.Kind is "edit" or "revert") label += "  →  " + e.New;
            var textCol = e.Kind is "undo" or "redo" or "goto" ? t.TextDim : undone ? Theme.WithAlpha(t.TextDim, 0.7f) : e.Kind == "note" && e.Who == "safety" ? t.Danger : t.Text;
            ImGui.PushStyleColor(ImGuiCol.Text, textCol);
            float right = e.Kind == "edit" && !undone ? 64 * s : 8 * s;
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - right);
            ImGui.TextUnformatted(label);
            ImGui.PopTextWrapPos();
            ImGui.PopStyleColor();
            if (e.Target && ImGui.IsItemHovered())
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                if (ImGui.IsItemClicked()) ShowTarget(e.Target);
            }
            if (undone && e.Kind == "edit")
            {
                var a = ImGui.GetItemRectMin(); var b = ImGui.GetItemRectMax();
                dl.AddLine(new Vector2(a.X, (a.Y + b.Y) * 0.5f), new Vector2(b.X, (a.Y + b.Y) * 0.5f), Theme.U32(Theme.WithAlpha(t.TextDim, 0.6f)), 1f);
            }
            if (e.Kind == "edit" && !undone)
            {
                ImGui.SameLine(ImGui.GetWindowWidth() - 66 * s);
                if (ImGui.SmallButton("revert"))
                {
                    var answer = Commands.Run("revert " + e.Id, "mouse");
                    if (answer.StartsWith(Commands.No)) Flash(answer.Substring(Commands.No.Length));
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Undo just this change; later ones stay");
            }
            string ago = Ago(e.Time);
            string meta = (e.File != null ? Path.GetFileName(e.File.Replace(" (prefab override)", "")) + " · " : "") + ago + "  #" + e.Id;
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ws.X + 22 * s);
            ImGui.TextDisabled(meta);
            ImGui.Spacing();
            ImGui.PopID();
        }

        /// <summary>A feed entry's click: an object in the world is selected and framed, an asset opens in the inspector.</summary>
        static void ShowTarget(Object target)
        {
            var go = target is Component c ? c.gameObject : target as GameObject;
            if (go && go.scene.IsValid()) { Select(go); FrameSelected(); return; }
            if (target is ScriptableObject so) Inspect(so);
        }

        static string Ago(float time)
        {
            float d = Time.realtimeSinceStartup - time;
            return d < 5 ? "just now" : d < 60 ? $"{d:0} s ago" : d < 3600 ? $"{d / 60:0} min ago" : $"{d / 3600:0.#} h ago";
        }

        // ------------------------------------------------------------------ jobs

        static void JobsWindow()
        {
            jobsT = PanelT("Jobs");
            if (jobsT <= 0) return;
            var io = ImGui.GetIO();
            float s = Scale;
            bool open = true;
            int running = 0;
            foreach (var j in Jobs.List) if (j.Active) running++;
            bool vis = BeginDockPanel("Jobs", ref open, Jobs.Folder == null ? "no jobs folder" : $"{running} running · {Jobs.List.Count - running} finished");
            if (!open) showJobs = false;
            if (!vis) { ImGui.End(); return; }
            ImGui.BeginChild("jobs");
            if (Jobs.List.Count == 0) ImGui.TextWrapped(Jobs.Folder == null
                ? "Background agents write their progress as JSON files into a jobs folder (KETTLE_JOBS, or .jobs in the edit layer); they show here."
                : $"No jobs in {Jobs.Folder} yet.");
            foreach (var j in Jobs.List) JobCard(j);
            ImGui.EndChild();
            ImGui.End();
        }

        static void JobCard(Jobs.Job j)
        {
            var t = Theme.Current;
            float s = Scale;
            ImGui.PushID(j.Id);
            BeginCard("job");
            var dl = ImGui.GetWindowDrawList();
            var p = ImGui.GetCursorScreenPos();
            float lh = ImGui.GetTextLineHeight();
            var sc = j.State switch { "done" => t.Live, "failed" => t.Danger, "waiting" => t.Waiting, _ => t.Agent };
            float pulse = j.State == "running" ? 0.7f + 0.3f * MathF.Sin(Time.realtimeSinceStartup * 4f) : 1f;
            dl.AddCircleFilled(p + new Vector2(5 * s, lh * 0.5f + 1 * s), 4.5f * s * pulse, Theme.U32(sc));
            ImGui.SetCursorScreenPos(p + new Vector2(16 * s, 0));
            ImGui.PushFont(ImGuiBackend.BoldFont);
            ImGui.TextUnformatted(j.Title);
            ImGui.PopFont();
            ImGui.SameLine(ImGui.GetWindowWidth() - ImGui.CalcTextSize(j.State).X - 26 * s);
            ImGui.TextColored(sc, j.State);
            ImGui.TextColored(WhoColor(j.Who), j.Who);
            if (j.Branch != null) { ImGui.SameLine(); ImGui.PushFont(ImGuiBackend.MonoFont); ImGui.TextDisabled(j.Branch); ImGui.PopFont(); }
            if (j.Progress >= 0 && j.Active)
            {
                var a = ImGui.GetCursorScreenPos(); float bw = ImGui.GetContentRegionAvail().X;
                dl.AddRectFilled(a + new Vector2(0, 3 * s), a + new Vector2(bw, 7 * s), Theme.U32(t.Control), 2 * s);
                dl.AddRectFilled(a + new Vector2(0, 3 * s), a + new Vector2(bw * Math.Clamp(j.Progress, 0, 1), 7 * s), Theme.U32(sc), 2 * s);
                ImGui.Dummy(new Vector2(bw, 10 * s));
            }
            if (j.Note != null) { ImGui.PushTextWrapPos(); ImGui.TextUnformatted(j.Note); ImGui.PopTextWrapPos(); }
            foreach (var l in j.Landed) { ImGui.TextColored(t.Live, "landed"); ImGui.SameLine(); ImGui.PushTextWrapPos(); ImGui.TextUnformatted(l); ImGui.PopTextWrapPos(); }
            if (j.Screenshots.Length > 0)
            {
                float tw = (ImGui.GetContentRegionAvail().X - 8 * s * (j.Screenshots.Length - 1)) / Math.Max(1, Math.Min(3, j.Screenshots.Length));
                for (int i = 0; i < j.Screenshots.Length && i < 3; i++)
                {
                    if (i > 0) ImGui.SameLine(0, 8 * s);
                    var (id, aspect) = Thumb(j.Screenshots[i]);
                    if (id == IntPtr.Zero) { ImGui.Button("missing##" + i, new Vector2(tw, tw * 0.56f)); continue; }
                    // Texture2D rows are stored bottom-up: flip V
                    ImGui.Image(id, new Vector2(tw, tw / aspect), new Vector2(0, 1), new Vector2(1, 0));
                    if (ImGui.IsItemHovered()) { ImGui.BeginTooltip(); ImGui.Image(id, new Vector2(520 * s, 520 * s / aspect), new Vector2(0, 1), new Vector2(1, 0)); ImGui.TextDisabled(Path.GetFileName(j.Screenshots[i])); ImGui.EndTooltip(); }
                }
            }
            EndCard(true);
            ImGui.PopID();
        }

        /// <summary>A screenshot as an ImGui texture, loaded once.</summary>
        static (IntPtr, float) Thumb(string path)
        {
            if (thumbs.TryGetValue(path, out var r)) return r;
            r = (IntPtr.Zero, 1.6f);
            try
            {
                if (File.Exists(path) && RenderBridge.Instance != null)
                {
                    var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false, false) { name = Path.GetFileName(path) };
                    if (tex.LoadImage(File.ReadAllBytes(path)))
                    {
                        var gt = RenderBridge.Instance.Res.Texture(tex)?.Texture;
                        if (gt != null) r = (ui.Register(gt), tex.width / (float)Math.Max(1, tex.height));
                    }
                }
            }
            catch (Exception e) { Log.Warn($"jobs: screenshot {path}: {e.Message}"); }
            thumbs[path] = r;
            return r;
        }

        // ------------------------------------------------------------------ context, commands and voice

        static bool m12Installed;

        static void InstallM12()
        {
            if (m12Installed) return;
            m12Installed = true;
            EditContext.SelectHook = go => { if (Selected != go) Select(go); };
            // "that one" means the thing, not the mesh under the pointer: the nearest owner with a game script
            EditContext.PickHook = ray => { pickQuiet = true; try { return OwnerOf(Pick(ray)); } finally { pickQuiet = false; } };
            EditContext.ViewHook = () =>
            {
                if (Open && freeCamera) return new Ray(camPos, CamRotation * UnityEngine.Vector3.forward);
                var cam = Camera.main;
                return cam != null ? new Ray(cam.transform.position, cam.transform.forward) : (Ray?)null;
            };
            Commands.Register("pause", "pause", "pauses the game", a => { PlayerLoop.Paused = true; return "paused"; });
            Commands.Register("resume", "resume", "runs the game again", a => { PlayerLoop.Paused = false; return "running"; });
            Commands.Register("play", "play", "leaves the editor for the game", a => { SetMode(false); return "playing"; });
            Commands.Register("edit", "edit", "opens the editor", a => { SetMode(true); return "editing"; });
            Commands.Register("frame", "frame [object]", "points the camera at an object", a =>
            {
                if (a.Length > 0) { var go = EditContext.ResolveObject(a[0]); if (go == null) return Commands.No + $"nothing called '{a[0]}'"; Select(go); }
                if (Selected == null) return Commands.No + "nothing selected";
                FrameSelected(); return "framed " + Selected.name;
            });
            Commands.Register("show", "show <panel>", "opens a panel (history, jobs, hierarchy, frame, or any panel's name)", a =>
            {
                if (a.Length == 0) return Commands.No + "show what?";
                var name = string.Join(" ", a);
                if (string.Equals(name, "history", StringComparison.OrdinalIgnoreCase)) name = "Activity";
                var p = panelDefs.Find(x => string.Equals(x.Id, name, StringComparison.OrdinalIgnoreCase)) ?? panelDefs.Find(x => x.Id.StartsWith(name, StringComparison.OrdinalIgnoreCase));
                if (p == null || p.Show == null) return Commands.No + $"no panel '{name}'";
                p.Show(true);
                return "showing " + p.Id;
            });
            Commands.Register("workspace", "workspace <name>", "switches the workspace (what's offered, what's kept open)", a =>
            {
                if (a.Length == 0) return "workspaces: " + string.Join(", ", Workspaces.ConvertAll(w => w == CurrentWorkspace ? $"[{w.Name}]" : w.Name));
                var ws = Workspaces.Find(w => w.Name.StartsWith(string.Join(" ", a), StringComparison.OrdinalIgnoreCase));
                if (ws == null) return Commands.No + $"no workspace '{string.Join(" ", a)}'";
                UseWorkspace(ws.Name);
                return "workspace " + ws.Name;
            });
            Asks.Answered += a =>
            {
                var said = a.Answer.Replace('\n', ' ');
                if (said.Length > 60) said = said.Substring(0, 58) + "…";
                Notify($"#{a.Id}: {said}");
            };
            SafeEdits.Finished += (line, result) => { if (result != "kept") Notify("Rolled back: " + result.Replace("rolled back: ", "")); };
            Jobs.Install();
            Jobs.Changed += () => { };
        }

        /// <summary>Each frame: the selection and the mouse ray as context (cheap: a reference and a ray).</summary>
        static void UpdateContext(ImGuiIOPtr io)
        {
            EditContext.Selected = Selected;
            if (!inVr)
            {
                if (!io.WantCaptureMouse && io.MousePos.X >= 0) EditContext.SetPointer(MouseRay(io.MousePos), "mouse");
                else if (EditContext.PointerSource == "mouse") EditContext.ClearPointer();
            }
        }
    }
}
