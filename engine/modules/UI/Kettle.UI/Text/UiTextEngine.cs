#nullable disable
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.Json.Serialization;

namespace Kettle.GameUI
{
    public enum UiTextAlign : byte { Left, Center, Right }

    /// <summary>How text looks: plain data (editable live, loadable from JSON). Outline, shadow and glow are
    /// properties here, not material variants.</summary>
    public sealed class UiTextStyle
    {
        [JsonIgnore] public UiFontFamily Font;
        /// <summary>Family name, resolved through <see cref="UiTextEngine.Families"/> when <see cref="Font"/> is null.</summary>
        public string FontName;
        public float Size = 16f;
        public UiColor Color = UiColor.White;
        /// <summary>Multiplier of the font's natural line height.</summary>
        public float LineHeight = 1f;
        public float LetterSpacing;
        public UiTextAlign Align;
        public bool Wrap = true;
        /// <summary>0 = unlimited.</summary>
        public int MaxLines;
        /// <summary>Cut with "…" when the text doesn't fit (MaxLines, or one unwrapped line wider than the box).</summary>
        public bool Ellipsis = true;
        public float OutlineWidth;
        public UiColor OutlineColor = UiColor.Black;
        public UiColor ShadowColor;
        public Vector2 ShadowOffset = new Vector2(0, 2);
        /// <summary>Shadow softness in px (soft shadows use the distance field); a glow is a shadow with no offset.</summary>
        public float ShadowBlur;
        /// <summary>Always use distance-field glyphs (else small plain text is rasterised at its exact size).</summary>
        public bool ForceSdf;
        /// <summary>Markup: &lt;color=#rrggbb[aa]&gt;…&lt;/color&gt; and inline icons &lt;icon=name&gt; (registered with
        /// <see cref="UiTextEngine.RegisterIcon"/>; they sit in the line like a glyph and wrap with it).</summary>
        public bool RichText;
        /// <summary>A slanted (synthetic italic) face: each glyph sheared right by this much per unit of height above
        /// its baseline, as TextMesh Pro draws italic (0 = upright).</summary>
        public float Slant;
        /// <summary>A thickened (synthetic bold) face: each glyph's edge moved out by this many ems, as TextMesh Pro
        /// draws bold from a regular face (drawn from distance fields; 0 = as the font draws it).</summary>
        public float Embolden;

        public UiTextStyle Clone() => (UiTextStyle)MemberwiseClone();
    }

    /// <summary>A shaped glyph, positioned relative to the text's top-left (Y = its line's baseline), before alignment.</summary>
    public struct UiGlyph
    {
        public float X, Y;
        public int GlyphId;
        public byte FontIndex;
        public byte Line;
        public bool Invisible;   // spaces, line breaks
        public short Icon;       // index into the text's icons, -1 = none
        public uint Color;       // rich-text colour, 0 = the style's
        internal int Slot, SlotGen;
        internal float SlotSize;
        internal byte SlotMode;
    }

    public struct UiTextLine { public int Start, Count; public float Width; }

    /// <summary>Text shaped once (HarfBuzz, with the family's fallback chain), wrapped and measured; cached by the engine
    /// until unused for a while. Drawing it allocates nothing.</summary>
    public sealed class UiShapedText
    {
        public string Text { get; internal set; }
        internal UiGlyph[] Glyphs;
        internal UiTextLine[] Lines;
        public int GlyphCount { get; internal set; }
        public int LineCount { get; internal set; }
        public float Width { get; internal set; }
        public float Height { get; internal set; }
        /// <summary>The widest unbreakable piece (longest word; one character in CJK): the narrowest it can wrap to.</summary>
        public float MinWidth { get; internal set; }
        /// <summary>The width it was wrapped to (0 = none).</summary>
        public float MaxWidth { get; internal set; }
        public float Size { get; internal set; }
        public float LineHeight { get; internal set; }
        public bool Truncated { get; internal set; }
        internal UiFontFamily Family;
        internal UiIcon[] Icons;
        internal int LastUsed;
    }

    /// <summary>A picture that can sit in a line of text (a button prompt, a currency mark): part of a texture,
    /// sized relative to the font size.</summary>
    public sealed class UiIcon
    {
        public string Name;
        public GpuTexture Texture;
        public Vector4 Uv = new Vector4(0, 0, 1, 1);
        /// <summary>Width / height.</summary>
        public float Aspect = 1;
        /// <summary>Height relative to the font size.</summary>
        public float Scale = 1.1f;
        /// <summary>Tinted with the text colour (monochrome icons) or drawn as is.</summary>
        public bool Tinted;
        public bool Premultiplied;
    }

    /// <summary>Fonts, shaping, the glyph atlas and the shaped-text cache. One per UI (shared by canvases).</summary>
    public sealed class UiTextEngine : IDisposable
    {
        public readonly GlyphAtlas Atlas;
        public readonly Dictionary<string, UiFontFamily> Families = new Dictionary<string, UiFontFamily>(StringComparer.OrdinalIgnoreCase);
        public UiFontFamily DefaultFamily;
        /// <summary>Plain text at or below this pixel size is rasterised at its exact size; above, distance fields.</summary>
        public float RasterMaxSize = 30f;
        /// <summary>Coverage contrast for rasterised text (compensates for blending in linear light; 1 = none).</summary>
        public float RasterGamma = 1.35f;
        /// <summary>Comparison / debugging: draw distance-field text from the true-distance channel alone (a plain
        /// single-channel SDF, corners rounded) instead of the multi-channel median.</summary>
        public bool TrueDistanceOnly;
        public int Frame { get; private set; }
        public int CacheCount => cache.Count;

        readonly Dictionary<TextKey, UiShapedText> cache = new Dictionary<TextKey, UiShapedText>(256, new TextKeyComparer());
        readonly List<TextKey> evict = new List<TextKey>(1024);
        // scratch (grown on cache misses only)
        int[] cps = new int[256];
        byte[] cpFont = new byte[256];
        uint[] cpColor = new uint[256];
        short[] cpIcon = new short[256];
        readonly List<UiIcon> iconList = new List<UiIcon>();
        readonly uint[] colorStack = new uint[16];
        Raw[] raw = new Raw[256];
        int rawCount;

        struct Raw { public int Gid, Cluster; public float X, Adv, Dx, Dy; public byte Font; }

        public UiTextEngine(UiFontFamily defaultFamily = null, int atlasSize = 2048)
        {
            Atlas = new GlyphAtlas(atlasSize);
            DefaultFamily = defaultFamily;
            if (defaultFamily != null) Families[defaultFamily.Name] = defaultFamily;
        }

        public void Add(UiFontFamily family) => Families[family.Name] = family;

        readonly Dictionary<string, UiIcon> icons = new Dictionary<string, UiIcon>(StringComparer.OrdinalIgnoreCase);
        public void RegisterIcon(UiIcon icon) => icons[icon.Name] = icon;

        UiFontFamily Resolve(UiTextStyle st)
        {
            if (st.Font != null) return st.Font;
            if (st.FontName != null && Families.TryGetValue(st.FontName, out var f)) { st.Font = f; return f; }
            return DefaultFamily;
        }

        /// <summary>Call once per frame: drops shaped text unused for ~4 seconds.</summary>
        public void NewFrame()
        {
            Frame++;
            if ((Frame & 63) != 0) return;
            evict.Clear();
            foreach (var kv in cache) if (Frame - kv.Value.LastUsed > 240) evict.Add(kv.Key);
            foreach (var k in evict) cache.Remove(k);
        }

        // ------------------------------------------------------------------ cache

        readonly struct TextKey
        {
            public readonly string Text; public readonly UiFontFamily Family;
            public readonly float Size, Spacing, LineHeight, MaxWidth; public readonly int MaxLines; public readonly bool Ellipsis, Wrap, Rich;
            public TextKey(string t, UiFontFamily f, UiTextStyle s, float maxWidth)
            {
                Text = t; Family = f; Size = s.Size; Spacing = s.LetterSpacing; LineHeight = s.LineHeight;
                MaxWidth = maxWidth; MaxLines = s.MaxLines; Ellipsis = s.Ellipsis; Wrap = s.Wrap; Rich = s.RichText;
            }
        }
        sealed class TextKeyComparer : IEqualityComparer<TextKey>
        {
            public bool Equals(TextKey a, TextKey b) => a.Family == b.Family && a.Size == b.Size && a.MaxWidth == b.MaxWidth && a.Spacing == b.Spacing
                && a.LineHeight == b.LineHeight && a.MaxLines == b.MaxLines && a.Ellipsis == b.Ellipsis && a.Wrap == b.Wrap && a.Rich == b.Rich && string.Equals(a.Text, b.Text);
            public int GetHashCode(TextKey k) => HashCode.Combine(k.Text.GetHashCode(), k.Size, k.MaxWidth, k.Family);
        }

        /// <summary>Shapes (or finds cached) text. maxWidth &gt; 0 wraps to it (if the style wraps) or ellipsizes a single
        /// line to it. Widths are rounded up to whole pixels for the cache key.</summary>
        public UiShapedText Shape(string text, UiTextStyle style, float maxWidth = 0)
        {
            text ??= "";
            var fam = Resolve(style);
            if (fam == null) throw new InvalidOperationException("UiTextEngine: no font (set DefaultFamily)");
            maxWidth = maxWidth > 0 ? MathF.Ceiling(maxWidth) : 0;
            var key = new TextKey(text, fam, style, maxWidth);
            if (cache.TryGetValue(key, out var t)) { t.LastUsed = Frame; return t; }
            t = Build(text, fam, style, maxWidth);
            t.LastUsed = Frame;
            cache[key] = t;
            return t;
        }

        /// <summary>Measures without wrapping constraints beyond maxWidth (cached like Shape).</summary>
        public Vector2 Measure(string text, UiTextStyle style, float maxWidth = 0)
        {
            var t = Shape(text, style, maxWidth);
            return new Vector2(t.Width, t.Height);
        }

        static bool IsSpace(int c) => c == ' ' || c == '\t' || c == 0x3000 || c == 0xA0;
        static bool IsCjk(int c) => (c >= 0x2E80 && c <= 0x9FFF) || (c >= 0xF900 && c <= 0xFAFF) || (c >= 0xFF00 && c <= 0xFFEF) || (c >= 0x20000 && c <= 0x2FFFF);
        // characters a line must not start with / end with (basic kinsoku)
        static bool NoLineStart(int c) => c == '、' || c == '。' || c == '，' || c == '．' || c == '」' || c == '』' || c == '）' || c == ')' || c == '！' || c == '？'
            || c == 'ー' || c == 'ゃ' || c == 'ゅ' || c == 'ょ' || c == 'っ' || c == 'ャ' || c == 'ュ' || c == 'ョ' || c == 'ッ' || c == '・' || c == ',' || c == '.' || c == '!' || c == '?';
        static bool NoLineEnd(int c) => c == '「' || c == '『' || c == '（' || c == '(';

        UiShapedText Build(string text, UiFontFamily fam, UiTextStyle st, float maxWidth)
        {
            // 1. code points and the face for each (fallback chain; spaces and shared punctuation stay with the run)
            int n = 0;
            if (cps.Length < text.Length + 1) { cps = new int[text.Length * 2]; cpFont = new byte[text.Length * 2]; cpColor = new uint[text.Length * 2]; cpIcon = new short[text.Length * 2]; }
            iconList.Clear();
            int colorDepth = 0; uint color = 0;
            for (int i = 0; i < text.Length; i++)
            {
                int c = text[i];
                if (st.RichText && c == '<')
                {
                    int close = text.IndexOf('>', i);
                    if (close > i)
                    {
                        var tag = text.AsSpan(i + 1, close - i - 1).Trim();
                        if (tag.StartsWith("color=", StringComparison.OrdinalIgnoreCase) || tag.StartsWith("c=", StringComparison.OrdinalIgnoreCase))
                        {
                            if (colorDepth < colorStack.Length) colorStack[colorDepth++] = color;
                            color = UiColor.Hex(tag.Slice(tag.IndexOf('=') + 1).Trim().ToString()).Packed;
                            if (color == 0) color = 1;   // fully transparent black still counts as set
                            i = close; continue;
                        }
                        if (tag.Equals("/color", StringComparison.OrdinalIgnoreCase) || tag.Equals("/c", StringComparison.OrdinalIgnoreCase))
                        {
                            color = colorDepth > 0 ? colorStack[--colorDepth] : 0;
                            i = close; continue;
                        }
                        if (tag.StartsWith("icon=", StringComparison.OrdinalIgnoreCase))
                        {
                            if (icons.TryGetValue(tag.Slice(5).Trim().ToString(), out var icon))
                            {
                                cps[n] = 0xFFFC; cpColor[n] = color; cpIcon[n] = (short)iconList.Count; n++;
                                iconList.Add(icon);
                            }
                            i = close; continue;
                        }
                    }
                }
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) { c = char.ConvertToUtf32(text[i], text[i + 1]); i++; }
                cps[n] = c; cpColor[n] = color; cpIcon[n] = -1; n++;
            }
            byte cur = 0;
            for (int i = 0; i < n; i++)
            {
                int c = cps[i];
                byte f = 0;
                bool shared = c < 0x30 || IsSpace(c) || c == '\n';
                if (shared && fam.Fonts[cur].Has(c)) f = cur;
                else
                {
                    f = 0;
                    for (int k = 0; k < fam.Fonts.Length; k++) if (fam.Fonts[k].Has(c)) { f = (byte)k; break; }
                }
                cpFont[i] = f; cur = f;
            }

            // 2. shape each run
            rawCount = 0;
            float px = st.Size;
            float pen = 0;
            int runStart = 0;
            for (int i = 1; i <= n; i++)
            {
                if (i < n && cpFont[i] == cpFont[runStart]) continue;
                var font = fam.Fonts[cpFont[runStart]];
                float scale = px / font.UnitsPerEm;
                if (raw.Length < rawCount + (i - runStart)) Array.Resize(ref raw, (rawCount + i - runStart) * 2);
                int prevGid = 0;
                for (int c = runStart; c < i; c++)
                {
                    int gid = font.GlyphIndex(cps[c]);
                    if (prevGid != 0) { float k = font.Kern(prevGid, gid) * scale; raw[rawCount - 1].Adv += k; pen += k; }
                    ref var r = ref raw[rawCount++];
                    r.Gid = gid;
                    r.Cluster = c;
                    r.Font = cpFont[runStart];
                    r.Adv = font.Advance(gid, scale) + st.LetterSpacing;
                    short ic = cpIcon[r.Cluster];
                    if (ic >= 0) { var icon = iconList[ic]; r.Adv = px * icon.Scale * icon.Aspect + px * 0.12f + st.LetterSpacing; }
                    r.Dx = 0;
                    r.Dy = 0;
                    r.X = pen;
                    pen += r.Adv;
                    prevGid = gid;
                }
                runStart = i;
            }

            // longest unbreakable piece (for layout's minimum width)
            float minWidth = 0, word = 0;
            for (int i = 0; i < rawCount; i++)
            {
                int c = cps[raw[i].Cluster];
                if (IsSpace(c) || c == '\n') { word = 0; continue; }
                word += raw[i].Adv;
                minWidth = MathF.Max(minWidth, word);
                int next = i + 1 < rawCount ? cps[raw[i + 1].Cluster] : -1;
                if (c == '-' || c == '/' || ((IsCjk(c) || IsCjk(next)) && next >= 0 && !NoLineStart(next) && !NoLineEnd(c))) word = 0;
            }

            // 3. break into lines
            var prim = fam.Primary;
            float pscale = px / prim.UnitsPerEm;
            float natural = (prim.Ascent - prim.Descent + prim.LineGap) * pscale;
            float lineH = natural * st.LineHeight;
            float ascent = prim.Ascent * pscale + (lineH - natural) * 0.5f;
            bool wrap = st.Wrap && maxWidth > 0;
            var lines = new List<UiTextLine>(4);
            int lineStart = 0;
            while (lineStart < rawCount)
            {
                // skip leading spaces of wrapped lines
                if (lines.Count > 0 && lines[^1].Start + lines[^1].Count == lineStart)
                    while (lineStart < rawCount && IsSpace(cps[raw[lineStart].Cluster]) && cps[raw[lineStart].Cluster] != '\n') lineStart++;
                if (lineStart >= rawCount) break;
                float x0 = raw[lineStart].X;
                int lastBreak = -1, end = rawCount;
                bool hard = false;
                for (int i = lineStart; i < rawCount; i++)
                {
                    int c = cps[raw[i].Cluster];
                    if (c == '\n') { end = i; hard = true; break; }
                    float right = raw[i].X + raw[i].Adv - st.LetterSpacing - x0;   // as the line's width is measured: no spacing after the last letter
                    if (wrap && right > maxWidth + 0.01f && !IsSpace(c) && i > lineStart)
                    {
                        end = lastBreak >= lineStart ? lastBreak + 1 : i;
                        break;
                    }
                    int next = i + 1 < rawCount ? cps[raw[i + 1].Cluster] : -1;
                    bool canBreak = IsSpace(c) || c == '-' || c == '/' || ((IsCjk(c) || IsCjk(next)) && next >= 0 && !NoLineStart(next) && !NoLineEnd(c));
                    if (canBreak) lastBreak = i;
                }
                int count = end - lineStart;
                // width without trailing spaces
                int last = end - 1;
                while (last >= lineStart && IsSpace(cps[raw[last].Cluster])) last--;
                float w = last >= lineStart ? raw[last].X + raw[last].Adv - st.LetterSpacing - x0 : 0;
                lines.Add(new UiTextLine { Start = lineStart, Count = count, Width = w });
                lineStart = hard ? end + 1 : end;
                if (hard && lineStart >= rawCount) lines.Add(new UiTextLine { Start = rawCount, Count = 0, Width = 0 });
            }
            if (lines.Count == 0) lines.Add(new UiTextLine { Start = 0, Count = 0, Width = 0 });

            // 4. ellipsis
            bool truncated = false;
            int ellipsisLine = -1;
            if (st.MaxLines > 0 && lines.Count > st.MaxLines) { lines.RemoveRange(st.MaxLines, lines.Count - st.MaxLines); ellipsisLine = st.MaxLines - 1; truncated = true; }
            if (!wrap && maxWidth > 0) for (int l = 0; l < lines.Count; l++) if (lines[l].Width > maxWidth + 0.01f) { ellipsisLine = l; truncated = true; break; }
            int ellGid = 0; float ellAdv = 0; byte ellFont = 0;
            if (truncated && st.Ellipsis)
            {
                for (int k = 0; k < fam.Fonts.Length && ellGid == 0; k++)
                {
                    int g = fam.Fonts[k].GlyphIndex(0x2026);
                    if (g != 0) { ellGid = g; ellFont = (byte)k; ellAdv = fam.Fonts[k].Advance(g, px / fam.Fonts[k].UnitsPerEm); }
                }
                var ln = lines[ellipsisLine];
                float limit = maxWidth > 0 ? maxWidth : ln.Width + ellAdv;
                float x0 = ln.Count > 0 ? raw[ln.Start].X : 0;
                int cnt = ln.Count;
                while (cnt > 0)
                {
                    int i = ln.Start + cnt - 1;
                    float right = raw[i].X + raw[i].Adv - st.LetterSpacing - x0;   // as the line's width is measured: no spacing after the last letter
                    if (!IsSpace(cps[raw[i].Cluster]) && right + ellAdv <= limit) break;
                    cnt--;
                }
                float w = cnt > 0 ? raw[ln.Start + cnt - 1].X + raw[ln.Start + cnt - 1].Adv - x0 : 0;
                lines[ellipsisLine] = new UiTextLine { Start = ln.Start, Count = cnt, Width = w + ellAdv };
            }

            // 5. place
            int total = 0;
            foreach (var l in lines) total += l.Count;
            if (ellipsisLine >= 0 && st.Ellipsis) total++;
            var t = new UiShapedText
            {
                Text = text, Family = fam, Size = px, LineHeight = lineH, MaxWidth = maxWidth, Truncated = truncated,
                Glyphs = new UiGlyph[total], Lines = new UiTextLine[lines.Count], LineCount = lines.Count,
                Icons = iconList.Count > 0 ? iconList.ToArray() : null,
            };
            int o = 0; float width = 0;
            for (int l = 0; l < lines.Count; l++)
            {
                var ln = lines[l];
                float x0 = ln.Count > 0 ? raw[ln.Start].X : 0;
                float baseline = ascent + l * lineH;
                int start = o;
                for (int i = ln.Start; i < ln.Start + ln.Count; i++)
                {
                    ref var r = ref raw[i];
                    int c = cps[r.Cluster];
                    short ic = cpIcon[r.Cluster];
                    t.Glyphs[o++] = new UiGlyph { X = r.X - x0 + r.Dx, Y = baseline + r.Dy, GlyphId = r.Gid, FontIndex = r.Font, Line = (byte)Math.Min(l, 255),
                        Invisible = IsSpace(c) || c == '\n' || ic >= 0, Slot = -1, Icon = ic, Color = cpColor[r.Cluster] };
                }
                if (l == ellipsisLine && st.Ellipsis && ellGid != 0)
                    t.Glyphs[o++] = new UiGlyph { X = ln.Width - ellAdv, Y = baseline, GlyphId = ellGid, FontIndex = ellFont, Line = (byte)Math.Min(l, 255), Slot = -1, Icon = -1 };
                t.Lines[l] = new UiTextLine { Start = start, Count = o - start, Width = ln.Width };
                width = MathF.Max(width, ln.Width);
            }
            t.GlyphCount = o;
            t.Width = MathF.Ceiling(width);
            t.MinWidth = MathF.Ceiling(MathF.Min(minWidth, MathF.Max(width, minWidth)));
            t.Height = MathF.Ceiling(lines.Count * lineH);
            return t;
        }

        // ------------------------------------------------------------------ draw

        /// <summary>Emits glyph quads. boxWidth aligns lines (0 = the text's own width).</summary>
        internal void Draw(UiCanvas canvas, UiShapedText t, float x, float y, UiTextStyle st, UiColor color, float boxWidth = 0)
        {
            t.LastUsed = Frame;
            if (boxWidth <= 0) boxWidth = t.MaxWidth > 0 ? t.MaxWidth : t.Width;
            float s = canvas.Scale;
            float renderSize = t.Size * s;
            // raster only at the canvas's own scale (animated scaling would re-rasterise every frame)
            bool sdf = st.ForceSdf || st.OutlineWidth > 0 || st.Embolden > 0 || renderSize > RasterMaxSize || MathF.Abs(s - canvas.BaseScale) > 1e-3f;
            if (st.ShadowColor.IsVisible)
            {
                bool shadowSdf = sdf || st.ShadowBlur > 0;
                Emit(canvas, t, x + st.ShadowOffset.X, y + st.ShadowOffset.Y, st, st.ShadowColor.Packed, boxWidth, shadowSdf, st.OutlineWidth, st.ShadowColor.Packed, st.ShadowBlur);
            }
            Emit(canvas, t, x, y, st, color.Packed, boxWidth, sdf, st.OutlineWidth, st.OutlineColor.Packed, 0, main: true);
        }

        void Emit(UiCanvas canvas, UiShapedText t, float x, float y, UiTextStyle st, uint color, float boxWidth, bool sdf, float outline, uint outlineColor, float soft, bool main = false)
        {
            uint baseColor = color;
            var fam = t.Family;
            float s = canvas.Scale;
            float renderSize = t.Size * s;
            float k = renderSize / GlyphAtlas.SdfBaseSize;
            float inv = 1f / Atlas.Size;
            float align = st.Align == UiTextAlign.Center ? 0.5f : st.Align == UiTextAlign.Right ? 1f : 0f;
            int gen = Atlas.Generation;
            byte mode = (byte)(sdf ? 255 : 0);
            // synthetic bold: the face's own edge moved out, drawn as an outline of the glyph's colour (one added to
            // a real outline's width)
            float grow = sdf ? st.Embolden * t.Size : 0;
            bool growOnly = grow > 0 && outline <= 0;
            outline += grow;
            for (int l = 0; l < t.LineCount; l++)
            {
                ref var ln = ref t.Lines[l];
                float lx = x + (boxWidth - ln.Width) * align;
                if (align != 0) lx = MathF.Round(lx);
                for (int gi = ln.Start; gi < ln.Start + ln.Count; gi++)
                {
                    ref var g = ref t.Glyphs[gi];
                    if (g.Icon >= 0)
                    {
                        if (!main || t.Icons == null) continue;
                        var icon = t.Icons[g.Icon];
                        float h = t.Size * icon.Scale, w = h * icon.Aspect;
                        float top = y + g.Y - t.Size * 0.36f - h * 0.5f;
                        var tint = icon.Tinted ? new UiColor(g.Color != 0 ? g.Color : baseColor) : new UiColor(255, 255, 255, new UiColor(baseColor).A);
                        canvas.Image(icon.Texture, new UiRect(lx + g.X + t.Size * 0.06f, top, w, h), tint, default, icon.Uv, premultiplied: icon.Premultiplied);
                        continue;
                    }
                    if (g.Invisible) continue;
                    color = main && g.Color != 0 ? (g.Color == 1 ? 0 : MulAlpha(g.Color, baseColor)) : baseColor;
                    var font = fam.Fonts[g.FontIndex];
                    float sx = canvas.ToScreenX(lx + g.X), sy = canvas.ToScreenY(y + g.Y);
                    if (sdf)
                    {
                        if (g.Slot < 0 || g.SlotGen != gen || g.SlotMode != 255) { g.Slot = Atlas.Msdf(font, g.GlyphId); g.SlotGen = Atlas.Generation; g.SlotMode = 255; gen = Atlas.Generation; }
                        var a = Atlas[g.Slot];
                        if (a.W == 0) continue;
                        float x0 = sx + a.OffX * k, y0 = sy + a.OffY * k;
                        canvas.GlyphScreen(x0, y0, x0 + a.W * k, y0 + a.H * k, new Vector4(a.X * inv, a.Y * inv, (a.X + a.W) * inv, (a.Y + a.H) * inv),
                            color, true, new Vector4(GlyphAtlas.MsdfTexelsPerUnit, GlyphAtlas.TrueTexelsPerUnit, TrueDistanceOnly ? 1 : 0, sy), outline * s, growOnly ? color : outlineColor, soft * s, st.Slant);
                    }
                    else
                    {
                        float fx = MathF.Floor(sx);
                        int sub = Math.Min(GlyphAtlas.SubpixelSteps - 1, (int)((sx - fx) * GlyphAtlas.SubpixelSteps));
                        byte m = (byte)(1 + sub);
                        if (g.Slot < 0 || g.SlotGen != gen || g.SlotMode != m || g.SlotSize != renderSize)
                        { g.Slot = Atlas.Raster(font, g.GlyphId, renderSize, sub); g.SlotGen = Atlas.Generation; g.SlotMode = m; g.SlotSize = renderSize; gen = Atlas.Generation; }
                        var a = Atlas[g.Slot];
                        if (a.W == 0) continue;
                        float x0 = fx + a.OffX, y0 = MathF.Round(sy) + a.OffY;
                        canvas.GlyphScreen(x0, y0, x0 + a.W, y0 + a.H, new Vector4(a.X * inv, a.Y * inv, (a.X + a.W) * inv, (a.Y + a.H) * inv),
                            color, false, new Vector4(RasterGamma, 0, 0, MathF.Round(sy)), 0, 0, 0, st.Slant);
                    }
                }
            }
        }

        // a rich-text colour takes the style colour's alpha into account (fades, opacity)
        static uint MulAlpha(uint c, uint baseColor)
        {
            uint a = baseColor >> 24;
            if (a == 255) return c;
            return (c & 0x00FFFFFF) | (((c >> 24) * a / 255) << 24);
        }

        public void Dispose()
        {
            foreach (var f in Families.Values) foreach (var font in f.Fonts) font.Dispose();
        }
    }
}
