using System;
using System.Collections.Generic;
using System.Reflection;
using ImGuiNET;
using Kettle.UI;
using NV2 = System.Numerics.Vector2;
using NV4 = System.Numerics.Vector4;

namespace Kettle.Editor
{
    /// <summary>
    /// The UI inspector (docs/UI.md U6): the native UI trees running in the game (the screen overlay, the VR wrist panel),
    /// each node with its kind, size and text; pick a node by clicking it on screen; its style's values edited live,
    /// and saved field by field into the style sheet file it came from (styles made in code are edited for the session).
    /// </summary>
    public static partial class EditorApp
    {
        static bool showUiInspector;
        static int uiIndex;
        static ulong uiSelected;
        static bool uiPicking;
        static readonly Dictionary<UiStyle, HashSet<string>> uiEdited = new Dictionary<UiStyle, HashSet<string>>();
        static readonly List<Ui> uiList = new List<Ui>();
        static readonly FieldInfo[] uiStyleFields = typeof(UiStyle).GetFields(BindingFlags.Public | BindingFlags.Instance);

        static void UiInspectorWindow()
        {
            if (!showUiInspector) return;
            uiList.Clear();
            lock (Ui.Live) foreach (var w in Ui.Live) if (w.TryGetTarget(out var u)) uiList.Add(u);
            var io = ImGui.GetIO();
            ImGui.SetNextWindowPos(new NV2(io.DisplaySize.X * 0.5f - 200 * Scale, 80 * Scale), ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowSize(new NV2(420 * Scale, 560 * Scale), ImGuiCond.FirstUseEver);
            if (!Frost.BeginPanel("UI inspector", ref showUiInspector)) { ImGui.End(); return; }
            if (uiList.Count == 0) { ImGui.TextDisabled("No native UI is running (F3 shows the performance HUD)."); ImGui.End(); return; }
            uiIndex = Math.Clamp(uiIndex, 0, uiList.Count - 1);
            if (ImGui.BeginCombo("Tree", Label(uiList[uiIndex], uiIndex)))
            {
                for (int i = 0; i < uiList.Count; i++) if (ImGui.Selectable(Label(uiList[i], i), i == uiIndex)) { uiIndex = i; uiSelected = 0; }
                ImGui.EndCombo();
            }
            var ui = uiList[uiIndex];
            if (ui.OnScreen) { ImGui.SameLine(); ImGui.Checkbox("Pick", ref uiPicking); }
            ImGui.TextDisabled($"{ui.NodeCount} nodes, layout ran {ui.LayoutRuns} times");

            // picking: the deepest node under the mouse, on click
            if (uiPicking && ui.OnScreen && !io.WantCaptureMouse)
            {
                var pick = ui.Pick(io.MousePos.X / ui.Scale, io.MousePos.Y / ui.Scale);
                if (!pick.IsNull) Outline(ui, pick, 0xFF40C0FFu);
                if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !pick.IsNull) { uiSelected = pick.Id; uiPicking = false; }
            }

            ImGui.BeginChild("tree", new NV2(0, 220 * Scale), (ImGuiChildFlags)1);
            UiNodeView selected = default;
            for (var c = ui.RootView.FirstChild; !c.IsNull; c = c.Next) TreeNode(c, ref selected);
            ImGui.EndChild();

            if (!selected.IsNull)
            {
                if (ui.OnScreen) Outline(ui, selected, 0xFF30FF60u);
                ImGui.Text($"{selected.Name}  ({selected.Kind})");
                ImGui.TextDisabled($"x {selected.X:0.#}  y {selected.Y:0.#}  w {selected.Width:0.#}  h {selected.Height:0.#}");
                var st = selected.Style;
                if (st != null)
                {
                    var sheet = UiStyleSheet.Owning(st);
                    ImGui.TextDisabled(sheet != null ? $"style '{st.Name}' from {System.IO.Path.GetFileName(sheet.Path)}" : $"style '{st.Name ?? "(unnamed)"}' made in code: edits last this session");
                    if (sheet != null && uiEdited.TryGetValue(st, out var fields) && fields.Count > 0)
                    {
                        if (ImGui.Button($"Save {fields.Count} change(s) to {System.IO.Path.GetFileName(sheet.Path)}"))
                        {
                            try { sheet.SaveFields(st, fields); Log.Info($"UI inspector: saved {string.Join(", ", fields)} of '{st.Name}' to {sheet.Path}"); fields.Clear(); }
                            catch (Exception e) { Log.Warn("UI inspector: " + e.Message); }
                        }
                    }
                    ImGui.BeginChild("style", new NV2(0, 0), (ImGuiChildFlags)0);
                    foreach (var f in uiStyleFields)
                        if (StyleField(st, f)) { st.Changed(); (uiEdited.TryGetValue(st, out var set) ? set : uiEdited[st] = new HashSet<string>()).Add(f.Name); }
                    ImGui.EndChild();
                }
            }
            ImGui.End();
        }

        static string Label(Ui u, int i) => (u.DebugName ?? "UI") + "##ui" + i;

        static void TreeNode(UiNodeView n, ref UiNodeView selected)
        {
            if (!n.Current) return;
            var flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.SpanAvailWidth;
            if (n.ChildCount == 0) flags |= ImGuiTreeNodeFlags.Leaf;
            if (n.Id == uiSelected) { flags |= ImGuiTreeNodeFlags.Selected; selected = n; }
            string text = n.Text != null ? $"  \"{(n.Text.Length > 24 ? n.Text.Substring(0, 24) + "…" : n.Text)}\"" : "";
            bool open = ImGui.TreeNodeEx($"{n.Name}  [{n.Kind}]{text}##{n.Id}", flags);
            if (ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen()) uiSelected = n.Id;
            if (open)
            {
                for (var c = n.FirstChild; !c.IsNull; c = c.Next) TreeNode(c, ref selected);
                ImGui.TreePop();
            }
        }

        static void Outline(Ui ui, UiNodeView n, uint color)
        {
            var dl = ImGui.GetForegroundDrawList();
            float s = ui.Scale;
            dl.AddRect(new NV2(n.X * s, n.Y * s), new NV2((n.X + n.Width) * s, (n.Y + n.Height) * s), color, 0, ImDrawFlags.None, 2f);
        }

        /// <summary>One style field as a widget; true when it changed.</summary>
        static bool StyleField(UiStyle st, FieldInfo f)
        {
            var t = f.FieldType; var v = f.GetValue(st); string id = f.Name;
            bool changed = false;
            if (t == typeof(float)) { float x = (float)v; if (ImGui.DragFloat(id, ref x, 0.5f)) { f.SetValue(st, x); changed = true; } }
            else if (t == typeof(bool)) { bool x = (bool)v; if (ImGui.Checkbox(id, ref x)) { f.SetValue(st, x); changed = true; } }
            else if (t.IsEnum)
            {
                var names = Enum.GetNames(t); int cur = Array.IndexOf(names, v.ToString());
                if (ImGui.Combo(id, ref cur, names, names.Length)) { f.SetValue(st, Enum.Parse(t, names[cur])); changed = true; }
            }
            else if (t == typeof(UiColor))
            {
                var c = ((UiColor)v).ToVector(); var x = new NV4(c.X, c.Y, c.Z, c.W);
                if (ImGui.ColorEdit4(id, ref x, ImGuiColorEditFlags.AlphaBar | ImGuiColorEditFlags.AlphaPreviewHalf)) { f.SetValue(st, UiColor.Rgba(x.X, x.Y, x.Z, x.W)); changed = true; }
            }
            else if (t == typeof(UiSize))
            {
                var s = (UiSize)v; int mode = (int)s.Mode; float val = s.Value;
                ImGui.PushID(id);
                ImGui.SetNextItemWidth(90 * Scale);
                if (ImGui.Combo("##mode", ref mode, Enum.GetNames(typeof(UiSizeMode)), 4)) changed = true;
                ImGui.SameLine(); ImGui.SetNextItemWidth(110 * Scale);
                if (s.Mode != UiSizeMode.Fit && ImGui.DragFloat(id, ref val, s.Mode == UiSizeMode.Percent ? 0.01f : 0.5f)) changed = true;
                else if (s.Mode == UiSizeMode.Fit) { ImGui.TextUnformatted(id); }
                ImGui.PopID();
                if (changed) f.SetValue(st, new UiSize { Mode = (UiSizeMode)mode, Value = val });
            }
            else if (t == typeof(UiEdges))
            {
                var e = (UiEdges)v; var x = new NV4(e.L, e.T, e.R, e.B);
                if (ImGui.DragFloat4(id + " (l t r b)", ref x, 0.5f)) { e.L = x.X; e.T = x.Y; e.R = x.Z; e.B = x.W; f.SetValue(st, e); changed = true; }
            }
            else if (t == typeof(UiCorners))
            {
                var e = (UiCorners)v; var x = new NV4(e.TL, e.TR, e.BR, e.BL);
                if (ImGui.DragFloat4(id + " (tl tr br bl)", ref x, 0.5f)) { e.TL = x.X; e.TR = x.Y; e.BR = x.Z; e.BL = x.W; f.SetValue(st, e); changed = true; }
            }
            else if (t == typeof(System.Numerics.Vector2))
            {
                var x = (System.Numerics.Vector2)v;
                if (ImGui.DragFloat2(id, ref x, 0.5f)) { f.SetValue(st, x); changed = true; }
            }
            else if (t == typeof(UiTextStyle) && v is UiTextStyle ts)
            {
                if (ImGui.TreeNode(id))
                {
                    foreach (var tf in typeof(UiTextStyle).GetFields(BindingFlags.Public | BindingFlags.Instance))
                    {
                        var tv = tf.GetValue(ts);
                        if (tf.FieldType == typeof(float)) { float x = (float)tv; if (ImGui.DragFloat(tf.Name, ref x, 0.25f)) { tf.SetValue(ts, x); changed = true; } }
                        else if (tf.FieldType == typeof(UiColor)) { var c = ((UiColor)tv).ToVector(); var x = new NV4(c.X, c.Y, c.Z, c.W); if (ImGui.ColorEdit4(tf.Name, ref x)) { tf.SetValue(ts, UiColor.Rgba(x.X, x.Y, x.Z, x.W)); changed = true; } }
                        else if (tf.FieldType == typeof(bool)) { bool x = (bool)tv; if (ImGui.Checkbox(tf.Name, ref x)) { tf.SetValue(ts, x); changed = true; } }
                        else if (tf.FieldType.IsEnum) { var names = Enum.GetNames(tf.FieldType); int cur = Array.IndexOf(names, tv.ToString()); if (ImGui.Combo(tf.Name, ref cur, names, names.Length)) { tf.SetValue(ts, Enum.Parse(tf.FieldType, names[cur])); changed = true; } }
                        else ImGui.TextDisabled($"{tf.Name}: {tv}");
                    }
                    ImGui.TreePop();
                }
            }
            else ImGui.TextDisabled($"{id}: {v}");
            return changed;
        }
    }
}
