using Kettle.Audio;
using Kettle.Capture;

namespace Kettle.Checks;

/// <summary>
/// Share-ready MP4s without ffmpeg: each platform's own encoder (Media Foundation, VideoToolbox; ffmpeg only on Linux)
/// turns a render's masters into H.264 and AAC, and the file is probed (durations, picture and sample counts) and
/// decoded by the platform's own decoder to compare a picture with the master. The muxer Apple's path writes through
/// is also checked on its own against ffmpeg's streams.
/// </summary>
static class Mp4Checks
{
    const int W = 320, H = 180, Fps = 30, Frames = 45, Rate = 48000;

    /// <summary>Masters with something to tell pictures apart: a gradient and a square that moves 6 pixels a picture,
    /// and a 440 Hz tone (left) and 660 Hz (right).</summary>
    static (string y4m, string wav) Masters(string dir)
    {
        string y4m = Path.Combine(dir, "clip.y4m"), wav = Path.Combine(dir, "clip.wav");
        var rgba = new byte[W * H * 4];
        using (var v = new Y4mWriter(y4m, W, H, Fps))
            for (int f = 0; f < Frames; f++)
            {
                for (int y = 0; y < H; y++)
                    for (int x = 0; x < W; x++)
                    {
                        int i = (y * W + x) * 4;
                        bool square = x >= 20 + f * 6 && x < 60 + f * 6 && y >= 60 && y < 120;
                        rgba[i] = (byte)(square ? 240 : x * 200 / W);
                        rgba[i + 1] = (byte)(square ? 240 : 40 + y);
                        rgba[i + 2] = (byte)(square ? 60 : 120);
                        rgba[i + 3] = 255;
                    }
                v.Write(rgba);
            }
        int n = Rate * Frames / Fps;
        var pcm = new float[n * 2];
        for (int i = 0; i < n; i++) { pcm[2 * i] = 0.3f * MathF.Sin(2 * MathF.PI * 440 * i / Rate); pcm[2 * i + 1] = 0.3f * MathF.Sin(2 * MathF.PI * 660 * i / Rate); }
        Wav.Write(wav, pcm, 2, Rate, 32);
        return (y4m, wav);
    }

    static double MeanDiff(byte[] a, byte[] b)
    {
        long sum = 0;
        for (int i = 0; i < a.Length; i++) sum += Math.Abs(a[i] - b[i]);
        return sum / (double)a.Length;
    }

    /// <summary>The probe and decode every encoded clip must pass.</summary>
    static string Verify(string mp4, string y4m, string by)
    {
        var f = Mp4File.Read(mp4);
        var v = f.Video;
        Expect.That(v != null && v.Codec == "avc1" && v.AvcC != null, $"{by}: an H.264 track with its configuration");
        Expect.Equal(W, v.Width, $"{by}: width"); Expect.Equal(H, v.Height, $"{by}: height");
        Expect.Equal(Frames, v.Samples, $"{by}: every picture is a sample");
        Expect.That(Math.Abs(v.Seconds - Frames / (double)Fps) < 0.5 / Fps, $"{by}: the pictures last {Frames / (double)Fps:F3} s ({v.Seconds:F4} s)");
        Expect.That(v.Sync.Count == 0 || v.Sync[0] == 1, $"{by}: it starts on a key picture");
        var s = f.Sound;
        Expect.That(s != null && s.Codec == "mp4a" && s.Esds != null, $"{by}: an AAC track");
        Expect.Equal(2, s.Channels, $"{by}: stereo");
        Expect.Equal(Rate, s.SampleRate, $"{by}: {Rate} Hz");
        double want = Frames / (double)Fps;
        Expect.That(Math.Abs(s.Seconds - want) < 0.1, $"{by}: the sound lasts about as long ({s.Seconds:F3} s, priming included, for {want:F3} s)");
        Expect.That(Math.Abs(f.Seconds - want) < 0.1, $"{by}: and the movie ({f.Seconds:F3} s)");

        var master = Y4mWriter.ReadLuma(y4m).luma;
        const int Keep = 30;
        var decoded = Encoder.DecodeLuma(mp4, Keep);
        if (decoded == null) return $"{by}: probed (nothing here decodes H.264)";
        var (frames, w, h, luma) = decoded.Value;
        Expect.Equal(Frames, frames, $"{by}: the decoder gives every picture back");
        Expect.That(w == W && h == H && luma != null, $"{by}: picture {Keep} decoded at {W}x{H} ({w}x{h})");
        double same = MeanDiff(luma, master[Keep]), other = MeanDiff(luma, master[Keep - 5]);
        Expect.That(same < 4, $"{by}: picture {Keep} matches its master (mean luma difference {same:F2})");
        Expect.That(other > same * 2, $"{by}: and it's that picture, not another ({other:F2} against picture {Keep - 5})");
        return $"{by}: {v.Samples} pictures, {v.Seconds:F3} s, AAC {s.Seconds:F3} s, picture {Keep} within {same:F2} of the master, {new FileInfo(mp4).Length / 1024} KB";
    }

    [Check("mp4-encode", Order = 46)]
    static void Encode()
    {
        if (!Encoder.CanEncode) throw new SkipCheck("no MP4 encoder here (Linux without ffmpeg): the masters are the result, as the render says");
        string dir = Paths.Scratch("mp4-encode");
        var (y4m, wav) = Masters(dir);
        string mp4 = Path.Combine(dir, "clip.mp4");
        var (ok, why, by) = Encoder.Mp4(y4m, wav, mp4);
        Expect.That(ok, "encoded: " + why);
        Expect.Equal(Encoder.Platform ?? "ffmpeg", by, "made by the platform's own encoder (" + why + ")");
        Note.Add(Verify(mp4, y4m, by));
    }

    [Check("mp4-writer", Order = 47)]
    static void Writer()
    {
        // ffmpeg's H.264 and AAC streams through our muxer (what Apple's encoders feed), probed and decoded by ffmpeg
        string ffmpeg = Encoder.FindFfmpeg();
        if (ffmpeg == null) throw new SkipCheck("needs an installed ffmpeg for the H.264 and AAC streams");
        string dir = Paths.Scratch("mp4-writer");
        var (y4m, wav) = Masters(dir);
        string h264 = Path.Combine(dir, "clip.h264"), aac = Path.Combine(dir, "clip.aac");
        var (code, err) = Encoder.Run(ffmpeg, ["-y", "-loglevel", "error", "-i", y4m, "-c:v", "libx264", "-bf", "0", "-g", "15", "-x264-params", "slices=1", "-crf", "18", "-f", "h264", h264]);
        if (code != 0 && err.Contains("libx264", StringComparison.Ordinal)) throw new SkipCheck("this ffmpeg has no H.264 encoder");
        Expect.Equal(0, code, "ffmpeg's H.264 stream: " + err);
        (code, err) = Encoder.Run(ffmpeg, ["-y", "-loglevel", "error", "-i", wav, "-c:a", "aac", "-b:a", "192k", "-f", "adts", aac]);
        Expect.Equal(0, code, "ffmpeg's AAC stream: " + err);

        string mp4 = Path.Combine(dir, "clip.mp4");
        using (var w = new Mp4Writer(mp4, W, H, Fps, Rate, 2))
        {
            var (pictures, sps, pps) = AccessUnits(File.ReadAllBytes(h264));
            Expect.Equal(Frames, pictures.Count, "a picture an access unit");
            w.VideoConfig(sps, pps);
            var (units, asc) = Adts(File.ReadAllBytes(aac));
            w.AudioConfig(asc, 1024);   // ffmpeg's AAC encoder primes 1024 samples
            int a = 0;
            for (int f = 0; f < pictures.Count; f++)
            {
                w.Video(pictures[f].data, pictures[f].key);
                while (a < units.Count && (long)a * 1024 < (long)(f + 1) * Rate / Fps) w.Audio(units[a++]);
            }
            while (a < units.Count) w.Audio(units[a++]);
            w.Finish();
        }
        (code, err) = Encoder.Run(ffmpeg, ["-v", "error", "-i", mp4, "-f", "null", "-"]);
        Expect.That(code == 0 && err.Trim().Length == 0, "ffmpeg decodes our MP4 without a complaint: " + err);
        Note.Add(Verify(mp4, y4m, "our muxer"));
    }

    /// <summary>Annex B H.264 (start codes) to length-prefixed access units, a picture each; and its SPS and PPS.</summary>
    static (List<(byte[] data, bool key)> pictures, List<byte[]> sps, List<byte[]> pps) AccessUnits(byte[] b)
    {
        var nals = new List<(int at, int len)>();
        int start = -1;
        for (int i = 0; i + 3 <= b.Length; i++)
            if (b[i] == 0 && b[i + 1] == 0 && b[i + 2] == 1)
            {
                if (start >= 0) nals.Add((start, (i > 0 && b[i - 1] == 0 ? i - 1 : i) - start));
                start = i + 3; i += 2;
            }
        if (start >= 0) nals.Add((start, b.Length - start));
        var pictures = new List<(byte[], bool)>();
        var sps = new List<byte[]>(); var pps = new List<byte[]>();
        var unit = new List<byte>();
        bool key = false;
        foreach (var (at, len) in nals)
        {
            int type = b[at] & 31;
            if (type == 7) { sps.Add(b.AsSpan(at, len).ToArray()); continue; }
            if (type == 8) { pps.Add(b.AsSpan(at, len).ToArray()); continue; }
            if (type is 9 or 6) continue;   // delimiters and SEI aren't needed
            unit.Add((byte)(len >> 24)); unit.Add((byte)(len >> 16)); unit.Add((byte)(len >> 8)); unit.Add((byte)len);
            unit.AddRange(b.AsSpan(at, len).ToArray());
            key |= type == 5;
            if (type is 1 or 5) { pictures.Add((unit.ToArray(), key)); unit.Clear(); key = false; }   // one slice a picture
        }
        return (pictures, sps, pps);
    }

    /// <summary>ADTS frames to raw AAC access units, and the AudioSpecificConfig from the first header.</summary>
    static (List<byte[]> units, byte[] asc) Adts(byte[] b)
    {
        var units = new List<byte[]>();
        byte[] asc = null;
        for (int p = 0; p + 7 <= b.Length;)
        {
            if (b[p] != 0xFF || (b[p + 1] & 0xF0) != 0xF0) throw new FormatException("not an ADTS stream");
            bool crc = (b[p + 1] & 1) == 0;
            int profile = (b[p + 2] >> 6) + 1, rate = (b[p + 2] >> 2) & 15, channels = (b[p + 2] & 1) << 2 | b[p + 3] >> 6;
            int length = (b[p + 3] & 3) << 11 | b[p + 4] << 3 | b[p + 5] >> 5, header = crc ? 9 : 7;
            asc ??= [(byte)(profile << 3 | rate >> 1), (byte)((rate & 1) << 7 | channels << 3)];
            units.Add(b.AsSpan(p + header, length - header).ToArray());
            p += length;
        }
        return (units, asc);
    }
}
