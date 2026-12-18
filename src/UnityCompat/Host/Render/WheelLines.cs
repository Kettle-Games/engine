using System;
using System.Collections.Generic;
using Kettle.Render;
using Kettle.UI;
using UnityEngine;
using N = System.Numerics;
using Material = UnityEngine.Material;

namespace Kettle.Compat
{
    // U6: flat LineRenderers on an overlay camera (radial menus, cursors) drawn natively through Kettle.UI. They lie
    // in their own XY plane (alignment TransformZ) and use a shader the project mapped in UiShaderMap: OverlayLine (vertex
    // colour x _Color) or, frosted, GlassLine (the wedge's arc from the material vector UiShaderMap.GlassArcProperty). Each such line, when its plane faces the camera squarely (its local
    // space reaches the screen as a similarity: no tilt, no perspective across it), becomes one Kettle.UI shape:
    //  - glass: a glass arc stroke from _GlassArc (an aperture of 0 is the dot), refraction and look from UiStyle.frost;
    //  - points on a circle round the local origin: an arc stroke with round caps (numCapVertices > 0) or a ring
    //    sector (butt ends);
    //  - two points: a line (the plain cursor dot).
    // Anything else on the overlay camera (other renderers, a tilted wheel, varying width or colour) draws the scene
    // renderer's way, in the same queue / back-to-front order: runs of each kind alternate as needed.
    public sealed unsafe partial class RenderBridge
    {
        enum WheelKind : byte { Arc, Sector, Line, GlassArc }

        struct WheelLine
        {
            public WheelKind Kind;
            public N.Vector2 A, B;          // arc: centre (px); line: ends (px)
            public float Radius, Width;     // px
            public float Start, End;        // arc: degrees, 0 = up, clockwise
            public UiColor Color;
            public float BendWidth;         // glass: px
            public long SortBase;           // queue and distance part of the stack sort key
        }

        readonly List<WheelLine> wheelLines = new List<WheelLine>(32);
        readonly UiCanvas wheelCanvas = new UiCanvas();
        readonly List<DrawItem> wheelRun = new List<DrawItem>(64);
        int[] stackOrder = new int[256], wheelEnds = new int[256];
        bool wheelSink;
        ViewSetup wheelView;
        int wheelW, wheelH;

        static readonly int OverlayColorId = Shader.PropertyToID("_Color");

        /// <summary>Called for a LineRenderer while an overlay camera's draws are collected: true = it is drawn natively.</summary>
        bool TryWheelLine(LineRenderer lr)
        {
            var mat = lr.sharedMaterial;
            if (mat == null || mat.shader == null) return false;
            string sh = mat.shader.name;
            if (!UiShaderMap.TryGet(sh, out var nk) || (nk != UiShaderKind.GlassLine && nk != UiShaderKind.OverlayLine)) return false;
            bool glass = nk == UiShaderKind.GlassLine;
            if (lr.useWorldSpace || lr.loop || lr.alignment != LineAlignment.TransformZ) return false;
            int n = lr.positionCount;
            if (n < 2) return false;
            float width = lr.startWidth;
            if (Mathf.Abs(lr.endWidth - width) > 1e-5f || width <= 0) return false;
            Color c0 = lr.startColor;
            if (c0 != lr.endColor) return false;

            // the line's plane on screen: origin, and where local +x / +y (one unit) land
            var t = lr.transform;
            var m = t.localToWorldMatrix;
            if (!ToScreen(m.MultiplyPoint3x4(Vector3.zero), out var o)) return false;
            float probe = 1f;
            var pts = lr.Positions;
            for (int i = 0; i < n; i++) probe = Mathf.Max(probe, Mathf.Abs(pts[i].x), Mathf.Abs(pts[i].y));
            if (!ToScreen(m.MultiplyPoint3x4(new Vector3(probe, 0, 0)), out var px) || !ToScreen(m.MultiplyPoint3x4(new Vector3(0, probe, 0)), out var py)
                || !ToScreen(m.MultiplyPoint3x4(new Vector3(-probe, 0, 0)), out var nx) || !ToScreen(m.MultiplyPoint3x4(new Vector3(0, -probe, 0)), out var ny))
                return false;
            var ex = (px - o) / probe; var ey = (py - o) / probe;
            float k = ex.Length();
            if (k < 1e-4f || MathF.Abs(ey.Length() - k) > 0.01f * k || MathF.Abs(N.Vector2.Dot(ex, ey)) > 0.01f * k * k) return false;
            // no perspective across it: the far sides land where the near sides say
            if ((nx - (o - ex * probe)).Length() > 0.5f || (ny - (o - ey * probe)).Length() > 0.5f) return false;
            // every point on the plane, near enough (the cursor sits a hair in front of the ring)
            Vector3 bmin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue), bmax = -bmin;
            for (int i = 0; i < n; i++)
            {
                if (Mathf.Abs(pts[i].z) > 0.02f * probe) return false;
                var wp = m.MultiplyPoint3x4(pts[i]);
                bmin = Vector3.Min(bmin, wp); bmax = Vector3.Max(bmax, wp);
            }

            var w = new WheelLine { Width = width * k };
            w.SortBase = StackSortBase(mat.renderQueue, GpuResources.V3((bmin + bmax) * 0.5f));
            if (glass)
            {
                var block = lr.PropertyBlock;
                if (block == null || !block.Sheet.TryGetVector(UiShaderMap.Id(UiShaderMap.GlassArcProperty), out var arcV)) return false;
                Vector4 arc = arcV;
                // _GlassArc: centre angle and half aperture (radians, CCW from local +x), radius, half thickness
                w.Kind = WheelKind.GlassArc;
                w.A = o;
                w.Radius = arc.z * k;
                w.Width = arc.w * 2f * k;
                float mid = ScreenAngle(ex, ey, arc.x), half = arc.y * Mathf.Rad2Deg;
                w.Start = mid - half; w.End = mid + half;
                w.BendWidth = arc.w * k;
                w.Color = Col(c0);
            }
            else
            {
                var col = c0 * mat.GetColor(OverlayColorId);
                w.Color = Col(col);
                if (n == 2 || AllSame(pts))
                {
                    // a segment with round caps (a cursor dot: two points a hair apart)
                    if (lr.numCapVertices == 0) return false;
                    w.Kind = WheelKind.Line;
                    if (!ToScreen(m.MultiplyPoint3x4(pts[0]), out w.A) || !ToScreen(m.MultiplyPoint3x4(pts[n - 1]), out w.B)) return false;
                }
                else
                {
                    // points on a circle round the local origin, one way round
                    float r = new Vector2(pts[0].x, pts[0].y).magnitude;
                    if (r < 1e-5f) return false;
                    float sweep = 0, prev = Mathf.Atan2(pts[0].y, pts[0].x), a0 = prev;
                    for (int i = 0; i < n; i++)
                    {
                        float ri = new Vector2(pts[i].x, pts[i].y).magnitude;
                        if (Mathf.Abs(ri - r) > 0.005f * r) return false;
                        if (i == 0) continue;
                        float a = Mathf.Atan2(pts[i].y, pts[i].x), d = Mathf.DeltaAngle(prev * Mathf.Rad2Deg, a * Mathf.Rad2Deg) * Mathf.Deg2Rad;
                        if (sweep != 0 && MathF.Sign(d) != MathF.Sign(sweep) && MathF.Abs(d) > 1e-5f) return false;
                        sweep += d; prev = a;
                    }
                    if (MathF.Abs(sweep) > 2f * MathF.PI - 1e-3f) return false;   // a closed ring: the mesh
                    w.Kind = lr.numCapVertices > 0 ? WheelKind.Arc : WheelKind.Sector;
                    w.A = o;
                    w.Radius = r * k;
                    float mid = ScreenAngle(ex, ey, a0 + sweep * 0.5f), half = MathF.Abs(sweep) * 0.5f * Mathf.Rad2Deg;
                    w.Start = mid - half; w.End = mid + half;
                }
            }
            wheelLines.Add(w);
            if ((kuiSeen & (32 << (int)w.Kind)) == 0) Seen(32 << (int)w.Kind, $"radial-wheel line '{lr.name}' as a Kettle.UI {(w.Kind == WheelKind.GlassArc ? "glass arc" : w.Kind == WheelKind.Arc ? "arc stroke" : w.Kind == WheelKind.Sector ? "ring sector" : "round-capped line")}");
            return true;
        }

        static bool AllSame(ReadOnlySpan<Vector3> pts)
        {
            for (int i = 1; i < pts.Length; i++) if ((pts[i] - pts[0]).sqrMagnitude > 1e-8f) return false;
            return true;
        }

        static UiColor Col(Color c) => UiColor.Rgba(Mathf.Clamp01(c.r), Mathf.Clamp01(c.g), Mathf.Clamp01(c.b), Mathf.Clamp01(c.a));

        /// <summary>The screen direction of local angle a (radians, CCW from +x) as Kettle.UI's angle: degrees from up, clockwise.</summary>
        static float ScreenAngle(N.Vector2 ex, N.Vector2 ey, float a)
        {
            var d = ex * MathF.Cos(a) + ey * MathF.Sin(a);
            return MathF.Atan2(d.X, -d.Y) * (180f / MathF.PI);
        }

        bool ToScreen(Vector3 world, out N.Vector2 p)
        {
            var v = wheelView;
            var c = N.Vector4.Transform(new N.Vector4(world.x, world.y, world.z, 1f), v.View * v.Projection);
            p = default;
            if (c.W <= 1e-6f) return false;
            p = new N.Vector2((c.X / c.W * 0.5f + 0.5f) * wheelW, (0.5f - c.Y / c.W * 0.5f) * wheelH);
            return true;
        }

        long StackSortBase(int queue, N.Vector3 centre)
        {
            var v = wheelView;
            float dist = N.Vector3.Dot(centre - v.Position, v.Forward);
            int far = (int)Math.Clamp(100000f - dist * 10f, 0, 0xFFFFFF);   // back to front
            return ((long)queue << 40) | ((long)far << 16);
        }

        /// <summary>The overlay camera's draws with native wheel lines among them: sorted together (as SortStack does),
        /// then drawn in runs, scene-renderer items through RenderOverlay and wheel lines through Kettle.UI.</summary>
        void RenderStackMixed(ViewSetup v, N.Matrix4x4 viewProj, GpuTexture target)
        {
            var draws = Renderer.Draws;
            int nd = draws.Count, nw = wheelLines.Count, n = nd + nw;
            if (stackSortKeys.Length < n) { stackSortKeys = new long[n * 2]; stackSorted = new DrawItem[n * 2]; }
            if (stackOrder.Length < n) { stackOrder = new int[n * 2]; wheelEnds = new int[n * 2]; }
            for (int i = 0; i < nd; i++)
            {
                var d = draws[i];
                stackSortKeys[i] = StackSortBase(d.Material?.RenderQueue ?? 3000, (d.BoundsMin + d.BoundsMax) * 0.5f) | (uint)i & 0xFFFF;
                stackOrder[i] = i;
            }
            for (int j = 0; j < nw; j++) { stackSortKeys[nd + j] = wheelLines[j].SortBase | (uint)(nd + j) & 0xFFFF; stackOrder[nd + j] = nd + j; }
            Array.Sort(stackSortKeys, stackOrder, 0, n);

            // the wheel shapes in sorted order, then the runs
            wheelCanvas.Begin(wheelW, wheelH, 1f);
            wheelCanvas.Time = UnityEngine.Time.unscaledTime;
            var look = Shader.GetGlobalVector(UiShaderMap.Id(UiShaderMap.GlassLookGlobal));
            var shape = Shader.GetGlobalVector(UiShaderMap.Id(UiShaderMap.GlassShapeGlobal));
            bool ready = Shader.GetGlobalFloat(UiShaderMap.Id(UiShaderMap.GlassReadyGlobal)) > 0.5f;
            for (int s = 0; s < n; s++)
            {
                if (stackOrder[s] >= nd) EmitWheel(wheelLines[stackOrder[s] - nd], look, shape, ready);
                wheelEnds[s] = wheelCanvas.ShapeCount;
            }
            if (!EnsureKui()) { wheelRun.Clear(); for (int i = 0; i < nd; i++) wheelRun.Add(draws[i]); Renderer.RenderOverlay(wheelRun, viewProj, target); return; }
            var cmd = gpu.Cmd;
            kui.Upload(cmd, wheelCanvas);
            var tex = target ?? gpu.Backbuffer;
            int shapeAt = 0;
            for (int s = 0; s < n;)
            {
                bool native = stackOrder[s] >= nd;
                int e = s;
                while (e < n && (stackOrder[e] >= nd) == native) e++;
                if (native)
                {
                    int from = shapeAt;
                    shapeAt = wheelEnds[e - 1];
                    kui.RenderRange(cmd, tex, wheelCanvas, from, shapeAt);
                }
                else
                {
                    wheelRun.Clear();
                    for (int i = s; i < e; i++) wheelRun.Add(draws[stackOrder[i]]);
                    Renderer.RenderOverlay(wheelRun, viewProj, target);
                }
                s = e;
            }
        }

        void EmitWheel(in WheelLine w, Vector4 look, Vector4 shape, bool ready)
        {
            var paint = (UiPaint)w.Color;
            switch (w.Kind)
            {
                case WheelKind.Arc: wheelCanvas.ArcStroke(w.A.X, w.A.Y, w.Radius, w.Start, w.End, w.Width, paint); break;
                case WheelKind.Sector: wheelCanvas.Arc(w.A.X, w.A.Y, w.Radius - w.Width * 0.5f, w.Radius + w.Width * 0.5f, w.Start, w.End, paint); break;
                case WheelKind.Line: wheelCanvas.Line(w.A.X, w.A.Y, w.B.X, w.B.Y, w.Width, paint, UiCap.Round); break;
                case WheelKind.GlassArc:
                    if (!ready) { wheelCanvas.ArcStroke(w.A.X, w.A.Y, w.Radius, w.Start, w.End, w.Width, paint); break; }
                    var g = new UiGlass { Saturation = look.x, Brightness = look.y, Grain = look.z, Refraction = shape.z * wheelH, Tint = w.Color, Opacity = Mathf.Max(1e-3f, look.w) };
                    wheelCanvas.GlassArcStroke(w.A.X, w.A.Y, w.Radius, w.Start, w.End, w.Width, g, w.BendWidth);
                    break;
            }
        }
    }
}
