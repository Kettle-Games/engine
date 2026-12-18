using System;
using ImGuiNET;
using Kettle.Compat.Editing;
using UnityEngine;
using NV2 = System.Numerics.Vector2;
using NV4 = System.Numerics.Vector4;

namespace Kettle.Editor
{
    /// <summary>Terrain sculpting in the editor (docs/TerrainEditor.md, T1): a window with the tool, brush and layers, and
    /// the brush in the scene view (left drag paints; Shift inverts raise/lower; Ctrl smooths; [ ] change the radius).
    /// The brush itself is <see cref="TerrainBrush"/>, which VR and scripts drive the same way.</summary>
    public static partial class EditorApp
    {
        static bool terrainMode, showTerrain = true;
        static bool brushHit;
        static Vector3 brushPoint;
        static Terrain brushTerrain;
        static NV2? forcedBrushScreen;   // headless shots: where the brush is shown
        static float opacityDragFrom = -1;
        static readonly NV2[] ring = new NV2[64];

        static TerrainBrush Brush => TerrainEdits.Instance?.Brush;

        static void TerrainWindow()
        {
            // a tool's options only while it is in use: in the inspector's place, sliding in
            terrT = Ease(terrT, terrainMode && showTerrain && Brush != null);
            if (terrT <= 0 || Brush == null) return;
            var b = Brush;
            var io = ImGui.GetIO();
            float pw = 330 * Scale, slide = Smooth(terrT);
            ImGui.SetNextWindowPos(new NV2(io.DisplaySize.X - 20 * Scale - pw + (1 - slide) * (pw + 40 * Scale), panelTop), ImGuiCond.Always);
            ImGui.SetNextWindowSize(new NV2(pw, 0), ImGuiCond.Always);
            ImGui.PushStyleVar(ImGuiStyleVar.Alpha, ImGui.GetStyle().Alpha * slide);
            bool shown = Frost.BeginPanel("Terrain", ref showTerrain, ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.AlwaysAutoResize);
            ImGui.PopStyleVar();
            if (!shown) { ImGui.End(); return; }

            var tools = TerrainBrush.Tools;
            for (int i = 0; i < tools.Length; i++)
            {
                if (i % 4 != 0) ImGui.SameLine();
                ToolButton(b, tools[i], TerrainBrush.Name(tools[i]));
            }
            ImGui.TextDisabled(TerrainBrush.Hint(b.Tool));
            ImGui.SliderFloat("Radius", ref b.Radius, 1f, 120f, "%.1f m", ImGuiSliderFlags.Logarithmic);
            bool add = HeightRaster.Additive(b.Tool);
            if (!add) b.Strength = Math.Min(b.Strength, 1f);
            ImGui.SliderFloat("Strength", ref b.Strength, add ? 0.01f : 0.02f, add ? 3f : 1f, add ? "%.2f m/dab" : "%.2f", add ? ImGuiSliderFlags.Logarithmic : 0);
            ImGui.SliderFloat("Hardness", ref b.Hardness, 0f, 1f);
            if (b.Tool == TerrainTool.Terrace) ImGui.SliderFloat("Step", ref b.TerraceStep, 0.5f, 30f, "%.1f m", ImGuiSliderFlags.Logarithmic);
            if (b.Tool == TerrainTool.Roughen) ImGui.SliderFloat("Scale", ref b.RoughScale, 1f, 60f, "%.1f m", ImGuiSliderFlags.Logarithmic);
            if (b.Tool == TerrainTool.Clone)
                ImGui.TextDisabled(b.CloneSource is Vector3 cs ? $"Source ({cs.x:0}, {cs.z:0}) · Alt+click sets it" : "Alt+click the ground to set the source");
            if (b.Tool == TerrainTool.Flatten)
            {
                if (b.Plane(out _, out float gx, out float gz))
                    ImGui.TextDisabled($"To a plane, {MathF.Atan(MathF.Sqrt(gx * gx + gz * gz)) * 57.2958f:0.#}° · Alt+click starts a new one");
                else ImGui.TextDisabled(b.PlanePoints.Count == 0 ? "Level · Alt+click three points for a slope" : $"Plane: {b.PlanePoints.Count} of 3 points (Alt+click)");
                if (b.PlanePoints.Count > 0) { ImGui.SameLine(); if (ImGui.SmallButton("Level")) b.PlanePoints.Clear(); }
            }
            // overlays (slope, height bands, contours) around the brush
            var om = TerrainOverlay.Mode;
            bool slope = (om & TerrainOverlayMode.Slope) != 0, height = (om & TerrainOverlayMode.Height) != 0, contours = (om & TerrainOverlayMode.Contours) != 0;
            ImGui.TextDisabled("Overlay"); ImGui.SameLine();
            if (ImGui.Checkbox("Slope", ref slope)) { if (slope) height = false; }
            ImGui.SameLine();
            if (ImGui.Checkbox("Height", ref height)) { if (height) slope = false; }
            ImGui.SameLine();
            ImGui.Checkbox("Contours", ref contours);
            bool water = (om & TerrainOverlayMode.Water) != 0;
            if (TerrainOverlay.WaterLevel != null) { ImGui.SameLine(); ImGui.Checkbox("Water", ref water); }
            TerrainOverlay.Mode = (slope ? TerrainOverlayMode.Slope : 0) | (height ? TerrainOverlayMode.Height : 0) | (contours ? TerrainOverlayMode.Contours : 0) | (water ? TerrainOverlayMode.Water : 0);
            if (b.Tool == TerrainTool.Paint)
            {
                // Bards' ground palette (Overworld.json), as swatches
                var pal = TerrainEdits.Palette;
                for (int i = 0; i < pal.Count; i++)
                {
                    if (i % 7 != 0) ImGui.SameLine();
                    var c = Hex(pal[i].Hex);
                    bool sel = pal[i].Hex == b.Color;
                    if (sel) ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 2.5f * Scale);
                    if (ImGui.ColorButton(pal[i].Name + "##sw" + i, c, ImGuiColorEditFlags.NoAlpha, new NV2(24 * Scale, 24 * Scale))) { b.Color = pal[i].Hex; b.ColorName = pal[i].Name; }
                    if (sel) ImGui.PopStyleVar();
                }
                ImGui.TextDisabled("Painting: " + b.ColorName);
            }
            if (b.Tool == TerrainTool.Scatter || b.Tool == TerrainTool.Erase)
            {
                // the kinds Bards' ScatterField knows (found when the terrain is first edited)
                var kinds = TerrainScatter.Kinds;
                if (kinds.Count == 0 && Terrain.activeTerrain) TerrainEdits.Instance?.For(Terrain.activeTerrain.terrainData)?.Scatter.ToString();
                string label = string.IsNullOrEmpty(b.Kind) ? (b.Tool == TerrainTool.Erase ? "(any)" : "(pick one)") : b.Kind;
                if (ImGui.BeginCombo("Kind", label))
                {
                    if (b.Tool == TerrainTool.Erase && ImGui.Selectable("(any)", string.IsNullOrEmpty(b.Kind))) b.Kind = "";
                    foreach (var k in kinds) if (ImGui.Selectable(k, k == b.Kind)) b.Kind = k;
                    ImGui.EndCombo();
                }
                if (b.Tool == TerrainTool.Scatter) ImGui.SliderFloat("Density", ref b.Density, 0.1f, 20f, "%.1f per 100 m²", ImGuiSliderFlags.Logarithmic);
            }
            ImGui.TextDisabled("LMB paint · Shift invert · Ctrl smooth · [ ] radius · hold Tab: tool wheel");

            var t = brushTerrain ? brushTerrain : Terrain.activeTerrain;
            var s = t ? TerrainEdits.Instance.For(t.terrainData) : null;
            if (s != null)
            {
                ImGui.SeparatorText($"Layers · {t.name}");
                var layers = s.Set.Layers;
                b.LayerIndex = Math.Clamp(b.LayerIndex, 0, layers.Count - 1);
                for (int i = layers.Count - 1; i >= 0; i--)   // top layer first, like an image editor
                {
                    var l = layers[i];
                    ImGui.PushID(i);
                    bool vis = l.Visible;
                    if (ImGui.Checkbox("##vis", ref vis)) TerrainEdits.Instance.SetLayerVisible(s, l, vis);
                    ImGui.SameLine();
                    if (ImGui.Selectable($"{l.Name}  ({l.Strokes.Count} strokes)", b.LayerIndex == i, 0, new NV2(170 * Scale, 0))) b.LayerIndex = i;
                    ImGui.SameLine();
                    float op = l.Opacity;
                    ImGui.SetNextItemWidth(60 * Scale);
                    if (ImGui.SliderFloat("##op", ref op, 0, 1, "%.2f")) { if (opacityDragFrom < 0) opacityDragFrom = l.Opacity; l.Opacity = op; s.Rebuild(); }
                    if (ImGui.IsItemDeactivatedAfterEdit() && opacityDragFrom >= 0) { TerrainEdits.Instance.SetLayerOpacity(s, l, opacityDragFrom, l.Opacity); opacityDragFrom = -1; }
                    ImGui.PopID();
                }
                if (ImGui.Button("Add layer")) { TerrainEdits.Instance.AddLayer(s, "Layer " + (layers.Count + 1)); b.LayerIndex = layers.Count - 1; }
                ImGui.SameLine();
                ImGui.BeginDisabled(layers.Count <= 1);
                if (ImGui.Button("Delete")) TerrainEdits.Instance.DeleteLayer(s, layers[b.LayerIndex]);
                ImGui.EndDisabled();
                ImGui.SameLine();
                if (ImGui.ArrowButton("##up", ImGuiDir.Up) && b.LayerIndex < layers.Count - 1) { TerrainEdits.Instance.MoveLayer(s, layers[b.LayerIndex], 1); b.LayerIndex++; }
                ImGui.SameLine();
                if (ImGui.ArrowButton("##down", ImGuiDir.Down) && b.LayerIndex > 0) { TerrainEdits.Instance.MoveLayer(s, layers[b.LayerIndex], -1); b.LayerIndex--; }
                ImGui.TextDisabled($"{s.Resolution}² samples · {s.SampleSpacing:0.00} m apart");
                ImGui.TextDisabled(TerrainEdits.Instance.LoadedFrom != null ? "from " + System.IO.Path.GetFileName(TerrainEdits.Instance.LoadedFrom) : "saved to Overworld.edits.json (Ctrl+S)");
            }
            ImGui.End();
        }

        static NV4 Hex(string h)
        {
            uint v = h != null && h.Length >= 7 && uint.TryParse(h.AsSpan(1, 6), System.Globalization.NumberStyles.HexNumber, null, out var x) ? x : 0x808080;
            return new NV4((v >> 16 & 255) / 255f, (v >> 8 & 255) / 255f, (v & 255) / 255f, 1f);
        }

        static void ToolButton(TerrainBrush b, TerrainTool tool, string label)
        {
            bool on = b.Tool == tool;
            ImGui.PushStyleColor(ImGuiCol.Button, on ? new NV4(0.26f, 0.52f, 0.86f, 1f) : new NV4(0.20f, 0.22f, 0.26f, 1f));
            if (ImGui.Button(label, new NV2(68 * Scale, 0))) b.Tool = tool;
            ImGui.PopStyleColor();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(TerrainBrush.Hint(tool));
        }

        /// <summary>The brush in the scene view (instead of picking and gizmos while terrain mode is on).</summary>
        static void TerrainSceneTool(ImGuiIOPtr io, ImDrawListPtr dl, bool overUi)
        {
            var b = Brush;
            if (b == null) return;
            if (!io.WantTextInput)
            {
                if (ImGui.IsKeyPressed(ImGuiKey.LeftBracket)) b.Radius = Math.Max(1f, b.Radius / 1.15f);
                if (ImGui.IsKeyPressed(ImGuiKey.RightBracket)) b.Radius = Math.Min(200f, b.Radius * 1.15f);
            }
            if (ToolWheel(io, dl, b)) return;
            var mouse = forcedBrushScreen ?? io.MousePos;
            brushHit = (!overUi || b.Stroking || forcedBrushScreen != null) && b.Aim(MouseRay(mouse), out brushTerrain, out brushPoint);
            if (brushHit) TerrainOverlay.Focus = brushPoint;
            if (!brushHit) { if (b.Stroking && !ImGui.IsMouseDown(ImGuiMouseButton.Left)) b.End(); return; }

            var baseTool = b.Tool;
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !overUi && io.KeyAlt && b.Tool == TerrainTool.Clone)
            {
                b.CloneSource = brushPoint; Flash($"Clone source at ({brushPoint.x:0}, {brushPoint.z:0})");
            }
            else if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !overUi && io.KeyAlt && b.Tool == TerrainTool.Flatten)
            {
                if (b.PlanePoints.Count >= 3) b.PlanePoints.Clear();
                b.PlanePoints.Add(brushPoint);
                Flash(b.PlanePoints.Count < 3 ? $"Plane point {b.PlanePoints.Count} of 3" : b.Plane(out _, out _, out _) ? "Flatten now follows the plane through the three points" : "Those three points are in a line; pick another");
            }
            else if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !overUi)
            {
                if (io.KeyCtrl) b.Tool = TerrainTool.Smooth;
                else if (io.KeyShift && b.Tool == TerrainTool.Raise) b.Tool = TerrainTool.Lower;
                else if (io.KeyShift && b.Tool == TerrainTool.Lower) b.Tool = TerrainTool.Raise;
                b.Begin(brushTerrain, brushPoint, 1f);
                b.Tool = baseTool;
            }
            else if (b.Stroking)
            {
                if (ImGui.IsMouseDown(ImGuiMouseButton.Left)) b.Move(brushTerrain, brushPoint, 1f, Time.unscaledDeltaTime);
                else b.End();
            }
            DrawBrush(dl, b);
        }

        static void DrawBrush(ImDrawListPtr dl, TerrainBrush b)
        {
            var t = brushTerrain; var d = t.terrainData; var o = t.GetPosition(); var size = d.size;
            void Circle(float radius, uint col, float thick)
            {
                int n = 0;
                for (int i = 0; i < ring.Length; i++)
                {
                    float a = i * MathF.PI * 2 / ring.Length;
                    float x = brushPoint.x + MathF.Cos(a) * radius, z = brushPoint.z + MathF.Sin(a) * radius;
                    float y = o.y + d.GetInterpolatedHeight((x - o.x) / size.x, (z - o.z) / size.z) + 0.15f;
                    if (Project(new Vector3(x, y, z), out var sp)) ring[n++] = sp;
                }
                if (n > 2) dl.AddPolyline(ref ring[0], n, col, ImDrawFlags.Closed, thick);
            }
            var cc = TerrainBrush.ColorOf(b.Tool);
            uint col = 0xFF000000u | (uint)(cc.b * 255) << 16 | (uint)(cc.g * 255) << 8 | (uint)(cc.r * 255);
            if (!b.Stroking) Ghost(dl, b, col);
            if (b.Tool == TerrainTool.Clone)
            {
                // where it copies from: the source while choosing, or its offset from the stroke's start
                var src = b.CloneSource ?? brushPoint + new Vector3(b.Radius * 2.5f, 0, 0);
                if (Project(new Vector3(src.x, o.y + d.GetInterpolatedHeight((src.x - o.x) / size.x, (src.z - o.z) / size.z) + 0.2f, src.z), out var sp))
                {
                    dl.AddCircle(sp, 7 * Scale, col, 0, 2 * Scale);
                    dl.AddLine(sp - new NV2(10 * Scale, 0), sp + new NV2(10 * Scale, 0), col, 1.5f * Scale);
                    dl.AddLine(sp - new NV2(0, 10 * Scale), sp + new NV2(0, 10 * Scale), col, 1.5f * Scale);
                }
            }
            if (b.Tool == TerrainTool.Flatten)
                for (int i = 0; i < b.PlanePoints.Count; i++)
                    if (Project(b.PlanePoints[i] + Vector3.up * 0.2f, out var pp))
                    {
                        dl.AddCircleFilled(pp, 6 * Scale, 0xC0000000u);
                        dl.AddCircleFilled(pp, 4.5f * Scale, col);
                        dl.AddText(pp + new NV2(8 * Scale, -8 * Scale), 0xFFFFFFFFu, (i + 1).ToString());
                    }
            Circle(b.Radius, col, 2.5f * Scale);
            if (b.Hardness > 0.02f && b.Hardness < 0.98f) Circle(b.Radius * b.Hardness, col & 0x80FFFFFFu, 1.5f * Scale);
            if (Project(brushPoint, out var c)) dl.AddCircleFilled(c, 3 * Scale, col);
        }
    }
}
