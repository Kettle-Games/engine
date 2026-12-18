using System;
using ImGuiNET;
using Kettle.Compat.Editing;
using UnityEngine;
using Kettle.World;
using NV2 = System.Numerics.Vector2;

namespace Kettle.Editor
{
    /// <summary>The terrain tool wheel on the desktop (the same tools, order and colours as the VR one) and the brush
    /// ghost: what one second of the brush would do where it rests, drawn as a mesh over the ground before you press.</summary>
    public static partial class EditorApp
    {
        static bool wheelOpen;
        static NV2 wheelCentre;
        static int wheelHover = -1;
        static bool forcedWheel;   // scripts: show it open (headless shots)

        /// <summary>Hold Tab: the wheel opens at the mouse; move towards a tool and let go. True while it's open.</summary>
        static bool ToolWheel(ImGuiIOPtr io, ImDrawListPtr dl, TerrainBrush b)
        {
            bool held = forcedWheel || (!io.WantTextInput && ImGui.IsKeyDown(ImGuiKey.Tab));
            var tools = TerrainBrush.Tools;
            if (held && !wheelOpen) { wheelOpen = true; wheelCentre = io.MousePos; wheelHover = -1; }
            if (!wheelOpen) return false;
            float ri = 48 * Scale, ro = 150 * Scale, step = MathF.PI * 2 / tools.Length;
            var m = io.MousePos - wheelCentre;
            if (!forcedWheel)
                wheelHover = m.Length() > 24 * Scale ? (int)MathF.Round(Norm(MathF.Atan2(m.X, -m.Y)) / step) % tools.Length : -1;
            for (int i = 0; i < tools.Length; i++)
            {
                bool lit = i == wheelHover, cur = b.Tool == tools[i];
                var c = TerrainBrush.ColorOf(tools[i]);
                uint tint = 0xFF000000u | (uint)(c.b * 255) << 16 | (uint)(c.g * 255) << 8 | (uint)(c.r * 255);
                uint fill = lit ? 0xF0D09040u : cur ? 0xEB664D38u : 0xDC211A14u;
                float a0 = i * step - step * 0.5f + 0.02f, a1 = i * step + step * 0.5f - 0.02f, rOut = lit ? ro * 1.06f : ro;
                const int seg = 6;
                for (int k = 0; k < seg; k++)
                {
                    float u0 = a0 + (a1 - a0) * k / seg, u1 = a0 + (a1 - a0) * (k + 1) / seg;
                    dl.AddQuadFilled(P(u0, ri), P(u0, rOut), P(u1, rOut), P(u1, ri), fill);
                }
                dl.AddLine(P(a0 + 0.04f, rOut - 3 * Scale), P(a1 - 0.04f, rOut - 3 * Scale), tint, 3 * Scale);
                string name = TerrainBrush.Name(tools[i]);
                var ts = ImGui.CalcTextSize(name);
                var at = P(i * step, (ri + rOut) * 0.5f) - ts * 0.5f;
                dl.AddText(at, lit || cur ? 0xFFFFFFFFu : 0xD0FFFFFFu, name);
            }
            dl.AddCircleFilled(wheelCentre, ri - 4 * Scale, 0xE0141210u);
            string mid = wheelHover >= 0 ? TerrainBrush.Name(tools[wheelHover]) : TerrainBrush.Name(b.Tool);
            var ms = ImGui.CalcTextSize(mid);
            dl.AddText(wheelCentre - ms * 0.5f, 0xFFFFFFFFu, mid);
            if (wheelHover >= 0)
            {
                string hint = TerrainBrush.Hint(tools[wheelHover]);
                var hs = ImGui.CalcTextSize(hint);
                var hp = wheelCentre + new NV2(-hs.X * 0.5f, ro + 14 * Scale);
                dl.AddRectFilled(hp - new NV2(8, 4) * Scale, hp + hs + new NV2(8, 4) * Scale, 0xE0141210u, 4 * Scale);
                dl.AddText(hp, 0xFFFFFFFFu, hint);
            }
            if (!held)
            {
                if (wheelHover >= 0) { b.Tool = tools[wheelHover]; Flash(TerrainBrush.Name(b.Tool) + ": " + TerrainBrush.Hint(b.Tool)); }
                wheelOpen = false;
            }
            return true;

            NV2 P(float a, float r) => wheelCentre + new NV2(MathF.Sin(a) * r, -MathF.Cos(a) * r);
            static float Norm(float a) => a < 0 ? a + MathF.PI * 2 : a;
        }

        // ------------------------------------------------------------------ the ghost

        const int GhostN = 64;
        static float[] ghostH = new float[64 * 64];
        static readonly NV2[] ghostLine = new NV2[GhostN];
        static readonly HeightRaster ghostRaster = new HeightRaster();
        static readonly TerrainStroke ghostStroke = new TerrainStroke();

        /// <summary>Runs one second of the brush (as the airbrush would lay it, still) on a copy of the ground under it
        /// and draws the result as a grid of lines; the sculpt tools only.</summary>
        static void Ghost(ImDrawListPtr dl, TerrainBrush b, uint col)
        {
            if (!HeightRaster.Shapes(b.Tool) || b.Tool == TerrainTool.Grab || brushTerrain == null) return;
            var t = brushTerrain; var d = t.terrainData; var o = t.GetPosition(); var size = d.size;
            var s = TerrainEdits.Instance?.For(d, t);
            if (s == null) return;
            // a local grid at the terrain's own spacing (coarser for big brushes), the brush plus a margin
            float step = Math.Max(s.SampleSpacing, b.Radius * 2.6f / 60f);
            float half = b.Radius * 1.3f;
            int n = Math.Clamp((int)MathF.Ceiling(half * 2 / step) + 1, 8, 64);
            step = half * 2 / (n - 1);
            float lx0 = brushPoint.x - o.x - half, lz0 = brushPoint.z - o.z - half;
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                    ghostH[i * n + j] = s.HeightAt(lx0 + j * step, lz0 + i * step);
            var st = ghostStroke;
            st.Tool = b.Tool; st.Radius = b.Radius; st.Strength = b.Strength; st.Hardness = b.Hardness;
            st.Target = s.HeightAt(brushPoint.x - o.x, brushPoint.z - o.z);
            st.PlaneX = st.PlaneZ = 0;
            if (b.Tool == TerrainTool.Flatten && b.Plane(out float pa, out float pbx, out float pbz))
            { st.Target = pa + pbx * brushPoint.x + pbz * brushPoint.z - o.y; st.PlaneX = pbx; st.PlaneZ = pbz; }
            st.Step = b.Tool == TerrainTool.Terrace ? b.TerraceStep : b.RoughScale;
            var src = b.CloneSource ?? brushPoint + new Vector3(b.Radius * 2.5f, 0, 0);
            st.OffsetX = src.x - brushPoint.x; st.OffsetZ = src.z - brushPoint.z;
            if (b.Tool == TerrainTool.Clone) return;   // its source lies outside the local grid: the source marker says enough
            var dab = new TerrainDab { X = half, Z = half, P = 1 };
            int dabs = Math.Max(1, (int)b.Rate);
            for (int k = 0; k < dabs; k++) ghostRaster.Apply(ghostH, n, step, step, st, dab, 1f, out _);
            // a grid of lines at the ghost heights, inside the brush
            uint line = (col & 0x00FFFFFFu) | 0x90000000u;
            int every = Math.Max(1, (n - 1) / 12);
            for (int pass = 0; pass < 2; pass++)
                for (int a = 0; a < n; a += every)
                {
                    int cnt = 0;
                    for (int bb = 0; bb < n; bb++)
                    {
                        int i = pass == 0 ? a : bb, j = pass == 0 ? bb : a;
                        float x = lx0 + j * step, z = lz0 + i * step;
                        float dx = x - (brushPoint.x - o.x), dz = z - (brushPoint.z - o.z);
                        if (dx * dx + dz * dz > b.Radius * b.Radius * 1.02f) { Flush(dl, cnt, line); cnt = 0; continue; }
                        if (Project(new Vector3(x + o.x, ghostH[i * n + j] + o.y + 0.1f, z + o.z), out var sp)) ghostLine[cnt++] = sp;
                    }
                    Flush(dl, cnt, line);
                }
        }

        static void Flush(ImDrawListPtr dl, int n, uint col)
        {
            if (n >= 2) dl.AddPolyline(ref ghostLine[0], n, col, ImDrawFlags.None, 1.2f * Scale);
        }
    }
}
