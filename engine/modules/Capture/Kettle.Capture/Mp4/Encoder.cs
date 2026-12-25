using System.Diagnostics;

namespace Kettle.Capture;

/// <summary>
/// A render's masters (Y4M and WAV) to a share-ready MP4 (H.264 and AAC) with the platform's own encoder: Media
/// Foundation on Windows, VideoToolbox and AudioToolbox on macOS and iOS, MediaCodec on Android. Linux has none, so
/// an ffmpeg the user installed (on PATH or in KETTLE_FFMPEG) does it there, and elsewhere if the platform's fails.
/// Without either, the masters are the result. Runs in the background renderer, never on a game's frame.
/// </summary>
public static class Encoder
{
    /// <summary>The platform's encoder, or null where there is none (Linux).</summary>
    public static string Platform =>
        OperatingSystem.IsWindows() ? "Media Foundation"
        : OperatingSystem.IsMacOS() || OperatingSystem.IsIOS() ? "VideoToolbox"
        : OperatingSystem.IsAndroid() ? "MediaCodec"
        : null;

    /// <summary>Whether an MP4 can be made here at all.</summary>
    public static bool CanEncode => Platform != null || FindFfmpeg() != null;

    public static string FindFfmpeg()
    {
        string env = Environment.GetEnvironmentVariable("KETTLE_FFMPEG");
        if (!string.IsNullOrEmpty(env) && File.Exists(env)) return env;
        string exe = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string p = Path.Combine(dir, exe);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>H.264 and AAC in MP4: the platform's encoder, else ffmpeg. <c>by</c> names what made it.</summary>
    public static (bool ok, string why, string by) Mp4(string y4m, string wav, string mp4)
    {
        string failed = null;
        if (Platform != null && Environment.GetEnvironmentVariable("KETTLE_MP4") != "ffmpeg")
        {
            try
            {
                using (var src = new Mp4Source(y4m, wav)) EncodeHere(src, mp4);
                return (true, null, Platform);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                failed = $"{Platform} couldn't encode it ({e.Message})";
                try { File.Delete(mp4); } catch (IOException) { }
            }
        }
        var (ok, why) = Ffmpeg(y4m, wav, mp4);
        if (ok) return (true, failed == null ? null : failed + "; ffmpeg did", "ffmpeg");
        if (failed != null) return (false, why == null ? failed : $"{failed}; {why}", null);
        return (false, why, null);
    }

    static void EncodeHere(Mp4Source src, string mp4)
    {
        if (OperatingSystem.IsWindows()) MediaFoundation.Encode(src, mp4);
        else if (OperatingSystem.IsMacOS() || OperatingSystem.IsIOS()) AppleMedia.Encode(src, mp4);
        else if (OperatingSystem.IsAndroid()) AndroidMedia.Encode(src, mp4);
        else throw new PlatformNotSupportedException("no platform encoder");
    }

    /// <summary>Decodes an MP4 with the platform's decoder (ffmpeg on Linux) and keeps picture <paramref name="keep"/>'s
    /// luma: what the checks compare with the master. Null where nothing here can decode.</summary>
    public static (int frames, int width, int height, byte[] luma)? DecodeLuma(string mp4, int keep)
    {
        if (OperatingSystem.IsWindows()) return MediaFoundation.Decode(mp4, keep);
        if (OperatingSystem.IsMacOS()) return AppleMedia.Decode(mp4, keep);
        return FfmpegLuma(mp4, keep);
    }

    /// <summary>H.264 (or MPEG-4 part 2 if this ffmpeg has no H.264 encoder) and AAC in MP4, by an installed ffmpeg.</summary>
    public static (bool ok, string why) Ffmpeg(string y4m, string wav, string mp4)
    {
        string ffmpeg = FindFfmpeg();
        if (ffmpeg == null)
            return (false, Platform == null ? "no MP4 encoder on Linux without ffmpeg (install ffmpeg for MP4s): the Y4M and WAV masters are the result"
                : "and no ffmpeg installed: the Y4M and WAV masters are the result");
        foreach (var video in new[] { new[] { "-c:v", "libx264", "-pix_fmt", "yuv420p", "-crf", "18" }, new[] { "-c:v", "mpeg4", "-q:v", "3" } })
        {
            var args = new List<string> { "-y", "-loglevel", "error", "-i", y4m };
            if (wav != null) { args.Add("-i"); args.Add(wav); }
            args.AddRange(video);
            if (wav != null) args.AddRange(["-c:a", "aac", "-b:a", "192k"]);
            args.Add(mp4);
            var (code, err) = Run(ffmpeg, args);
            if (code == 0) return (true, null);
            if (!err.Contains("libx264", StringComparison.Ordinal) && !err.Contains("Unknown encoder", StringComparison.Ordinal))
                return (false, "ffmpeg: " + err.Trim());
        }
        return (false, "ffmpeg has no usable video encoder");
    }

    static (int frames, int width, int height, byte[] luma)? FfmpegLuma(string mp4, int keep)
    {
        string ffmpeg = FindFfmpeg();
        if (ffmpeg == null) return null;
        var t = Mp4File.Read(mp4).Video;
        if (t == null) return null;
        string raw = mp4 + ".yuv";
        try
        {
            var (code, err) = Run(ffmpeg, ["-y", "-loglevel", "error", "-i", mp4, "-map", "0:v:0", "-f", "rawvideo", "-pix_fmt", "yuv420p", raw]);   // the planes as coded (gray would stretch the range)
            if (code != 0) throw new InvalidOperationException("ffmpeg couldn't decode it: " + err.Trim());
            var all = File.ReadAllBytes(raw);
            int n = t.Width * t.Height, picture = n * 3 / 2, frames = all.Length / picture;
            byte[] luma = keep < frames ? all.AsSpan(keep * picture, n).ToArray() : null;
            return (frames, t.Width, t.Height, luma);
        }
        finally { try { File.Delete(raw); } catch (IOException) { } }
    }

    /// <summary>Runs a tool with its own stdin (ffmpeg reads keys from it, and inheriting kettle mcp's protocol pipe
    /// blocks on Windows).</summary>
    public static (int code, string err) Run(string exe, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        var err = p.StandardError.ReadToEndAsync();
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, err.Result);
    }
}
