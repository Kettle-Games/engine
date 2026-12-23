using System.Text;

namespace Kettle.Capture;

/// <summary>Picture helpers for capture: downsampling a supersampled frame, and what a frame looks like in numbers
/// (mean brightness, a fingerprint) for the black-, still- and dropped-frame checks. RGBA8, rows top to bottom.</summary>
public static class Pictures
{
    /// <summary>Box-filters a picture <paramref name="factor"/> times larger in each direction down to
    /// <paramref name="width"/>×<paramref name="height"/>. Averages in linear light (the pixels are sRGB).</summary>
    public static void Downsample(ReadOnlySpan<byte> big, int width, int height, int factor, Span<byte> small)
    {
        if (factor == 1) { big[..(width * height * 4)].CopyTo(small); return; }
        int bigWidth = width * factor;
        float inv = 1f / (factor * factor);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                float r = 0, g = 0, b = 0, a = 0;
                for (int sy = 0; sy < factor; sy++)
                {
                    int row = ((y * factor + sy) * bigWidth + x * factor) * 4;
                    for (int sx = 0; sx < factor; sx++)
                    {
                        int i = row + sx * 4;
                        r += ToLinear[big[i]]; g += ToLinear[big[i + 1]]; b += ToLinear[big[i + 2]]; a += big[i + 3];
                    }
                }
                int o = (y * width + x) * 4;
                small[o] = ToSrgb(r * inv); small[o + 1] = ToSrgb(g * inv); small[o + 2] = ToSrgb(b * inv);
                small[o + 3] = (byte)(a * inv + 0.5f);
            }
    }

    static readonly float[] ToLinear = MakeLinear();

    static float[] MakeLinear()
    {
        var t = new float[256];
        for (int i = 0; i < 256; i++)
        {
            float c = i / 255f;
            t[i] = c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
        }
        return t;
    }

    static byte ToSrgb(float l)
    {
        float c = l <= 0.0031308f ? l * 12.92f : 1.055f * MathF.Pow(l, 1f / 2.4f) - 0.055f;
        return (byte)Math.Clamp((int)(c * 255f + 0.5f), 0, 255);
    }

    /// <summary>Mean brightness (Rec. 601 luma, 0–255) of an RGBA8 picture.</summary>
    public static float MeanLuma(ReadOnlySpan<byte> rgba)
    {
        long sum = 0;
        int n = rgba.Length / 4;
        for (int i = 0; i < rgba.Length; i += 4) sum += 77 * rgba[i] + 150 * rgba[i + 1] + 29 * rgba[i + 2];
        return n == 0 ? 0 : sum / 256f / n;
    }

    /// <summary>A 64-bit fingerprint of a picture (FNV-1a over the colour bytes): equal pictures, equal prints.</summary>
    public static ulong Fingerprint(ReadOnlySpan<byte> rgba)
    {
        ulong h = 14695981039346656037UL;
        for (int i = 0; i < rgba.Length; i++)
        {
            if ((i & 3) == 3) continue;
            h = (h ^ rgba[i]) * 1099511628211UL;
        }
        return h;
    }
}

/// <summary>
/// Writes video as YUV4MPEG2 (.y4m): uncompressed 4:2:0 pictures, which any video tool reads and an encoder takes
/// as is. Rec. 601 limited range, the format's default. Buffers are made once; writing a frame allocates nothing.
/// </summary>
public sealed class Y4mWriter : IDisposable
{
    readonly Stream stream;
    readonly byte[] planes;
    static readonly byte[] FrameTag = Encoding.ASCII.GetBytes("FRAME\n");
    public readonly int Width, Height, Fps;
    public long Frames { get; private set; }
    public readonly string Path;

    /// <param name="into">Where the video goes instead of a file at <paramref name="path"/>.</param>
    public Y4mWriter(string path, int width, int height, int fps, Stream into = null)
    {
        if (width % 2 != 0 || height % 2 != 0) throw new ArgumentException($"video size {width}x{height}: width and height must be even");
        Path = path; Width = width; Height = height; Fps = fps;
        if (into == null) Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        stream = into ?? new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20);
        var header = Encoding.ASCII.GetBytes($"YUV4MPEG2 W{width} H{height} F{fps}:1 Ip A1:1 C420jpeg XYSCSS=420JPEG XCOLORRANGE=LIMITED\n");
        stream.Write(header);
        planes = new byte[width * height * 3 / 2];
    }

    /// <summary>Appends one RGBA8 picture of the writer's size.</summary>
    public void Write(ReadOnlySpan<byte> rgba)
    {
        ToYuv(rgba, Width, Height, planes);
        stream.Write(FrameTag);
        stream.Write(planes);
        Frames++;
    }

    /// <summary>RGBA8 → planar Y, U, V (4:2:0, Rec. 601, limited range).</summary>
    public static void ToYuv(ReadOnlySpan<byte> rgba, int width, int height, Span<byte> yuv)
    {
        int cw = width / 2, ch = height / 2;
        var yPlane = yuv[..(width * height)];
        var uPlane = yuv.Slice(width * height, cw * ch);
        var vPlane = yuv.Slice(width * height + cw * ch, cw * ch);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 4;
                yPlane[y * width + x] = (byte)(((66 * rgba[i] + 129 * rgba[i + 1] + 25 * rgba[i + 2] + 128) >> 8) + 16);
            }
        for (int y = 0; y < ch; y++)
            for (int x = 0; x < cw; x++)
            {
                int r = 0, g = 0, b = 0;
                for (int dy = 0; dy < 2; dy++)
                    for (int dx = 0; dx < 2; dx++)
                    {
                        int i = ((y * 2 + dy) * width + x * 2 + dx) * 4;
                        r += rgba[i]; g += rgba[i + 1]; b += rgba[i + 2];
                    }
                r = (r + 2) >> 2; g = (g + 2) >> 2; b = (b + 2) >> 2;
                uPlane[y * cw + x] = (byte)(((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128);
                vPlane[y * cw + x] = (byte)(((112 * r - 94 * g - 18 * b + 128) >> 8) + 128);
            }
    }

    /// <summary>Reads a .y4m written by this writer: its size, rate and pictures' luma planes (for checks).</summary>
    public static (int width, int height, int fps, List<byte[]> luma) ReadLuma(string path)
    {
        var bytes = File.ReadAllBytes(path);
        int nl = Array.IndexOf(bytes, (byte)'\n');
        var header = Encoding.ASCII.GetString(bytes, 0, nl).Split(' ');
        if (header[0] != "YUV4MPEG2") throw new FormatException(path + ": not a YUV4MPEG2 file");
        int w = 0, h = 0, fps = 0;
        foreach (var t in header)
        {
            if (t[0] == 'W') w = int.Parse(t.AsSpan(1));
            else if (t[0] == 'H') h = int.Parse(t.AsSpan(1));
            else if (t[0] == 'F') fps = int.Parse(t.AsSpan(1, t.IndexOf(':') - 1));
        }
        int frameBytes = w * h * 3 / 2;
        var luma = new List<byte[]>();
        int at = nl + 1;
        while (at < bytes.Length)
        {
            int end = Array.IndexOf(bytes, (byte)'\n', at);
            if (end < 0 || !Encoding.ASCII.GetString(bytes, at, end - at).StartsWith("FRAME", StringComparison.Ordinal)) throw new FormatException(path + ": bad frame header");
            at = end + 1;
            if (at + frameBytes > bytes.Length) throw new FormatException(path + ": a frame is cut short");
            luma.Add(bytes.AsSpan(at, w * h).ToArray());
            at += frameBytes;
        }
        return (w, h, fps, luma);
    }

    public void Dispose() => stream.Dispose();
}
