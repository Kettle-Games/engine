using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Kettle.Render;

namespace Kettle.UI
{
    /// <summary>One shape instance as the shader reads it (96 bytes, a StructuredBuffer element).</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct ShapeData
    {
        public Vector4 Rect;      // quad to rasterise, canvas px (x0, y0, x1, y1)
        public Vector4 A, B, C;   // per kind (see Ui.hlsl)
        public uint Col0, Col1, ColB, Kind;
        public float Border; public uint Clip; public float Soft; public uint Extra;
        public const int Size = 96;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ClipData
    {
        public Vector4 Rect;      // centre x, y, half w, h
        public Vector4 Radii;     // tl, tr, br, bl
        public Vector4 Feather;   // l, t, r, b fade widths (0 = a crisp anti-aliased edge)
        public uint Parent; uint p0, p1, p2;
        public const int Size = 64;
        public const uint None = 0xFFFFFFFF;
    }

    internal static class ShapeKind
    {
        public const uint RoundRect = 0, Arc = 1, Line = 2, Shadow = 3, Glyph = 4, Image = 5, Glass = 6;
        public const uint GradientShift = 8;
        public const uint DecodeSrgb = 1 << 10;   // image: texture holds sRGB values in a UNORM format
        public const uint GlyphSdf = 1 << 11;     // glyph: the atlas cell is a distance field (else coverage)
        public const uint Premultiplied = 1 << 12; // image: premultiplied alpha (a canvas rendered to a texture)
    }

    /// <summary>A frame's worth of UI drawing: shapes, text, images, glass and shape clips, recorded as instances and
    /// drawn by <see cref="UiRenderer"/> in as few draws as possible (one per change of image texture; glass splits
    /// the frame once to capture the backdrop). Coordinates are canvas pixels, origin top-left, y down. Angles are
    /// degrees, 0 = up (12 o'clock), clockwise. Colours are sRGB. Reuse one canvas every frame: arrays grow, never shrink.</summary>
    public sealed class UiCanvas
    {
        internal ShapeData[] Shapes = new ShapeData[1024];
        internal GpuTexture[] Textures = new GpuTexture[1024];   // image texture per shape (null = none)
        internal int Count;
        internal ClipData[] Clips = new ClipData[64];
        internal int ClipCount;
        internal int FirstGlass = -1;

        public float Width { get; private set; }
        public float Height { get; private set; }
        /// <summary>Text engine used by <see cref="Text(string, float, float, UiTextStyle, float)"/>; optional.</summary>
        public UiTextEngine TextEngine;
        /// <summary>Frame time, for glass grain animation.</summary>
        public float Time;

        // clip stack: index into Clips, and the clip's bounds (culling)
        readonly uint[] clipStack = new uint[32];
        readonly UiRect[] clipBounds = new UiRect[32];
        int clipDepth;
        uint currentClip = ClipData.None;
        UiRect currentBounds;

        // transform stack: p' = p * scale + offset
        struct Xf { public float S, X, Y, Opacity; }
        readonly Xf[] xfStack = new Xf[32];
        int xfDepth;
        Xf xf = new Xf { S = 1, Opacity = 1 };

        public int ShapeCount => Count;

        /// <summary>Starts recording. Coordinates are in units of 1/scale target pixels: with scale 2 a 960x540 canvas
        /// fills a 1920x1080 target and text is rasterised at the physical size (UI scale, high-DPI).</summary>
        public void Begin(float width, float height, float scale = 1f)
        {
            if (scale <= 0) scale = 1;
            BaseScale = scale;
            Width = width * scale; Height = height * scale;
            Count = 0; ClipCount = 0; FirstGlass = -1;
            clipDepth = 0; currentClip = ClipData.None;
            currentBounds = new UiRect(-1e6f, -1e6f, 2e6f, 2e6f);
            xfDepth = 0; xf = new Xf { S = scale, Opacity = 1 };
        }

        /// <summary>Target pixels per canvas unit (see <see cref="Begin"/>).</summary>
        public float BaseScale { get; private set; } = 1f;

        // ------------------------------------------------------------------ transform / opacity

        /// <summary>Scales by s about (ox, oy) then translates by (dx, dy); nests.</summary>
        public void PushTransform(float s, float ox, float oy, float dx = 0, float dy = 0)
        {
            xfStack[xfDepth++] = xf;
            // new(p) = old((p - o) * s + o + d)
            float nx = (-ox * s + ox + dx), ny = (-oy * s + oy + dy);
            xf = new Xf { S = xf.S * s, X = xf.X + nx * xf.S, Y = xf.Y + ny * xf.S, Opacity = xf.Opacity };
        }
        public void PushOpacity(float a)
        {
            xfStack[xfDepth++] = xf;
            xf.Opacity *= Math.Clamp(a, 0f, 1f);
        }
        public void PopTransform() { if (xfDepth > 0) xf = xfStack[--xfDepth]; }
        public void PopOpacity() => PopTransform();
        public float Opacity => xf.Opacity;

        float TX(float x) => x * xf.S + xf.X;
        float TY(float y) => y * xf.S + xf.Y;
        uint Col(UiColor c) => xf.Opacity >= 1f ? c.Packed : c.MulAlpha(xf.Opacity).Packed;

        // ------------------------------------------------------------------ clips

        /// <summary>Clips everything drawn until <see cref="PopClip"/> to a (rounded) rectangle, anti-aliased, with
        /// optional faded edges (feather widths per side). Clips nest (intersect).</summary>
        public void PushClip(UiRect r, UiCorners radii = default, UiEdges feather = default)
        {
            if (ClipCount == Clips.Length) Array.Resize(ref Clips, Clips.Length * 2);
            float s = xf.S;
            float x = TX(r.X), y = TY(r.Y), w = r.W * s, h = r.H * s;
            ref var c = ref Clips[ClipCount];
            c.Rect = new Vector4(x + w * 0.5f, y + h * 0.5f, MathF.Max(0, w * 0.5f), MathF.Max(0, h * 0.5f));
            float maxR = MathF.Min(w, h) * 0.5f;
            c.Radii = new Vector4(MathF.Min(radii.TL * s, maxR), MathF.Min(radii.TR * s, maxR), MathF.Min(radii.BR * s, maxR), MathF.Min(radii.BL * s, maxR));
            c.Feather = new Vector4(feather.L * s, feather.T * s, feather.R * s, feather.B * s);
            c.Parent = currentClip;
            clipStack[clipDepth] = currentClip;
            clipBounds[clipDepth] = currentBounds;
            clipDepth++;
            currentClip = (uint)ClipCount++;
            currentBounds = UiRect.Intersect(currentBounds, new UiRect(x, y, w, h));
        }

        public void PushClipCircle(float cx, float cy, float r, float feather = 0) =>
            PushClip(new UiRect(cx - r, cy - r, 2 * r, 2 * r), r, feather);

        public void PopClip()
        {
            if (clipDepth == 0) return;
            clipDepth--;
            currentClip = clipStack[clipDepth];
            currentBounds = clipBounds[clipDepth];
        }

        // ------------------------------------------------------------------ emit

        ref ShapeData Add(float x0, float y0, float x1, float y1, uint kind, out bool culled, GpuTexture tex = null)
        {
            // cull against the clip bounds and trim the quad to them
            var b = currentBounds;
            float bx0 = b.X - 1, by0 = b.Y - 1, bx1 = b.Right + 1, by1 = b.Bottom + 1;
            if (x1 <= bx0 || y1 <= by0 || x0 >= bx1 || y0 >= by1 || x1 <= x0 || y1 <= y0) { culled = true; return ref Scratch; }
            culled = false;
            if (Count == Shapes.Length) { Array.Resize(ref Shapes, Count * 2); Array.Resize(ref Textures, Count * 2); }
            Textures[Count] = tex;
            ref var s = ref Shapes[Count++];
            s = default;
            s.Rect = new Vector4(MathF.Max(x0, bx0), MathF.Max(y0, by0), MathF.Min(x1, bx1), MathF.Min(y1, by1));
            s.Kind = kind;
            s.Clip = currentClip;
            return ref s;
        }
        static ShapeData scratch;
        static ref ShapeData Scratch => ref scratch;

        void SetPaint(ref ShapeData s, in UiPaint p)
        {
            s.Col0 = Col(p.Color0);
            s.Col1 = Col(p.Gradient == UiGradient.None ? p.Color0 : p.Color1);
            s.Kind |= (uint)p.Gradient << (int)ShapeKind.GradientShift;
            if (p.Gradient == UiGradient.Linear) s.C = new Vector4(TX(p.From.X), TY(p.From.Y), TX(p.To.X), TY(p.To.Y));
            else if (p.Gradient == UiGradient.Radial) s.C = new Vector4(TX(p.From.X), TY(p.From.Y), p.To.X * xf.S, 0);
            else if (p.Gradient == UiGradient.Conic) s.C = new Vector4(TX(p.From.X), TY(p.From.Y), p.To.X * MathF.PI / 180f, 0);
        }

        /// <summary>A rounded rectangle (per-corner radii), filled, with an optional border drawn inside its edge.
        /// <paramref name="soft"/> widens the edge into a blur (glows).</summary>
        public void RoundRect(UiRect r, UiCorners radii, UiPaint fill, float border = 0, UiColor borderColor = default, float soft = 0)
        {
            if (!fill.IsVisible && (border <= 0 || !borderColor.IsVisible)) return;
            float s = xf.S, x = TX(r.X), y = TY(r.Y), w = r.W * s, h = r.H * s;
            float pad = 1 + soft * s;
            ref var d = ref Add(x - pad, y - pad, x + w + pad, y + h + pad, ShapeKind.RoundRect, out bool culled);
            if (culled) return;
            d.A = new Vector4(x + w * 0.5f, y + h * 0.5f, w * 0.5f, h * 0.5f);
            float m = MathF.Min(w, h) * 0.5f;
            d.B = new Vector4(MathF.Min(radii.TL * s, m), MathF.Min(radii.TR * s, m), MathF.Min(radii.BR * s, m), MathF.Min(radii.BL * s, m));
            SetPaint(ref d, fill);
            d.Border = border * s; d.ColB = Col(borderColor); d.Soft = soft * s;
        }

        public void Rect(UiRect r, UiPaint fill) => RoundRect(r, default, fill);

        public void Circle(float cx, float cy, float radius, UiPaint fill, float border = 0, UiColor borderColor = default, float soft = 0) =>
            RoundRect(new UiRect(cx - radius, cy - radius, radius * 2, radius * 2), radius, fill, border, borderColor, soft);

        /// <summary>A circle outline of the given thickness (inside the radius).</summary>
        public void Ring(float cx, float cy, float radius, float thickness, UiColor color, float soft = 0) =>
            RoundRect(new UiRect(cx - radius, cy - radius, radius * 2, radius * 2), radius, UiColor.Transparent, thickness, color, soft);

        /// <summary>An annular sector (a wheel wedge; innerRadius 0 = a pie slice). Angles in degrees, 0 = up, clockwise.
        /// <paramref name="gap"/> cuts a parallel gap of that width along both straight sides (so adjacent wedges keep an even
        /// gap); <paramref name="cornerRadius"/> rounds the corners.</summary>
        public void Arc(float cx, float cy, float innerRadius, float outerRadius, float startDeg, float endDeg, UiPaint fill,
            float gap = 0, float cornerRadius = 0, float border = 0, UiColor borderColor = default, float soft = 0)
        {
            float s = xf.S, x = TX(cx), y = TY(cy), ro = outerRadius * s, pad = 1 + soft * s;
            ref var d = ref Add(x - ro - pad, y - ro - pad, x + ro + pad, y + ro + pad, ShapeKind.Arc, out bool culled);
            if (culled) return;
            if (endDeg < startDeg) (startDeg, endDeg) = (endDeg, startDeg);
            d.A = new Vector4(x, y, MathF.Max(0, innerRadius * s), ro);
            d.B = new Vector4(startDeg * MathF.PI / 180f, endDeg * MathF.PI / 180f, gap * 0.5f * s, cornerRadius * s);
            SetPaint(ref d, fill);
            d.Border = border * s; d.ColB = Col(borderColor); d.Soft = soft * s;
        }

        /// <summary>A line segment of the given thickness with caps.</summary>
        public void Line(float x0, float y0, float x1, float y1, float thickness, UiPaint paint, UiCap cap = UiCap.Round, float soft = 0)
        {
            float s = xf.S;
            float ax = TX(x0), ay = TY(y0), bx = TX(x1), by = TY(y1), ht = thickness * 0.5f * s, pad = ht + 1 + soft * s;
            ref var d = ref Add(MathF.Min(ax, bx) - pad, MathF.Min(ay, by) - pad, MathF.Max(ax, bx) + pad, MathF.Max(ay, by) + pad, ShapeKind.Line, out bool culled);
            if (culled) return;
            d.A = new Vector4(ax, ay, bx, by);
            d.B = new Vector4(ht, (float)cap, 0, 0);
            SetPaint(ref d, paint);
            d.Soft = soft * s;
        }

        /// <summary>Segments through the points (round caps make round joins). Translucent lines double up where
        /// segments meet.</summary>
        public void Polyline(ReadOnlySpan<Vector2> points, float thickness, UiPaint paint, UiCap cap = UiCap.Round, bool closed = false)
        {
            int n = points.Length;
            for (int i = 0; i + 1 < n; i++) Line(points[i].X, points[i].Y, points[i + 1].X, points[i + 1].Y, thickness, paint, cap);
            if (closed && n > 2) Line(points[n - 1].X, points[n - 1].Y, points[0].X, points[0].Y, thickness, paint, cap);
        }

        /// <summary>A soft drop shadow of a rounded rectangle, closed form (a Gaussian blur of the shape, no blur pass).
        /// <paramref name="blur"/> is the Gaussian sigma in pixels; spread grows the shape first.</summary>
        public void Shadow(UiRect r, float radius, float blur, UiColor color, float offsetX = 0, float offsetY = 0, float spread = 0)
        {
            if (!color.IsVisible) return;
            float s = xf.S;
            float x = TX(r.X + offsetX - spread), y = TY(r.Y + offsetY - spread), w = (r.W + 2 * spread) * s, h = (r.H + 2 * spread) * s;
            float sigma = MathF.Max(0.5f, blur * s), pad = sigma * 3 + 1;
            ref var d = ref Add(x - pad, y - pad, x + w + pad, y + h + pad, ShapeKind.Shadow, out bool culled);
            if (culled) return;
            d.A = new Vector4(x + w * 0.5f, y + h * 0.5f, w * 0.5f, h * 0.5f);
            d.B = new Vector4(MathF.Min((radius + spread) * s, MathF.Min(w, h) * 0.5f), sigma, 0, 0);
            d.Col0 = Col(color);
        }

        /// <summary>A texture in a (rounded) rectangle. uv = (u0, v0, u1, v1), default the whole texture.
        /// <paramref name="premultiplied"/>: the texture's colour is premultiplied by alpha (true for a canvas rendered
        /// offscreen with <see cref="UiRenderer.Render"/>). RGBA8 UNORM textures are taken to hold sRGB values.</summary>
        public void Image(GpuTexture texture, UiRect r, UiColor tint, UiCorners radii = default, Vector4? uv = null, float border = 0, UiColor borderColor = default, bool premultiplied = false)
        {
            if (texture == null) return;
            float s = xf.S, x = TX(r.X), y = TY(r.Y), w = r.W * s, h = r.H * s;
            uint kind = ShapeKind.Image | (texture.Format == SDL.SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM ? ShapeKind.DecodeSrgb : 0)
                | (premultiplied ? ShapeKind.Premultiplied : 0);
            ref var d = ref Add(x - 1, y - 1, x + w + 1, y + h + 1, kind, out bool culled, texture);
            if (culled) return;
            d.A = new Vector4(x + w * 0.5f, y + h * 0.5f, w * 0.5f, h * 0.5f);
            float m = MathF.Min(w, h) * 0.5f;
            d.B = new Vector4(MathF.Min(radii.TL * s, m), MathF.Min(radii.TR * s, m), MathF.Min(radii.BR * s, m), MathF.Min(radii.BL * s, m));
            d.C = uv ?? new Vector4(0, 0, 1, 1);
            d.Col0 = Col(tint);
            d.Border = border * s; d.ColB = Col(borderColor);
        }

        /// <summary>A frosted-glass pane: the scene behind (everything drawn before the first glass shape this frame)
        /// blurred and adjusted, with an optional light border.</summary>
        public void Glass(UiRect r, UiCorners radii, in UiGlass g, float border = 0, UiColor borderColor = default)
        {
            float s = xf.S, x = TX(r.X), y = TY(r.Y), w = r.W * s, h = r.H * s;
            ref var d = ref Add(x - 1, y - 1, x + w + 1, y + h + 1, ShapeKind.Glass, out bool culled);
            if (culled) return;
            if (FirstGlass < 0) FirstGlass = Count - 1;
            d.A = new Vector4(x + w * 0.5f, y + h * 0.5f, w * 0.5f, h * 0.5f);
            float m = MathF.Min(w, h) * 0.5f;
            d.B = new Vector4(MathF.Min(radii.TL * s, m), MathF.Min(radii.TR * s, m), MathF.Min(radii.BR * s, m), MathF.Min(radii.BL * s, m));
            d.C = new Vector4(g.Saturation, g.Brightness, g.Grain, g.Refraction * s);
            d.Col0 = g.Tint.Packed;
            d.Col1 = (uint)(xf.Opacity * 255f);   // glass opacity
            d.Border = border * s; d.ColB = Col(borderColor);
            d.Soft = Time;
        }

        // ------------------------------------------------------------------ text

        /// <summary>Draws shaped text with its top-left at (x, y). Colour, outline and shadow come from the style;
        /// <paramref name="colorOverride"/> replaces the fill colour when visible; lines align within boxWidth
        /// (0 = the wrap width, else the text's width).</summary>
        public void Text(UiShapedText text, float x, float y, UiTextStyle style, UiColor colorOverride = default, float boxWidth = 0)
        {
            if (text == null || text.GlyphCount == 0 || TextEngine == null) return;
            TextEngine.Draw(this, text, x, y, style, colorOverride.IsVisible ? colorOverride : style.Color, boxWidth);
        }

        /// <summary>Shapes (cached) and draws a string; maxWidth &gt; 0 wraps (or ellipsizes, per the style).</summary>
        public UiShapedText Text(string s, float x, float y, UiTextStyle style, float maxWidth = 0)
        {
            if (TextEngine == null || string.IsNullOrEmpty(s)) return null;
            var t = TextEngine.Shape(s, style, maxWidth);
            Text(t, x, y, style);
            return t;
        }

        internal float Scale => xf.S;

        internal float ToScreenX(float x) => TX(x);
        internal float ToScreenY(float y) => TY(y);

        /// <summary>Emits one glyph quad in screen (transformed) coordinates (called by the text engine).</summary>
        internal void GlyphScreen(float x0, float y0, float x1, float y1, Vector4 uv, uint color, bool sdf, float param,
            float outline, uint outlineColor, float soft)
        {
            ref var d = ref Add(x0, y0, x1, y1, ShapeKind.Glyph | (sdf ? ShapeKind.GlyphSdf : 0), out bool culled);
            if (culled) return;
            // the quad may be trimmed by the clip: keep the glyph's own box in A to map uvs
            d.A = new Vector4(x0, y0, x1, y1);
            d.C = uv;
            d.B = new Vector4(param, 0, 0, 0);
            d.Col0 = xf.Opacity >= 1f ? color : new UiColor(color).MulAlpha(xf.Opacity).Packed;
            d.Border = outline; d.ColB = xf.Opacity >= 1f ? outlineColor : new UiColor(outlineColor).MulAlpha(xf.Opacity).Packed;
            d.Soft = soft;
        }
    }
}
