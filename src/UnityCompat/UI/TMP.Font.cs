using Kettle;
using System;
using System.Collections.Generic;
using Kettle.Compat;
using Kettle.UI;
using UnityEngine;
using UnityEngine.TextCore;
using UnityEngine.TextCore.LowLevel;

namespace UnityEngine.TextCore
{
    [Serializable]
    public struct FaceInfo
    {
        [SerializeField] internal int m_FaceIndex;
        [SerializeField] internal string m_FamilyName;
        [SerializeField] internal string m_StyleName;
        [SerializeField] internal int m_PointSize;
        [SerializeField] internal float m_Scale;
        [SerializeField] internal int m_UnitsPerEM;
        [SerializeField] internal float m_LineHeight;
        [SerializeField] internal float m_AscentLine;
        [SerializeField] internal float m_CapLine;
        [SerializeField] internal float m_MeanLine;
        [SerializeField] internal float m_Baseline;
        [SerializeField] internal float m_DescentLine;
        [SerializeField] internal float m_SuperscriptOffset;
        [SerializeField] internal float m_SuperscriptSize;
        [SerializeField] internal float m_SubscriptOffset;
        [SerializeField] internal float m_SubscriptSize;
        [SerializeField] internal float m_UnderlineOffset;
        [SerializeField] internal float m_UnderlineThickness;
        [SerializeField] internal float m_StrikethroughOffset;
        [SerializeField] internal float m_StrikethroughThickness;
        [SerializeField] internal float m_TabWidth;

        public int faceIndex { get => m_FaceIndex; set => m_FaceIndex = value; }
        public string familyName { get => m_FamilyName; set => m_FamilyName = value; }
        public string styleName { get => m_StyleName; set => m_StyleName = value; }
        public float pointSize { get => m_PointSize; set => m_PointSize = (int)value; }
        public float scale { get => m_Scale; set => m_Scale = value; }
        public int unitsPerEM { get => m_UnitsPerEM; set => m_UnitsPerEM = value; }
        public float lineHeight { get => m_LineHeight; set => m_LineHeight = value; }
        public float ascentLine { get => m_AscentLine; set => m_AscentLine = value; }
        public float capLine { get => m_CapLine; set => m_CapLine = value; }
        public float meanLine { get => m_MeanLine; set => m_MeanLine = value; }
        public float baseline { get => m_Baseline; set => m_Baseline = value; }
        public float descentLine { get => m_DescentLine; set => m_DescentLine = value; }
        public float superscriptOffset { get => m_SuperscriptOffset; set => m_SuperscriptOffset = value; }
        public float superscriptSize { get => m_SuperscriptSize; set => m_SuperscriptSize = value; }
        public float subscriptOffset { get => m_SubscriptOffset; set => m_SubscriptOffset = value; }
        public float subscriptSize { get => m_SubscriptSize; set => m_SubscriptSize = value; }
        public float underlineOffset { get => m_UnderlineOffset; set => m_UnderlineOffset = value; }
        public float underlineThickness { get => m_UnderlineThickness; set => m_UnderlineThickness = value; }
        public float strikethroughOffset { get => m_StrikethroughOffset; set => m_StrikethroughOffset = value; }
        public float strikethroughThickness { get => m_StrikethroughThickness; set => m_StrikethroughThickness = value; }
        public float tabWidth { get => m_TabWidth; set => m_TabWidth = value; }
    }

    [Serializable]
    public struct GlyphRect
    {
        [SerializeField] internal int m_X, m_Y, m_Width, m_Height;
        public GlyphRect(int x, int y, int width, int height) { m_X = x; m_Y = y; m_Width = width; m_Height = height; }
        public int x { get => m_X; set => m_X = value; }
        public int y { get => m_Y; set => m_Y = value; }
        public int width { get => m_Width; set => m_Width = value; }
        public int height { get => m_Height; set => m_Height = value; }
    }

    [Serializable]
    public struct GlyphMetrics
    {
        [SerializeField] internal float m_Width, m_Height, m_HorizontalBearingX, m_HorizontalBearingY, m_HorizontalAdvance;
        public GlyphMetrics(float width, float height, float bearingX, float bearingY, float advance)
        { m_Width = width; m_Height = height; m_HorizontalBearingX = bearingX; m_HorizontalBearingY = bearingY; m_HorizontalAdvance = advance; }
        public float width { get => m_Width; set => m_Width = value; }
        public float height { get => m_Height; set => m_Height = value; }
        public float horizontalBearingX { get => m_HorizontalBearingX; set => m_HorizontalBearingX = value; }
        public float horizontalBearingY { get => m_HorizontalBearingY; set => m_HorizontalBearingY = value; }
        public float horizontalAdvance { get => m_HorizontalAdvance; set => m_HorizontalAdvance = value; }
    }

    [Serializable]
    public class Glyph
    {
        [SerializeField] internal uint m_Index;
        [SerializeField] internal GlyphMetrics m_Metrics;
        [SerializeField] internal GlyphRect m_GlyphRect;
        [SerializeField] internal float m_Scale = 1;
        [SerializeField] internal int m_AtlasIndex;
        [SerializeField] internal int m_ClassDefinitionType;

        public Glyph() { }
        public Glyph(uint index, GlyphMetrics metrics, GlyphRect glyphRect, float scale = 1, int atlasIndex = 0)
        { m_Index = index; m_Metrics = metrics; m_GlyphRect = glyphRect; m_Scale = scale; m_AtlasIndex = atlasIndex; }
        public uint index { get => m_Index; set => m_Index = value; }
        public GlyphMetrics metrics { get => m_Metrics; set => m_Metrics = value; }
        public GlyphRect glyphRect { get => m_GlyphRect; set => m_GlyphRect = value; }
        public float scale { get => m_Scale; set => m_Scale = value; }
        public int atlasIndex { get => m_AtlasIndex; set => m_AtlasIndex = value; }
    }
}

namespace UnityEngine.TextCore.LowLevel
{
    [Serializable]
    public struct GlyphValueRecord
    {
        [SerializeField] internal float m_XPlacement, m_YPlacement, m_XAdvance, m_YAdvance;
        public float xPlacement { get => m_XPlacement; set => m_XPlacement = value; }
        public float yPlacement { get => m_YPlacement; set => m_YPlacement = value; }
        public float xAdvance { get => m_XAdvance; set => m_XAdvance = value; }
        public float yAdvance { get => m_YAdvance; set => m_YAdvance = value; }
    }
    [Serializable]
    public struct GlyphAdjustmentRecord
    {
        [SerializeField] internal uint m_GlyphIndex;
        [SerializeField] internal GlyphValueRecord m_GlyphValueRecord;
        public uint glyphIndex { get => m_GlyphIndex; set => m_GlyphIndex = value; }
        public GlyphValueRecord glyphValueRecord { get => m_GlyphValueRecord; set => m_GlyphValueRecord = value; }
    }
    [Serializable]
    public struct GlyphPairAdjustmentRecord
    {
        [SerializeField] internal GlyphAdjustmentRecord m_FirstAdjustmentRecord;
        [SerializeField] internal GlyphAdjustmentRecord m_SecondAdjustmentRecord;
        [SerializeField] internal int m_FeatureLookupFlags;
        public GlyphAdjustmentRecord firstAdjustmentRecord { get => m_FirstAdjustmentRecord; set => m_FirstAdjustmentRecord = value; }
        public GlyphAdjustmentRecord secondAdjustmentRecord { get => m_SecondAdjustmentRecord; set => m_SecondAdjustmentRecord = value; }
    }
}

namespace TMPro
{
    /// <summary>
    /// Where TMP gets its font assets when no scene/asset loader has provided them. The host (or the
    /// asset loader) sets <see cref="TmpFonts.Source"/>; Bards' default font is LiberationSans SDF
    /// (guid 8f586378b4e144a9851e7b34d9b748ee, named by "TMP Settings.asset").
    /// </summary>
    public interface ITmpFontSource
    {
        /// <summary>The project's TMP Settings asset, or null (then defaults are used).</summary>
        TMP_Settings LoadSettings();
        /// <summary>The default font asset, or null.</summary>
        TMP_FontAsset LoadDefaultFontAsset();
    }

    public static class TmpFonts
    {
        public static ITmpFontSource Source;
    }

    public enum AtlasPopulationMode { Static = 0, Dynamic = 1, DynamicOS = 2 }
    public enum TMP_TextElementType { Character, Sprite }

    [Serializable]
    public class TMP_TextElement
    {
        [SerializeField] internal TMP_TextElementType m_ElementType;
        [SerializeField] internal uint m_Unicode;
        [SerializeField] internal uint m_GlyphIndex;
        [SerializeField] internal float m_Scale = 1;
        [NonSerialized] internal Glyph m_Glyph;
        public TMP_TextElementType elementType => m_ElementType;
        public uint unicode { get => m_Unicode; set => m_Unicode = value; }
        public uint glyphIndex { get => m_GlyphIndex; set => m_GlyphIndex = value; }
        public Glyph glyph { get => m_Glyph; set => m_Glyph = value; }
        public float scale { get => m_Scale; set => m_Scale = value; }
    }

    [Serializable]
    public class TMP_Character : TMP_TextElement
    {
        public TMP_Character() { m_ElementType = TMP_TextElementType.Character; }
        public TMP_Character(uint unicode, Glyph glyph) { m_ElementType = TMP_TextElementType.Character; m_Unicode = unicode; m_Glyph = glyph; m_GlyphIndex = glyph?.index ?? 0; }
    }

    [Serializable]
    public class TMP_FontFeatureTable
    {
        [SerializeField] internal List<GlyphPairAdjustmentRecord> m_GlyphPairAdjustmentRecords = new List<GlyphPairAdjustmentRecord>();
        public List<GlyphPairAdjustmentRecord> glyphPairAdjustmentRecords { get => m_GlyphPairAdjustmentRecords; set => m_GlyphPairAdjustmentRecords = value; }
    }

    public abstract class TMP_Asset : ScriptableObject
    {
        [SerializeField] internal string m_Version;
        [SerializeField] internal int m_InstanceID;
        [SerializeField] internal int m_HashCode;
        /// <summary>The default material (TMP_SDF shader + atlas) of the asset.</summary>
        public Material material;
        public int hashCode { get => m_HashCode; set => m_HashCode = value; }
        public string version { get => m_Version; internal set => m_Version = value; }
    }

    [Serializable]
    public class FontAssetCreationSettings { }

    /// <summary>
    /// An SDF font: face metrics, glyph and character tables and the atlas texture. Fields carry Unity's
    /// serialized names so the asset loader can fill them from the .asset YAML. Implements the engine's
    /// <see cref="ITextFont"/> for <see cref="TextLayout"/>.
    /// </summary>
    public class TMP_FontAsset : TMP_Asset, ITextFont
    {
        [SerializeField] internal FaceInfo m_FaceInfo;
        [SerializeField] internal List<Glyph> m_GlyphTable = new List<Glyph>();
        [SerializeField] internal List<TMP_Character> m_CharacterTable = new List<TMP_Character>();
        [SerializeField] internal Texture2D[] m_AtlasTextures = Array.Empty<Texture2D>();
        [SerializeField] internal int m_AtlasTextureIndex;
        [SerializeField] internal int m_AtlasWidth = 1024;
        [SerializeField] internal int m_AtlasHeight = 1024;
        [SerializeField] internal int m_AtlasPadding = 9;
        [SerializeField] internal int m_AtlasRenderMode;
        [SerializeField] internal AtlasPopulationMode m_AtlasPopulationMode;
        [SerializeField] internal TMP_FontFeatureTable m_FontFeatureTable = new TMP_FontFeatureTable();
        [SerializeField] internal List<TMP_FontAsset> m_FallbackFontAssetTable = new List<TMP_FontAsset>();
        [SerializeField] internal bool m_IsMultiAtlasTexturesEnabled;
        [SerializeField] internal List<GlyphRect> m_FreeGlyphRects = new List<GlyphRect>();
        [SerializeField] internal string m_SourceFontFileGUID;
        public float normalStyle = 0;
        public float normalSpacingOffset = 0;
        public float boldStyle = 0.75f;
        public float boldSpacing = 7f;
        public byte italicStyle = 35;
        public byte tabSize = 10;

        [NonSerialized] Dictionary<uint, TMP_Character> m_CharacterLookup;
        [NonSerialized] Dictionary<uint, Glyph> m_GlyphLookup;
        [NonSerialized] Dictionary<ulong, float> m_Kerning;
        [NonSerialized] bool m_Read;

        public FaceInfo faceInfo { get => m_FaceInfo; set { m_FaceInfo = value; } }
        public List<Glyph> glyphTable { get => m_GlyphTable; internal set { m_GlyphTable = value; m_Read = false; } }
        public List<TMP_Character> characterTable { get => m_CharacterTable; internal set { m_CharacterTable = value; m_Read = false; } }
        public Dictionary<uint, Glyph> glyphLookupTable { get { Read(); return m_GlyphLookup; } }
        public Dictionary<uint, TMP_Character> characterLookupTable { get { Read(); return m_CharacterLookup; } }
        public Texture2D atlasTexture => m_AtlasTextures != null && m_AtlasTextures.Length > 0 ? m_AtlasTextures[0] : null;
        public Texture2D[] atlasTextures { get => m_AtlasTextures; set => m_AtlasTextures = value; }
        public int atlasTextureCount => m_AtlasTextures?.Length ?? 0;
        public bool isMultiAtlasTexturesEnabled { get => m_IsMultiAtlasTexturesEnabled; set => m_IsMultiAtlasTexturesEnabled = value; }
        public int atlasWidth { get => m_AtlasWidth; internal set => m_AtlasWidth = value; }
        public int atlasHeight { get => m_AtlasHeight; internal set => m_AtlasHeight = value; }
        public int atlasPadding { get => m_AtlasPadding; internal set => m_AtlasPadding = value; }
        public AtlasPopulationMode atlasPopulationMode { get => m_AtlasPopulationMode; set => m_AtlasPopulationMode = value; }
        public TMP_FontFeatureTable fontFeatureTable { get => m_FontFeatureTable; internal set { m_FontFeatureTable = value; m_Read = false; } }
        public List<TMP_FontAsset> fallbackFontAssetTable { get => m_FallbackFontAssetTable; set => m_FallbackFontAssetTable = value; }

        public void ReadFontAssetDefinition() { m_Read = false; Read(); }

        void Read()
        {
            if (m_Read) return;
            m_Read = true;
            m_GlyphLookup = new Dictionary<uint, Glyph>(m_GlyphTable?.Count ?? 0);
            if (m_GlyphTable != null) foreach (var g in m_GlyphTable) if (g != null) m_GlyphLookup[g.index] = g;
            m_CharacterLookup = new Dictionary<uint, TMP_Character>(m_CharacterTable?.Count ?? 0);
            if (m_CharacterTable != null)
                foreach (var c in m_CharacterTable)
                {
                    if (c == null) continue;
                    if (m_GlyphLookup.TryGetValue(c.glyphIndex, out var g)) c.glyph = g;
                    m_CharacterLookup[c.unicode] = c;
                }
            m_Kerning = new Dictionary<ulong, float>();
            var recs = m_FontFeatureTable?.m_GlyphPairAdjustmentRecords;
            if (recs != null)
                foreach (var r in recs)
                {
                    float adv = r.m_FirstAdjustmentRecord.m_GlyphValueRecord.m_XAdvance + r.m_SecondAdjustmentRecord.m_GlyphValueRecord.m_XPlacement;
                    if (adv != 0) m_Kerning[(ulong)r.m_FirstAdjustmentRecord.m_GlyphIndex << 32 | r.m_SecondAdjustmentRecord.m_GlyphIndex] = adv;
                }
        }

        public bool HasCharacter(int character) { Read(); return m_CharacterLookup.ContainsKey((uint)character); }
        public bool HasCharacter(char character, bool searchFallbacks = false, bool tryAddCharacter = false) => HasCharacter((int)character);
        public bool HasCharacters(string text) { if (text == null) return false; foreach (var ch in text) if (!HasCharacter(ch)) return false; return true; }

        // ---------------------------------------------------------------- ITextFont
        float ITextFont.PointSize => m_FaceInfo.m_PointSize > 0 ? m_FaceInfo.m_PointSize : 90;
        float ITextFont.FaceScale => m_FaceInfo.m_Scale > 0 ? m_FaceInfo.m_Scale : 1;
        float ITextFont.LineHeight => m_FaceInfo.m_LineHeight;
        float ITextFont.Ascender => m_FaceInfo.m_AscentLine;
        float ITextFont.Descender => m_FaceInfo.m_DescentLine;
        float ITextFont.CapLine => m_FaceInfo.m_CapLine;
        float ITextFont.MeanLine => m_FaceInfo.m_MeanLine;
        float ITextFont.SuperscriptOffset => m_FaceInfo.m_SuperscriptOffset;
        float ITextFont.SuperscriptSize => m_FaceInfo.m_SuperscriptSize > 0 ? m_FaceInfo.m_SuperscriptSize : 0.5f;
        float ITextFont.SubscriptOffset => m_FaceInfo.m_SubscriptOffset;
        float ITextFont.SubscriptSize => m_FaceInfo.m_SubscriptSize > 0 ? m_FaceInfo.m_SubscriptSize : 0.5f;
        float ITextFont.TabWidth => m_FaceInfo.m_TabWidth;
        int ITextFont.AtlasWidth => m_AtlasWidth;
        int ITextFont.AtlasHeight => m_AtlasHeight;
        int ITextFont.AtlasPadding => m_AtlasPadding;
        float ITextFont.BoldSpacing => boldSpacing;
        float ITextFont.ItalicStyle => italicStyle;
        float ITextFont.NormalSpacingOffset => normalSpacingOffset;

        bool ITextFont.TryGetGlyph(uint unicode, out Kettle.UI.GlyphMetrics glyph)
        {
            Read();
            if (m_CharacterLookup.TryGetValue(unicode, out var c) && c.glyph != null)
            {
                var g = c.glyph;
                glyph = new Kettle.UI.GlyphMetrics
                {
                    GlyphIndex = g.m_Index,
                    Width = g.m_Metrics.m_Width, Height = g.m_Metrics.m_Height,
                    BearingX = g.m_Metrics.m_HorizontalBearingX, BearingY = g.m_Metrics.m_HorizontalBearingY,
                    Advance = g.m_Metrics.m_HorizontalAdvance,
                    AtlasX = g.m_GlyphRect.m_X, AtlasY = g.m_GlyphRect.m_Y, AtlasW = g.m_GlyphRect.m_Width, AtlasH = g.m_GlyphRect.m_Height,
                    Scale = g.m_Scale * c.m_Scale,
                };
                return true;
            }
            if (m_FallbackFontAssetTable != null)
                for (int i = 0; i < m_FallbackFontAssetTable.Count; i++)
                {
                    var fb = m_FallbackFontAssetTable[i];
                    // a fallback with another atlas can't share this draw; only same-atlas fallbacks would work
                    if (fb != null && fb != this && fb.atlasTexture == atlasTexture && ((ITextFont)fb).TryGetGlyph(unicode, out glyph)) return true;
                }
            if (TryAddFromDynamicFallback(unicode) && m_CharacterLookup.TryGetValue(unicode, out _)) return ((ITextFont)this).TryGetGlyph(unicode, out glyph);
            glyph = default;
            return false;
        }

        // ---- characters from a dynamic fallback, drawn into this atlas -------------------------------------------------
        // TMP draws a fallback font's characters with that font's own atlas and material (a second mesh). Here a character
        // missing from a static atlas is instead rasterised from a dynamic fallback's source font straight into free space
        // in this atlas (the asset's m_FreeGlyphRects), as the same kind of distance field, so it draws with the rest.

        [NonSerialized] HashSet<uint> m_Unavailable;
        [NonSerialized] static Dictionary<string, Kettle.UI.UiFont> s_SourceFonts;
        [NonSerialized] static uint s_NextDynamicGlyph = 0x7F000000;

        bool TryAddFromDynamicFallback(uint unicode)
        {
            m_Unavailable ??= new HashSet<uint>();
            if (m_Unavailable.Contains(unicode)) return false;
            m_Unavailable.Add(unicode);
            var atlas = atlasTexture;
            if (atlas == null || atlas.Pixels32 == null || m_FreeGlyphRects == null || m_FreeGlyphRects.Count == 0) return false;
            var source = FindSourceFont(this, unicode, 0);
            if (source == null) return false;
            int gi = source.GlyphIndex((int)unicode);
            float size = m_FaceInfo.pointSize > 0 ? m_FaceInfo.pointSize : 86f;
            float scale = source.ScaleFor(size);
            int pad = Math.Max(1, m_AtlasPadding);
            float gradient = (material != null && material.HasProperty("_GradientScale")) ? material.GetFloat("_GradientScale") : pad + 1;
            var sdf = source.Sdf(gi, scale, pad, 128, 255f / (2f * gradient), out int w, out int h, out int xo, out int yo);
            var g = new Glyph { m_Index = s_NextDynamicGlyph++, m_Scale = 1f, m_AtlasIndex = 0 };
            g.m_Metrics = new UnityEngine.TextCore.GlyphMetrics(0, 0, 0, 0, source.Advance(gi, scale));
            if (sdf != null)
            {
                if (!Allocate(w, h, out int ax, out int ay)) { Log.NotYet($"TMP glyph U+{unicode:X4}: no room left in {name}'s atlas"); return false; }
                var px = atlas.Pixels32; int aw = atlas.width;
                for (int j = 0; j < h; j++)
                {
                    int row = (ay + h - 1 - j) * aw + ax;   // stb rows run top-down; the atlas is bottom-up
                    for (int i = 0; i < w; i++) px[row + i] = new Color32(255, 255, 255, sdf[j * w + i]);
                }
                atlas.Apply(false);
                g.m_GlyphRect = new GlyphRect(ax + pad, ay + pad, w - 2 * pad, h - 2 * pad);
                g.m_Metrics = new UnityEngine.TextCore.GlyphMetrics(w - 2 * pad, h - 2 * pad, xo + pad, -(yo + pad), source.Advance(gi, scale));
            }
            m_GlyphTable.Add(g); m_GlyphLookup[g.m_Index] = g;
            var c = new TMP_Character(unicode, g);
            m_CharacterTable.Add(c); m_CharacterLookup[unicode] = c;
            Log.Info($"TMP: U+{unicode:X4} added to {name}'s atlas from {source.Name}");
            return true;
        }

        static Kettle.UI.UiFont FindSourceFont(TMP_FontAsset a, uint unicode, int depth)
        {
            if (a == null || depth > 4 || a.m_FallbackFontAssetTable == null) return null;
            foreach (var fb in a.m_FallbackFontAssetTable)
            {
                if (fb == null || fb == a) continue;
                if (fb.m_AtlasPopulationMode == AtlasPopulationMode.Dynamic && !string.IsNullOrEmpty(fb.m_SourceFontFileGUID))
                {
                    var f = LoadSource(fb.m_SourceFontFileGUID);
                    if (f != null && f.Has((int)unicode)) return f;
                }
                var deeper = FindSourceFont(fb, unicode, depth + 1);
                if (deeper != null) return deeper;
            }
            return null;
        }

        static Kettle.UI.UiFont LoadSource(string guid)
        {
            s_SourceFonts ??= new Dictionary<string, Kettle.UI.UiFont>();
            if (s_SourceFonts.TryGetValue(guid, out var f)) return f;
            try
            {
                var path = Kettle.Compat.Loading.AssetLoader.Db?.GetFullPath(guid);
                f = path != null && System.IO.File.Exists(path) ? new Kettle.UI.UiFont(path) : null;
            }
            catch (Exception e) { Log.Warn($"TMP: source font {guid}: {e.Message}"); f = null; }
            s_SourceFonts[guid] = f;
            return f;
        }

        /// <summary>The smallest free rectangle that fits, cut guillotine-style (the rest stays free).</summary>
        bool Allocate(int w, int h, out int x, out int y)
        {
            x = y = 0;
            int best = -1; long bestArea = long.MaxValue;
            for (int i = 0; i < m_FreeGlyphRects.Count; i++)
            {
                var r = m_FreeGlyphRects[i];
                if (r.m_Width < w || r.m_Height < h) continue;
                long area = (long)r.m_Width * r.m_Height;
                if (area < bestArea) { bestArea = area; best = i; }
            }
            if (best < 0) return false;
            var f = m_FreeGlyphRects[best];
            m_FreeGlyphRects.RemoveAt(best);
            x = f.m_X; y = f.m_Y;
            if (f.m_Width - w > 0) m_FreeGlyphRects.Add(new GlyphRect(f.m_X + w, f.m_Y, f.m_Width - w, h));
            if (f.m_Height - h > 0) m_FreeGlyphRects.Add(new GlyphRect(f.m_X, f.m_Y + h, f.m_Width, f.m_Height - h));
            return true;
        }

        float ITextFont.GetKerning(uint firstGlyph, uint secondGlyph)
        {
            Read();
            return m_Kerning.TryGetValue((ulong)firstGlyph << 32 | secondGlyph, out var k) ? k : 0;
        }
    }

    /// <summary>TMP's project settings (Resources/TMP Settings.asset).</summary>
    public class TMP_Settings : ScriptableObject
    {
        [SerializeField] internal bool m_enableWordWrapping = true;
        [SerializeField] internal TextWrappingModes m_TextWrappingMode = TextWrappingModes.Normal;
        [SerializeField] internal bool m_enableKerning = true;
        [SerializeField] internal bool m_enableExtraPadding;
        [SerializeField] internal bool m_enableTintAllSprites;
        [SerializeField] internal bool m_enableParseEscapeCharacters = true;
        [SerializeField] internal bool m_EnableRaycastTarget = true;
        [SerializeField] internal bool m_GetFontFeaturesAtRuntime = true;
        [SerializeField] internal int m_missingGlyphCharacter;
        [SerializeField] internal bool m_warningsDisabled;
        [SerializeField] internal TMP_FontAsset m_defaultFontAsset;
        [SerializeField] internal string m_defaultFontAssetPath = "Fonts & Materials/";
        [SerializeField] internal float m_defaultFontSize = 36;
        [SerializeField] internal float m_defaultAutoSizeMinRatio = 0.5f;
        [SerializeField] internal float m_defaultAutoSizeMaxRatio = 2f;
        [SerializeField] internal Vector2 m_defaultTextMeshProTextContainerSize = new Vector2(20, 5);
        [SerializeField] internal Vector2 m_defaultTextMeshProUITextContainerSize = new Vector2(200, 50);
        [SerializeField] internal bool m_autoSizeTextContainer;
        [SerializeField] internal bool m_IsTextObjectScaleStatic;
        [SerializeField] internal List<TMP_FontAsset> m_fallbackFontAssets = new List<TMP_FontAsset>();
        [SerializeField] internal bool m_matchMaterialPreset = true;
        [SerializeField] internal bool m_HideSubTextObjects = true;

        static TMP_Settings s_Instance;
        static bool s_Loaded, s_DefaultFontTried;

        public static TMP_Settings instance
        {
            get
            {
                if (s_Instance == null && !s_Loaded)
                {
                    s_Loaded = true;
                    try { s_Instance = TmpFonts.Source?.LoadSettings(); }
                    catch (Exception e) { Log.Exception(e, "TMP settings"); }
                    if (s_Instance == null) s_Instance = CreateInstance<TMP_Settings>();
                }
                return s_Instance;
            }
        }
        /// <summary>For the asset loader: replace the settings instance.</summary>
        public static void SetInstance(TMP_Settings settings) { s_Instance = settings; s_Loaded = settings != null; s_DefaultFontTried = false; }

        public static string version => "3.2.0 (Kettle)";
        public static TextWrappingModes textWrappingMode => instance.m_TextWrappingMode;
        public static bool enableWordWrapping => instance.m_TextWrappingMode != TextWrappingModes.NoWrap;
        public static bool enableKerning => instance.m_enableKerning;
        public static bool enableExtraPadding => instance.m_enableExtraPadding;
        public static bool enableTintAllSprites => instance.m_enableTintAllSprites;
        public static bool enableParseEscapeCharacters => instance.m_enableParseEscapeCharacters;
        public static bool enableRaycastTarget => instance.m_EnableRaycastTarget;
        public static int missingGlyphCharacter { get => instance.m_missingGlyphCharacter; set => instance.m_missingGlyphCharacter = value; }
        public static bool warningsDisabled => instance.m_warningsDisabled;
        public static float defaultFontSize => instance.m_defaultFontSize;
        public static float defaultTextAutoSizingMinRatio => instance.m_defaultAutoSizeMinRatio;
        public static float defaultTextAutoSizingMaxRatio => instance.m_defaultAutoSizeMaxRatio;
        public static Vector2 defaultTextMeshProTextContainerSize => instance.m_defaultTextMeshProTextContainerSize;
        public static Vector2 defaultTextMeshProUITextContainerSize => instance.m_defaultTextMeshProUITextContainerSize;
        public static bool autoSizeTextContainer => instance.m_autoSizeTextContainer;
        public static List<TMP_FontAsset> fallbackFontAssets => instance.m_fallbackFontAssets;
        public static bool matchMaterialPreset => instance.m_matchMaterialPreset;
        public static string defaultFontAssetPath => instance.m_defaultFontAssetPath;

        public static TMP_FontAsset defaultFontAsset
        {
            get
            {
                var s = instance;
                if (s.m_defaultFontAsset == null && !s_DefaultFontTried)
                {
                    s_DefaultFontTried = true;
                    try { s.m_defaultFontAsset = TmpFonts.Source?.LoadDefaultFontAsset(); }
                    catch (Exception e) { Log.Exception(e, "TMP default font"); }
                    if (s.m_defaultFontAsset == null) Log.NotYet("TMP default font asset (set TMPro.TmpFonts.Source)");
                }
                return s.m_defaultFontAsset;
            }
            set => instance.m_defaultFontAsset = value;
        }
    }
}
