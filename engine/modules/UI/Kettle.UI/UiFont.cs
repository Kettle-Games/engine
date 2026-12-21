using StbTrueTypeSharp;
using static StbTrueTypeSharp.StbTrueType;

namespace Kettle.UI;

/// <summary>One TTF/OTF face baked at three sizes (normal, large, and small for captions and key chips) into a coverage atlas (printable ASCII), with a white block for solid
/// fills. Sizes are in points; the glyphs are baked at <c>points × scale</c> pixels (the UI scale: 1.5 on a 150%
/// display), and every metric it answers is in points again, so layout never sees the scale. Made once per scale or
/// theme change (never per frame); text drawing then only reads tables.</summary>
public sealed unsafe class UiFont
{
    /// <summary>The atlas's side in pixels: 512, or larger when big sizes at a high scale need it.</summary>
    public readonly int AtlasSize;
    public readonly byte[] Atlas;
    public readonly string Path;
    /// <summary>Pixels per point the glyphs were baked at.</summary>
    public readonly float Scale;
    const int First = 32, Ascii = 95;
    /// <summary>Beyond ASCII: Latin-1's letters and marks (é, ·, ×), then a few the shells use (… → ← — • and curly quotes).</summary>
    static readonly int[] More = MakeMore();
    const int Count = Ascii + 96 + 13;
    static int[] MakeMore()
    {
        var m = new List<int>();
        for (int c = 0xA0; c <= 0xFF; c++) m.Add(c);
        m.AddRange(new[] { 0x2026, 0x2192, 0x2190, 0x2014, 0x2022, 0x2191, 0x2193, 0x2318, 0x203A, 0x201C, 0x201D, 0x2018, 0x2019 });
        return m.ToArray();
    }
    readonly Face[] faces = new Face[6];

    public struct Glyph { public float U0, V0, U1, V1, X, Y, W, H, Advance; }

    sealed class Face
    {
        public float Size, Ascent, LineHeight;
        public readonly Glyph[] Glyphs = new Glyph[Count];
    }

    /// <summary>The atlas point that is fully covered (for solid quads).</summary>
    public readonly System.Numerics.Vector2 White;

    /// <summary>A white block's atlas point for an atlas of <paramref name="size"/> (no font: the overlay's own).</summary>
    public static System.Numerics.Vector2 WhiteFor(int size) => new(1.5f / size, 1.5f / size);

    /// <param name="boldPath">The bold face (titles); null or missing: the regular one.</param>
    /// <param name="monoPath">A monospaced face (values); null or missing: the regular one.</param>
    public UiFont(string path, float normal = 13, float large = 19, float scale = 1, float small = 0, UiSpriteSet sprites = null, string boldPath = null, string monoPath = null)
    {
        if (small <= 0) small = MathF.Round(normal * 0.77f);
        Path = path;
        Scale = scale = Math.Clamp(scale, 0.5f, 4);
        byte[] regular = File.ReadAllBytes(path);
        byte[] bold = ReadOr(boldPath, regular), mono = ReadOr(monoPath, regular);
        var data = new[] { regular, regular, regular, bold, bold, mono };
        var baked = BakeSprites(sprites, scale);
        // the smallest square atlas the three sizes fit in
        for (int size = 512; ; size *= 2)
        {
            if (size > 4096) throw new InvalidDataException($"{path}: {normal}/{large}/{small} pt at {scale}x doesn't fit a 4096 atlas");
            var atlas = new byte[size * size];
            if (Bake(data, atlas, size, new[] { normal * scale, large * scale, small * scale, normal * scale, large * scale, small * scale }, out int top) && Pack(baked, atlas, size, top))
            { AtlasSize = size; Atlas = atlas; break; }
        }
        White = WhiteFor(AtlasSize);
    }

    static byte[] ReadOr(string path, byte[] fallback)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return fallback;
        try { return File.ReadAllBytes(path); } catch (IOException) { return fallback; }
    }

    bool Bake(byte[][] data, byte[] atlas, int size, float[] pixels, out int top)
    {
        top = 0;
        for (int y = 0; y < 4; y++) for (int x = 0; x < 4; x++) atlas[y * size + x] = 255;
        top = 4;
        for (int f = 0; f < pixels.Length; f++)
            if (!BakeFace(data[f], atlas, size, f, pixels[f], ref top)) return false;
        return true;
    }

    bool BakeFace(byte[] data, byte[] atlas, int size, int f, float facePixels, ref int top)
    {
        fixed (byte* d = data)
        {
            int offset = stbtt_GetFontOffsetForIndex(d, 0);
            if (offset < 0) throw new InvalidDataException(Path + ": not a font");
            var info = new stbtt_fontinfo();
            if (stbtt_InitFont(info, d, offset) == 0) throw new InvalidDataException(Path + ": not a font stb_truetype can read");
            // a size is the em, as CSS's font-size (the spec's 11 px labels): stb_truetype's bake takes the height
            // from ascent to descent, which is 1.16 em in DejaVu and 1.21 in Inter, so it gets that much more
            float emToHeight = stbtt_ScaleForMappingEmToPixels(info, 1) / stbtt_ScaleForPixelHeight(info, 1);
            {
                float h = facePixels * emToHeight;
                int bw = size, bh = size - top;
                if (bh <= 0) return false;
                var bitmap = new byte[bw * bh];
                var baked = new stbtt_bakedchar[Ascii];
                int rows;
                fixed (byte* b = bitmap)
                fixed (stbtt_bakedchar* c = baked)
                    rows = stbtt_BakeFontBitmap(d, offset, h, b, bw, bh, First, Ascii, c);
                if (rows <= 0 || top + rows > size) return false;   // a bigger atlas
                Array.Copy(bitmap, 0, atlas, top * size, rows * size);

                float s = stbtt_ScaleForPixelHeight(info, h);
                int ascent, descent, gap;
                stbtt_GetFontVMetrics(info, &ascent, &descent, &gap);
                float k = 1 / Scale;   // pixels back to points
                var face = new Face { Size = facePixels * k, Ascent = ascent * s * k, LineHeight = (ascent - descent + gap) * s * k };
                for (int i = 0; i < Ascii; i++)
                {
                    var c = baked[i];
                    face.Glyphs[i] = new Glyph
                    {
                        U0 = c.x0 / (float)size, V0 = (c.y0 + top) / (float)size,
                        U1 = c.x1 / (float)size, V1 = (c.y1 + top) / (float)size,
                        X = c.xoff * k, Y = c.yoff * k, W = (c.x1 - c.x0) * k, H = (c.y1 - c.y0) * k, Advance = c.xadvance * k,
                    };
                }
                top += rows + 2;
                // the rest one by one, packed in rows below (a glyph the face lacks shows as '?')
                int px = 1, rowH = 0;
                for (int i = 0; i < More.Length; i++)
                {
                    int cp = More[i];
                    if (stbtt_FindGlyphIndex(info, cp) == 0) { face.Glyphs[Ascii + i] = face.Glyphs['?' - First]; continue; }
                    int x0, y0, x1, y1, adv, lsb;
                    stbtt_GetCodepointBitmapBox(info, cp, s, s, &x0, &y0, &x1, &y1);
                    stbtt_GetCodepointHMetrics(info, cp, &adv, &lsb);
                    int gw = x1 - x0, gh = y1 - y0;
                    if (px + gw + 1 > size) { px = 1; top += rowH + 1; rowH = 0; }
                    if (top + gh + 1 > size) return false;
                    if (gw > 0 && gh > 0)
                        fixed (byte* a = atlas) stbtt_MakeCodepointBitmap(info, a + top * size + px, gw, gh, size, s, s, cp);
                    face.Glyphs[Ascii + i] = new Glyph
                    {
                        U0 = px / (float)size, V0 = top / (float)size, U1 = (px + gw) / (float)size, V1 = (top + gh) / (float)size,
                        X = x0 * k, Y = y0 * k, W = gw * k, H = gh * k, Advance = MathF.Round(adv * s) * k,
                    };
                    px += gw + 1;
                    rowH = Math.Max(rowH, gh);
                }
                top += rowH + 2;
                faces[f] = face;
            }
        }
        return true;
    }

    // ---- sprites: vector pictures (the shell's icons) baked beside the glyphs ----

    /// <summary>Each sprite's coverage at each size: [image * 2 + layer][size], null where a layer is empty.</summary>
    sealed class BakedSprites
    {
        public float[] Points;
        public byte[][][] Cover;
        public int[] Pixels;
    }

    Glyph[][] sprites;
    float[] spritePoints;

    static BakedSprites BakeSprites(UiSpriteSet set, float scale)
    {
        if (set == null || set.Images.Length == 0 || set.Points.Length == 0) return null;
        var b = new BakedSprites { Points = set.Points, Cover = new byte[set.Images.Length * 2][][], Pixels = new int[set.Points.Length] };
        for (int s = 0; s < set.Points.Length; s++) b.Pixels[s] = Math.Max(1, (int)MathF.Round(set.Points[s] * scale));
        for (int i = 0; i < set.Images.Length; i++)
            for (int layer = 0; layer < 2; layer++)
            {
                var c = b.Cover[i * 2 + layer] = new byte[set.Points.Length][];
                for (int s = 0; s < set.Points.Length; s++)
                    c[s] = set.Images[i].Bake(b.Pixels[s], layer == 1, set.StrokeScale(set.Points[s]));
            }
        return b;
    }

    /// <summary>Packs the baked sprites in rows below <paramref name="top"/>; false when they don't fit.</summary>
    bool Pack(BakedSprites b, byte[] atlas, int size, int top)
    {
        if (b == null) return true;
        var table = new Glyph[b.Cover.Length][];
        int px = 1, rowH = 0;
        top += 1;
        float k = 1 / Scale;
        for (int s = 0; s < b.Pixels.Length; s++)
        {
            int n = b.Pixels[s];
            for (int i = 0; i < b.Cover.Length; i++)
            {
                table[i] ??= new Glyph[b.Pixels.Length];
                var cov = b.Cover[i][s];
                if (cov == null) continue;
                // a pixel of space round each, so linear filtering never bleeds a neighbour in
                if (px + n + 1 > size) { px = 1; top += rowH + 1; rowH = 0; }
                if (top + n + 1 > size) return false;
                for (int y = 0; y < n; y++) Array.Copy(cov, y * n, atlas, (top + y) * size + px, n);
                table[i][s] = new Glyph
                {
                    U0 = px / (float)size, V0 = top / (float)size, U1 = (px + n) / (float)size, V1 = (top + n) / (float)size,
                    W = n * k, H = n * k, Advance = n * k,
                };
                px += n + 1;
                rowH = Math.Max(rowH, n);
            }
        }
        sprites = table;
        spritePoints = b.Points;
        return true;
    }

    static readonly Glyph NoSprite = default;

    /// <summary>Sprite <paramref name="image"/>'s <paramref name="layer"/> (0: tinted, 1: its white edge) at the baked
    /// size nearest <paramref name="points"/>; W is 0 when there's none.</summary>
    public ref readonly Glyph Sprite(int image, int layer, float points)
    {
        int i = image * 2 + layer;
        if (sprites == null || (uint)i >= (uint)sprites.Length) return ref NoSprite;
        int best = 0;
        for (int s = 1; s < spritePoints.Length; s++)
            if (MathF.Abs(spritePoints[s] - points) < MathF.Abs(spritePoints[best] - points)) best = s;
        return ref sprites[i][best];
    }

    /// <summary>True when this font carries baked sprites.</summary>
    public bool HasSprites => sprites != null;

    /// <summary>The size in points a text size was baked for (its pixels are this times <see cref="Scale"/>).</summary>
    public float Size(TextSize s) => faces[(int)s].Size;
    public float LineHeight(TextSize s) => faces[(int)s].LineHeight;
    public float Ascent(TextSize s) => faces[(int)s].Ascent;

    public ref readonly Glyph Get(char ch, TextSize s)
    {
        int i = ch - First;
        if ((uint)i >= Ascii) i = ch >= 0xA0 && ch <= 0xFF ? Ascii + ch - 0xA0 : Extra(ch);
        return ref faces[(int)s].Glyphs[i];
    }

    static int Extra(char ch)
    {
        for (int j = 96; j < More.Length; j++) if (More[j] == ch) return Ascii + j;
        return '?' - First;
    }

    public float Measure(ReadOnlySpan<char> text, TextSize s)
    {
        float w = 0;
        foreach (char c in text) w += Get(c, s).Advance;
        return MathF.Ceiling(w * Scale) / Scale;
    }

    /// <summary>The system UI fonts tried in order (Segoe UI on Windows, then the usual Linux and macOS faces).</summary>
    public static IEnumerable<string> SystemCandidates()
    {
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        if (!string.IsNullOrEmpty(win)) yield return System.IO.Path.Combine(win, "segoeui.ttf");
        yield return "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf";
        yield return "/usr/share/fonts/TTF/DejaVuSans.ttf";
        yield return "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf";
        yield return "/usr/share/fonts/truetype/noto/NotoSans-Regular.ttf";
        yield return "/System/Library/Fonts/Supplemental/Arial.ttf";
        yield return "/Library/Fonts/Arial.ttf";
    }

    /// <summary>A font file's bold beside it (segoeui.ttf → segoeuib.ttf, DejaVuSans.ttf → DejaVuSans-Bold.ttf,
    /// Inter-Regular.ttf → Inter-SemiBold.ttf or -Bold), or null.</summary>
    public static string BoldOf(string path)
    {
        string dir = System.IO.Path.GetDirectoryName(path) ?? "", name = System.IO.Path.GetFileNameWithoutExtension(path), ext = System.IO.Path.GetExtension(path);
        var tries = new List<string>();
        if (name.Equals("segoeui", StringComparison.OrdinalIgnoreCase)) { tries.Add("seguisb"); tries.Add("segoeuib"); }
        if (name.EndsWith("-Regular", StringComparison.Ordinal)) { string b = name[..^8]; tries.Add(b + "-SemiBold"); tries.Add(b + "-Bold"); }
        tries.Add(name + "-Bold");
        tries.Add(name + " Bold");
        foreach (var t in tries)
        {
            string p = System.IO.Path.Combine(dir, t + ext);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>The system's monospaced fonts tried in order (Consolas, DejaVu Sans Mono, Liberation Mono, Menlo).</summary>
    public static IEnumerable<string> MonoCandidates()
    {
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        if (!string.IsNullOrEmpty(win)) yield return System.IO.Path.Combine(win, "consola.ttf");
        yield return "/usr/share/fonts/truetype/dejavu/DejaVuSansMono.ttf";
        yield return "/usr/share/fonts/TTF/DejaVuSansMono.ttf";
        yield return "/usr/share/fonts/truetype/liberation/LiberationMono-Regular.ttf";
        yield return "/System/Library/Fonts/Menlo.ttc";
    }

    /// <summary>The first font found among <paramref name="preferred"/> (file paths), then the system's usual UI
    /// fonts, baked at these sizes (points) and scale; or null.</summary>
    public static UiFont LoadSystem(float normal = 13, float large = 19, float scale = 1, IEnumerable<string> preferred = null, float small = 0, UiSpriteSet sprites = null)
    {
        foreach (var p in (preferred ?? Array.Empty<string>()).Concat(SystemCandidates()))
        {
            if (string.IsNullOrEmpty(p) || !File.Exists(p)) continue;
            try { return new UiFont(p, normal, large, scale, small, sprites, BoldOf(p), MonoCandidates().FirstOrDefault(File.Exists)); }
            catch (InvalidDataException e) { Log.Warn(e.Message); }
        }
        Log.Warn("no UI font found; text won't be drawn");
        return null;
    }
}
