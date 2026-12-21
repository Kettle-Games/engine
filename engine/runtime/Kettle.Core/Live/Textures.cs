using System.Numerics;

namespace Kettle;

public enum TextureFormat { Alpha8 = 1, RGB24 = 3, RGBA32 = 4, ARGB32 = 5, R8 = 63, RGBAFloat = 20, RGBAHalf = 17 }
public enum TextureWrapMode { Repeat, Clamp, Mirror, MirrorOnce }
public enum FilterMode { Point, Bilinear, Trilinear }
public enum SpriteMeshType { FullRect, Tight }

/// <summary>A picture's size and how it is sampled (Unity's Texture).</summary>
public abstract class Texture : Object
{
    public TextureWrapMode wrapMode;
    public FilterMode filterMode = FilterMode.Bilinear;
    public int anisoLevel = 1;
    public abstract int width { get; }
    public abstract int height { get; }
}

/// <summary>
/// A picture made or changed in code, with Unity's API: pixels are set on the CPU, and <see cref="Apply"/> hands them
/// to whatever draws it (the game UI uploads it the next time it is drawn). Row 0 is the bottom, as in Unity. Kept as
/// 8-bit RGBA whatever format is asked for.
/// </summary>
public sealed class Texture2D : Texture
{
    int w, h;
    internal byte[] pixels;   // (replaced whole only by Take: a picture read again)

    /// <summary>Bumped by <see cref="Apply"/>; a renderer uploads again when it differs from what it has.</summary>
    public int version { get; private set; }
    /// <summary>What a renderer made of it (its GPU texture), and for which <see cref="version"/>: for renderers only.</summary>
    public object gpu;
    public int gpuVersion = -1;

    /// <summary>Destroyed (<c>Object.Destroy</c>): it reads as false, as Unity's does, draws as nothing, and the GPU
    /// copies made of it are freed (each cache sweeps when <see cref="DestroyedCount"/> moves).</summary>
    public bool destroyed { get; private set; }
    internal override bool gone => destroyed;
    static int destroyedCount;

    /// <summary>Goes up each time a Texture2D is destroyed: a cache of GPU copies looks for destroyed ones only then.</summary>
    public static int DestroyedCount => Volatile.Read(ref destroyedCount);

    internal void Destroy()
    {
        if (destroyed) return;
        destroyed = true;
        Interlocked.Increment(ref destroyedCount);
    }

    public Texture2D(int width, int height) : this(width, height, TextureFormat.RGBA32, true) { }
    public Texture2D(int width, int height, TextureFormat format, bool mipChain) : this(width, height, format, mipChain, false) { }
    public Texture2D(int width, int height, TextureFormat format, bool mipChain, bool linear)
    {
        if (width <= 0 || height <= 0) throw new ArgumentException($"a texture of {width}×{height}");
        w = width; h = height;
        pixels = new byte[w * h * 4];
        this.format = format;
    }

    public readonly TextureFormat format;

    protected internal override Object Copy()
    {
        var t = new Texture2D(w, h, format, false) { wrapMode = wrapMode, filterMode = filterMode, anisoLevel = anisoLevel };
        pixels.CopyTo(t.pixels, 0);
        return t;
    }
    /// <summary>Takes another texture's size and pixels as its own (a picture read again from its changed file), handed
    /// on whole (<see cref="Apply"/>).</summary>
    internal void Take(Texture2D from)
    {
        w = from.w; h = from.h; pixels = from.pixels;
        Apply();
    }

    public override int width => w;
    public override int height => h;

    /// <summary>The pixels as RGBA bytes, bottom row first.</summary>
    public ReadOnlySpan<byte> Pixels => pixels;

    public void SetPixel(int x, int y, Color c)
    {
        if ((uint)x >= (uint)w || (uint)y >= (uint)h) return;
        Color32 p = c;
        int i = (y * w + x) * 4;
        pixels[i] = p.r; pixels[i + 1] = p.g; pixels[i + 2] = p.b; pixels[i + 3] = p.a;
    }

    public Color GetPixel(int x, int y)
    {
        x = Math.Clamp(x, 0, w - 1); y = Math.Clamp(y, 0, h - 1);
        int i = (y * w + x) * 4;
        return new Color32(pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]);
    }

    /// <summary>Bilinear at UV (0..1).</summary>
    public Color GetPixelBilinear(float u, float v)
    {
        float x = u * w - 0.5f, y = v * h - 0.5f;
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        float fx = x - x0, fy = y - y0;
        Vector4 a = (Vector4)GetPixel(x0, y0), b = (Vector4)GetPixel(x0 + 1, y0), c = (Vector4)GetPixel(x0, y0 + 1), d = (Vector4)GetPixel(x0 + 1, y0 + 1);
        return Vector4.Lerp(Vector4.Lerp(a, b, fx), Vector4.Lerp(c, d, fx), fy);
    }

    public void SetPixels(Color[] colors) => SetPixels(0, 0, w, h, colors);

    public void SetPixels(int x, int y, int blockWidth, int blockHeight, Color[] colors)
    {
        for (int j = 0; j < blockHeight; j++)
            for (int i = 0; i < blockWidth; i++) SetPixel(x + i, y + j, colors[j * blockWidth + i]);
    }

    public void SetPixels32(Color32[] colors)
    {
        int n = Math.Min(colors.Length, w * h);
        for (int i = 0; i < n; i++)
        {
            pixels[i * 4] = colors[i].r; pixels[i * 4 + 1] = colors[i].g; pixels[i * 4 + 2] = colors[i].b; pixels[i * 4 + 3] = colors[i].a;
        }
    }

    public Color[] GetPixels()
    {
        var c = new Color[w * h];
        for (int i = 0; i < c.Length; i++) c[i] = new Color32(pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2], pixels[i * 4 + 3]);
        return c;
    }

    public Color32[] GetPixels32()
    {
        var c = new Color32[w * h];
        for (int i = 0; i < c.Length; i++) c[i] = new Color32(pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2], pixels[i * 4 + 3]);
        return c;
    }

    /// <summary>Hands the pixels set so far to whatever draws the texture.</summary>
    public void Apply(bool updateMipmaps = true, bool makeNoLongerReadable = false) { version++; wholeVersion = version; rowsLo = colsLo = int.MaxValue; rowsHi = colsHi = -1; }

    /// <summary>Hands on a change to rows <paramref name="y0"/>..<paramref name="y1"/> only (a brush painting it): a
    /// renderer that had the texture before can upload just those rows (<see cref="ChangedRows"/>).</summary>
    public void ApplyRows(int y0, int y1) => ApplyRegion(0, y0, w - 1, y1);

    /// <summary>Hands on a change to pixels <paramref name="x0"/>..<paramref name="x1"/> of rows
    /// <paramref name="y0"/>..<paramref name="y1"/> only (a brush's dab): a renderer that had the texture before can
    /// upload just that rectangle (<see cref="ChangedRegion"/>).</summary>
    public void ApplyRegion(int x0, int y0, int x1, int y1)
    {
        version++;
        rowsLo = Math.Min(rowsLo, Math.Clamp(y0, 0, h - 1));
        rowsHi = Math.Max(rowsHi, Math.Clamp(y1, 0, h - 1));
        colsLo = Math.Min(colsLo, Math.Clamp(x0, 0, w - 1));
        colsHi = Math.Max(colsHi, Math.Clamp(x1, 0, w - 1));
    }

    /// <summary>As <see cref="ChangedRows"/>, with the columns: the rectangle every region applied since the
    /// renderer's copy lies in.</summary>
    public bool ChangedRegion(int since, out int x0, out int y0, out int x1, out int y1)
    {
        x0 = colsLo; x1 = colsHi;
        return ChangedRows(since, out y0, out y1) && colsHi >= colsLo;
    }

    /// <summary>Which rows changed since the renderer's copy at <paramref name="since"/> (a <see cref="version"/>):
    /// false when the whole picture must go again (an <see cref="Apply"/> since, or none of it is on the GPU yet). The
    /// rows are a superset: every row given to <see cref="ApplyRows"/> since the last whole Apply.</summary>
    public bool ChangedRows(int since, out int y0, out int y1)
    {
        y0 = rowsLo; y1 = rowsHi;
        return since >= wholeVersion && since <= version && rowsHi >= rowsLo;
    }
    int wholeVersion, rowsLo = int.MaxValue, rowsHi = -1, colsLo = int.MaxValue, colsHi = -1;

    /// <summary>The pixels to change in place (RGBA bytes, bottom row first); hand the change on with
    /// <see cref="Apply"/> or <see cref="ApplyRows"/>.</summary>
    public Span<byte> PixelsToChange => pixels;
    /// <summary>Kettle keeps every texture's pixels: always true.</summary>
    public bool isReadable => true;

    static Texture2D Solid(string name, Color c)
    {
        var t = new Texture2D(4, 4) { name = name };
        for (int y = 0; y < 4; y++) for (int x = 0; x < 4; x++) t.SetPixel(x, y, c);
        t.Apply();
        return t;
    }

    /// <summary>A PNG or JPEG file's picture (bottom row first, as every Texture2D).</summary>
    public static Texture2D Decode(byte[] file, string name)
    {
        if (Ktx2Rgba8(file, name) is { } cooked) return cooked;
        var image = StbImageSharp.ImageResult.FromMemory(file, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
        var t = new Texture2D(image.Width, image.Height) { name = name };
        int row = image.Width * 4;
        for (int y = 0; y < image.Height; y++)
            Buffer.BlockCopy(image.Data, (image.Height - 1 - y) * row, t.pixels, y * row, row);
        t.Apply();
        return t;
    }

    // A built game's pictures are cooked into KTX2 (by the Render module). One kept as RGBA8 reads back here: the first
    // level, its rows (top first, as in the file it came from) turned bottom first. A compressed one (BC7, ASTC) has no
    // pixels to read on the CPU, so it's refused with what it is.
    static ReadOnlySpan<byte> Ktx2Identifier => [0xAB, 0x4B, 0x54, 0x58, 0x20, 0x32, 0x30, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A];

    static Texture2D Ktx2Rgba8(byte[] file, string name)
    {
        if (file.Length < 104 || !file.AsSpan(0, 12).SequenceEqual(Ktx2Identifier)) return null;
        uint format = BitConverter.ToUInt32(file, 12);
        if (format is not (37 or 43))   // VK_FORMAT_R8G8B8A8_UNORM, _SRGB
            throw new FormatException($"a KTX2 picture in GPU format {format} (compressed): no pixels to read here");
        int w = (int)BitConverter.ToUInt32(file, 20), h = (int)BitConverter.ToUInt32(file, 24);
        if (BitConverter.ToUInt32(file, 44) != 0) throw new FormatException("a supercompressed KTX2 picture");
        long offset = (long)BitConverter.ToUInt64(file, 80), length = (long)BitConverter.ToUInt64(file, 88);   // level 0
        int row = w * 4;
        if (w <= 0 || h <= 0 || length < (long)row * h || offset + length > file.Length) throw new FormatException("a KTX2 picture whose first level doesn't fit");
        var t = new Texture2D(w, h) { name = name };
        for (int y = 0; y < h; y++)
            Buffer.BlockCopy(file, (int)offset + (h - 1 - y) * row, t.pixels, y * row, row);
        t.Apply();
        return t;
    }

    public static Texture2D whiteTexture { get; } = Solid("white", Color.white);
    public static Texture2D blackTexture { get; } = Solid("black", Color.black);
    public static Texture2D grayTexture { get; } = Solid("gray", new Color(0.5f, 0.5f, 0.5f));

    public override string ToString() => $"{name} (Texture2D {w}×{h})";
}

/// <summary>A region of a texture to draw in the UI (Unity's Sprite): its rectangle in pixels, pivot, pixels per
/// unit, and border (left, bottom, right, top) for nine-slicing.</summary>
public sealed class Sprite : Object
{
    public Texture2D texture { get; private init; }
    public Rect rect { get; private init; }
    /// <summary>In pixels from the rectangle's bottom-left.</summary>
    public Vector2 pivot { get; private init; }
    public float pixelsPerUnit { get; private init; } = 100;
    public Vector4 border { get; private init; }
    public Bounds bounds => new(new Vector3((rect.width * 0.5f - pivot.X) / pixelsPerUnit, (rect.height * 0.5f - pivot.Y) / pixelsPerUnit, 0),
        new Vector3(rect.width / pixelsPerUnit, rect.height / pixelsPerUnit, 0));

    /// <param name="pivot">Normalised: (0.5, 0.5) is the middle.</param>
    public static Sprite Create(Texture2D texture, Rect rect, Vector2 pivot, float pixelsPerUnit = 100, uint extrude = 0,
        SpriteMeshType meshType = SpriteMeshType.Tight, Vector4 border = default, bool generateFallbackPhysicsShape = false)
        => new() { texture = texture, rect = rect, pivot = new Vector2(pivot.X * rect.width, pivot.Y * rect.height), pixelsPerUnit = pixelsPerUnit, border = border };

    public override string ToString() => $"{name} (Sprite)";
}
