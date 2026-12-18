using System;
using System.Collections.Generic;
using Kettle.Render;
using StbTrueTypeSharp;

namespace Kettle.UI
{
    /// <summary>One glyph's cell in the atlas. Offsets are from the pen position (baseline) to the cell's top-left,
    /// in pixels at the cell's own size (SDF cells: at <see cref="GlyphAtlas.SdfBaseSize"/>, scaled when drawn).</summary>
    public struct AtlasGlyph
    {
        public short X, Y, W, H;
        public float OffX, OffY;
        public bool Sdf;
    }

    /// <summary>A dynamic single-channel glyph atlas (R8): small text as plain coverage rasterised at its exact pixel
    /// size (four horizontal sub-pixel positions), large or outlined text as a signed distance field made once at a
    /// base size. Cells are packed on shelves; when full the atlas starts over (generation bump) and glyphs are made
    /// again as they're drawn. The renderer uploads the changed rows.</summary>
    public sealed unsafe class GlyphAtlas
    {
        public readonly int Size;
        public readonly byte[] Pixels;
        public int DirtyY0, DirtyY1;
        public GpuTexture Texture;   // set by the renderer
        public int Generation { get; private set; }
        public const float SdfBaseSize = 48f;
        public const int SdfPadding = 8;
        public const float SdfPixelDistScale = 128f / SdfPadding;   // atlas value units per base pixel
        /// <summary>Atlas texels per unit of sampled value (what the shader multiplies by).</summary>
        public const float SdfTexelsPerUnit = 255f / SdfPixelDistScale;
        public const int SubpixelSteps = 4;

        struct Shelf { public int Y, H, X; }
        readonly List<Shelf> shelves = new List<Shelf>();
        int shelfBottom;
        readonly Dictionary<ulong, int> lookup = new Dictionary<ulong, int>(1024);
        readonly List<AtlasGlyph> glyphs = new List<AtlasGlyph>(1024);
        public int GlyphCount => glyphs.Count;

        public GlyphAtlas(int size = 2048)
        {
            Size = size;
            Pixels = new byte[size * size];
            DirtyY0 = size; DirtyY1 = 0;
        }

        public void MarkAllDirty() { DirtyY0 = 0; DirtyY1 = Size; }

        public AtlasGlyph this[int slot] => glyphs[slot];

        static ulong Key(UiFont font, int glyph, int sizeKey, int mode) =>
            (ulong)(uint)font.Id << 48 | (ulong)(uint)(glyph & 0xFFFFF) << 28 | (ulong)(uint)(sizeKey & 0xFFFFF) << 8 | (uint)(mode & 0xFF);

        /// <summary>Coverage glyph at an exact pixel size; subpixel = 0..SubpixelSteps-1 (x shift of i/steps px).</summary>
        public int Raster(UiFont font, int glyph, float pixelSize, int subpixel)
        {
            int sizeKey = (int)MathF.Round(pixelSize * 8);
            ulong key = Key(font, glyph, sizeKey, subpixel);
            if (lookup.TryGetValue(key, out int slot)) return slot;
            float scale = font.ScaleFor(sizeKey / 8f);
            float shift = subpixel / (float)SubpixelSteps;
            int x0, y0, x1, y1;
            StbTrueType.stbtt_GetGlyphBitmapBoxSubpixel(font.Info, glyph, scale, scale, shift, 0, &x0, &y0, &x1, &y1);
            int w = x1 - x0, h = y1 - y0;
            var g = new AtlasGlyph { OffX = x0, OffY = y0, Sdf = false };
            if (w > 0 && h > 0)
            {
                if (!Allocate(w, h, out int ax, out int ay)) return Overflow(font, glyph, pixelSize, subpixel, sdf: false);
                fixed (byte* p = &Pixels[ay * Size + ax])
                    StbTrueType.stbtt_MakeGlyphBitmapSubpixel(font.Info, p, w, h, Size, scale, scale, shift, 0, glyph);
                g.X = (short)ax; g.Y = (short)ay; g.W = (short)w; g.H = (short)h;
                Dirty(ay, h);
            }
            return Add(key, g);
        }

        /// <summary>Distance-field glyph at the base size (one cell serves every display size).</summary>
        public int Sdf(UiFont font, int glyph)
        {
            ulong key = Key(font, glyph, 0, 255);
            if (lookup.TryGetValue(key, out int slot)) return slot;
            float scale = font.ScaleFor(SdfBaseSize);
            int w, h, xo, yo;
            byte* sdf = StbTrueType.stbtt_GetGlyphSDF(font.Info, scale, glyph, SdfPadding, 128, SdfPixelDistScale, &w, &h, &xo, &yo);
            var g = new AtlasGlyph { OffX = xo, OffY = yo, Sdf = true };
            if (sdf != null && w > 0 && h > 0)
            {
                if (!Allocate(w, h, out int ax, out int ay)) { StbTrueType.stbtt_FreeSDF(sdf, null); return Overflow(font, glyph, 0, 0, sdf: true); }
                for (int y = 0; y < h; y++)
                    new ReadOnlySpan<byte>(sdf + y * w, w).CopyTo(new Span<byte>(Pixels, (ay + y) * Size + ax, w));
                g.X = (short)ax; g.Y = (short)ay; g.W = (short)w; g.H = (short)h;
                Dirty(ay, h);
            }
            if (sdf != null) StbTrueType.stbtt_FreeSDF(sdf, null);
            return Add(key, g);
        }

        int Add(ulong key, in AtlasGlyph g)
        {
            glyphs.Add(g);
            lookup[key] = glyphs.Count - 1;
            return glyphs.Count - 1;
        }

        int overflowDepth;
        int Overflow(UiFont font, int glyph, float px, int sub, bool sdf)
        {
            // full: start over (the text engine re-resolves cells by generation)
            if (overflowDepth > 0) return Add(ulong.MaxValue - (ulong)glyphs.Count, default);
            Log.Info($"UI glyph atlas full ({glyphs.Count} glyphs): starting over");
            Clear();
            overflowDepth++;
            int r = sdf ? Sdf(font, glyph) : Raster(font, glyph, px, sub);
            overflowDepth--;
            return r;
        }

        public void Clear()
        {
            Array.Clear(Pixels);
            shelves.Clear(); shelfBottom = 0;
            lookup.Clear(); glyphs.Clear();
            Generation++;
            MarkAllDirty();
        }

        void Dirty(int y, int h)
        {
            DirtyY0 = Math.Min(DirtyY0, y);
            DirtyY1 = Math.Max(DirtyY1, y + h);
        }

        bool Allocate(int w, int h, out int x, out int y)
        {
            const int Gap = 1;
            int best = -1;
            for (int i = 0; i < shelves.Count; i++)
            {
                var s = shelves[i];
                if (s.H >= h && s.H <= h * 4 / 3 + 2 && s.X + w + Gap <= Size)
                    if (best < 0 || shelves[best].H > s.H) best = i;
            }
            if (best < 0)
            {
                if (shelfBottom + h + Gap > Size) { x = y = 0; return false; }
                shelves.Add(new Shelf { Y = shelfBottom, H = h + 1, X = 0 });
                shelfBottom += h + 1 + Gap;
                best = shelves.Count - 1;
            }
            var sh = shelves[best];
            x = sh.X; y = sh.Y;
            sh.X += w + Gap;
            shelves[best] = sh;
            return true;
        }
    }
}
