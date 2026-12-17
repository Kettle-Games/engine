using Kettle;
using System;
using System.Text;
using Kettle.Compat;
using Kettle.UI;
using UnityEngine;
using UnityEngine.UI;

namespace TMPro
{
    [Flags]
    public enum FontStyles
    {
        Normal = 0x0, Bold = 0x1, Italic = 0x2, Underline = 0x4, LowerCase = 0x8, UpperCase = 0x10,
        SmallCaps = 0x20, Strikethrough = 0x40, Superscript = 0x80, Subscript = 0x100, Highlight = 0x200,
    }
    public enum FontWeight { Thin = 100, ExtraLight = 200, Light = 300, Regular = 400, Medium = 500, SemiBold = 600, Bold = 700, Heavy = 800, Black = 900 }

    public enum HorizontalAlignmentOptions { Left = 0x1, Center = 0x2, Right = 0x4, Justified = 0x8, Flush = 0x10, Geometry = 0x20 }
    public enum VerticalAlignmentOptions { Top = 0x100, Middle = 0x200, Bottom = 0x400, Baseline = 0x800, Geometry = 0x1000, Capline = 0x2000 }

    public enum TextAlignmentOptions
    {
        TopLeft = 0x101, Top = 0x102, TopRight = 0x104, TopJustified = 0x108, TopFlush = 0x110, TopGeoAligned = 0x120,
        Left = 0x201, Center = 0x202, Right = 0x204, Justified = 0x208, Flush = 0x210, CenterGeoAligned = 0x220,
        BottomLeft = 0x401, Bottom = 0x402, BottomRight = 0x404, BottomJustified = 0x408, BottomFlush = 0x410, BottomGeoAligned = 0x420,
        BaselineLeft = 0x801, Baseline = 0x802, BaselineRight = 0x804, BaselineJustified = 0x808, BaselineFlush = 0x810, BaselineGeoAligned = 0x820,
        MidlineLeft = 0x1001, Midline = 0x1002, MidlineRight = 0x1004, MidlineJustified = 0x1008, MidlineFlush = 0x1010, MidlineGeoAligned = 0x1020,
        CaplineLeft = 0x2001, Capline = 0x2002, CaplineRight = 0x2004, CaplineJustified = 0x2008, CaplineFlush = 0x2010, CaplineGeoAligned = 0x2020,
        Converted = 0xFFFF,
    }

    public enum TextWrappingModes { NoWrap = 0, Normal = 1, PreserveWhitespace = 2, PreserveWhitespaceNoWrap = 3 }
    public enum TextOverflowModes { Overflow = 0, Ellipsis = 1, Masking = 2, Truncate = 3, ScrollRect = 4, Page = 5, Linked = 6 }
    public enum TextureMappingOptions { Character = 0, Line = 1, Paragraph = 2, MatchAspect = 3 }
    public enum TextRenderFlags { DontRender = 0x0, Render = 0xFF }
    public enum VertexSortingOrder { Normal, Reverse }

    /// <summary>
    /// Text component base. Layout runs in <see cref="Kettle.UI.TextLayout"/>; quads become the Graphic's mesh:
    /// uv0 = (atlas u, atlas v, 0, scale) with scale &lt; 0 for bold (TMP's convention), uv1 = position in the
    /// text box (0..1). The scale is the glyph's size factor in local units per font unit.
    /// </summary>
    public abstract class TMP_Text : MaskableGraphic, ILayoutElement
    {
        [SerializeField] [TextArea(5, 10)] protected string m_text = string.Empty;
        [SerializeField] protected bool m_IsTextObjectScaleStatic;
        [SerializeField] protected TMP_FontAsset m_fontAsset;
        [SerializeField] protected Material m_sharedMaterial;
        [SerializeField] protected Material[] m_fontSharedMaterials;
        [SerializeField] protected Material m_fontMaterial;
        [SerializeField] protected bool m_isMaterialDirty;
        [SerializeField] protected Color32 m_fontColor32 = new Color32(255, 255, 255, 255);
        [SerializeField] protected Color m_fontColor = Color.white;
        [SerializeField] protected bool m_enableVertexGradient;
        [SerializeField] protected bool m_overrideHtmlColors;
        [SerializeField] protected Color32 m_faceColor = new Color32(255, 255, 255, 255);
        [SerializeField] protected Color32 m_outlineColor = new Color32(0, 0, 0, 255);
        [SerializeField] protected float m_fontSize = -99;
        [SerializeField] protected float m_fontSizeBase = 36;
        [SerializeField] protected bool m_enableAutoSizing;
        [SerializeField] protected float m_fontSizeMin = 0;
        [SerializeField] protected float m_fontSizeMax = 0;
        [SerializeField] protected FontStyles m_fontStyle = FontStyles.Normal;
        [SerializeField] protected FontWeight m_fontWeight = FontWeight.Regular;
        [SerializeField] protected HorizontalAlignmentOptions m_HorizontalAlignment = HorizontalAlignmentOptions.Left;
        [SerializeField] protected VerticalAlignmentOptions m_VerticalAlignment = VerticalAlignmentOptions.Top;
        [SerializeField] protected TextAlignmentOptions m_textAlignment = TextAlignmentOptions.Converted;
        [SerializeField] protected float m_characterSpacing;
        [SerializeField] protected float m_wordSpacing;
        [SerializeField] protected float m_lineSpacing;
        [SerializeField] protected float m_lineSpacingMax;
        [SerializeField] protected float m_paragraphSpacing;
        [SerializeField] protected float m_charWidthMaxAdj;
        [SerializeField] protected TextWrappingModes m_TextWrappingMode = TextWrappingModes.Normal;
        [SerializeField] protected bool m_enableWordWrapping = true;
        [SerializeField] protected float m_wordWrappingRatios = 0.4f;
        [SerializeField] protected TextOverflowModes m_overflowMode = TextOverflowModes.Overflow;
        [SerializeField] protected bool m_enableKerning = true;
        [SerializeField] protected bool m_enableExtraPadding;
        [SerializeField] protected bool m_isRichText = true;
        [SerializeField] protected bool m_parseCtrlCharacters = true;
        [SerializeField] protected bool m_isOrthographic;
        [SerializeField] protected bool m_isCullingEnabled;
        [SerializeField] protected bool m_ignoreCulling = true;
        [SerializeField] protected int m_maxVisibleCharacters = 99999;
        [SerializeField] protected int m_maxVisibleLines = 99999;
        [SerializeField] protected Vector4 m_margin = Vector4.zero;
        [SerializeField] protected TextureMappingOptions m_horizontalMapping;
        [SerializeField] protected TextureMappingOptions m_verticalMapping;

        [NonSerialized] bool m_HasFontSizeInit;
        [NonSerialized] float m_RenderedWidth, m_RenderedHeight;
        [NonSerialized] bool m_IsOverflowing;
        [NonSerialized] protected bool m_havePropertiesChanged;
        [NonSerialized] Bounds m_TextBounds;

        static readonly TextLayout s_Layout = new TextLayout();
        static readonly TextSettings s_Settings = new TextSettings();
        static bool s_ReportHooked;

        protected TMP_Text()
        {
            if (!s_ReportHooked) { s_ReportHooked = true; TextLayout.ReportMissing ??= (Action<string>)(msg => Log.NotYet("TMP " + msg)); }
        }

        /// <summary>World-space text (TextMeshPro) draws on its own, not through a canvas.</summary>
        internal virtual bool IsWorldText => false;
        internal virtual int WorldSortingOrder => 0;
        /// <summary>Font sizes of 3D text are in tenths of a world unit (TMP's convention).</summary>
        protected virtual float SizeUnit => 1f;

        void InitFontSize()
        {
            if (m_HasFontSizeInit) return;
            m_HasFontSizeInit = true;
            if (m_fontSize == -99) m_fontSize = m_fontSizeBase;
            if (m_fontSizeMin <= 0) m_fontSizeMin = m_fontSizeBase * 0.5f;
            if (m_fontSizeMax <= 0) m_fontSizeMax = m_fontSizeBase * 2f;
        }

        // ---------------------------------------------------------------- properties
        public virtual string text
        {
            get => m_text ?? string.Empty;
            set
            {
                value ??= string.Empty;
                if (string.Equals(m_text, value, StringComparison.Ordinal)) return;
                m_text = value;
                m_havePropertiesChanged = true;
                SetVerticesDirty(); SetLayoutDirty();
            }
        }
        public void SetText(string sourceText) => text = sourceText;
        public void SetText(string sourceText, bool syncTextInputBox) => text = sourceText;
        public void SetText(StringBuilder sourceText) => text = sourceText?.ToString();
        public void SetText(char[] sourceText) => text = sourceText == null ? "" : new string(sourceText);
        public void SetText(char[] sourceText, int start, int length) => text = sourceText == null ? "" : new string(sourceText, start, length);
        public void SetText(string sourceText, float arg0) => text = FormatArgs(sourceText, arg0, 0, 0);
        public void SetText(string sourceText, float arg0, float arg1) => text = FormatArgs(sourceText, arg0, arg1, 0);
        public void SetText(string sourceText, float arg0, float arg1, float arg2) => text = FormatArgs(sourceText, arg0, arg1, arg2);
        static string FormatArgs(string s, float a0, float a1, float a2)
        {
            // TMP's "{0:2}" = argument 0 with 2 decimals
            if (s == null) return "";
            var sb = new StringBuilder(s.Length + 16);
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '{' && i + 2 < s.Length && char.IsDigit(s[i + 1]))
                {
                    int close = s.IndexOf('}', i);
                    if (close > 0)
                    {
                        int arg = s[i + 1] - '0';
                        int decimals = 0;
                        if (s[i + 2] == ':' && close > i + 3) int.TryParse(s.AsSpan(i + 3, close - i - 3), out decimals);
                        float v = arg == 0 ? a0 : arg == 1 ? a1 : a2;
                        sb.Append(v.ToString("F" + decimals, System.Globalization.CultureInfo.InvariantCulture));
                        i = close;
                        continue;
                    }
                }
                sb.Append(s[i]);
            }
            return sb.ToString();
        }

        public TMP_FontAsset font
        {
            get
            {
                if (m_fontAsset == null) m_fontAsset = TMP_Settings.defaultFontAsset;
                return m_fontAsset;
            }
            set { if (m_fontAsset == value) return; m_fontAsset = value; SetAllDirty(); }
        }
        public virtual Material fontSharedMaterial
        {
            get => m_sharedMaterial != null ? m_sharedMaterial : font?.material;
            set { if (m_sharedMaterial == value) return; m_sharedMaterial = value; SetMaterialDirty(); }
        }
        public virtual Material[] fontSharedMaterials { get => new[] { fontSharedMaterial }; set { if (value != null && value.Length > 0) fontSharedMaterial = value[0]; } }
        /// <summary>Unity makes an instance here; materials are shared until the Graphics area offers instancing.</summary>
        public Material fontMaterial { get => fontSharedMaterial; set => fontSharedMaterial = value; }
        public virtual Material[] fontMaterials { get => fontSharedMaterials; set => fontSharedMaterials = value; }
        public override Material material { get => fontSharedMaterial; set => fontSharedMaterial = value; }
        internal override Material EngineMaterial => m_sharedMaterial != null ? m_sharedMaterial : (font != null ? font.material : null);
        public override Texture mainTexture => font?.atlasTexture;

        public override Color color
        {
            get => m_fontColor;
            set { if (m_fontColor == value) return; m_havePropertiesChanged = true; m_fontColor = value; m_fontColor32 = value; SetVerticesDirty(); }
        }
        public float alpha { get => m_fontColor.a; set { if (m_fontColor.a == value) return; var c = m_fontColor; c.a = value; color = c; } }
        public bool enableVertexGradient { get => m_enableVertexGradient; set => m_enableVertexGradient = value; }
        public bool overrideColorTags { get => m_overrideHtmlColors; set { if (m_overrideHtmlColors == value) return; m_overrideHtmlColors = value; SetVerticesDirty(); } }
        public Color32 faceColor { get => m_faceColor; set { m_faceColor = value; Log.NotYet("TMP faceColor (material property)"); } }
        public Color32 outlineColor { get => m_outlineColor; set { m_outlineColor = value; Log.NotYet("TMP outlineColor (material property)"); } }
        public float outlineWidth { get => 0; set => Log.NotYet("TMP outlineWidth (material property)"); }

        public float fontSize
        {
            get { InitFontSize(); return m_fontSize; }
            set { InitFontSize(); if (m_fontSize == value && m_fontSizeBase == value) return; m_fontSize = value; m_fontSizeBase = value; m_havePropertiesChanged = true; SetVerticesDirty(); SetLayoutDirty(); }
        }
        public float fontScale => font == null ? 1 : fontSize / ((ITextFont)font).PointSize;
        public FontWeight fontWeight { get => m_fontWeight; set { if (m_fontWeight == value) return; m_fontWeight = value; SetVerticesDirty(); SetLayoutDirty(); } }
        public float pixelsPerUnit
        {
            get
            {
                var c = canvas;
                if (c == null) return 1;
                if (font == null) return c.scaleFactor;
                return fontSize / ((ITextFont)font).PointSize * c.scaleFactor;
            }
        }
        public bool enableAutoSizing { get => m_enableAutoSizing; set { if (m_enableAutoSizing == value) return; m_enableAutoSizing = value; SetVerticesDirty(); SetLayoutDirty(); } }
        public float fontSizeMin { get { InitFontSize(); return m_fontSizeMin; } set { InitFontSize(); if (m_fontSizeMin == value) return; m_fontSizeMin = value; SetVerticesDirty(); SetLayoutDirty(); } }
        public float fontSizeMax { get { InitFontSize(); return m_fontSizeMax; } set { InitFontSize(); if (m_fontSizeMax == value) return; m_fontSizeMax = value; SetVerticesDirty(); SetLayoutDirty(); } }
        public FontStyles fontStyle { get => m_fontStyle; set { if (m_fontStyle == value) return; m_fontStyle = value; SetVerticesDirty(); SetLayoutDirty(); } }
        public bool isUsingBold => (m_fontStyle & FontStyles.Bold) != 0;

        public HorizontalAlignmentOptions horizontalAlignment
        {
            get => m_HorizontalAlignment;
            set { if (m_HorizontalAlignment == value) return; m_HorizontalAlignment = value; m_textAlignment = TextAlignmentOptions.Converted; SetVerticesDirty(); }
        }
        public VerticalAlignmentOptions verticalAlignment
        {
            get => m_VerticalAlignment;
            set { if (m_VerticalAlignment == value) return; m_VerticalAlignment = value; m_textAlignment = TextAlignmentOptions.Converted; SetVerticesDirty(); }
        }
        public TextAlignmentOptions alignment
        {
            get => (TextAlignmentOptions)((int)m_HorizontalAlignment | (int)m_VerticalAlignment);
            set
            {
                var h = (HorizontalAlignmentOptions)((int)value & 0xFF);
                var v = (VerticalAlignmentOptions)((int)value & 0xFF00);
                if (h == m_HorizontalAlignment && v == m_VerticalAlignment) return;
                m_HorizontalAlignment = h; m_VerticalAlignment = v;
                m_textAlignment = TextAlignmentOptions.Converted;
                SetVerticesDirty();
            }
        }

        public float characterSpacing { get => m_characterSpacing; set { if (m_characterSpacing == value) return; m_characterSpacing = value; SetVerticesDirty(); SetLayoutDirty(); } }
        public float wordSpacing { get => m_wordSpacing; set { if (m_wordSpacing == value) return; m_wordSpacing = value; SetVerticesDirty(); SetLayoutDirty(); } }
        public float lineSpacing { get => m_lineSpacing; set { if (m_lineSpacing == value) return; m_lineSpacing = value; SetVerticesDirty(); SetLayoutDirty(); } }
        public float lineSpacingAdjustment { get => m_lineSpacingMax; set => m_lineSpacingMax = value; }
        public float paragraphSpacing { get => m_paragraphSpacing; set { if (m_paragraphSpacing == value) return; m_paragraphSpacing = value; SetVerticesDirty(); SetLayoutDirty(); } }
        public float characterWidthAdjustment { get => m_charWidthMaxAdj; set => m_charWidthMaxAdj = value; }
        public TextWrappingModes textWrappingMode
        {
            get => m_TextWrappingMode;
            set { if (m_TextWrappingMode == value) return; m_TextWrappingMode = value; m_enableWordWrapping = value == TextWrappingModes.Normal || value == TextWrappingModes.PreserveWhitespace; SetVerticesDirty(); SetLayoutDirty(); }
        }
        [Obsolete("Use textWrappingMode")]
        public bool enableWordWrapping { get => m_TextWrappingMode == TextWrappingModes.Normal || m_TextWrappingMode == TextWrappingModes.PreserveWhitespace; set => textWrappingMode = value ? TextWrappingModes.Normal : TextWrappingModes.NoWrap; }
        public float wordWrappingRatios { get => m_wordWrappingRatios; set => m_wordWrappingRatios = value; }
        public TextOverflowModes overflowMode { get => m_overflowMode; set { if (m_overflowMode == value) return; m_overflowMode = value; SetVerticesDirty(); SetLayoutDirty(); } }
        public bool isTextOverflowing => m_IsOverflowing;
        public bool isTextTruncated => m_IsOverflowing;
        public bool enableKerning { get => m_enableKerning; set { if (m_enableKerning == value) return; m_enableKerning = value; SetVerticesDirty(); SetLayoutDirty(); } }
        public bool extraPadding { get => m_enableExtraPadding; set => m_enableExtraPadding = value; }
        public bool richText { get => m_isRichText; set { if (m_isRichText == value) return; m_isRichText = value; SetVerticesDirty(); SetLayoutDirty(); } }
        public bool parseCtrlCharacters { get => m_parseCtrlCharacters; set { if (m_parseCtrlCharacters == value) return; m_parseCtrlCharacters = value; SetVerticesDirty(); SetLayoutDirty(); } }
        public bool isOverlay { get => false; set { } }
        public bool isOrthographic { get => m_isOrthographic; set => m_isOrthographic = value; }
        public bool enableCulling { get => m_isCullingEnabled; set => m_isCullingEnabled = value; }
        public bool ignoreVisibility { get => m_ignoreCulling; set => m_ignoreCulling = value; }
        public TextureMappingOptions horizontalMapping { get => m_horizontalMapping; set => m_horizontalMapping = value; }
        public TextureMappingOptions verticalMapping { get => m_verticalMapping; set => m_verticalMapping = value; }
        public int maxVisibleCharacters { get => m_maxVisibleCharacters; set { if (m_maxVisibleCharacters == value) return; m_maxVisibleCharacters = value; SetVerticesDirty(); } }
        public int maxVisibleLines { get => m_maxVisibleLines; set { if (m_maxVisibleLines == value) return; m_maxVisibleLines = value; SetVerticesDirty(); } }
        public virtual Vector4 margin { get => m_margin; set { if (m_margin == value) return; m_margin = value; SetVerticesDirty(); SetLayoutDirty(); } }
        public bool havePropertiesChanged { get => m_havePropertiesChanged; set { m_havePropertiesChanged = value; if (value) { SetVerticesDirty(); SetLayoutDirty(); } } }
        public bool isVolumetricText { get => false; set { } }
        public bool isTextObjectScaleStatic { get => m_IsTextObjectScaleStatic; set => m_IsTextObjectScaleStatic = value; }
        public virtual bool autoSizeTextContainer { get => false; set { if (value) Log.NotYet("TMP autoSizeTextContainer"); } }
        public Bounds bounds => m_TextBounds;
        public Bounds textBounds => m_TextBounds;
        public float renderedWidth => m_RenderedWidth;
        public float renderedHeight => m_RenderedHeight;
        public int firstVisibleCharacter { get => 0; set { } }
        public bool useMaxVisibleDescender { get => true; set { } }

        // ---------------------------------------------------------------- layout
        void FillSettings(TextSettings s, string forText)
        {
            InitFontSize();
            float unit = SizeUnit;
            s.FontSize = m_fontSize * unit;
            s.AutoSize = m_enableAutoSizing;
            s.FontSizeMin = m_fontSizeMin * unit;
            s.FontSizeMax = m_fontSizeMax * unit;
            if (s.AutoSize && !m_HasFontSizeInit) { }
            s.Style = (TextStyle)(ushort)m_fontStyle;
            Color32 c = m_fontColor;
            s.Color = TextLayout.Pack(c.r, c.g, c.b, c.a);
            s.CharacterSpacing = m_characterSpacing;
            s.WordSpacing = m_wordSpacing;
            s.LineSpacing = m_lineSpacing;
            s.ParagraphSpacing = m_paragraphSpacing;
            s.Wrap = m_TextWrappingMode == TextWrappingModes.Normal || m_TextWrappingMode == TextWrappingModes.PreserveWhitespace;
            s.Overflow = (TextOverflow)(int)m_overflowMode;
            s.HAlign = HAlign(m_HorizontalAlignment);
            s.VAlign = VAlign(m_VerticalAlignment);
            s.RichText = m_isRichText;
            s.Kerning = m_enableKerning;
            s.ParseEscapes = m_parseCtrlCharacters;
            s.Padding = -1f;
        }

        static TextHAlign HAlign(HorizontalAlignmentOptions h) => h switch
        {
            HorizontalAlignmentOptions.Center => TextHAlign.Center,
            HorizontalAlignmentOptions.Right => TextHAlign.Right,
            HorizontalAlignmentOptions.Justified => TextHAlign.Justified,
            HorizontalAlignmentOptions.Flush => TextHAlign.Flush,
            HorizontalAlignmentOptions.Geometry => TextHAlign.Geometry,
            _ => TextHAlign.Left,
        };
        static TextVAlign VAlign(VerticalAlignmentOptions v) => v switch
        {
            VerticalAlignmentOptions.Middle => TextVAlign.Middle,
            VerticalAlignmentOptions.Bottom => TextVAlign.Bottom,
            VerticalAlignmentOptions.Baseline => TextVAlign.Baseline,
            VerticalAlignmentOptions.Geometry => TextVAlign.Geometry,
            VerticalAlignmentOptions.Capline => TextVAlign.Capline,
            _ => TextVAlign.Top,
        };

        /// <summary>Measures <paramref name="t"/> in a box of the given size (≤ 0 or infinity = unbounded), margins included.</summary>
        Vector2 Measure(string t, float width, float height)
        {
            var f = font;
            if (f == null) return Vector2.zero;
            FillSettings(s_Settings, t);
            s_Settings.AutoSize = false;
            if (m_enableAutoSizing) s_Settings.FontSize = m_fontSizeMax * SizeUnit;
            s_Settings.Overflow = TextOverflow.Overflow;
            float mw = m_margin.x + m_margin.z, mh = m_margin.y + m_margin.w;
            float w = width > 0 && !float.IsInfinity(width) && width < 32767f ? Mathf.Max(0, width - mw) : float.PositiveInfinity;
            s_Layout.Layout(t ?? "", f, s_Settings, 0, 0, w, float.PositiveInfinity);
            return new Vector2(s_Layout.PreferredWidth + mw, s_Layout.PreferredHeight + mh);
        }

        public Vector2 GetPreferredValues() => Measure(text, float.PositiveInfinity, float.PositiveInfinity);
        public Vector2 GetPreferredValues(float width, float height) => Measure(text, width, height);
        public Vector2 GetPreferredValues(string text) => Measure(text, float.PositiveInfinity, float.PositiveInfinity);
        public Vector2 GetPreferredValues(string text, float width, float height) => Measure(text, width, height);
        public Vector2 GetRenderedValues() => new Vector2(m_RenderedWidth, m_RenderedHeight);
        public Vector2 GetRenderedValues(bool onlyVisibleCharacters) => GetRenderedValues();

        public virtual float preferredWidth => Measure(text, float.PositiveInfinity, float.PositiveInfinity).x;
        public virtual float preferredHeight
        {
            get
            {
                var rt = rectTransform;
                float w = rt != null ? rt.rect.width : float.PositiveInfinity;
                if (w <= 0) w = float.PositiveInfinity;
                return Measure(text, w, float.PositiveInfinity).y;
            }
        }
        public virtual float flexibleHeight => -1;
        public virtual float flexibleWidth => -1;
        public virtual float minWidth => 0;
        public virtual float minHeight => 0;
        public virtual float maxWidth => 10000;
        public virtual float maxHeight => 10000;
        public virtual int layoutPriority => 0;
        public virtual void CalculateLayoutInputHorizontal() { }
        public virtual void CalculateLayoutInputVertical() { }

        public virtual void ForceMeshUpdate(bool ignoreActiveState = false, bool forceTextReparsing = false)
        {
            if (!ignoreActiveState && !IsActive()) return;
            UpdateGeometry();
            m_havePropertiesChanged = false;
        }
        public virtual void UpdateMeshPadding() { }
        public void UpdateVertexData() => SetVerticesDirty();
        public override void SetAllDirty() { m_havePropertiesChanged = true; base.SetAllDirty(); }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            m_IsOverflowing = false;
            m_RenderedWidth = m_RenderedHeight = 0;
            var f = font;
            var rt = rectTransform;
            if (rt == null) return;
            var r = rt.rect;
            m_TextBounds = new Bounds(r.center, Vector3.zero);
            if (f == null || string.IsNullOrEmpty(m_text)) return;

            FillSettings(s_Settings, m_text);
            float bx = r.x + m_margin.x, by = r.y + m_margin.w;
            float bw = Mathf.Max(0, r.width - m_margin.x - m_margin.z), bh = Mathf.Max(0, r.height - m_margin.y - m_margin.w);
            s_Layout.Layout(m_text, f, s_Settings, bx, by, bw, bh);
            if (m_enableAutoSizing) m_fontSize = s_Layout.FontSizeUsed / SizeUnit;
            m_IsOverflowing = s_Layout.Truncated || s_Layout.PreferredHeight > bh + 0.01f;
            m_RenderedWidth = s_Layout.BoundsMaxX - s_Layout.BoundsMinX;
            m_RenderedHeight = s_Layout.BoundsMaxY - s_Layout.BoundsMinY;
            m_TextBounds = new Bounds(
                new Vector3((s_Layout.BoundsMinX + s_Layout.BoundsMaxX) * 0.5f, (s_Layout.BoundsMinY + s_Layout.BoundsMaxY) * 0.5f),
                new Vector3(m_RenderedWidth, m_RenderedHeight));

            var quads = s_Layout.Quads;
            int max = Math.Min(quads.Length, Math.Max(0, m_maxVisibleCharacters));
            float invW = r.width != 0 ? 1f / r.width : 0, invH = r.height != 0 ? 1f / r.height : 0;
            for (int i = 0; i < max; i++)
            {
                ref readonly var q = ref quads[i];
                if (q.Line >= m_maxVisibleLines) break;
                var col = new Color32((byte)q.Color, (byte)(q.Color >> 8), (byte)(q.Color >> 16), (byte)(q.Color >> 24));
                int start = vh.currentVertCount;
                AddV(vh, q.X0 + q.ShearBottom, q.Y0, col, q.U0, q.V0, q.SdfScale, r, invW, invH);
                AddV(vh, q.X0 + q.ShearTop, q.Y1, col, q.U0, q.V1, q.SdfScale, r, invW, invH);
                AddV(vh, q.X1 + q.ShearTop, q.Y1, col, q.U1, q.V1, q.SdfScale, r, invW, invH);
                AddV(vh, q.X1 + q.ShearBottom, q.Y0, col, q.U1, q.V0, q.SdfScale, r, invW, invH);
                vh.AddTriangle(start, start + 1, start + 2);
                vh.AddTriangle(start + 2, start + 3, start);
            }
        }

        static void AddV(VertexHelper vh, float x, float y, Color32 c, float u, float v, float scale, Rect r, float invW, float invH)
        {
            vh.AddVert(new Vector3(x, y, 0), c, new Vector4(u, v, 0, scale), new Vector4((x - r.x) * invW, (y - r.y) * invH, 0, 0), Vector3.back, new Vector4(1, 0, 0, -1));
        }

        protected override void OnEnable()
        {
            InitFontSize();
            base.OnEnable();
        }
    }

    /// <summary>Screen-space / canvas text.</summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(RectTransform))]
    [RequireComponent(typeof(CanvasRenderer))]
    [AddComponentMenu("UI/TextMeshPro - Text (UI)", 11)]
    [ExecuteAlways]
    public class TextMeshProUGUI : TMP_Text, ILayoutElement
    {
        [NonSerialized] bool m_SizeInit;
        public TextMeshProUGUI() { m_isOrthographic = true; }

        protected override void Awake()
        {
            base.Awake();
            // a new object (not loaded: m_fontSize still -99) gets TMP's default box, as TMP's LoadDefaultSettings does
            var rt = rectTransform;
            if (!m_SizeInit && m_fontSize == -99 && rt != null && rt.sizeDelta == new Vector2(100, 100)) rt.sizeDelta = TMP_Settings.defaultTextMeshProUITextContainerSize;
            m_SizeInit = true;
            if (m_fontSize == -99) m_fontSizeBase = TMP_Settings.defaultFontSize;
        }

        public override void SetVerticesDirty() => base.SetVerticesDirty();
        public override void SetLayoutDirty() => base.SetLayoutDirty();
        public override void SetMaterialDirty() => base.SetMaterialDirty();
    }

    /// <summary>
    /// World-space text. It is not part of a canvas: UIWorld lists it in <c>UIWorld.InWorld</c> as its own draw,
    /// localToWorld = its transform. Font sizes are in tenths of a world unit (TMP's 3D convention).
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(RectTransform))]
    [AddComponentMenu("Mesh/TextMeshPro - Text", 11)]
    [ExecuteAlways]
    public class TextMeshPro : TMP_Text, ILayoutElement
    {
        [SerializeField] int m_sortingLayerID;
        [SerializeField] int m_sortingOrder;
        [NonSerialized] bool m_SizeInit;

        public TextMeshPro() { m_isOrthographic = false; }

        internal override bool IsWorldText => true;
        internal override int WorldSortingOrder => m_sortingOrder;
        protected override float SizeUnit => m_isOrthographic ? 1f : 0.1f;

        public int sortingLayerID { get => m_sortingLayerID; set { m_sortingLayerID = value; SetMaterialDirty(); } }
        public int sortingOrder { get => m_sortingOrder; set { if (m_sortingOrder == value) return; m_sortingOrder = value; SetMaterialDirty(); } }
        public new Renderer renderer => GetComponent<Renderer>();
        public Mesh mesh { get { Log.NotYet("TextMeshPro.mesh (text draws through UIWorld)"); return null; } }

        protected override void Awake()
        {
            base.Awake();
            var rt = rectTransform;
            if (!m_SizeInit && m_fontSize == -99 && rt != null && rt.sizeDelta == new Vector2(100, 100)) rt.sizeDelta = TMP_Settings.defaultTextMeshProTextContainerSize;
            m_SizeInit = true;
        }
    }
}
