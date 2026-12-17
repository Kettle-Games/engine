using System;
using System.Collections.Generic;
using System.Globalization;

namespace Kettle.UI
{
    /// <summary>One glyph of an SDF atlas, in font units (the font's sampling point size) and atlas pixels.</summary>
    public struct GlyphMetrics
    {
        public uint GlyphIndex;
        public float Width, Height, BearingX, BearingY, Advance;
        /// <summary>Glyph rect in the atlas, pixels, origin bottom-left (TMP convention).</summary>
        public float AtlasX, AtlasY, AtlasW, AtlasH;
        public float Scale;
    }

    /// <summary>What the layout needs from a font (a TMP font asset implements this).</summary>
    public interface ITextFont
    {
        float PointSize { get; }
        float FaceScale { get; }
        float LineHeight { get; }
        float Ascender { get; }
        float Descender { get; }
        float CapLine { get; }
        float MeanLine { get; }
        float SuperscriptOffset { get; }
        float SuperscriptSize { get; }
        float SubscriptOffset { get; }
        float SubscriptSize { get; }
        float TabWidth { get; }
        int AtlasWidth { get; }
        int AtlasHeight { get; }
        int AtlasPadding { get; }
        /// <summary>Extra advance for bold, in 1/100 em.</summary>
        float BoldSpacing { get; }
        /// <summary>Italic shear, TMP's italicStyle (35 = tan-ish 0.35).</summary>
        float ItalicStyle { get; }
        float NormalSpacingOffset { get; }
        bool TryGetGlyph(uint unicode, out GlyphMetrics glyph);
        /// <summary>Kerning: extra x advance (font units) between two glyph indices.</summary>
        float GetKerning(uint firstGlyph, uint secondGlyph);
    }

    [Flags]
    public enum TextStyle : ushort
    {
        Normal = 0, Bold = 1, Italic = 2, Underline = 4, LowerCase = 8, UpperCase = 16, SmallCaps = 32,
        Strikethrough = 64, Superscript = 128, Subscript = 256, Highlight = 512,
    }

    public enum TextHAlign { Left, Center, Right, Justified, Flush, Geometry }
    public enum TextVAlign { Top, Middle, Bottom, Baseline, Geometry, Capline }
    public enum TextOverflow { Overflow, Ellipsis, Masking, Truncate, ScrollRect, Page, Linked }

    /// <summary>Layout parameters (TMP_Text's properties).</summary>
    public sealed class TextSettings
    {
        public float FontSize = 36f;
        public bool AutoSize;
        public float FontSizeMin = 18f, FontSizeMax = 72f;
        public TextStyle Style;
        public uint Color = 0xFFFFFFFF;   // RGBA: r | g<<8 | b<<16 | a<<24
        public float CharacterSpacing, WordSpacing, LineSpacing, ParagraphSpacing;
        public bool Wrap = true;
        public TextOverflow Overflow;
        public TextHAlign HAlign;
        public TextVAlign VAlign;
        public bool RichText = true;
        public bool Kerning = true;
        public bool ParseEscapes;
        /// <summary>SDF padding around each glyph quad, in atlas pixels (TMP: material padding; capped to atlas padding).</summary>
        public float Padding = -1f;
    }

    /// <summary>One output glyph quad. Positions in the text's local space (y up).</summary>
    public struct TextQuad
    {
        public float X0, Y0, X1, Y1;          // bottom-left, top-right
        public float ShearTop, ShearBottom;   // x offsets of the top / bottom vertices (italic)
        public float U0, V0, U1, V1;          // atlas uv (0..1, v up)
        public uint Color;
        /// <summary>The SDF scale TMP's shaders read from uv0.w: glyph scale (pixels per font unit), negative for bold.</summary>
        public float SdfScale;
        public int CharIndex, Line;
    }

    public struct TextLineInfo
    {
        public int FirstChar, LastChar, FirstQuad, QuadCount;
        public float Width, Ascender, Descender, Baseline, OffsetX;
    }

    /// <summary>
    /// TMP-style text layout over an SDF font: rich text (b, i, u, s, color, alpha, size, mspace, cspace,
    /// voffset, noparse, br, nobr, sup, sub, smallcaps, uppercase/allcaps, lowercase, line-height), word wrap,
    /// alignment, overflow (ellipsis / truncate), auto-size, kerning, bold/italic. Instances are reusable;
    /// buffers only grow (no per-call allocation once warm).
    /// </summary>
    public sealed class TextLayout
    {
        struct PChar
        {
            public uint Code;
            public int Src;
            public float SizeMul;      // multiplier of the base font size (size tags, smallcaps, sup/sub)
            public float SizeAbs;      // absolute size override (pt) when > 0
            public float SizeAdd;      // relative size (+N / -N pt)
            public TextStyle Style;
            public uint Color;
            public float CSpace, MSpace, VOffset;   // in em
            public bool NoBreak;
            public float LineHeight;   // em, < 0 = font default
        }

        PChar[] chars = new PChar[64];
        int charCount;
        string parsedText;
        TextSettings parsedSettings;
        int parsedSettingsHash;

        TextQuad[] quads = new TextQuad[64];
        int quadCount;
        TextLineInfo[] lines = new TextLineInfo[8];
        int lineCount;
        int[] lineStarts = new int[16], lineEnds = new int[16];
        bool[] lineEllipsis = new bool[16];

        public ReadOnlySpan<TextQuad> Quads => new ReadOnlySpan<TextQuad>(quads, 0, quadCount);
        public ReadOnlySpan<TextLineInfo> Lines => new ReadOnlySpan<TextLineInfo>(lines, 0, lineCount);
        public int QuadCount => quadCount;
        public int LineCount => lineCount;
        public int CharacterCount => charCount;
        /// <summary>Size of the laid-out text block (widest line incl. trailing-space-free width; first ascender to last descender).</summary>
        public float PreferredWidth, PreferredHeight;
        /// <summary>Bounds of the emitted geometry (glyph boxes, without SDF padding).</summary>
        public float BoundsMinX, BoundsMinY, BoundsMaxX, BoundsMaxY;
        public bool Truncated;
        /// <summary>The font size used (after auto-size).</summary>
        public float FontSizeUsed;

        static readonly HashSet<string> missingReported = new HashSet<string>();
        static readonly HashSet<uint> missingGlyphs = new HashSet<uint>();
        static bool ignoredTagReported;
        static bool ReportGlyph(uint code) { lock (missingGlyphs) return missingGlyphs.Add(code); }
        public static Action<string> ReportMissing;

        // ======================================================================= parse
        void EnsureChars(int n) { if (chars.Length < n) Array.Resize(ref chars, Math.Max(n, chars.Length * 2)); }

        static int Hash(TextSettings s) => HashCode.Combine(s.Style, s.Color, s.RichText, s.ParseEscapes);

        void Parse(string text, TextSettings s)
        {
            int h = Hash(s);
            if (ReferenceEquals(text, parsedText) && ReferenceEquals(s, parsedSettings) && h == parsedSettingsHash) return;
            parsedText = text; parsedSettings = s; parsedSettingsHash = h;
            charCount = 0;
            if (string.IsNullOrEmpty(text)) return;
            EnsureChars(text.Length + 1);

            var style = s.Style;
            uint color = s.Color;
            float sizeMul = 1f, sizeAbs = 0f, sizeAdd = 0f, cspace = 0f, mspace = 0f, voffset = 0f, lineHeight = -1f;
            bool nobr = false, noparse = false;
            // simple stacks (fixed depth) for color/size
            Span<uint> colorStack = stackalloc uint[16]; int colorDepth = 0;
            Span<float> sizeStack = stackalloc float[16]; Span<float> sizeAbsStack = stackalloc float[16]; Span<float> sizeAddStack = stackalloc float[16]; int sizeDepth = 0;
            int bold = (style & TextStyle.Bold) != 0 ? 1 : 0, italic = (style & TextStyle.Italic) != 0 ? 1 : 0;
            style &= ~(TextStyle.Bold | TextStyle.Italic);

            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (s.RichText && ch == '<')
                {
                    int close = text.IndexOf('>', i + 1);
                    if (close > i)
                    {
                        var tag = text.AsSpan(i + 1, close - i - 1);
                        if (noparse)
                        {
                            if (tag.Equals("/noparse", StringComparison.OrdinalIgnoreCase)) { noparse = false; i = close; continue; }
                        }
                        else if (ApplyTag(tag, ref bold, ref italic, ref style, ref color, colorStack, ref colorDepth, s.Color,
                                          ref sizeMul, ref sizeAbs, ref sizeAdd, sizeStack, sizeAbsStack, sizeAddStack, ref sizeDepth, ref cspace, ref mspace, ref voffset,
                                          ref nobr, ref noparse, ref lineHeight, out bool lineBreak))
                        {
                            if (lineBreak) Add('\n', i);
                            i = close;
                            continue;
                        }
                    }
                }
                if (s.ParseEscapes && ch == '\\' && i + 1 < text.Length)
                {
                    char n = text[i + 1];
                    if (n == 'n') { Add('\n', i); i++; continue; }
                    if (n == 't') { Add('\t', i); i++; continue; }
                }
                uint code = ch;
                if (char.IsHighSurrogate(ch) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    code = (uint)char.ConvertToUtf32(ch, text[i + 1]);
                    Add(code, i); i++;
                    continue;
                }
                if (ch == '\r') { if (i + 1 < text.Length && text[i + 1] == '\n') continue; code = '\n'; }
                Add(code, i);
            }

            void Add(uint code, int src)
            {
                var st = style | (bold > 0 ? TextStyle.Bold : 0) | (italic > 0 ? TextStyle.Italic : 0);
                float mul = sizeMul;
                if ((st & TextStyle.UpperCase) != 0) code = ToUpper(code);
                else if ((st & TextStyle.LowerCase) != 0) code = ToLower(code);
                else if ((st & TextStyle.SmallCaps) != 0)
                {
                    uint up = ToUpper(code);
                    if (up != code) { code = up; mul *= 0.8f; }
                }
                chars[charCount++] = new PChar
                {
                    Code = code, Src = src, SizeMul = mul, SizeAbs = sizeAbs, SizeAdd = sizeAdd, Style = st, Color = color,
                    CSpace = cspace, MSpace = mspace, VOffset = voffset, NoBreak = nobr, LineHeight = lineHeight,
                };
            }
        }

        static uint ToUpper(uint c) => c < 0x10000 ? char.ToUpperInvariant((char)c) : c;
        static uint ToLower(uint c) => c < 0x10000 ? char.ToLowerInvariant((char)c) : c;

        /// <summary>Returns false for tags we don't know (TMP shows those as text).</summary>
        static bool ApplyTag(ReadOnlySpan<char> tag, ref int bold, ref int italic, ref TextStyle style, ref uint color,
            Span<uint> colorStack, ref int colorDepth, uint baseColor,
            ref float sizeMul, ref float sizeAbs, ref float sizeAdd, Span<float> sizeStack, Span<float> sizeAbsStack, Span<float> sizeAddStack, ref int sizeDepth,
            ref float cspace, ref float mspace, ref float voffset, ref bool nobr, ref bool noparse, ref float lineHeight, out bool lineBreak)
        {
            lineBreak = false;
            if (tag.Length == 0) return false;
            bool closing = tag[0] == '/';
            if (closing) tag = tag.Slice(1);
            ReadOnlySpan<char> name = tag, value = default;
            int eq = tag.IndexOf('=');
            if (eq >= 0) { name = tag.Slice(0, eq).Trim(); value = tag.Slice(eq + 1).Trim().Trim('"'); }
            else
            {
                int sp = tag.IndexOf(' ');
                if (sp >= 0) name = tag.Slice(0, sp);
            }

            if (Eq(name, "b")) { bold = closing ? Math.Max(0, bold - 1) : bold + 1; return true; }
            if (Eq(name, "i")) { italic = closing ? Math.Max(0, italic - 1) : italic + 1; return true; }
            if (Eq(name, "u")) { style = closing ? style & ~TextStyle.Underline : style | TextStyle.Underline; return true; }
            if (Eq(name, "s")) { style = closing ? style & ~TextStyle.Strikethrough : style | TextStyle.Strikethrough; return true; }
            if (Eq(name, "sup")) { style = closing ? style & ~TextStyle.Superscript : style | TextStyle.Superscript; return true; }
            if (Eq(name, "sub")) { style = closing ? style & ~TextStyle.Subscript : style | TextStyle.Subscript; return true; }
            if (Eq(name, "smallcaps")) { style = closing ? style & ~TextStyle.SmallCaps : style | TextStyle.SmallCaps; return true; }
            if (Eq(name, "uppercase") || Eq(name, "allcaps")) { style = closing ? style & ~TextStyle.UpperCase : style | TextStyle.UpperCase; return true; }
            if (Eq(name, "lowercase")) { style = closing ? style & ~TextStyle.LowerCase : style | TextStyle.LowerCase; return true; }
            if (Eq(name, "nobr")) { nobr = !closing; return true; }
            if (Eq(name, "noparse")) { if (!closing) noparse = true; return true; }
            if (Eq(name, "br") && !closing) { lineBreak = true; return true; }
            if (Eq(name, "color"))
            {
                if (closing) { color = colorDepth > 0 ? colorStack[--colorDepth] : baseColor; return true; }
                if (!TryParseColor(value, out uint c)) return false;
                if (colorDepth < colorStack.Length) colorStack[colorDepth++] = color;
                // the tag's alpha multiplies nothing: TMP replaces the colour (alpha too when given)
                color = c;
                return true;
            }
            if (Eq(name, "alpha"))
            {
                if (closing) { color = (color & 0x00FFFFFF) | (baseColor & 0xFF000000); return true; }
                if (value.Length >= 3 && value[0] == '#' && byte.TryParse(value.Slice(1, 2), NumberStyles.HexNumber, null, out byte a))
                { color = (color & 0x00FFFFFF) | ((uint)a << 24); return true; }
                return false;
            }
            if (Eq(name, "size"))
            {
                if (closing) { if (sizeDepth > 0) { sizeDepth--; sizeMul = sizeStack[sizeDepth]; sizeAbs = sizeAbsStack[sizeDepth]; sizeAdd = sizeAddStack[sizeDepth]; } else { sizeMul = 1f; sizeAbs = 0f; sizeAdd = 0f; } return true; }
                if (sizeDepth < sizeStack.Length) { sizeStack[sizeDepth] = sizeMul; sizeAbsStack[sizeDepth] = sizeAbs; sizeAddStack[sizeDepth] = sizeAdd; sizeDepth++; }
                if (value.EndsWith("%")) { if (!TryFloat(value.Slice(0, value.Length - 1), out float p)) return false; sizeMul *= p / 100f; return true; }
                if (value.EndsWith("em")) { if (!TryFloat(value.Slice(0, value.Length - 2), out float em)) return false; sizeMul *= em; return true; }
                bool rel = value.Length > 0 && (value[0] == '+' || value[0] == '-');
                var num = value.EndsWith("px") ? value.Slice(0, value.Length - 2) : value;
                if (!TryFloat(num, out float v)) return false;
                if (rel) { sizeAdd += v; return true; }
                sizeAbs = v; sizeMul = 1f; sizeAdd = 0f;
                return true;
            }
            if (Eq(name, "cspace")) { if (closing) { cspace = 0; return true; } return TryEm(value, out cspace); }
            if (Eq(name, "mspace")) { if (closing) { mspace = 0; return true; } return TryEm(value, out mspace); }
            if (Eq(name, "voffset")) { if (closing) { voffset = 0; return true; } return TryEm(value, out voffset); }
            if (Eq(name, "line-height")) { if (closing) { lineHeight = -1f; return true; } return TryEm(value, out lineHeight); }
            // recognised but not rendered: keep the text clean
            if (Eq(name, "link") || Eq(name, "font") || Eq(name, "material") || Eq(name, "mark") || Eq(name, "align") || Eq(name, "indent")
                || Eq(name, "margin") || Eq(name, "style") || Eq(name, "gradient") || Eq(name, "rotate") || Eq(name, "width") || Eq(name, "pos")
                || Eq(name, "space") || Eq(name, "font-weight") || Eq(name, "line-indent") || Eq(name, "page"))
            {
                if (!ignoredTagReported) { ignoredTagReported = true; Report("rich text <" + name.ToString() + "> (and other layout tags) are ignored"); }
                return true;
            }
            if (Eq(name, "sprite")) { Report("rich text <sprite>"); return true; }
            return false;
        }

        static void Report(string what)
        {
            lock (missingReported) { if (!missingReported.Add(what)) return; }
            ReportMissing?.Invoke(what);
        }

        static bool Eq(ReadOnlySpan<char> a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
        static bool TryFloat(ReadOnlySpan<char> s, out float v) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);

        /// <summary>A length in em (stored as em; "px"/plain numbers are font units at 1/100 em... TMP treats plain numbers as pixels: we store negative to mark pixels).</summary>
        static bool TryEm(ReadOnlySpan<char> value, out float em)
        {
            if (value.EndsWith("em")) return TryFloat(value.Slice(0, value.Length - 2), out em);
            if (value.EndsWith("%")) { bool ok = TryFloat(value.Slice(0, value.Length - 1), out float p); em = p / 100f; return ok; }
            var num = value.EndsWith("px") ? value.Slice(0, value.Length - 2) : value;
            bool r = TryFloat(num, out float px);
            em = -px; // negative = pixels (resolved with the font size at layout)
            if (px == 0) em = 0;
            return r;
        }

        static readonly (string name, uint rgba)[] namedColors =
        {
            ("black", 0xFF000000), ("blue", 0xFFFF0000), ("green", 0xFF00FF00), ("orange", 0xFF0080FF), ("purple", 0xFFF020A0),
            ("red", 0xFF0000FF), ("white", 0xFFFFFFFF), ("yellow", 0xFF00FFFF),
        };

        public static bool TryParseColor(ReadOnlySpan<char> v, out uint rgba)
        {
            rgba = 0xFFFFFFFF;
            if (v.Length > 0 && v[0] == '#')
            {
                var hex = v.Slice(1);
                if (!uint.TryParse(hex, NumberStyles.HexNumber, null, out uint x)) return false;
                switch (hex.Length)
                {
                    case 3: rgba = Pack((x >> 8 & 0xF) * 17, (x >> 4 & 0xF) * 17, (x & 0xF) * 17, 255); return true;
                    case 4: rgba = Pack((x >> 12 & 0xF) * 17, (x >> 8 & 0xF) * 17, (x >> 4 & 0xF) * 17, (x & 0xF) * 17); return true;
                    case 6: rgba = Pack(x >> 16 & 0xFF, x >> 8 & 0xFF, x & 0xFF, 255); return true;
                    case 8: rgba = Pack(x >> 24 & 0xFF, x >> 16 & 0xFF, x >> 8 & 0xFF, x & 0xFF); return true;
                }
                return false;
            }
            foreach (var (name, c) in namedColors) if (v.Equals(name, StringComparison.OrdinalIgnoreCase)) { rgba = c; return true; }
            return false;
        }
        public static uint Pack(uint r, uint g, uint b, uint a) => r | g << 8 | b << 16 | a << 24;

        // ======================================================================= layout
        /// <summary>
        /// Lays out <paramref name="text"/> in the box (x, y = bottom-left; local units). maxWidth/Height may be
        /// float.PositiveInfinity for measuring. Fills Quads/Lines and the size results.
        /// </summary>
        public void Layout(string text, ITextFont font, TextSettings s, float boxX, float boxY, float boxW, float boxH)
        {
            Parse(text, s);
            quadCount = 0; lineCount = 0; Truncated = false;
            PreferredWidth = PreferredHeight = 0;
            BoundsMinX = BoundsMinY = BoundsMaxX = BoundsMaxY = 0;
            FontSizeUsed = s.FontSize;
            if (font == null) return;
            if (charCount == 0)
            {
                // TMP reports an empty text's height as one line? it reports 0. Keep 0.
                return;
            }

            float size = s.FontSize;
            if (s.AutoSize && !float.IsInfinity(boxW) && !float.IsInfinity(boxH))
            {
                float lo = s.FontSizeMin, hi = Math.Max(s.FontSizeMin, s.FontSizeMax);
                if (!Fits(font, s, hi, boxW, boxH))
                {
                    for (int it = 0; it < 10; it++)
                    {
                        float mid = (lo + hi) * 0.5f;
                        if (Fits(font, s, mid, boxW, boxH)) lo = mid; else hi = mid;
                    }
                    size = (float)Math.Floor(lo * 10f) / 10f; // TMP rounds auto-sized fonts to 0.1? close enough
                    if (size < s.FontSizeMin) size = s.FontSizeMin;
                }
                else size = hi;
            }
            FontSizeUsed = size;
            Run(font, s, size, boxX, boxY, boxW, boxH, emit: true);
        }

        bool Fits(ITextFont font, TextSettings s, float size, float w, float h)
        {
            Run(font, s, size, 0, 0, w, h, emit: false);
            return PreferredHeight <= h + 0.01f && (s.Wrap || PreferredWidth <= w + 0.01f) && !Truncated;
        }

        float CharSize(in PChar c, float baseSize)
        {
            float sz = (c.SizeAbs > 0 ? c.SizeAbs : baseSize) + c.SizeAdd;
            sz *= c.SizeMul;
            if ((c.Style & (TextStyle.Superscript | TextStyle.Subscript)) != 0) sz *= 0.5f;
            return sz;
        }

        static float Em(float v, float size) => v < 0 ? -v : v * size;   // negative = pixels

        struct GlyphPlace { public bool Has; public GlyphMetrics G; public float Scale, Adv, Left, Right; }

        GlyphPlace Measure(ITextFont font, in PChar c, float baseSize, TextSettings s, uint prevGlyph, out uint glyphIndex)
        {
            var gp = new GlyphPlace();
            float size = CharSize(c, baseSize);
            float scale = size / font.PointSize * font.FaceScale;
            float em = size * 0.01f;
            glyphIndex = 0;
            uint code = c.Code;
            if (code == '\t')
            {
                gp.Scale = scale;
                gp.Adv = font.TabWidth * scale * 4f;
                return gp;
            }
            if (code == 0x200B || code == '\n') return gp;
            if (!font.TryGetGlyph(code, out var g))
            {
                if (code != 0xA0 && code != ' ' && ReportGlyph(code)) Report($"glyph U+{code:X4}");
                if (!font.TryGetGlyph(0x25A1, out g) && !font.TryGetGlyph(' ', out g)) return gp;
            }
            glyphIndex = g.GlyphIndex;
            float gs = scale * (g.Scale == 0 ? 1 : g.Scale);
            gp.Has = g.Width > 0 && g.Height > 0;
            gp.G = g;
            gp.Scale = gs;
            gp.Left = g.BearingX * gs;
            gp.Right = (g.BearingX + g.Width) * gs;
            float adv = g.Advance * gs;
            float kern = 0;
            if (s.Kerning && prevGlyph != 0) kern = font.GetKerning(prevGlyph, g.GlyphIndex) * gs;
            if (c.MSpace != 0)
            {
                float m = Em(c.MSpace, size);
                // monospace: centre the glyph in the fixed cell
                float shift = (m - adv) * 0.5f;
                gp.Left += shift; gp.Right += shift;
                adv = m; kern = 0;
            }
            float extra = s.CharacterSpacing + font.NormalSpacingOffset;
            if ((c.Style & TextStyle.Bold) != 0) extra += font.BoldSpacing;
            adv += extra * em + Em(c.CSpace, size) + kern;
            if (code == ' ' || code == 0xA0) adv += s.WordSpacing * em;
            gp.Adv = adv;
            return gp;
        }

        static bool IsWhite(uint c) => c == ' ' || c == '\t' || c == 0x200B || c == 0x3000;
        static bool IsBreakAfter(uint c) => c == ' ' || c == '\t' || c == 0x200B || c == '-' || c == 0x2014 || c == 0x2013 || c == 0x3000;

        void EnsureLines(int n)
        {
            if (lineStarts.Length >= n) return;
            int m = Math.Max(n, lineStarts.Length * 2);
            Array.Resize(ref lineStarts, m); Array.Resize(ref lineEnds, m); Array.Resize(ref lineEllipsis, m);
        }

        void Run(ITextFont font, TextSettings s, float size, float boxX, float boxY, float boxW, float boxH, bool emit)
        {
            quadCount = 0; lineCount = 0; Truncated = false;
            bool wrap = s.Wrap && !float.IsInfinity(boxW);
            float maxW = boxW;

            // ---- pass 1: line ranges
            int nLines = 0;
            int lineStart = 0;
            float x = 0;
            int lastBreak = -1;
            uint prevGlyph = 0;
            for (int i = 0; i < charCount; i++)
            {
                ref var c = ref chars[i];
                if (c.Code == '\n')
                {
                    AddLine(lineStart, i); lineStart = i + 1; x = 0; lastBreak = -1; prevGlyph = 0;
                    continue;
                }
                var gp = Measure(font, c, size, s, prevGlyph, out prevGlyph);
                if (wrap && !c.NoBreak && i > lineStart && !IsWhite(c.Code) && x + (gp.Has ? gp.Right : gp.Adv) > maxW + 0.001f)
                {
                    if (lastBreak >= lineStart)
                    {
                        int end = lastBreak + 1;
                        AddLine(lineStart, end);
                        i = lastBreak;              // resume after the break
                        lineStart = end;
                    }
                    else
                    {
                        AddLine(lineStart, i);
                        lineStart = i;
                        i--;
                    }
                    // skip whitespace at the start of the wrapped line
                    while (lineStart < charCount && IsWhite(chars[lineStart].Code)) { lineStart++; if (i < lineStart - 1) i = lineStart - 1; }
                    x = 0; lastBreak = -1; prevGlyph = 0;
                    continue;
                }
                x += gp.Adv;
                if (IsBreakAfter(c.Code) && !c.NoBreak) lastBreak = i;
            }
            AddLine(lineStart, charCount);

            void AddLine(int a, int b)
            {
                EnsureLines(nLines + 1);
                lineStarts[nLines] = a; lineEnds[nLines] = b; lineEllipsis[nLines] = false; nLines++;
            }

            // ---- pass 2: line metrics (ascender/descender/width) and vertical placement
            if (lines.Length < nLines + 1) Array.Resize(ref lines, Math.Max(nLines + 1, lines.Length * 2));
            float baseline = 0, top = 0;
            float maxLineW = 0;
            float lineSpacingPx = s.LineSpacing * size * 0.01f;
            for (int li = 0; li < nLines; li++)
            {
                float asc = 0, desc = 0, lh = 0; bool any = false;
                for (int i = lineStarts[li]; i < lineEnds[li]; i++)
                {
                    ref var c = ref chars[i];
                    float cs = CharSize(c, size), sc = cs / font.PointSize * font.FaceScale;
                    float a = font.Ascender * sc, d = font.Descender * sc;
                    float shift = VShift(font, c, size, sc);
                    a += shift; d += shift;
                    if (!any || a > asc) asc = a;
                    if (!any || d < desc) desc = d;
                    float l = c.LineHeight >= 0 ? Em(c.LineHeight, cs) : font.LineHeight * sc;
                    if (!any || l > lh) lh = l;
                    any = true;
                }
                if (!any)
                {
                    // empty line: the size in force at the line break
                    int at = Math.Min(lineStarts[li], charCount - 1);
                    float cs = at >= 0 ? CharSize(chars[at], size) : size, sc = cs / font.PointSize * font.FaceScale;
                    asc = font.Ascender * sc; desc = font.Descender * sc; lh = font.LineHeight * sc;
                }
                if (li == 0) baseline = -asc;
                else
                {
                    ref var prev = ref lines[li - 1];
                    float gap = lh - (asc - desc);
                    float step = Math.Max(asc - prev.Descender + gap, 0) + lineSpacingPx;
                    // paragraph spacing after a hard break
                    if (lineStarts[li] > 0 && chars[lineStarts[li] - 1].Code == '\n') step += s.ParagraphSpacing * size * 0.01f;
                    baseline = prev.Baseline - step;
                }
                lines[li] = new TextLineInfo { FirstChar = lineStarts[li], LastChar = lineEnds[li] - 1, Ascender = asc, Descender = desc, Baseline = baseline };
                float w = LineWidth(font, s, size, lineStarts[li], lineEnds[li], false);
                lines[li].Width = w;
                if (w > maxLineW) maxLineW = w;
            }
            lineCount = nLines;

            // ---- overflow
            int visibleLines = nLines;
            if ((s.Overflow == TextOverflow.Ellipsis || s.Overflow == TextOverflow.Truncate) && !float.IsInfinity(boxH))
            {
                for (int li = 0; li < nLines; li++)
                    if (-(lines[li].Baseline + lines[li].Descender) > boxH + 0.01f) { visibleLines = Math.Max(li, 1); break; }
                if (visibleLines < nLines)
                {
                    Truncated = true;
                    if (s.Overflow == TextOverflow.Ellipsis) lineEllipsis[visibleLines - 1] = true;
                }
            }
            if (s.Overflow == TextOverflow.Ellipsis && !float.IsInfinity(boxW))
                for (int li = 0; li < visibleLines; li++)
                    if (lines[li].Width > boxW + 0.01f) { lineEllipsis[li] = true; Truncated = true; }
            lineCount = visibleLines;

            maxLineW = 0;
            for (int li = 0; li < lineCount; li++)
            {
                if (lineEllipsis[li]) lines[li].Width = FitEllipsis(font, s, size, li, boxW);
                if (lines[li].Width > maxLineW) maxLineW = lines[li].Width;
            }
            PreferredWidth = maxLineW;
            PreferredHeight = lineCount > 0 ? -(lines[lineCount - 1].Baseline + lines[lineCount - 1].Descender) : 0;
            if (!emit) return;

            // ---- pass 3: emit quads
            float blockTop;
            float boxTop = boxY + boxH;
            switch (s.VAlign)
            {
                default:
                case TextVAlign.Top: blockTop = boxTop; break;
                case TextVAlign.Middle: blockTop = boxY + (boxH + PreferredHeight) * 0.5f; break;
                case TextVAlign.Bottom: blockTop = boxY + PreferredHeight; break;
                case TextVAlign.Baseline: blockTop = boxY + boxH * 0.5f + (lineCount > 0 ? lines[0].Ascender : 0); break;
                case TextVAlign.Capline:
                    {
                        float cap = font.CapLine * size / font.PointSize * font.FaceScale;
                        blockTop = boxY + boxH * 0.5f + (lineCount > 0 ? lines[0].Ascender : 0) - cap * 0.5f; break;
                    }
                case TextVAlign.Geometry: blockTop = boxTop; break;   // corrected after emission
            }
            if (float.IsInfinity(boxH) || float.IsNaN(blockTop)) blockTop = boxY + (float.IsInfinity(boxH) ? 0 : boxH);
            float pad = s.Padding >= 0 ? Math.Min(s.Padding, font.AtlasPadding) : font.AtlasPadding;
            float invW = 1f / Math.Max(1, font.AtlasWidth), invH = 1f / Math.Max(1, font.AtlasHeight);
            float italic = font.ItalicStyle * 0.01f;
            bool first = true;
            for (int li = 0; li < lineCount; li++)
            {
                ref var line = ref lines[li];
                float lineW = line.Width;
                float avail = float.IsInfinity(boxW) ? lineW : boxW;
                float ox = 0, justifyExtra = 0;
                int spaces = 0;
                switch (s.HAlign)
                {
                    case TextHAlign.Center: case TextHAlign.Geometry: ox = (avail - lineW) * 0.5f; break;
                    case TextHAlign.Right: ox = avail - lineW; break;
                    case TextHAlign.Justified:
                    case TextHAlign.Flush:
                        {
                            bool lastOfPara = li == lineCount - 1 || (line.LastChar + 1 < charCount && chars[line.LastChar + 1].Code == '\n') || lineEnds[li] >= charCount;
                            if (s.HAlign == TextHAlign.Flush || !lastOfPara)
                            {
                                int last = TrimEnd(lineStarts[li], lineEnds[li]);
                                for (int i = lineStarts[li]; i < last; i++) if (chars[i].Code == ' ') spaces++;
                                if (spaces > 0) justifyExtra = (avail - lineW) / spaces;
                            }
                            break;
                        }
                }
                if (float.IsInfinity(boxW)) ox = 0;
                line.OffsetX = ox;
                line.FirstQuad = quadCount;
                float penX = boxX + ox, by = blockTop + line.Baseline;
                uint prev = 0;
                int lastVisible = lineEllipsis[li] ? ellipsisCut : TrimEnd(lineStarts[li], lineEnds[li]);
                for (int i = lineStarts[li]; i < lastVisible; i++)
                {
                    ref var c = ref chars[i];
                    var gp = Measure(font, c, size, s, prev, out prev);
                    if (gp.Has) EmitGlyph(font, c, gp, penX, by, size, pad, invW, invH, italic, i, li, ref first);
                    penX += gp.Adv;
                    if (c.Code == ' ' && justifyExtra > 0) penX += justifyExtra;
                }
                if (lineEllipsis[li] && lastVisible > 0)
                {
                    var ec = chars[Math.Max(lineStarts[li], lastVisible - 1)];
                    ec.Code = font.TryGetGlyph(0x2026, out _) ? 0x2026u : '.';
                    int reps = ec.Code == 0x2026 ? 1 : 3;
                    for (int r = 0; r < reps; r++)
                    {
                        var gp = Measure(font, ec, size, s, 0, out _);
                        if (gp.Has) EmitGlyph(font, ec, gp, penX, by, size, pad, invW, invH, italic, lastVisible - 1, li, ref first);
                        penX += gp.Adv;
                    }
                }
                line.QuadCount = quadCount - line.FirstQuad;
            }

            // geometry alignment: shift by the glyph bounds
            if (quadCount > 0 && (s.HAlign == TextHAlign.Geometry || s.VAlign == TextVAlign.Geometry))
            {
                float dx = 0, dy = 0;
                if (s.HAlign == TextHAlign.Geometry && !float.IsInfinity(boxW))
                    dx = boxX + (boxW - (BoundsMaxX - BoundsMinX)) * 0.5f - BoundsMinX;
                if (s.VAlign == TextVAlign.Geometry && !float.IsInfinity(boxH))
                    dy = boxY + (boxH - (BoundsMaxY - BoundsMinY)) * 0.5f - BoundsMinY;
                if (dx != 0 || dy != 0)
                {
                    for (int q = 0; q < quadCount; q++) { quads[q].X0 += dx; quads[q].X1 += dx; quads[q].Y0 += dy; quads[q].Y1 += dy; }
                    BoundsMinX += dx; BoundsMaxX += dx; BoundsMinY += dy; BoundsMaxY += dy;
                }
            }
        }

        int ellipsisCut;

        float VShift(ITextFont font, in PChar c, float size, float sc)
        {
            float shift = Em(c.VOffset, CharSize(c, size));
            if ((c.Style & TextStyle.Superscript) != 0) shift += font.SuperscriptOffset * (sc * 2f);
            else if ((c.Style & TextStyle.Subscript) != 0) shift += font.SubscriptOffset * (sc * 2f);
            return shift;
        }

        int TrimEnd(int a, int b)
        {
            while (b > a && (IsWhite(chars[b - 1].Code) || chars[b - 1].Code == '\n')) b--;
            return b;
        }

        float LineWidth(ITextFont font, TextSettings s, float size, int a, int b, bool _)
        {
            b = TrimEnd(a, b);
            float x = 0, right = 0; uint prev = 0;
            for (int i = a; i < b; i++)
            {
                var gp = Measure(font, chars[i], size, s, prev, out prev);
                float r = x + (gp.Has ? Math.Max(gp.Right, gp.Adv) : gp.Adv);
                if (i == b - 1) right = Math.Max(right, gp.Has ? Math.Max(x + gp.Right, x + gp.Adv) : x + gp.Adv);
                else right = Math.Max(right, r);
                x += gp.Adv;
            }
            return Math.Max(right, 0);
        }

        /// <summary>Cuts line li so that it plus an ellipsis fits maxW; sets ellipsisCut; returns the new width.</summary>
        float FitEllipsis(ITextFont font, TextSettings s, float size, int li, float maxW)
        {
            int a = lineStarts[li], b = TrimEnd(a, lineEnds[li]);
            var ec = b > a ? chars[b - 1] : (charCount > 0 ? chars[0] : default);
            bool hasEll = font.TryGetGlyph(0x2026, out _);
            ec.Code = hasEll ? 0x2026u : '.';
            float ellW = Measure(font, ec, size, s, 0, out _).Adv * (hasEll ? 1 : 3);
            if (float.IsInfinity(maxW)) maxW = float.MaxValue;
            int cut = b;
            while (cut > a && LineWidth(font, s, size, a, cut, false) + ellW > maxW + 0.01f) cut--;
            cut = TrimEnd(a, cut);
            ellipsisCut = cut;
            lineEnds[li] = cut;
            return LineWidth(font, s, size, a, cut, false) + ellW;
        }

        void EmitGlyph(ITextFont font, in PChar c, in GlyphPlace gp, float penX, float baselineY, float size, float pad,
                       float invW, float invH, float italic, int charIndex, int line, ref bool first)
        {
            if (quadCount == quads.Length) Array.Resize(ref quads, quads.Length * 2);
            var g = gp.G;
            float sc = gp.Scale;
            float shift = VShift(font, c, size, CharSize(c, size) / font.PointSize * font.FaceScale);
            float x0 = penX + gp.Left - pad * sc, x1 = penX + gp.Right + pad * sc;
            float y1 = baselineY + shift + (g.BearingY + pad) * sc, y0 = baselineY + shift + (g.BearingY - g.Height - pad) * sc;
            ref var q = ref quads[quadCount++];
            q.X0 = x0; q.Y0 = y0; q.X1 = x1; q.Y1 = y1;
            if ((c.Style & TextStyle.Italic) != 0)
            {
                q.ShearTop = italic * (g.BearingY + pad) * sc;
                q.ShearBottom = italic * (g.BearingY - g.Height - pad) * sc;
            }
            else q.ShearTop = q.ShearBottom = 0;
            q.U0 = (g.AtlasX - pad) * invW; q.V0 = (g.AtlasY - pad) * invH;
            q.U1 = (g.AtlasX + g.AtlasW + pad) * invW; q.V1 = (g.AtlasY + g.AtlasH + pad) * invH;
            q.Color = c.Color;
            q.SdfScale = (c.Style & TextStyle.Bold) != 0 ? -sc : sc;
            q.CharIndex = c.Src; q.Line = line;
            float bx0 = penX + gp.Left, bx1 = penX + gp.Right, by0 = baselineY + shift + (g.BearingY - g.Height) * sc, by1 = baselineY + shift + g.BearingY * sc;
            if (first) { BoundsMinX = bx0; BoundsMaxX = bx1; BoundsMinY = by0; BoundsMaxY = by1; first = false; }
            else
            {
                if (bx0 < BoundsMinX) BoundsMinX = bx0; if (bx1 > BoundsMaxX) BoundsMaxX = bx1;
                if (by0 < BoundsMinY) BoundsMinY = by0; if (by1 > BoundsMaxY) BoundsMaxY = by1;
            }
        }
    }
}
