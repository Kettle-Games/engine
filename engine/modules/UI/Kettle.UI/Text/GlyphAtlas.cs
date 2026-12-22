#nullable disable
using System;
using System.Collections.Generic;
using StbTrueTypeSharp;

namespace Kettle.GameUI
{
    /// <summary>One glyph's cell in the atlas. Offsets are from the pen position (baseline) to the cell's top-left,
    /// in pixels at the cell's own size (SDF cells: at <see cref="GlyphAtlas.SdfBaseSize"/>, scaled when drawn).</summary>
    public struct AtlasGlyph
    {
        public short X, Y, W, H;
        public float OffX, OffY;
        public bool Sdf;
    }

    /// <summary>A dynamic glyph atlas (RGBA8): small text as plain coverage rasterised at its exact pixel size (four
    /// horizontal sub-pixel positions; coverage in every channel), large, outlined or scaled text as a multi-channel
    /// signed distance field made once at a base size (MTSDF: median of RGB = the sharp-cornered edge, A = the true
    /// distance for outlines and soft effects; see <see cref="MsdfGenerator"/>). Cells are packed on shelves; when full
    /// the atlas starts over (generation bump) and glyphs are made again as they're drawn. The renderer uploads the
    /// changed rows.</summary>
    public sealed unsafe class GlyphAtlas
    {
        public readonly int Size;
        /// <summary>RGBA8, Size × Size.</summary>
        public readonly byte[] Pixels;
        public int DirtyY0, DirtyY1;
        public GpuTexture Texture;   // set by the renderer
        public int Generation { get; private set; }
        public const float SdfBaseSize = 48f;
        public const int SdfPadding = 8;
        /// <summary>Atlas texels per unit of sampled value, colour channels (what the shader multiplies the median by).</summary>
        public const float MsdfTexelsPerUnit = 2 * MsdfGenerator.RangeRgb;
        /// <summary>Atlas texels per unit of sampled value, alpha (true distance).</summary>
        public const float TrueTexelsPerUnit = 2 * MsdfGenerator.RangeTrue;
        public const int SubpixelSteps = 4;

        readonly MsdfGenerator msdf = new MsdfGenerator();
        byte[] coverage = new byte[64 * 64];
        /// <summary>Distance-field glyphs generated, and the time spent (since construction).</summary>
        public int MsdfGlyphs { get; private set; }
        public double MsdfMilliseconds { get; private set; }
        public double MsdfMaxMilliseconds { get; private set; }
        /// <summary>Texels the MSDF clash correction replaced with the true distance (since construction).</summary>
        public long MsdfCorrectedTexels => msdf.CorrectedTexels;

        struct Shelf { public int Y, H, X; }
        readonly List<Shelf> shelves = new List<Shelf>();
        int shelfBottom;
        readonly Dictionary<ulong, int> lookup = new Dictionary<ulong, int>(1024);
        readonly List<AtlasGlyph> glyphs = new List<AtlasGlyph>(1024);
        public int GlyphCount => glyphs.Count;

        public GlyphAtlas(int size = 2048)
        {
            Size = size;
            Pixels = new byte[size * size * 4];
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
                if (coverage.Length < w * h) coverage = new byte[w * h * 2];
                fixed (byte* c = coverage)
                {
                    StbTrueType.stbtt_MakeGlyphBitmapSubpixel(font.Info, c, w, h, w, scale, scale, shift, 0, glyph);
                    fixed (byte* px = Pixels)
                        for (int y = 0; y < h; y++)
                        {
                            uint* row = (uint*)(px + ((ay + y) * Size + ax) * 4);
                            byte* src = c + y * w;
                            for (int x = 0; x < w; x++) row[x] = src[x] * 0x01010101u;
                        }
                }
                g.X = (short)ax; g.Y = (short)ay; g.W = (short)w; g.H = (short)h;
                Dirty(ay, h);
            }
            return Add(key, g);
        }

        /// <summary>Multi-channel distance-field glyph at the base size (one cell serves every display size).</summary>
        public int Msdf(UiFont font, int glyph)
        {
            ulong key = Key(font, glyph, 0, 255);
            if (lookup.TryGetValue(key, out int slot)) return slot;
            float scale = font.ScaleFor(SdfBaseSize);
            int x0, y0, x1, y1;
            StbTrueType.stbtt_GetGlyphBitmapBox(font.Info, glyph, scale, scale, &x0, &y0, &x1, &y1);
            var g = new AtlasGlyph { Sdf = true };
            if (x1 > x0 && y1 > y0)
            {
                int ox = x0 - SdfPadding, oy = y0 - SdfPadding;
                int w = x1 - x0 + 2 * SdfPadding, h = y1 - y0 + 2 * SdfPadding;
                if (!Allocate(w, h, out int ax, out int ay)) return Overflow(font, glyph, 0, 0, sdf: true);
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                bool made;
                fixed (byte* px = &Pixels[(ay * Size + ax) * 4])
                    made = msdf.Generate(font, glyph, scale, ox, oy, w, h, px, Size * 4);
                double ms = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                MsdfGlyphs++; MsdfMilliseconds += ms; MsdfMaxMilliseconds = Math.Max(MsdfMaxMilliseconds, ms);
                if (made)
                {
                    g.OffX = ox; g.OffY = oy;
                    g.X = (short)ax; g.Y = (short)ay; g.W = (short)w; g.H = (short)h;
                    Dirty(ay, h);
                }
            }
            return Add(key, g);
        }

        /// <summary>Measuring: makes a glyph's distance field <paramref name="reps"/> times into a scratch buffer (the
        /// atlas is untouched) and returns the fastest time in milliseconds.</summary>
        public double TimeMsdf(UiFont font, int glyph, int reps)
        {
            float scale = font.ScaleFor(SdfBaseSize);
            int x0, y0, x1, y1;
            StbTrueType.stbtt_GetGlyphBitmapBox(font.Info, glyph, scale, scale, &x0, &y0, &x1, &y1);
            if (x1 <= x0 || y1 <= y0) return 0;
            int w = x1 - x0 + 2 * SdfPadding, h = y1 - y0 + 2 * SdfPadding;
            var buf = new byte[w * h * 4];
            double best = double.MaxValue;
            fixed (byte* p = buf)
                for (int i = 0; i < reps; i++)
                {
                    long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                    msdf.Generate(font, glyph, scale, x0 - SdfPadding, y0 - SdfPadding, w, h, p, w * 4);
                    best = Math.Min(best, System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
                }
            return best;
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
            int r = sdf ? Msdf(font, glyph) : Raster(font, glyph, px, sub);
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
