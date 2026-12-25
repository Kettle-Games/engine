using Kettle.Audio;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Kettle.Capture;

/// <summary>
/// What an MP4 is made from: a render's masters, a .y4m (4:2:0, as <see cref="Y4mWriter"/> writes it) read a picture
/// at a time into one buffer, and its .wav as 16-bit PCM (what the platforms' AAC encoders take). Encoding runs in
/// the background renderer, never on a game's frame; the picture buffers are made once.
/// </summary>
public sealed class Mp4Source : IDisposable
{
    readonly FileStream video;
    readonly long firstFrame;
    readonly int frameBytes;
    readonly byte[] tag = new byte[6];
    public readonly int Width, Height, Fps;
    /// <summary>The current picture, planar Y then U then V (4:2:0).</summary>
    public readonly byte[] I420;
    /// <summary>The pictures in the file.</summary>
    public readonly int Frames;
    /// <summary>Interleaved 16-bit samples (null with no sound).</summary>
    public readonly short[] Pcm;
    public readonly int Channels, SampleRate;

    public Mp4Source(string y4m, string wav)
    {
        video = new FileStream(y4m, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        var header = new StringBuilder();
        for (int b; (b = video.ReadByte()) != '\n';)
        {
            if (b < 0 || header.Length > 512) throw new FormatException($"{y4m}: not a .y4m");
            header.Append((char)b);
        }
        string h = header.ToString();
        if (!h.StartsWith("YUV4MPEG2 ", StringComparison.Ordinal)) throw new FormatException($"{y4m}: not a .y4m");
        foreach (var part in h.Split(' '))
        {
            if (part.Length < 2) continue;
            string v = part[1..];
            switch (part[0])
            {
                case 'W': Width = int.Parse(v, CultureInfo.InvariantCulture); break;
                case 'H': Height = int.Parse(v, CultureInfo.InvariantCulture); break;
                case 'F':
                    var f = v.Split(':');
                    Fps = (int)Math.Round(double.Parse(f[0], CultureInfo.InvariantCulture) / double.Parse(f[1], CultureInfo.InvariantCulture));
                    break;
                case 'C' when !v.StartsWith("420", StringComparison.Ordinal): throw new FormatException($"{y4m}: only 4:2:0 video is encoded (this is {v})");
            }
        }
        if (Width <= 0 || Height <= 0 || Fps <= 0) throw new FormatException($"{y4m}: no size or rate in its header");
        firstFrame = video.Position;
        frameBytes = Width * Height * 3 / 2;
        I420 = new byte[frameBytes];
        Frames = (int)((video.Length - firstFrame) / (frameBytes + 6));

        if (wav != null)
        {
            var clip = AudioClip.ReadWav(wav);
            Channels = clip.channels; SampleRate = clip.frequency;
            var d = clip.data;
            Pcm = new short[d.Length];
            for (int i = 0; i < d.Length; i++) Pcm[i] = (short)Math.Clamp((int)MathF.Round(d[i] * 32767f), short.MinValue, short.MaxValue);
        }
    }

    /// <summary>Reads picture <paramref name="index"/> into <see cref="I420"/>.</summary>
    public void Read(int index)
    {
        video.Position = firstFrame + (long)index * (frameBytes + 6);
        video.ReadExactly(tag);
        if (tag[0] != 'F' || tag[4] != 'E') throw new FormatException($"picture {index}: no FRAME tag");
        video.ReadExactly(I420);
    }

    /// <summary>The current picture as NV12 (Y, then U and V interleaved): what the platform encoders take best.</summary>
    public void ToNv12(Span<byte> nv12, int yStride, int uvStride)
    {
        int w = Width, h = Height, cw = w / 2, ch = h / 2;
        for (int y = 0; y < h; y++) I420.AsSpan(y * w, w).CopyTo(nv12.Slice(y * yStride, w));
        var uv = nv12[(yStride * h)..];
        int u0 = w * h, v0 = u0 + cw * ch;
        for (int y = 0; y < ch; y++)
        {
            var row = uv.Slice(y * uvStride, w);
            for (int x = 0; x < cw; x++) { row[2 * x] = I420[u0 + y * cw + x]; row[2 * x + 1] = I420[v0 + y * cw + x]; }
        }
    }

    /// <summary>A picture's presentation time in 100 ns units (Media Foundation's clock).</summary>
    public long Time100ns(int frame) => frame * 10_000_000L / Fps;

    public void Dispose() => video.Dispose();
}
