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
    /// <summary>Beyond ASCII: Latin-1's letters and marks (é, ·, ×), then a few the shells use (… → ← — •).</summary>
    static readonly int[] More = MakeMore();
    const int Count = Ascii + 96 + 9;
    static int[] MakeMore()
    {
        var m = new List<int>();
        for (int c = 0xA0; c <= 0xFF; c++) m.Add(c);
        m.AddRange(new[] { 0x2026, 0x2192, 0x2190, 0x2014, 0x2022, 0x2191, 0x2193, 0x2318, 0x203A });
        return m.ToArray();
    }
    readonly Face[] faces = new Face[3];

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

    public UiFont(string path, float normal = 15, float large = 22, float scale = 1, float small = 0)
    {
        if (small <= 0) small = MathF.Round(normal * 0.77f);
        Path = path;
        Scale = scale = Math.Clamp(scale, 0.5f, 4);
        byte[] data = File.ReadAllBytes(path);
        // the smallest square atlas the three sizes fit in
        for (int size = 512; ; size *= 2)
        {
            if (size > 4096) throw new InvalidDataException($"{path}: {normal}/{large}/{small} pt at {scale}x doesn't fit a 4096 atlas");
            var atlas = new byte[size * size];
            if (Bake(data, atlas, size, new[] { normal * scale, large * scale, small * scale })) { AtlasSize = size; Atlas = atlas; break; }
        }
        White = WhiteFor(AtlasSize);
    }

    bool Bake(byte[] data, byte[] atlas, int size, float[] pixels)
    {
        for (int y = 0; y < 4; y++) for (int x = 0; x < 4; x++) atlas[y * size + x] = 255;
        int top = 4;
        fixed (byte* d = data)
        {
            int offset = stbtt_GetFontOffsetForIndex(d, 0);
            if (offset < 0) throw new InvalidDataException(Path + ": not a font");
            var info = new stbtt_fontinfo();
            if (stbtt_InitFont(info, d, offset) == 0) throw new InvalidDataException(Path + ": not a font stb_truetype can read");
            for (int f = 0; f < pixels.Length; f++)
            {
                int bw = size, bh = size - top;
                if (bh <= 0) return false;
                var bitmap = new byte[bw * bh];
                var baked = new stbtt_bakedchar[Ascii];
                int rows;
                fixed (byte* b = bitmap)
                fixed (stbtt_bakedchar* c = baked)
                    rows = stbtt_BakeFontBitmap(d, offset, pixels[f], b, bw, bh, First, Ascii, c);
                if (rows <= 0 || top + rows > size) return false;   // a bigger atlas
                Array.Copy(bitmap, 0, atlas, top * size, rows * size);

                float s = stbtt_ScaleForPixelHeight(info, pixels[f]);
                int ascent, descent, gap;
                stbtt_GetFontVMetrics(info, &ascent, &descent, &gap);
                float k = 1 / Scale;   // pixels back to points
                var face = new Face { Size = pixels[f] * k, Ascent = ascent * s * k, LineHeight = (ascent - descent + gap) * s * k };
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

    /// <summary>The first font found among <paramref name="preferred"/> (file paths), then the system's usual UI
    /// fonts, baked at these sizes (points) and scale; or null.</summary>
    public static UiFont LoadSystem(float normal = 15, float large = 22, float scale = 1, IEnumerable<string> preferred = null, float small = 0)
    {
        foreach (var p in (preferred ?? Array.Empty<string>()).Concat(SystemCandidates()))
        {
            if (string.IsNullOrEmpty(p) || !File.Exists(p)) continue;
            try { return new UiFont(p, normal, large, scale, small); }
            catch (InvalidDataException e) { Log.Warn(e.Message); }
        }
        Log.Warn("no UI font found; text won't be drawn");
        return null;
    }
}
