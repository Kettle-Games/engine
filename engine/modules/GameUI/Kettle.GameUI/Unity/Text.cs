using System.Numerics;
using System.Text;

namespace Kettle.GameUI;

/// <summary>TextMesh Pro's alignment: a horizontal part (the low byte) and a vertical part (the high byte).</summary>
public enum TextAlignmentOptions
{
    TopLeft = 257, Top = 258, TopRight = 260, TopJustified = 264, TopFlush = 272, TopGeoAligned = 290,
    Left = 513, Center = 514, Right = 516, Justified = 520, Flush = 528, CenterGeoAligned = 546,
    BottomLeft = 1025, Bottom = 1026, BottomRight = 1028, BottomJustified = 1032, BottomFlush = 1040, BottomGeoAligned = 1058,
    BaselineLeft = 2049, Baseline = 2050, BaselineRight = 2052, BaselineJustified = 2056, BaselineFlush = 2064, BaselineGeoAligned = 2082,
    MidlineLeft = 4097, Midline = 4098, MidlineRight = 4100, MidlineJustified = 4104, MidlineFlush = 4112, MidlineGeoAligned = 4130,
    CaplineLeft = 8193, Capline = 8194, CaplineRight = 8196, CaplineJustified = 8200, CaplineFlush = 8208, CaplineGeoAligned = 8226,
    Converted = 65535,
}

[Flags]
public enum FontStyles { Normal = 0, Bold = 1, Italic = 2, Underline = 4, LowerCase = 8, UpperCase = 16, SmallCaps = 32, Strikethrough = 64, Superscript = 128, Subscript = 256, Highlight = 512 }

public enum TextWrappingModes { NoWrap = 0, Normal = 1, PreserveWhitespace = 2, PreserveWhitespaceNoWrap = 3 }
public enum TextOverflowModes { Overflow = 0, Ellipsis = 1, Masking = 2, Truncate = 3, ScrollRect = 4, Page = 5, Linked = 6 }

/// <summary>
/// A TextMesh Pro font: its source font file (Kettle draws from the file, not TextMesh Pro's distance-field atlas) and
/// the face settings TextMesh Pro synthesises bold and italic with. A converted project's default font is a small
/// document, <c>{"kettle": "tmp-font", "source": "&lt;.ttf&gt;", "boldStyle", "boldSpacing", "italicStyle",
/// "normalSpacingOffset"}</c>, named by TMP Settings (<c>{"kettle": "tmp-settings", "defaultFontAsset": path}</c>, the
/// Resources name "TMP Settings"). With none, text is drawn in Kettle's own sans.
/// </summary>
public sealed class TMP_FontAsset
{
    public string name = "";
    /// <summary>Spacing added between every letter, in hundredths of an em.</summary>
    public float normalSpacingOffset;
    /// <summary>Synthetic bold's weight: how far the glyphs' edges move out (TextMesh Pro's distance-field dilation).</summary>
    public float boldStyle = 0.75f;
    /// <summary>Synthetic bold's extra spacing between letters, in hundredths of an em.</summary>
    public float boldSpacing = 7;
    /// <summary>Synthetic italic's shear, in hundredths (35: each glyph leans 0.35 of its height above the baseline).</summary>
    public float italicStyle = 35;
    internal string source;
    internal UiFontFamily family;
    public override string ToString() => $"{name} (TMP_FontAsset)";

    // TMP Settings as converted: the default font's path
    internal sealed class Settings { public string defaultFontAsset; public float defaultFontSize = 36; }

    /// <summary>Runtime.AssetLoaders' loader for converted TMP fonts and TMP Settings.</summary>
    internal static object Load(Runtime runtime, string path, Type type)
    {
        if (type != typeof(TMP_FontAsset) && type != typeof(Settings)) return null;
        if (runtime.ReadFile?.Invoke(path) is not { } bytes) return null;
        using var doc = System.Text.Json.JsonDocument.Parse(bytes);
        var root = doc.RootElement;
        string kind = root.TryGetProperty("kettle", out var k) ? k.GetString() : null;
        float F(string key, float fallback) => root.TryGetProperty(key, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Number ? v.GetSingle() : fallback;
        string S(string key) => root.TryGetProperty(key, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
        if (type == typeof(Settings))
            return kind == "tmp-settings" ? new Settings { defaultFontAsset = S("defaultFontAsset"), defaultFontSize = F("defaultFontSize", 36) } : null;
        if (kind != "tmp-font") return null;
        return new TMP_FontAsset
        {
            name = S("name") ?? System.IO.Path.GetFileNameWithoutExtension(path), source = S("source"),
            normalSpacingOffset = F("normalSpacingOffset", 0), boldStyle = F("boldStyle", 0.75f),
            boldSpacing = F("boldSpacing", 7), italicStyle = F("italicStyle", 35),
        };
    }
}

/// <summary>TextMesh Pro's project settings: the font new text gets (the project's TMP default, else Kettle's sans).</summary>
public static class TMP_Settings
{
    static TMP_FontAsset kettleSans = new() { name = "Kettle Sans" }, set;
    public static TMP_FontAsset defaultFontAsset
    {
        get => set ?? (GameUi.Current?.Drawer.TmpDefault ?? kettleSans);
        set => set = value;
    }
    public static float defaultFontSize { get; set; } = 36;
    public static bool enableWordWrapping { get; set; } = true;
    public static bool enableKerning { get; set; } = true;
}

/// <summary>
/// Text in a rectangle, with TextMesh Pro's API (written from its documentation), drawn with Kettle's own text
/// engine and fonts: size, colour, alignment, wrapping, ellipsis, bold and upper/lower case, margins and auto-sizing.
/// Rich-text tags are taken out rather than applied.
/// </summary>
public abstract class TMP_Text : Graphic
{
    /// <summary>What's saved (TextMesh Pro's own name for it); <see cref="text"/> reads it.</summary>
    [SerializeField] string m_text = "";
    public string text { get => m_text ??= ""; set { m_text = value ?? ""; shownFor = null; } }
    public float fontSize = 36;
    public FontStyles fontStyle;
    public TextAlignmentOptions alignment = TextAlignmentOptions.TopLeft;
    public TextWrappingModes textWrappingMode = TextWrappingModes.Normal;
    public bool enableWordWrapping { get => textWrappingMode is TextWrappingModes.Normal or TextWrappingModes.PreserveWhitespace; set => textWrappingMode = value ? TextWrappingModes.Normal : TextWrappingModes.NoWrap; }
    public TextOverflowModes overflowMode;
    public bool richText = true;
    public bool enableAutoSizing;
    public float fontSizeMin = 18, fontSizeMax = 72;
    /// <summary>Left, top, right, bottom.</summary>
    public Vector4 margin;
    public float characterSpacing;
    public float lineSpacing;
    public int maxVisibleCharacters = 99999;
    public TMP_FontAsset font { get; set; }
    /// <summary>The colour's alpha.</summary>
    public float alpha { get => color.a; set => color = new Color(color.r, color.g, color.b, value); }
    public Kettle.Render.Material fontSharedMaterial { get; set; }

    public void SetText(string value) => text = value;
    public void ForceMeshUpdate(bool ignoreActiveState = false, bool forceTextReparsing = false) { }

    // the string drawn: tags out and case applied, remade only when the text or style changes
    string shown, shownFor;
    FontStyles shownStyle;
    internal readonly UiTextStyle style = new() { Ellipsis = false };
    float autoSize = -1; Vector2 autoFor; string autoText;

    internal string Shown()
    {
        m_text ??= "";
        if (ReferenceEquals(shownFor, m_text) && shownStyle == fontStyle && shown != null) return shown;
        string s = richText && m_text.Contains('<') ? StripTags(m_text) : m_text;
        if ((fontStyle & FontStyles.UpperCase) != 0 || (fontStyle & FontStyles.SmallCaps) != 0) s = s.ToUpperInvariant();
        else if ((fontStyle & FontStyles.LowerCase) != 0) s = s.ToLowerInvariant();
        if (maxVisibleCharacters < s.Length) s = s[..Math.Max(0, maxVisibleCharacters)];
        shown = s; shownFor = m_text; shownStyle = fontStyle;
        return s;
    }

    static string StripTags(string s)
    {
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '<')
            {
                int close = s.IndexOf('>', i + 1);
                if (close > i && close - i < 64) { if (s.AsSpan(i, close - i + 1) is "<br>" or "<br/>") sb.Append('\n'); i = close; continue; }
            }
            sb.Append(s[i]);
        }
        return sb.ToString();
    }

    bool Wraps => textWrappingMode is TextWrappingModes.Normal or TextWrappingModes.PreserveWhitespace;

    /// <summary>Synthetic bold's edge offset in ems per unit of the font's boldStyle. TextMesh Pro dilates its
    /// distance field by boldStyle / 4 / 2 of its value range (scaled by about 0.9), a range of twice the gradient
    /// scale (10 texels) on an atlas sampled at 86 px an em (Liberation Sans SDF): 0.75 → ≈ 0.02 em each side.</summary>
    const float BoldEmPerStyle = 0.0262f;

    internal UiTextStyle Style(CanvasDrawer drawer, float size, float alpha)
    {
        bool bold = (fontStyle & FontStyles.Bold) != 0;
        // the project's TextMesh Pro font (a text's own font asset is the default in every Bards text), with TMP's
        // synthetic bold and italic; else Kettle's sans, bold from its bold face
        var tmp = drawer.TmpDefault;
        float spacing = characterSpacing;
        if (tmp?.family is { } family)
        {
            style.Font = family;
            style.Embolden = bold ? tmp.boldStyle * BoldEmPerStyle : 0;
            spacing += tmp.normalSpacingOffset + (bold ? tmp.boldSpacing : 0);
        }
        else
        {
            style.Font = drawer.Font(bold);
            style.Embolden = 0;
        }
        style.Slant = (fontStyle & FontStyles.Italic) != 0 ? (tmp?.italicStyle ?? 35) * 0.01f : 0;
        style.Size = size;
        style.Color = Ui(color, alpha);
        style.LetterSpacing = spacing * size * 0.01f;   // TMP's spacing is in hundredths of an em
        style.LineHeight = 1 + lineSpacing * 0.01f;
        style.Wrap = Wraps;
        style.Ellipsis = overflowMode == TextOverflowModes.Ellipsis;
        int h = (int)alignment & 0xFF;
        style.Align = (h & 2) != 0 ? UiTextAlign.Center : (h & 4) != 0 ? UiTextAlign.Right : UiTextAlign.Left;
        return style;
    }

    /// <summary>The size the text would take: unbounded, or wrapped in the given width.</summary>
    public Vector2 GetPreferredValues() => GetPreferredValues(m_text, 0, 0);
    public Vector2 GetPreferredValues(string value) => GetPreferredValues(value, 0, 0);
    public Vector2 GetPreferredValues(float width, float height) => GetPreferredValues(m_text, width, height);
    public Vector2 GetPreferredValues(string value, float width, float height)
    {
        var drawer = CanvasDrawer.For(this);
        if (drawer == null || string.IsNullOrEmpty(value)) return Vector2.Zero;
        var st = Style(drawer, fontSize, 1);
        float inner = width > 0 ? MathF.Max(0, width - margin.X - margin.Z) : 0;
        var m = drawer.Text.Measure(ReferenceEquals(value, m_text) ? Shown() : value, st, Wraps ? inner : 0);
        return new Vector2(m.X + margin.X + margin.Z, m.Y + margin.Y + margin.W);
    }

    public float preferredWidth => GetPreferredValues().X;
    public float preferredHeight => rectTransform is { } rt ? GetPreferredValues(rt.rect.width, 0).Y : GetPreferredValues().Y;

    internal override void Draw(UiCanvas canvas, UiRect r, float alpha, CanvasDrawer drawer)
    {
        if (string.IsNullOrEmpty(m_text)) return;
        var s = Shown();
        r = new UiRect(r.X + margin.X, r.Y + margin.Y, MathF.Max(0, r.W - margin.X - margin.Z), MathF.Max(0, r.H - margin.Y - margin.W));
        float size = enableAutoSizing ? AutoSize(drawer, s, r) : fontSize;
        var st = Style(drawer, size, alpha);
        if (!st.Color.IsVisible) return;
        bool clip = overflowMode is TextOverflowModes.Masking or TextOverflowModes.Truncate or TextOverflowModes.Ellipsis;
        var shaped = drawer.Text.Shape(s, st, st.Wrap || st.Ellipsis ? r.W : 0);
        if (shaped == null) return;
        int v = (int)alignment & 0xFF00;
        float y = v switch
        {
            256 => r.Y,                                               // top
            1024 => r.Bottom - shaped.Height,                         // bottom
            2048 => r.Bottom - shaped.Height,                         // baseline: near enough to the bottom
            8192 => r.Y,                                              // capline
            _ => r.Y + (r.H - shaped.Height) * 0.5f,                  // middle and midline
        };
        if (clip) canvas.PushClip(r);
        canvas.Text(shaped, r.X, y, st, default, r.W);
        if (clip) canvas.PopClip();
    }

    // the largest size between min and max that fits the rectangle, found once per text and size
    float AutoSize(CanvasDrawer drawer, string s, UiRect r)
    {
        var box = new Vector2(r.W, r.H);
        if (autoSize > 0 && autoFor == box && ReferenceEquals(autoText, s)) return autoSize;
        float lo = MathF.Max(1, fontSizeMin), hi = MathF.Max(lo, fontSizeMax);
        for (int i = 0; i < 8; i++)
        {
            float mid = (lo + hi) * 0.5f;
            var m = drawer.Text.Measure(s, Style(drawer, mid, 1), Wraps ? r.W : 0);
            if (m.X <= r.W + 0.5f && m.Y <= r.H + 0.5f) lo = mid; else hi = mid;
        }
        autoSize = lo; autoFor = box; autoText = s;
        return lo;
    }
}

/// <summary>TextMesh Pro's UI text.</summary>
public sealed class TextMeshProUGUI : TMP_Text { }

/// <summary>TextMesh Pro's text in the world. Kept for code that makes it; it isn't drawn yet. Its object has a
/// MeshRenderer, as in Unity, which scripts switch on and off to show it.</summary>
[RequireComponent(typeof(Kettle.Render.MeshRenderer))]
public sealed class TextMeshPro : TMP_Text
{
    /// <summary>Draw order among world-space renderers.</summary>
    public int sortingOrder { get; set; }
    public int sortingLayerID { get; set; }
    internal override void Draw(UiCanvas canvas, UiRect r, float alpha, CanvasDrawer drawer) { }
}
