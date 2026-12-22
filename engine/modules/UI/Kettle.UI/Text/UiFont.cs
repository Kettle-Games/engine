#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using StbTrueTypeSharp;

namespace Kettle.GameUI
{
    /// <summary>One font face straight from a TTF/OTF/TTC file: outlines, rasterising and simple shaping (one glyph
    /// per character, with the font's kerning) through stb_truetype. No baked font asset. (Main shaped with HarfBuzz;
    /// ligatures and complex scripts wait for a need: engine/QUESTIONS.md.)</summary>
    public sealed unsafe class UiFont : IDisposable
    {
        static int nextId;
        public readonly int Id;
        public readonly string Name, Path;
        readonly byte[] data;
        GCHandle pin;
        internal readonly StbTrueType.stbtt_fontinfo Info;
        public readonly int UnitsPerEm;
        /// <summary>hhea metrics in font units (descent negative).</summary>
        public readonly int Ascent, Descent, LineGap;

        public UiFont(string path, int faceIndex = 0) : this(path, File.ReadAllBytes(path), faceIndex) { }

        /// <summary>A font from its file's bytes (a game's own font, read from its content); <paramref name="path"/>
        /// names it.</summary>
        public UiFont(string path, byte[] bytes, int faceIndex = 0)
        {
            Id = ++nextId;
            Path = path;
            Name = System.IO.Path.GetFileNameWithoutExtension(path) + (faceIndex != 0 ? "#" + faceIndex : "");
            data = bytes;
            pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            byte* p = (byte*)pin.AddrOfPinnedObject();
            int offset = StbTrueType.stbtt_GetFontOffsetForIndex(p, faceIndex);
            if (offset < 0) throw new InvalidDataException($"{path}: no face {faceIndex}");
            Info = new StbTrueType.stbtt_fontinfo();
            if (StbTrueType.stbtt_InitFont(Info, p, offset) == 0) throw new InvalidDataException($"{path}: not a font stb_truetype can read");
            int a, d, g;
            StbTrueType.stbtt_GetFontVMetrics(Info, &a, &d, &g);
            Ascent = a; Descent = d; LineGap = g;
            UnitsPerEm = (int)MathF.Round(1f / StbTrueType.stbtt_ScaleForMappingEmToPixels(Info, 1f));
        }

        public int GlyphIndex(int codepoint) => StbTrueType.stbtt_FindGlyphIndex(Info, codepoint);
        public bool Has(int codepoint) => GlyphIndex(codepoint) != 0;
        public float ScaleFor(float pixelSize) => pixelSize / UnitsPerEm;

        /// <summary>A glyph's horizontal advance in pixels at <paramref name="scale"/> (pixels per font unit).</summary>
        public float Advance(int glyph, float scale)
        {
            int adv, lsb;
            StbTrueType.stbtt_GetGlyphHMetrics(Info, glyph, &adv, &lsb);
            return adv * scale;
        }

        /// <summary>The kerning between two glyphs, in font units (0 for none).</summary>
        public int Kern(int left, int right) => left == 0 || right == 0 ? 0 : StbTrueType.stbtt_GetGlyphKernAdvance(Info, left, right);

        /// <summary>A signed distance field of one glyph (rows top-down, <paramref name="padding"/> texels of border; the
        /// edge reads <paramref name="onEdge"/>, inside is higher by <paramref name="perPixel"/> a texel). Offsets are
        /// from the pen position to the bitmap's top-left, y down. Null for an empty glyph (a space).</summary>
        public byte[] Sdf(int glyph, float scale, int padding, byte onEdge, float perPixel, out int width, out int height, out int xOffset, out int yOffset)
        {
            int w, h, xo, yo;
            byte* p = StbTrueType.stbtt_GetGlyphSDF(Info, scale, glyph, padding, onEdge, perPixel, &w, &h, &xo, &yo);
            width = w; height = h; xOffset = xo; yOffset = yo;
            if (p == null || w <= 0 || h <= 0) { if (p != null) StbTrueType.stbtt_FreeSDF(p, null); return null; }
            var a = new byte[w * h];
            new ReadOnlySpan<byte>(p, w * h).CopyTo(a);
            StbTrueType.stbtt_FreeSDF(p, null);
            return a;
        }

        public void Dispose()
        {
            if (pin.IsAllocated) pin.Free();
        }
    }

    /// <summary>A font with its fallback chain: each character is drawn with the first face that has it
    /// (e.g. a Latin face, then a Japanese one).</summary>
    public sealed class UiFontFamily
    {
        public readonly string Name;
        public readonly UiFont[] Fonts;
        public UiFont Primary => Fonts[0];
        public UiFontFamily(string name, params UiFont[] fonts)
        {
            if (fonts == null || fonts.Length == 0) throw new ArgumentException("a family needs at least one font");
            Name = name; Fonts = fonts;
        }

        /// <summary>Loads the first existing file of each candidate list ("path" or "path#faceIndex"), in order:
        /// each list is one link of the fallback chain. Links with no existing file are skipped.</summary>
        public static UiFontFamily FromFiles(string name, params string[][] chain)
        {
            var fonts = new List<UiFont>();
            foreach (var link in chain)
                foreach (var spec in link)
                {
                    string path = spec; int index = 0;
                    int hash = spec.LastIndexOf('#');
                    if (hash > 0 && int.TryParse(spec.AsSpan(hash + 1), out index)) path = spec.Substring(0, hash);
                    if (!File.Exists(path)) continue;
                    try { fonts.Add(new UiFont(path, index)); break; }
                    catch (Exception e) { Log.Warn($"UI font {spec}: {e.Message}"); }
                }
            if (fonts.Count == 0) throw new FileNotFoundException($"UI font family {name}: none of the files exist");
            return new UiFontFamily(name, fonts.ToArray());
        }

        /// <summary>A sans-serif UI face with a Japanese fallback, from the system (Windows: Segoe UI + Yu Gothic /
        /// Meiryo / MS Gothic; Linux: DejaVu, Liberation or Noto; macOS: Arial; Android: Roboto), else the given file.
        /// A game that cares how its text looks ships its own font (<see cref="FromFiles"/>).</summary>
        public static UiFontFamily SystemSans(string extraLatin = null, bool bold = false)
        {
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            if (string.IsNullOrEmpty(win)) win = @"C:\Windows\Fonts";
            string P(string f) => System.IO.Path.Combine(win, f);
            var latin = new List<string>
            {
                P(bold ? "segoeuib.ttf" : "segoeui.ttf"),
                bold ? "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf" : "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
                bold ? "/usr/share/fonts/TTF/DejaVuSans-Bold.ttf" : "/usr/share/fonts/TTF/DejaVuSans.ttf",
                bold ? "/usr/share/fonts/truetype/liberation/LiberationSans-Bold.ttf" : "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf",
                bold ? "/usr/share/fonts/truetype/noto/NotoSans-Bold.ttf" : "/usr/share/fonts/truetype/noto/NotoSans-Regular.ttf",
                bold ? "/System/Library/Fonts/Supplemental/Arial Bold.ttf" : "/System/Library/Fonts/Supplemental/Arial.ttf",
                bold ? "/system/fonts/Roboto-Bold.ttf" : "/system/fonts/Roboto-Regular.ttf",
            };
            if (extraLatin != null) latin.Add(extraLatin);
            var jp = new[] { P(bold ? "YuGothB.ttc" : "YuGothM.ttc"), P("meiryo.ttc"), P("msgothic.ttc"), P("NotoSansJP-VF.ttf"), "/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc" };
            var symbols = new[] { P("seguisym.ttf") };
            return FromFiles(bold ? "Sans Bold" : "Sans", latin.ToArray(), jp, symbols);
        }
    }
}
