using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using StbTrueTypeSharp;

namespace Kettle.UI
{
    /// <summary>One font face straight from a TTF/OTF/TTC file: outlines and rasterising through stb_truetype,
    /// shaping (kerning, ligatures, scripts) through HarfBuzz. No baked font asset.</summary>
    public sealed unsafe class UiFont : IDisposable
    {
        static int nextId;
        public readonly int Id;
        public readonly string Name, Path;
        readonly byte[] data;
        GCHandle pin;
        internal readonly StbTrueType.stbtt_fontinfo Info;
        internal readonly HarfBuzzSharp.Font Hb;
        readonly HarfBuzzSharp.Face hbFace;
        readonly HarfBuzzSharp.Blob blob;
        public readonly int UnitsPerEm;
        /// <summary>hhea metrics in font units (descent negative).</summary>
        public readonly int Ascent, Descent, LineGap;

        public UiFont(string path, int faceIndex = 0)
        {
            Id = ++nextId;
            Path = path;
            Name = System.IO.Path.GetFileNameWithoutExtension(path) + (faceIndex != 0 ? "#" + faceIndex : "");
            data = File.ReadAllBytes(path);
            pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            byte* p = (byte*)pin.AddrOfPinnedObject();
            int offset = StbTrueType.stbtt_GetFontOffsetForIndex(p, faceIndex);
            if (offset < 0) throw new InvalidDataException($"{path}: no face {faceIndex}");
            Info = new StbTrueType.stbtt_fontinfo();
            if (StbTrueType.stbtt_InitFont(Info, p, offset) == 0) throw new InvalidDataException($"{path}: not a font stb_truetype can read");
            int a, d, g;
            StbTrueType.stbtt_GetFontVMetrics(Info, &a, &d, &g);
            Ascent = a; Descent = d; LineGap = g;
            blob = new HarfBuzzSharp.Blob((IntPtr)p, data.Length, HarfBuzzSharp.MemoryMode.ReadOnly);
            hbFace = new HarfBuzzSharp.Face(blob, faceIndex);
            UnitsPerEm = hbFace.UnitsPerEm;
            Hb = new HarfBuzzSharp.Font(hbFace);
            Hb.SetFunctionsOpenType();
        }

        public int GlyphIndex(int codepoint) => StbTrueType.stbtt_FindGlyphIndex(Info, codepoint);
        public bool Has(int codepoint) => GlyphIndex(codepoint) != 0;
        public float ScaleFor(float pixelSize) => pixelSize / UnitsPerEm;

        public void Dispose()
        {
            Hb.Dispose(); hbFace.Dispose(); blob.Dispose();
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
        /// Meiryo / MS Gothic), else Liberation Sans from the given extra folder.</summary>
        public static UiFontFamily SystemSans(string extraLatin = null, bool bold = false)
        {
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            if (string.IsNullOrEmpty(win)) win = @"C:\Windows\Fonts";
            string P(string f) => System.IO.Path.Combine(win, f);
            var latin = new List<string> { P(bold ? "segoeuib.ttf" : "segoeui.ttf"), "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf" };
            if (extraLatin != null) latin.Add(extraLatin);
            var jp = new[] { P(bold ? "YuGothB.ttc" : "YuGothM.ttc"), P("meiryo.ttc"), P("msgothic.ttc"), P("NotoSansJP-VF.ttf"), "/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc" };
            var symbols = new[] { P("seguisym.ttf") };
            return FromFiles(bold ? "Sans Bold" : "Sans", latin.ToArray(), jp, symbols);
        }
    }
}
