using System;
using System.Collections.Generic;
using Kettle.Render;
using Kettle.UI;
using UnityEngine;
using N = System.Numerics;
using Material = UnityEngine.Material;

namespace Kettle.Compat
{
    // Screen-space uGUI/TMP drawn through Kettle.UI (docs/UI.md: "the same shapes, text and glass underneath"). Each
    // overlay canvas draw (UIWorld) becomes Kettle.UI instances in order:
    //  - graphics' meshes (Image simple/sliced/filled/tiled, RawImage, TMP sprites) as textured triangles, a quad that
    //    is a parallelogram as one instance; TextMeshPro glyph quads the same, evaluated with the font material's
    //    face / outline / underlay from TMP's own SDF atlas (Kettle.UI's TmpSdf mode);
    //  - RectMask2D as Kettle.UI's anti-aliased rectangle clip (softness as a faded edge);
    //  - a uGUI Mask whose graphic is a rectangle or a circle (UIMaskShapes) as a rectangle / circle clip, so the map's
    //    round edge is anti-aliased for everything inside it, text included;
    //  - Bards/UI Map Circle (the map's per-pixel circle) as a soft circular clip from its global;
    //  - Bards/UI Glass (GlassPanel) as Kettle.UI glass, from UiStyle.frost's globals; the backdrop is what is drawn so
    //    far (world, then the UI under the pane), so GlassUnderlay's colour is already in it.
    // Anything else (another material, a mask of another shape and everything inside it) goes through the legacy path
    // (UiOverlay.cs) at its place in the order. KETTLE_UI=legacy or --ui legacy draws everything the legacy way.
    public sealed unsafe partial class RenderBridge
    {
        /// <summary>Draw uGUI/TMP with Bards' own UI materials through the scene renderer (the path before Kettle.UI):
        /// <c>--ui legacy</c> or <c>KETTLE_UI=legacy</c>.</summary>
        public bool UiLegacy = string.Equals(Environment.GetEnvironmentVariable("KETTLE_UI"), "legacy", StringComparison.OrdinalIgnoreCase);

        UiRenderer kui;
        readonly UiCanvas kuiCanvas = new UiCanvas();
        struct UiSegment { public bool Native; public int From, To; }   // native: canvas shapes; legacy: uiItems
        readonly List<UiSegment> kuiSegments = new List<UiSegment>(16);
        readonly List<DrawItem> kuiRun = new List<DrawItem>(64);
        readonly Dictionary<Material, int> kuiStyles = new Dictionary<Material, int>();
        readonly Dictionary<Material, MatKind> kuiMatKinds = new Dictionary<Material, MatKind>();
        readonly Dictionary<Material, (int version, UiSdfStyle style)> kuiStyleCache = new Dictionary<Material, (int, UiSdfStyle)>();
        bool[] kuiMaskLegacy = new bool[16];
        bool segNative = true;
        int segFrom;
        readonly HashSet<string> kuiLegacyLogged = new HashSet<string>();
        int kuiSeen;   // bits: 1 glass, 2 rect mask, 4 circle mask, 8 map circle, 16 stencil fallback

        void Seen(int bit, string what)
        {
            if ((kuiSeen & bit) != 0) return;
            kuiSeen |= bit;
            Log.Info("UI: first " + what);
        }

        enum MatKind : byte { Legacy, Texture, TmpSdf, MapCircle, Glass }

        static readonly int MapCircleId = Shader.PropertyToID("_BardsMapCircle");
        static readonly int GlassReadyId = Shader.PropertyToID("_BardsGlassReady");
        static readonly int GlassLookId = Shader.PropertyToID("_BardsGlassLook");
        static readonly int GlassShapeId = Shader.PropertyToID("_BardsGlassShape");

        void RenderUIKettle()
        {
            var overlay = UIWorld.Overlay;
            if (!EnsureKui() || !EnsureUiDefault()) return;
            int w = gpu.Width, h = gpu.Height;
            kuiCanvas.Begin(w, h, 1f);
            kuiCanvas.Time = UnityEngine.Time.unscaledTime;
            kuiSegments.Clear(); uiItems.Clear(); kuiStyles.Clear();
            segNative = true; segFrom = 0;
            for (int c = 0; c < overlay.Count; c++) EmitCanvas(overlay[c], w, h);
            CloseSegment();

            var cmd = gpu.Cmd;
            kui.Upload(cmd, kuiCanvas);
            Matrix4x4 legacyProj = default; bool projSet = false;
            for (int s = 0; s < kuiSegments.Count; s++)
            {
                var seg = kuiSegments[s];
                if (seg.Native) { kui.RenderRange(cmd, gpu.Backbuffer, kuiCanvas, seg.From, seg.To); continue; }
                kuiRun.Clear();
                for (int i = seg.From; i < seg.To; i++) kuiRun.Add(uiItems[i]);
                if (!projSet) { legacyProj = Matrix4x4.Ortho(0, w, 0, h, -1000, 1000); projSet = true; }
                Renderer.RenderOverlay(kuiRun, GpuResources.M(legacyProj));
            }
        }

        /// <summary>The Kettle.UI renderer for uGUI and the wheels (false = unavailable: the legacy path from now on).</summary>
        bool EnsureKui()
        {
            if (kui != null) return true;
            if (UiLegacy) return false;
            try { kui = new UiRenderer(gpu, Renderer.Uploads, null); }
            catch (Exception e) { Log.Exception(e, "UI: Kettle.UI renderer (falling back to the legacy path)"); UiLegacy = true; return false; }
            Log.Info("UI: uGUI/TMP and the radial wheels draw through Kettle.UI (--ui legacy for the old path)");
            return true;
        }

        void Segment(bool native)
        {
            if (native == segNative) return;
            CloseSegment();
            segNative = native;
            segFrom = native ? kuiCanvas.ShapeCount : uiItems.Count;
        }

        void CloseSegment()
        {
            int to = segNative ? kuiCanvas.ShapeCount : uiItems.Count;
            if (to > segFrom) kuiSegments.Add(new UiSegment { Native = segNative, From = segFrom, To = to });
            segFrom = to;
        }

        // ------------------------------------------------------------------ one canvas

        void EmitCanvas(UICanvasDraw d, int w, int h)
        {
            if (d.indexCount == 0 || d.batches.Count == 0) return;
            var m = d.localToWorld;
            MarkLegacyMasks(d);
            GpuMesh gm = null;
            for (int bi = 0; bi < d.batches.Count; bi++)
            {
                var b = d.batches[bi];
                if (b.indexCount == 0) continue;
                var kind = BatchKind(d, b);
                if (kind == MatKind.Legacy)
                {
                    if (b.mask >= 0 && (kuiSeen & 16) == 0) Seen(16, $"mask of another shape on '{d.canvas?.name}': its subtree keeps the stencil path");
                    Segment(false);
                    gm ??= UiMesh(d);
                    AddBatchItem(d, bi, gm, m, GpuResources.M(m), default, default, uiItems, w, h, true);
                    continue;
                }
                if (b.maskOp == 2 || (b.maskOp == 1 && !b.colorWrite)) continue;   // a mask's stencil work: a clip here
                Segment(true);
                int pushed = PushMaskClips(d, b.maskOp == 1 ? d.masks[b.mask].parent : b.mask, m, h);
                if (b.clip)
                {
                    var r = ScreenRect(m, b.clipRect, h);
                    float s = Scale(m);
                    kuiCanvas.PushClip(r, default, new UiEdges(b.clipSoftness.x * s, b.clipSoftness.y * s, b.clipSoftness.x * s, b.clipSoftness.y * s));
                    pushed++;
                }
                if (kind == MatKind.MapCircle)
                {
                    var c = Shader.GetGlobalVector(MapCircleId);
                    if (c.z > 0)
                    {
                        Seen(8, "map circle as a soft circular clip");
                        var p = m.MultiplyPoint3x4(new Vector3(c.x, c.y, 0));
                        float s = Scale(m);
                        kuiCanvas.PushClipCircleSoft(p.x, h - p.y, c.z * s, Mathf.Max(1e-3f, c.w) * s);
                        pushed++;
                    }
                }
                if (kind == MatKind.Glass) EmitGlass(d, b, m, h);
                else EmitMesh(d, b, kind, m, h);
                while (pushed-- > 0) kuiCanvas.PopClip();
            }
        }

        static float Scale(in Matrix4x4 m) => Mathf.Sqrt(m.m00 * m.m00 + m.m10 * m.m10);

        static UiRect ScreenRect(in Matrix4x4 m, Rect r, int h)
        {
            var p0 = m.MultiplyPoint3x4(new Vector3(r.xMin, r.yMin, 0));
            var p1 = m.MultiplyPoint3x4(new Vector3(r.xMax, r.yMax, 0));
            float x0 = Mathf.Min(p0.x, p1.x), x1 = Mathf.Max(p0.x, p1.x), y0 = Mathf.Min(p0.y, p1.y), y1 = Mathf.Max(p0.y, p1.y);
            return new UiRect(x0, h - y1, x1 - x0, y1 - y0);
        }

        /// <summary>Clips for the mask chain ending at <paramref name="mask"/>, outermost first; returns how many were pushed.</summary>
        int PushMaskClips(UICanvasDraw d, int mask, in Matrix4x4 m, int h)
        {
            if (mask < 0) return 0;
            var mk = d.masks[mask];
            int n = PushMaskClips(d, mk.parent, m, h);
            var r = ScreenRect(m, mk.rect, h);
            if (mk.shape == UIMaskShape.Circle) { Seen(4, "circular Mask as a circle clip"); kuiCanvas.PushClipCircle(r.CenterX, r.CenterY, Mathf.Min(r.W, r.H) * 0.5f); }
            else { Seen(2, "rectangular Mask as a rect clip"); kuiCanvas.PushClip(r); }
            return n + 1;
        }

        /// <summary>A mask of unknown shape keeps the stencil path, and with it every mask in the same outermost mask
        /// (they share the stencil buffer of one legacy pass).</summary>
        void MarkLegacyMasks(UICanvasDraw d)
        {
            int n = d.masks.Count;
            if (kuiMaskLegacy.Length < n) kuiMaskLegacy = new bool[Math.Max(n, kuiMaskLegacy.Length * 2)];
            for (int i = 0; i < n; i++) kuiMaskLegacy[i] = false;
            for (int i = 0; i < n; i++)
                if (d.masks[i].shape == UIMaskShape.Unknown) kuiMaskLegacy[RootMask(d, i)] = true;
        }

        static int RootMask(UICanvasDraw d, int i)
        {
            for (int guard = 0; guard < 64 && d.masks[i].parent >= 0; guard++) i = d.masks[i].parent;
            return i;
        }

        MatKind BatchKind(UICanvasDraw d, UIBatch b)
        {
            if (b.mask >= 0 && b.mask < d.masks.Count && kuiMaskLegacy[RootMask(d, b.mask)]) return MatKind.Legacy;
            if (b.stencil.compare != UIStencilCompare.Disabled && (b.mask < 0 || b.mask >= d.masks.Count)) return MatKind.Legacy;
            var mat = b.material;
            if (b.isText && mat == null) { var font = TMPro.TMP_Settings.defaultFontAsset; mat = font != null ? font.material : null; }
            if (mat == null) return b.isText ? MatKind.Legacy : MatKind.Texture;
            if (kuiMatKinds.TryGetValue(mat, out var k)) return k;
            string name = mat.shader != null ? mat.shader.name : "";
            if (b.isText && name.StartsWith("TextMeshPro/", StringComparison.Ordinal) && name.Contains("Distance Field") && !name.Contains("Surface") && !name.Contains("SSD")) k = MatKind.TmpSdf;
            else if (name == "TextMeshPro/Sprite" || name == "UI/Default") k = MatKind.Texture;
            else if (name == "Bards/UI Map Circle") k = MatKind.MapCircle;
            else if (name == "Bards/UI Glass") k = MatKind.Glass;
            else k = MatKind.Legacy;
            if (k == MatKind.TmpSdf && (mat.IsKeywordEnabled("UNDERLAY_INNER") || mat.IsKeywordEnabled("BEVEL_ON") || mat.IsKeywordEnabled("GLOW_ON"))) k = MatKind.Legacy;
            if (k == MatKind.Legacy && kuiLegacyLogged.Add(name)) Log.Info($"UI: '{mat.name}' ({name}) has no Kettle.UI equivalent: drawn the legacy way");
            kuiMatKinds[mat] = k;
            return k;
        }

        // ------------------------------------------------------------------ meshes and text

        void EmitMesh(UICanvasDraw d, UIBatch b, MatKind kind, in Matrix4x4 m, int h)
        {
            GpuTexture tex = null;
            var smp = UiSampler.LinearClamp;
            if (b.texture != null)
            {
                var tr = Res.Texture(b.texture);
                if (tr == null || tr.Texture == null) return;
                tex = tr.Texture;
                smp = SamplerOf(tr.Sampler);
            }
            var mode = UiMeshMode.Texture;
            int style = 0;
            if (kind == MatKind.TmpSdf)
            {
                mode = UiMeshMode.TmpSdf;
                var mat = b.material;
                if (mat == null) { var font = TMPro.TMP_Settings.defaultFontAsset; mat = font != null ? font.material : null; }
                if (mat == null) return;
                if (!kuiStyles.TryGetValue(mat, out style))
                {
                    if (!kuiStyleCache.TryGetValue(mat, out var cached) || cached.version != mat.version)
                    {
                        cached = (mat.version, SdfStyle(mat));
                        kuiStyleCache[mat] = cached;
                        var cs = cached.style;
                        Log.Info($"UI: TMP look '{mat.name}': G {cs.GradientScale} weight {cs.WeightNormal:0.###}/{cs.WeightBold:0.###} outline {((cs.Flags & 1) != 0 ? cs.OutlineWidth.ToString("0.###") : "off")} underlay {((cs.Flags & 2) != 0 ? $"dilate {cs.UnderlayDilate:0.###} soft {cs.UnderlaySoftness:0.###} offset {cs.UnderlayOffset}" : "off")}");
                    }
                    style = kuiCanvas.AddSdfStyle(cached.style); kuiStyles[mat] = style;
                }
                smp = UiSampler.LinearClamp;
            }
            var verts = d.vertices; var idx = d.indices;
            int k = b.indexStart, end = b.indexStart + b.indexCount;
            while (k + 2 < end)
            {
                int i0 = idx[k], i1 = idx[k + 1], i2 = idx[k + 2];
                var v0 = V(verts[i0], m, h); var v1 = V(verts[i1], m, h); var v2 = V(verts[i2], m, h);
                bool bold = kind == MatKind.TmpSdf && verts[i0].uv0.w < 0;
                // uGUI's quad: (a b c) (c d a)
                if (k + 5 < end && idx[k + 3] == i2 && idx[k + 5] == i0)
                {
                    var v3 = V(verts[idx[k + 4]], m, h);
                    if (Parallelogram(v0, v1, v2, v3)) kuiCanvas.MeshParallelogram(tex, v1, v0, v2, mode, style, bold, smp);
                    else { kuiCanvas.MeshTriangle(tex, v0, v1, v2, mode, style, bold, smp); kuiCanvas.MeshTriangle(tex, v2, v3, v0, mode, style, bold, smp); }
                    k += 6;
                }
                else { kuiCanvas.MeshTriangle(tex, v0, v1, v2, mode, style, bold, smp); k += 3; }
            }
        }

        static UiVertex V(in UIDrawVertex v, in Matrix4x4 m, int h)
        {
            var p = m.MultiplyPoint3x4(v.position);
            var c = v.color;
            return new UiVertex(new N.Vector2(p.x, h - p.y), new N.Vector2(v.uv0.x, v.uv0.y), new UiColor(c.r, c.g, c.b, c.a));
        }

        /// <summary>The quad a b c d (in order round it) is a parallelogram in position, uv and colour: a + c = b + d.</summary>
        static bool Parallelogram(in UiVertex a, in UiVertex b, in UiVertex c, in UiVertex d)
        {
            var dp = a.Position + c.Position - b.Position - d.Position;
            if (MathF.Abs(dp.X) > 0.02f || MathF.Abs(dp.Y) > 0.02f) return false;
            var du = a.Uv + c.Uv - b.Uv - d.Uv;
            if (MathF.Abs(du.X) > 1e-5f || MathF.Abs(du.Y) > 1e-5f) return false;
            return Near(a.Color.R + c.Color.R, b.Color.R + d.Color.R) && Near(a.Color.G + c.Color.G, b.Color.G + d.Color.G)
                && Near(a.Color.Bl + c.Color.Bl, b.Color.Bl + d.Color.Bl) && Near(a.Color.A + c.Color.A, b.Color.A + d.Color.A);
        }
        static bool Near(int x, int y) => Math.Abs(x - y) <= 1;

        static UiSampler SamplerOf(in SamplerKey k)
        {
            int wrap = k.WrapU == Kettle.Render.WrapMode.Repeat ? 1 : k.WrapU == Kettle.Render.WrapMode.Mirror ? 2 : 0;
            return (UiSampler)((k.Filter == Kettle.Render.FilterMode.Point ? 3 : 0) + wrap);
        }

        /// <summary>A TextMeshPro font material's look in Kettle.UI's terms (TMP's documented properties; the scale
        /// ratios TMP stored in the material keep the effects inside the atlas padding, as in TMP).</summary>
        static UiSdfStyle SdfStyle(Material mat)
        {
            bool mobile = mat.shader != null && mat.shader.name.Contains("Mobile");
            float ra = F(mat, "_ScaleRatioA", 1f), rc = F(mat, "_ScaleRatioC", 1f), dilate = F(mat, "_FaceDilate", 0f);
            var st = new UiSdfStyle
            {
                Face = C(mat, "_FaceColor", Color.white),
                Outline = C(mat, "_OutlineColor", Color.black),
                Underlay = C(mat, "_UnderlayColor", new Color(0, 0, 0, 0.5f)),
                GradientScale = F(mat, "_GradientScale", 5f),
                Sharpness = F(mat, "_Sharpness", 0f),
                WeightNormal = (F(mat, "_WeightNormal", 0f) / 4f + dilate) * ra * 0.5f,
                WeightBold = (F(mat, "_WeightBold", 0.75f) / 4f + dilate) * ra * 0.5f,
                OutlineWidth = F(mat, "_OutlineWidth", 0f) * ra,
                OutlineSoftness = F(mat, "_OutlineSoftness", 0f) * ra,
                UnderlayDilate = F(mat, "_UnderlayDilate", 0f) * rc,
                UnderlaySoftness = F(mat, "_UnderlaySoftness", 0f) * rc,
            };
            float g = st.GradientScale;
            st.UnderlayOffset = new N.Vector2(F(mat, "_UnderlayOffsetX", 0f) * rc * g, F(mat, "_UnderlayOffsetY", 0f) * rc * g);
            // the full shader always draws its outline (width 0 = none); Mobile only with OUTLINE_ON
            if (!mobile || mat.IsKeywordEnabled("OUTLINE_ON")) st.Flags |= UiSdfStyle.OutlineOn;
            if (mat.IsKeywordEnabled("UNDERLAY_ON")) st.Flags |= UiSdfStyle.UnderlayOn;
            return st;
        }

        static float F(Material m, string name, float fallback) => m.HasProperty(name) ? m.GetFloat(name) : fallback;
        static UiColor C(Material m, string name, Color fallback)
        {
            var c = m.HasProperty(name) ? m.GetColor(name) : fallback;
            return UiColor.Rgba(c.r, c.g, c.b, c.a);
        }

        // ------------------------------------------------------------------ glass (Bards' GlassPanel)

        void EmitGlass(UICanvasDraw d, UIBatch b, in Matrix4x4 m, int h)
        {
            var look = Shader.GetGlobalVector(GlassLookId);    // saturation, brightness, grain, opacity
            var shape = Shader.GetGlobalVector(GlassShapeId);  // corner radius, rim width, refraction (screen heights), refraction width
            bool ready = Shader.GetGlobalFloat(GlassReadyId) > 0.5f;
            Seen(1, "GlassPanel as Kettle.UI glass");
            float s = Scale(m);
            var verts = d.vertices; var idx = d.indices;
            int end = b.indexStart + b.indexCount;
            // one pane per quad: its screen box, and GlassPanel's uv1 = (width, height, own alpha, corner)
            for (int k = b.indexStart; k + 5 < end; k += 6)
            {
                ref var v = ref verts[idx[k]];
                float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
                for (int j = 0; j < 6; j++)
                {
                    var p = m.MultiplyPoint3x4(verts[idx[k + j]].position);
                    x0 = Mathf.Min(x0, p.x); x1 = Mathf.Max(x1, p.x); y0 = Mathf.Min(y0, h - p.y); y1 = Mathf.Max(y1, h - p.y);
                }
                var r = new UiRect(x0, y0, x1 - x0, y1 - y0);
                float own = v.uv1.z, a = v.color.a / 255f;
                float tintA = own > 0.004f ? own : a, fade = own > 0.004f ? Mathf.Clamp01(a / own) : 1f;
                float corner = (v.uv1.w > 0 ? v.uv1.w : shape.x) * s;
                var tint = new UiColor(v.color.r, v.color.g, v.color.b, (byte)Mathf.Clamp(Mathf.RoundToInt(tintA * 255f), 0, 255));
                if (!ready) { kuiCanvas.RoundRect(r, corner, tint.MulAlpha(fade)); continue; }
                var g = new UiGlass { Saturation = look.x, Brightness = look.y, Grain = look.z, Refraction = shape.z * h, Tint = tint, Opacity = Mathf.Max(1e-3f, look.w * fade) };
                kuiCanvas.Glass(r, corner, g, 0, default, Mathf.Max(0.1f, shape.w) * s);
            }
        }
    }
}
