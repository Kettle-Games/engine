using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Kettle.Audio;
using Kettle.Render;

namespace Kettle.Capture;

/// <summary>How an offline render is made.</summary>
public sealed class RenderSettings
{
    public int Width = 1280, Height = 720;
    /// <summary>Pictures are drawn this many times larger in each direction and filtered down.</summary>
    public int Supersample = 1;
    /// <summary>Frames to run when there is no shot list.</summary>
    public int Frames = 300;
    /// <summary>"all", or "no-ui" (the game without the editor's or game's overlay).</summary>
    public string Layers = "all";
    public bool Video = true;
    /// <summary>Also write every frame as a PNG (masters).</summary>
    public bool Pictures;
    /// <summary>"mp4" to encode the Y4M and WAV masters with an installed ffmpeg (an outside tool), or null.</summary>
    public string Encode;
    /// <summary>A camera path for the whole render (no shot list).</summary>
    public CameraPath Camera;
    /// <summary>The first frame drawn (no shot list): the frames before it run, undrawn, so the game reaches it as it
    /// did (a clip's last seconds).</summary>
    public int StartFrame;
    /// <summary>The run's own frame steps (a live run's, from a replay buffer), or null for the fixed step. The game
    /// runs those frames; the pictures are taken at the fixed rate along its game time and the sound follows it.</summary>
    public FrameSteps Steps;
    /// <summary>The aspect the game framed its cameras for (16:9, say), or 0: scene cameras are reframed to this
    /// render's shape by keeping the area they see (<see cref="SceneRenderer.FramedAspect"/>).</summary>
    public float FramedAspect;
    /// <summary>Frames the runtime already ran before this render (a standby re-run kept near the live game, so a clip
    /// starts from there instead of from the start): the render runs on from this frame, which can't be after the first
    /// frame drawn.</summary>
    public int RanFrames;

    /// <summary>Integrated loudness the sound is brought to (−14 LUFS for streaming platforms), its peak held at
    /// −1 dBFS; NaN leaves it as mixed.</summary>
    public double TargetLufs = double.NaN;
}

/// <summary>Where a render came from: written into its manifest.</summary>
public sealed class RenderSource
{
    public string Project, Commit, Scene, Recording, RecordingHash;
    public int RecordingFrames;
    public IReadOnlyDictionary<string, int> Marks;
    public ulong Seed;
}

/// <summary>What one output (the render, or one shot) came to, with its checks.</summary>
public sealed class OutputReport
{
    public string Name, Video, Sound, Encoded, PicturesFolder;
    public int From, To, Frames, Expected, Black, LongestStill;
    public double LoudnessLufs = double.NegativeInfinity, PeakDb = double.NegativeInfinity;
    /// <summary>The mix's loudness before it was brought to the target (when there is one).</summary>
    public double MixedLufs = double.NegativeInfinity;
    /// <summary>The game time the output starts at and spans (seconds).</summary>
    public double StartSeconds, Seconds;
    public long Samples, ExpectedSamples;
    public bool InSync => Samples == ExpectedSamples;
    public bool Ok => Frames == Expected && Black == 0 && InSync && Problems.Count == 0;
    public readonly List<string> Problems = new();
    /// <summary>Things worth knowing that don't fail the render (no encoder installed, …).</summary>
    public readonly List<string> Notes = new();
}

/// <summary>
/// Renders a game offline: frame by frame at the fixed step, so any size, supersampling and camera can be used and
/// sound is rendered in lockstep (exactly one frame's samples per picture). Writes the masters (Y4M video, WAV sound,
/// optional PNGs), a manifest of what it came from, and checks every output for dropped and black frames, loudness
/// and A/V sync. The host owns the runtime, scene, renderer (sized Width×Supersample by Height×Supersample) and
/// audio; it replays a recording through the runtime's input feed.
/// </summary>
public sealed class OfflineRender
{
    readonly Runtime runtime;
    readonly Func<LiveScene> scene;
    readonly SceneRenderer renderer;
    readonly AudioSystem audio;
    readonly RenderSettings s;
    readonly string outDir;

    public OfflineRender(Runtime runtime, Func<LiveScene> scene, SceneRenderer renderer, AudioSystem audio, RenderSettings settings, string outDir)
    {
        this.runtime = runtime; this.scene = scene; this.renderer = renderer; this.audio = audio; s = settings; this.outDir = outDir;
        if (renderer.Width != s.Width * s.Supersample || renderer.Height != s.Height * s.Supersample)
            throw new ArgumentException($"the renderer is {renderer.Width}x{renderer.Height}; this render needs {s.Width * s.Supersample}x{s.Height * s.Supersample}");
        if (s.Layers is not ("all" or "no-ui")) throw new ArgumentException($"layers \"{s.Layers}\": all or no-ui");
    }

    sealed class Output
    {
        public OutputReport Report;
        public ShotList.Shot Shot;
        public Y4mWriter Video;
        public float LastLuma;
        public ulong LastPrint;
        public int Still;
        /// <summary>Where its sound starts in the capture: what was mixed before its first frame ran.</summary>
        public long SoundFrom = -1;
    }

    /// <summary>Runs the game and renders. With a shot list, each shot is its own output (frames From..To-1, its
    /// own camera); otherwise one output of <see cref="RenderSettings.Frames"/> frames.</summary>
    public List<OutputReport> Run(RenderSource source, ShotList shots = null)
    {
        Directory.CreateDirectory(outDir);
        var clock = Stopwatch.StartNew();
        var outputs = new List<Output>();
        bool shotList = shots != null && shots.Shots.Count > 0;
        var steps = s.Steps;
        if (steps != null && shotList) throw new ArgumentException("a run with its own frame steps renders one output, not a shot list");
        if (steps != null && s.Frames > steps.Frames) throw new ArgumentException($"{s.Frames} frames asked for; the steps have {steps.Frames}");
        if (s.StartFrame < 0 || (!shotList && s.StartFrame >= s.Frames)) throw new ArgumentException($"start frame {s.StartFrame}: 0 to {s.Frames - 1}");
        if (s.RanFrames < 0 || s.RanFrames > (shotList ? shots.Shots.Min(x => x.From) : s.StartFrame))
            throw new ArgumentException($"{s.RanFrames} frames ran already: past the first frame to draw");
        if (!shotList)
            outputs.Add(new Output { Report = new OutputReport { Name = "render", From = s.StartFrame, To = s.Frames }, Shot = new ShotList.Shot { Name = "render", From = s.StartFrame, To = s.Frames, Path = s.Camera } });
        else
            foreach (var shot in shots.Shots) outputs.Add(new Output { Report = new OutputReport { Name = shot.Name, From = shot.From, To = shot.To }, Shot = shot });
        int total = outputs.Max(o => o.Shot.To);
        double step = 1.0 / Fps;
        foreach (var o in outputs)
        {
            var sh = o.Shot;
            o.Report.StartSeconds = steps?.TimeAt(sh.From) ?? sh.From * step;
            o.Report.Seconds = (steps?.TimeAt(sh.To) ?? sh.To * step) - o.Report.StartSeconds;
            // along the run's own steps, a picture each fixed step of its game time
            o.Report.Expected = steps == null ? sh.To - sh.From : (int)Math.Floor(o.Report.Seconds * Fps + 1e-6);
            if (s.Video) { o.Report.Video = o.Report.Name + ".y4m"; o.Video = new Y4mWriter(Path.Combine(outDir, o.Report.Video), s.Width, s.Height, Fps); }
            if (s.Pictures) { o.Report.PicturesFolder = o.Report.Name; Directory.CreateDirectory(Path.Combine(outDir, o.Report.Name)); }
        }
        var big = new byte[renderer.Width * renderer.Height * 4];
        var small = s.Supersample == 1 ? big : new byte[s.Width * s.Height * 4];
        var overlay = renderer.Overlay;
        if (s.Layers == "no-ui") renderer.Overlay = null;
        float framed = renderer.FramedAspect;
        renderer.FramedAspect = s.FramedAspect;
        bool deterministic = runtime.Deterministic;
        float speed = runtime.Speed;
        long startSamples = audio?.CapturedFrames ?? 0;
        double time = steps?.TimeAt(s.RanFrames) ?? 0;   // game time after the frames run so far (with steps)
        try
        {
            if (steps != null) runtime.Deterministic = false;
            for (int f = s.RanFrames; f < total; f++)
            {
                if (audio != null) foreach (var o in outputs) if (o.Shot.From == f) o.SoundFrom = audio.CapturedFrames;
                if (steps == null) runtime.Tick(0);
                else
                {
                    runtime.Speed = steps.Speed[f];
                    runtime.Tick(steps.Seconds[f]);
                    time += steps.Seconds[f] * steps.Speed[f];
                }
                var live = scene() ?? throw new InvalidOperationException("no scene is running");
                foreach (var o in outputs)
                {
                    if (f < o.Shot.From || f >= o.Shot.To) continue;
                    if (steps == null) { Draw(o, live, f - o.Shot.From); Take(o, small, f); continue; }
                    // each picture whose time this frame reached: the game as it is now (drawn once, kept for a slow frame's repeats)
                    bool drawn = false;
                    while (o.Report.Frames < o.Report.Expected && o.Report.StartSeconds + (o.Report.Frames + 1) * step <= time + 1e-6)
                    {
                        if (!drawn) { Draw(o, live, o.Report.Frames); drawn = true; }
                        Take(o, small, o.Shot.From + o.Report.Frames);
                    }
                }
            }
        }
        finally
        {
            renderer.Overlay = overlay;
            renderer.FramedAspect = framed;
            runtime.Deterministic = deterministic;
            runtime.Speed = speed;
            renderer.UseSceneCamera();
            foreach (var o in outputs) o.Video?.Dispose();
        }

        void Draw(Output o, LiveScene live, int at)
        {
            if (o.Shot.Path != null)
            {
                var pose = o.Shot.Path.At(at);
                renderer.SetCamera(pose.Position, pose.Rotation, pose.Fov);
            }
            else renderer.UseSceneCamera();
            renderer.RenderAndRead(live, big);
            if (s.Supersample > 1) Pictures.Downsample(big, s.Width, s.Height, s.Supersample, small);
        }
        int spf = audio == null ? 0 : (int)Math.Round(audio.SampleRate / (double)Fps);
        foreach (var o in outputs)
        {
            var r = o.Report;
            if (o.Video != null && o.Video.Frames != r.Frames) r.Problems.Add($"video has {o.Video.Frames} frames, {r.Frames} were rendered");
            if (r.Frames != r.Expected) r.Problems.Add($"dropped {r.Expected - r.Frames} frames");
            if (r.Black > 0) r.Problems.Add($"{r.Black} black frames");
            if (audio != null)
            {
                // the sound from the output's first picture, a frame's worth a picture (the mix follows game time)
                // the samples mixed before its first frame ran (counted, not worked out from game time: a long run's float
                // steps drift from it by a sample or so)
                long from = o.SoundFrom >= 0 ? o.SoundFrom : startSamples + (steps == null ? (long)r.From * spf : (long)Math.Round(r.StartSeconds * audio.SampleRate));
                long to = from + (long)r.Expected * spf;
                var all = audio.Captured;
                int ch = 2;
                long have = Math.Max(0, Math.Min(to, all.Length / ch) - from);
                var part = all.Slice((int)(from * ch), (int)(have * ch));
                r.Samples = have;
                r.ExpectedSamples = to - from;
                r.Sound = r.Name + ".wav";
                r.MixedLufs = Loudness.Integrated(part, ch, audio.SampleRate);
                if (double.IsFinite(s.TargetLufs) && double.IsFinite(r.MixedLufs))
                {
                    var (level, held) = Loudness.Normalize(part, ch, audio.SampleRate, s.TargetLufs, r.MixedLufs, -1);
                    part = level;
                    if (held) r.Notes.Add($"limited at a −1 dBFS peak: {Loudness.Integrated(part, ch, audio.SampleRate):F1} LUFS, not {s.TargetLufs:F1}");
                }
                Wav.Write(Path.Combine(outDir, r.Sound), part, ch, audio.SampleRate, 32);
                r.LoudnessLufs = Loudness.Integrated(part, ch, audio.SampleRate);
                r.PeakDb = Loudness.PeakDb(part);
                if (!r.InSync) r.Problems.Add($"sound is {r.Samples} samples for {r.ExpectedSamples} of pictures");
                if (r.PeakDb > 0) r.Problems.Add($"sound clips (peak {r.PeakDb:F1} dBFS)");
            }
            if (s.Encode == "mp4" && r.Video != null)
            {
                string mp4 = r.Name + ".mp4";
                var (ok, why) = Encoder.Mp4(Path.Combine(outDir, r.Video), r.Sound == null ? null : Path.Combine(outDir, r.Sound), Path.Combine(outDir, mp4));
                if (ok) r.Encoded = mp4;
                else if (Encoder.FindFfmpeg() == null) r.Notes.Add(why);   // not a fault of the render: the masters stand
                else r.Problems.Add(why);
            }
        }
        WriteManifest(source, outputs.Select(o => o.Report).ToList(), clock.Elapsed.TotalSeconds);
        return outputs.Select(o => o.Report).ToList();
    }

    public int Fps => (int)Math.Round(1 / runtime.FrameStep);

    void Take(Output o, byte[] rgba, int frame)
    {
        var r = o.Report;
        int n = s.Width * s.Height * 4;
        var pic = rgba.AsSpan(0, n);
        float luma = Pictures.MeanLuma(pic);
        if (luma < 2f) r.Black++;
        ulong print = Pictures.Fingerprint(pic);
        o.Still = r.Frames > 0 && print == o.LastPrint ? o.Still + 1 : 0;
        r.LongestStill = Math.Max(r.LongestStill, o.Still + 1);
        o.LastPrint = print; o.LastLuma = luma;
        o.Video?.Write(pic);
        if (s.Pictures) Kettle.Platform.GpuDevice.WritePng(Path.Combine(outDir, r.PicturesFolder, (frame - r.From).ToString("D5", CultureInfo.InvariantCulture) + ".png"), rgba[..n], s.Width, s.Height);
        r.Frames++;
    }

    /// <summary>manifest.json says the render is done, so it appears whole: written beside it, then renamed (a reader
    /// waiting for it never opens it half written, or while this still has it open).</summary>
    void WriteManifest(RenderSource src, List<OutputReport> reports, double seconds)
    {
        string path = Path.Combine(outDir, "manifest.json"), writing = path + ".writing";
        WriteManifest(writing, src, reports, seconds);
        File.Move(writing, path, overwrite: true);
    }

    void WriteManifest(string file, RenderSource src, List<OutputReport> reports, double seconds)
    {
        using var fs = File.Create(file);
        using var w = new Utf8JsonWriter(fs, new JsonWriterOptions { Indented = true });
        w.WriteStartObject();
        w.WriteString("kettle", "render");
        w.WriteNumber("version", 1);
        w.WriteString("project", src?.Project);
        w.WriteString("commit", src?.Commit);
        w.WriteString("scene", src?.Scene);
        w.WriteString("seed", (src?.Seed ?? 0).ToString("x16", CultureInfo.InvariantCulture));
        if (src?.Recording != null)
        {
            w.WriteStartObject("recording");
            w.WriteString("file", src.Recording);
            w.WriteString("sha256", src.RecordingHash);
            w.WriteNumber("frames", src.RecordingFrames);
            if (src.Marks is { Count: > 0 })
            {
                w.WriteStartObject("marks");
                foreach (var (k, v) in src.Marks) w.WriteNumber(k, v);
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }
        w.WriteStartObject("settings");
        w.WriteString("size", $"{s.Width}x{s.Height}");
        w.WriteNumber("fps", Fps);
        w.WriteNumber("supersample", s.Supersample);
        w.WriteString("layers", s.Layers);
        w.WriteString("camera", s.Camera?.Name);
        w.WriteString("encode", s.Encode);
        if (s.StartFrame > 0) w.WriteNumber("startFrame", s.StartFrame);
        if (s.Steps != null) w.WriteBoolean("ownSteps", true);
        if (s.RanFrames > 0) w.WriteNumber("ranBefore", s.RanFrames);   // run on from a standby re-run, not from the start
        if (s.FramedAspect > 0) w.WriteNumber("framedAspect", Math.Round(s.FramedAspect, 4));
        if (double.IsFinite(s.TargetLufs)) w.WriteNumber("targetLufs", s.TargetLufs);
        w.WriteEndObject();
        w.WriteStartArray("outputs");
        foreach (var r in reports)
        {
            w.WriteStartObject();
            w.WriteString("name", r.Name);
            w.WriteNumber("from", r.From); w.WriteNumber("to", r.To);
            w.WriteNumber("startSeconds", Math.Round(r.StartSeconds, 4)); w.WriteNumber("seconds", Math.Round(r.Seconds, 4));
            if (r.Video != null) w.WriteString("video", r.Video);
            if (r.Sound != null) w.WriteString("sound", r.Sound);
            if (r.Encoded != null) w.WriteString("encoded", r.Encoded);
            if (r.PicturesFolder != null) w.WriteString("pictures", r.PicturesFolder);
            w.WriteStartObject("checks");
            w.WriteNumber("frames", r.Frames);
            w.WriteNumber("expected", r.Expected);
            w.WriteNumber("black", r.Black);
            w.WriteNumber("longestStill", r.LongestStill);
            if (r.Sound != null)
            {
                w.WriteNumber("samples", r.Samples);
                w.WriteNumber("expectedSamples", r.ExpectedSamples);
                if (double.IsFinite(r.LoudnessLufs)) w.WriteNumber("loudnessLufs", Math.Round(r.LoudnessLufs, 2)); else w.WriteNull("loudnessLufs");
                if (double.IsFinite(s.TargetLufs) && double.IsFinite(r.MixedLufs)) w.WriteNumber("mixedLufs", Math.Round(r.MixedLufs, 2));
                if (double.IsFinite(r.PeakDb)) w.WriteNumber("peakDb", Math.Round(r.PeakDb, 2)); else w.WriteNull("peakDb");
                w.WriteBoolean("inSync", r.InSync);
            }
            w.WriteBoolean("ok", r.Ok && r.Problems.Count == 0);
            w.WriteStartArray("problems");
            foreach (var p in r.Problems) w.WriteStringValue(p);
            w.WriteEndArray();
            if (r.Notes.Count > 0)
            {
                w.WriteStartArray("notes");
                foreach (var n in r.Notes) w.WriteStringValue(n);
                w.WriteEndArray();
            }
            w.WriteEndObject();
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteNumber("seconds", Math.Round(seconds, 2));
        w.WriteEndObject();
    }
}

/// <summary>Encoding with an ffmpeg the user installed (never shipped with the engine): found on PATH or in
/// KETTLE_FFMPEG. Without one, the Y4M and WAV masters are the result.</summary>
public static class Encoder
{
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

    /// <summary>H.264 (or MPEG-4 part 2 if this ffmpeg has no H.264 encoder) and AAC in MP4.</summary>
    public static (bool ok, string why) Mp4(string y4m, string wav, string mp4)
    {
        string ffmpeg = FindFfmpeg();
        if (ffmpeg == null) return (false, "no ffmpeg installed: the Y4M and WAV masters are the result");
        foreach (var video in new[] { new[] { "-c:v", "libx264", "-pix_fmt", "yuv420p", "-crf", "18" }, new[] { "-c:v", "mpeg4", "-q:v", "3" } })
        {
            // its own stdin: ffmpeg reads keys from it, and inheriting kettle mcp's protocol pipe blocks on Windows
            var psi = new ProcessStartInfo(ffmpeg) { RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = true };
            foreach (var a in new[] { "-y", "-loglevel", "error", "-i", y4m }) psi.ArgumentList.Add(a);
            if (wav != null) { psi.ArgumentList.Add("-i"); psi.ArgumentList.Add(wav); }
            foreach (var a in video) psi.ArgumentList.Add(a);
            if (wav != null) foreach (var a in new[] { "-c:a", "aac", "-b:a", "192k" }) psi.ArgumentList.Add(a);
            psi.ArgumentList.Add(mp4);
            using var p = Process.Start(psi)!;
            p.StandardInput.Close();
            var err = p.StandardError.ReadToEndAsync();
            p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            if (p.ExitCode == 0) return (true, null);
            if (!err.Result.Contains("libx264", StringComparison.Ordinal) && !err.Result.Contains("Unknown encoder", StringComparison.Ordinal))
                return (false, "ffmpeg: " + err.Result.Trim());
        }
        return (false, "ffmpeg has no usable video encoder");
    }
}
