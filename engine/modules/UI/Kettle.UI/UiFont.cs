using StbTrueTypeSharp;
using static StbTrueTypeSharp.StbTrueType;

namespace Kettle.UI;

/// <summary>One TTF/OTF face baked at two pixel sizes into a coverage atlas (printable ASCII), with a white block for
/// solid fills. Loaded once; text drawing then only reads tables.</summary>
public sealed unsafe class UiFont
{
    public const int AtlasSize = 512;
    public readonly byte[] Atlas = new byte[AtlasSize * AtlasSize];
    public readonly string Path;
    const int First = 32, Count = 95;
    readonly Face[] faces = new Face[2];

    public struct Glyph { public float U0, V0, U1, V1, X, Y, W, H, Advance; }

    sealed class Face
    {
        public float Size, Ascent, LineHeight;
        public readonly Glyph[] Glyphs = new Glyph[Count];
    }

    /// <summary>The atlas point that is fully covered (for solid quads).</summary>
    public static readonly System.Numerics.Vector2 White = new(1.5f / AtlasSize, 1.5f / AtlasSize);

    public UiFont(string path, float normal = 15, float large = 22)
    {
        Path = path;
        byte[] data = File.ReadAllBytes(path);
        for (int y = 0; y < 4; y++) for (int x = 0; x < 4; x++) Atlas[y * AtlasSize + x] = 255;
        int top = 4;
        fixed (byte* d = data)
        {
            int offset = stbtt_GetFontOffsetForIndex(d, 0);
            if (offset < 0) throw new InvalidDataException(path + ": not a font");
            var info = new stbtt_fontinfo();
            if (stbtt_InitFont(info, d, offset) == 0) throw new InvalidDataException(path + ": not a font stb_truetype can read");
            float[] sizes = { normal, large };
            for (int f = 0; f < 2; f++)
            {
                const int bw = AtlasSize, bh = 200;
                var bitmap = new byte[bw * bh];
                var baked = new stbtt_bakedchar[Count];
                int rows;
                fixed (byte* b = bitmap)
                fixed (stbtt_bakedchar* c = baked)
                    rows = stbtt_BakeFontBitmap(d, offset, sizes[f], b, bw, bh, First, Count, c);
                if (rows <= 0) throw new InvalidDataException($"{path}: {sizes[f]} px doesn't fit the atlas");
                if (top + rows > AtlasSize) throw new InvalidDataException($"{path}: atlas full");
                Array.Copy(bitmap, 0, Atlas, top * AtlasSize, rows * AtlasSize);

                float scale = stbtt_ScaleForPixelHeight(info, sizes[f]);
                int ascent, descent, gap;
                stbtt_GetFontVMetrics(info, &ascent, &descent, &gap);
                var face = new Face { Size = sizes[f], Ascent = ascent * scale, LineHeight = (ascent - descent + gap) * scale };
                for (int i = 0; i < Count; i++)
                {
                    var c = baked[i];
                    face.Glyphs[i] = new Glyph
                    {
                        U0 = c.x0 / (float)AtlasSize, V0 = (c.y0 + top) / (float)AtlasSize,
                        U1 = c.x1 / (float)AtlasSize, V1 = (c.y1 + top) / (float)AtlasSize,
                        X = c.xoff, Y = c.yoff, W = c.x1 - c.x0, H = c.y1 - c.y0, Advance = c.xadvance,
                    };
                }
                faces[f] = face;
                top += rows + 2;
            }
        }
    }

    public float LineHeight(TextSize s) => faces[(int)s].LineHeight;
    public float Ascent(TextSize s) => faces[(int)s].Ascent;

    public ref readonly Glyph Get(char ch, TextSize s)
    {
        int i = ch - First;
        if ((uint)i >= Count) i = '?' - First;
        return ref faces[(int)s].Glyphs[i];
    }

    public float Measure(ReadOnlySpan<char> text, TextSize s)
    {
        float w = 0;
        foreach (char c in text) w += Get(c, s).Advance;
        return MathF.Ceiling(w);
    }

    /// <summary>The first font found among the system's usual UI fonts, or null.</summary>
    public static UiFont LoadSystem()
    {
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        string[] candidates =
        {
            System.IO.Path.Combine(win, "segoeui.ttf"),
            "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
            "/usr/share/fonts/TTF/DejaVuSans.ttf",
            "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf",
            "/usr/share/fonts/truetype/noto/NotoSans-Regular.ttf",
            "/System/Library/Fonts/Supplemental/Arial.ttf",
            "/Library/Fonts/Arial.ttf",
        };
        foreach (var p in candidates)
        {
            if (string.IsNullOrEmpty(p) || !File.Exists(p)) continue;
            try { return new UiFont(p); }
            catch (InvalidDataException e) { Log.Warn(e.Message); }
        }
        Log.Warn("no UI font found; text won't be drawn");
        return null;
    }
}
