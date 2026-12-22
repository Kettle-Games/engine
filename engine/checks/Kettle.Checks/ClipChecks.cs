using System.Numerics;
using System.Text.Json;
using Kettle.Audio;
using Kettle.Capture;
using Kettle.Kernel;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Moves by the Horizontal axis at a speed a second and turns by time: what it does depends on every
/// frame's input and step, so a replay that misses either ends somewhere else.</summary>
public sealed class ClipMover : Behaviour
{
    public float speed = 0.3f;

    protected override void Update()
    {
        transform.position += new Vector3(Input.GetAxis("Horizontal") * speed * Time.deltaTime, 0, 0);
        transform.Rotate(0, 40 * Time.deltaTime, 0);
        if (Input.GetButtonDown("Jump")) transform.position += new Vector3(0, 0.05f, 0);
    }
}

/// <summary>
/// Goal 4's clip and social presets: the always-on replay buffer keeps a live run's input and frame steps in memory
/// fixed at start (0 B a frame); the clip re-runs the whole run, undrawn, and renders only its last seconds, ending
/// exactly where the live game did; social presets reframe the cameras to their shape and bring the sound to −14 LUFS.
/// </summary>
static class ClipChecks
{
    const string Scene = """
        {"kettle": "scene", "version": 2, "name": "Clip", "objects": [
          {"$id": "436c697000000001", "name": "Camera", "components": [
            {"$type": "Transform", "$id": "436c697000000002", "localPosition": [0, 1, -6]},
            {"$type": "Camera", "$id": "436c697000000003", "background": "#40404C"},
            {"$type": "AudioListener", "$id": "436c697000000004"}
          ]},
          {"$id": "436c697000000005", "name": "Sun", "components": [
            {"$type": "Transform", "$id": "436c697000000006", "localRotation": [50, -30, 0]},
            {"$type": "Light", "$id": "436c697000000007", "kind": "directional"}
          ]},
          {"$id": "436c697000000008", "name": "Box", "components": [
            {"$type": "Transform", "$id": "436c697000000009", "localPosition": [0, 1, 0]},
            {"$type": "Shape", "$id": "436c69700000000a", "mesh": "cube", "color": "#C08040"},
            {"$type": "ClipMover", "$id": "436c69700000000b"},
            {"$type": "AudioSource", "$id": "436c69700000000c", "clip": "sounds/hum.wav", "loop": true, "playOnAwake": true, "volume": 0.5}
          ]}
        ]}
        """;

    static (Runtime, LiveScene, AudioSystem) Game(string dir, bool deterministic)
    {
        // a quiet hum, so the sound has a loudness to bring to the target
        var hum = new float[48000 * 2];
        for (int i = 0; i < 48000; i++) hum[i * 2] = hum[i * 2 + 1] = 0.05f * MathF.Sin(2 * MathF.PI * 220 * i / 48000f);
        Directory.CreateDirectory(Path.Combine(dir, "sounds"));
        AudioClip.FromSamples("hum", hum, 2, 48000).WriteWav(Path.Combine(dir, "sounds/hum.wav"), 32);
        Input.Clear();
        Input.Feed = null;
        var r = new Runtime { Deterministic = deterministic };
        RenderModule.Register(r.Types);
        var audio = AudioModule.Register(r, dir, offline: true);
        r.Types.Register<ClipMover>();
        var scene = r.Load(SceneFormat.Read(Scene, "clip"), "clip");
        return (r, scene, audio);
    }

    static Vector3 BoxAt(LiveScene s) => s.Entities.First(e => e.name == "Box").transform.position;

    [Check("capture-clip", Order = 77)]
    static void Clip()
    {
        string dir = Paths.Scratch("capture-clip");
        // a live run as a window plays it: uneven frame steps, a speed change, the player's input fed by the host
        var (live, liveScene, liveAudio) = Game(dir, deterministic: false);
        var buffer = new ReplayBuffer(maxFrames: 2000, maxChanges: 512).Attach(live);
        float[] stepsLive = [1 / 60f, 1 / 144f, 1 / 30f, 1 / 75f, 0.021f];
        int frames = 900;
        long bytes = 0;
        for (int f = 0; f < frames; f++)
        {
            Input.SetAxis("Horizontal", MathF.Sin(f * 0.031f) > 0.3f ? 1 : f % 200 < 50 ? -0.5f : 0);
            Input.SetButton("Jump", f % 97 == 10);
            live.Speed = f >= 600 && f < 700 ? 0.5f : 1;
            long b0 = GC.GetAllocatedBytesForCurrentThread();
            live.Tick(stepsLive[f % stepsLive.Length]);
            if (f >= 60) bytes += GC.GetAllocatedBytesForCurrentThread() - b0;
        }
        buffer.Detach();
        var end = BoxAt(liveScene);
        Expect.Equal(frames, buffer.Frames, "every frame kept");
        Expect.That(!buffer.Full && buffer.Changes > 20, $"the input's changes kept ({buffer.Changes})");
        Expect.That(bytes == 0, $"recording allocates nothing a frame ({bytes} B over {frames - 60} frames)");

        // the clip's files: the run's input and its steps (round-trip as text)
        string input = buffer.InputText();
        var steps = buffer.Steps();
        var back = FrameSteps.Parse(steps.ToText());
        Expect.That(back.Frames == frames && back.Seconds.AsSpan().SequenceEqual(steps.Seconds) && back.Speed.AsSpan().SequenceEqual(steps.Speed), "the steps round-trip");
        Expect.That(Math.Abs(steps.TimeAt(frames) - buffer.Seconds) < 1e-6, $"their game time is the run's ({buffer.Seconds:F3} s)");
        int from = buffer.FrameSecondsAgo(3);
        Expect.That(steps.TimeAt(frames) - steps.TimeAt(from) >= 3 - 1e-6 && steps.TimeAt(frames) - steps.TimeAt(from + 1) < 3, $"the last 3 s start at frame {from}");

        // rendered offline: the whole run again, undrawn until the last 3 s
        var (r, scene, audio) = Game(dir, deterministic: true);
        var rec = InputRecording.Parse(input);
        rec.Play();
        var renderer = RenderChecks.NewRenderer(160, 90);
        try
        {
            var settings = new Kettle.Capture.RenderSettings { Width = 160, Height = 90, Frames = frames, StartFrame = from, Steps = back };
            string outDir = Path.Combine(dir, "out");
            var rep = new OfflineRender(r, () => scene, renderer, audio, settings, outDir).Run(new RenderSource { Project = "checks", Scene = "clip" }).Single();
            rec.Stop();
            var again = BoxAt(scene);
            Expect.That(again == end, $"the replay ends exactly where the live run did ({again} against {end})");
            Expect.That(rep.Ok, "the clip's checks pass: " + string.Join("; ", rep.Problems));
            Expect.Equal(180, rep.Expected, "3 s at 60 fps");
            Expect.Equal(180, rep.Frames, "every picture");
            Expect.Equal(180L * 800, rep.Samples, "and a frame of sound each");
            var (_, _, fps, luma) = Y4mWriter.ReadLuma(Path.Combine(outDir, "render.y4m"));
            Expect.Equal(60, fps, "60 fps");
            int moved = Enumerable.Range(1, luma.Count - 1).Count(i => !luma[i].AsSpan().SequenceEqual(luma[i - 1]));
            Expect.That(luma.Count == 180 && moved > 100, $"moving pictures ({moved} of 179 differ from the one before; a 1/30 s frame shows twice)");
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "manifest.json")));
            var m = manifest.RootElement;
            Expect.That(m.GetProperty("settings").GetProperty("ownSteps").GetBoolean() && m.GetProperty("settings").GetProperty("startFrame").GetInt32() == from, "the manifest says how");
            Note.Add($"a live run of {frames} uneven frames kept in {buffer.Changes} changes, 0 B a frame; its last 3 s ({frames - from} frames) rendered as 180 pictures and 144000 samples, ending exactly where it did");
        }
        finally { renderer.Dispose(); Input.Feed = null; Input.Clear(); }
    }

    /// <summary>Goal 4's long sessions: a standby re-run follows the live buffer in pieces, a couple of seconds behind
    /// it, and the clip runs on from there; it's the same clip, picture for picture and sample for sample, as one
    /// re-run from the start.</summary>
    [Check("capture-clip-standby", Order = 77)]
    static void ClipStandby()
    {
        string dir = Paths.Scratch("capture-clip-standby");
        var (live, liveScene, _) = Game(dir, deterministic: false);
        var buffer = new ReplayBuffer(maxFrames: 2000, maxChanges: 512).Attach(live);
        float[] stepsLive = [1 / 60f, 1 / 144f, 1 / 30f, 1 / 75f, 0.021f];
        int frames = 900;
        var sent = new List<(string text, int frames)>();
        int fm = 0, cm = 0, nm = 0;
        var sb = new System.Text.StringBuilder();
        for (int f = 0; f < frames; f++)
        {
            Input.SetAxis("Horizontal", MathF.Sin(f * 0.031f) > 0.3f ? 1 : f % 200 < 50 ? -0.5f : 0);
            Input.SetButton("Jump", f % 97 == 10);
            if (f == 450) Input.SetButton("Fire1", true);   // a name the game first sees half way
            if (f == 455) Input.SetButton("Fire1", false);
            live.Speed = f >= 600 && f < 700 ? 0.5f : 1;
            live.Tick(stepsLive[f % stepsLive.Length]);
            if (f % 120 == 119 || f == frames - 1) { sb.Clear(); buffer.WriteSince(ref fm, ref cm, ref nm, sb); sent.Add((sb.ToString(), buffer.Frames)); }
        }
        buffer.Detach();
        var end = BoxAt(liveScene);
        string input = buffer.InputText();
        var steps = FrameSteps.Parse(buffer.Steps().ToText());
        int from = buffer.FrameSecondsAgo(3);

        (OutputReport rep, Vector3 at, byte[] video, byte[] sound) Render(string outDir, Func<Runtime, AudioSystem, int> prepare)
        {
            var (r, scene, audio) = Game(dir, deterministic: true);
            var renderer = RenderChecks.NewRenderer(160, 90);
            try
            {
                int ran = prepare(r, audio);
                var settings = new Kettle.Capture.RenderSettings { Width = 160, Height = 90, Frames = frames, StartFrame = from, Steps = steps, RanFrames = ran };
                var rep = new OfflineRender(r, () => scene, renderer, audio, settings, outDir).Run(new RenderSource { Project = "checks", Scene = "clip" }).Single();
                return (rep, BoxAt(scene), File.ReadAllBytes(Path.Combine(outDir, "render.y4m")), File.ReadAllBytes(Path.Combine(outDir, "render.wav")));
            }
            finally { renderer.Dispose(); Input.Feed = null; Input.Clear(); }
        }

        // from the start, as before
        var whole = Render(Path.Combine(dir, "whole"), (r, a) => { InputRecording.Parse(input).Play(); return 0; });
        // following: each piece taken as it came, run up to 4 s of game time behind the live end (the clip is 3 s)
        ClipFollower follower = null;
        int pieces = 0;
        var near = Render(Path.Combine(dir, "standby"), (r, audio) =>
        {
            follower = new ClipFollower().Play();
            foreach (var (text, known) in sent)
            {
                foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries)) follower.Take(line);
                follower.Advance(r, steps.FrameSecondsAgo(4, known));
                audio.ClearCapture();   // what it mixed is let go: only the clip's sound is kept
                pieces++;
            }
            audio.ClearCapture();   // the clip came: the render runs on from here
            string why = follower.Matches(input, steps);
            Expect.That(why == null, "what it played is the clip's run: " + why);
            Expect.That(follower.Matches(input.Replace("Jump=0", "Jump=0.5"), steps) != null, "and a different run isn't");
            return follower.Ran;
        });
        Expect.That(whole.rep.Ok && near.rep.Ok, "both clips' checks pass: " + string.Join("; ", whole.rep.Problems.Concat(near.rep.Problems)));
        Expect.That(whole.at == end && near.at == end, $"both end where the live run did ({whole.at}, {near.at}, live {end})");
        Expect.That(whole.video.AsSpan().SequenceEqual(near.video), "the same pictures");
        Expect.That(whole.sound.AsSpan().SequenceEqual(near.sound), $"the same sound ({near.rep.Samples} samples)");
        Note.Add($"a standby re-run took the live buffer in {pieces} pieces and ran {follower.Ran} of {frames} frames before the clip; " +
                 $"its last 3 s are the same {near.rep.Frames} pictures and {near.rep.Samples} samples as a re-run from the start");
    }


    static void Social()
    {
        string dir = Paths.Scratch("capture-social");
        Expect.Equal("vertical", SocialPreset.Find("9:16").Name, "9:16 is vertical");
        Expect.Throws<ArgumentException>(() => SocialPreset.Find("round"), "an unknown preset", "no social preset");
        Expect.That(SocialPreset.Find("wide").Length(200, out var cut) == 140 && cut != null, "a length limit: " + cut);

        // the box's height on screen: plain (the camera's own vertical view, its sides cropped), then reframed
        int BoxRows(SocialPreset p, float framed, out OutputReport rep)
        {
            var (r, scene, audio) = Game(dir, deterministic: true);
            var settings = p.Settings(framedAspect: framed, scale: 12);
            settings.Frames = 120;
            settings.Pictures = true;
            var renderer = RenderChecks.NewRenderer(settings.Width, settings.Height);
            try
            {
                string outDir = Path.Combine(dir, p.Name + (framed > 0 ? "" : "-plain"));
                rep = new OfflineRender(r, () => scene, renderer, audio, settings, outDir).Run(new RenderSource { Project = "checks", Scene = "clip" }).Single();
                var (w, h, _, luma) = Y4mWriter.ReadLuma(Path.Combine(outDir, "render.y4m"));
                var last = luma[^1];
                int rows = 0;
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                        if (last[y * w + x] > 110) { rows++; break; }   // the lit box, brighter than the grey background
                if (framed > 0) File.Copy(Path.Combine(outDir, "render", "00119.png"), Paths.Of($"docs/status/render/capture-social-{p.Name}.png"), true);
                return rows;
            }
            finally { renderer.Dispose(); }
        }
        var vertical = SocialPreset.Find("vertical");
        int plain = BoxRows(vertical, 0, out _);
        int reframed = BoxRows(vertical, 16 / 9f, out var vrep);
        double ratio = plain / (double)Math.Max(1, reframed), expect = Math.Sqrt(16 / 9.0 / (9 / 16.0));
        Expect.That(Math.Abs(ratio - expect) < 0.25, $"vertical sees {ratio:F2}x as high (keeping 16:9's area: {expect:F2})");
        Expect.That(vrep.Ok, "vertical's checks pass: " + string.Join("; ", vrep.Problems));
        Expect.That(Math.Abs(vrep.LoudnessLufs - SocialPreset.TargetLufs) < 0.1 && vrep.PeakDb <= -1, $"at {vrep.LoudnessLufs:F2} LUFS (mixed at {vrep.MixedLufs:F1}), peak {vrep.PeakDb:F1} dBFS");
        // a quiet bed with loud clicks: a gain alone would clip them; the limiter holds them at -1 dBFS and reaches -14
        var spiky = new float[48000 * 2 * 6];
        for (int i = 0; i < spiky.Length / 2; i++)
            spiky[i * 2] = spiky[i * 2 + 1] = 0.02f * MathF.Sin(2 * MathF.PI * 300 * i / 48000f) + (i % 24000 < 240 ? 0.9f * MathF.Sin(2 * MathF.PI * 2000 * i / 48000f) : 0);
        double mixed = Loudness.Integrated(spiky, 2, 48000);
        var (loud, held) = Loudness.Normalize(spiky, 2, 48000, -14, mixed, -1);
        double reached = Loudness.Integrated(loud, 2, 48000), peak = Loudness.PeakDb(loud);
        Expect.That(!held && Math.Abs(reached + 14) < 0.1 && peak <= -0.999, $"clicks limited: {mixed:F1} → {reached:F2} LUFS, peak {peak:F2} dBFS");
        int square = BoxRows(SocialPreset.Find("square"), 16 / 9f, out var srep);
        Expect.That(srep.Ok && square > 0, "square too");
        Note.Add($"vertical 90x160: the box {reframed} rows reframed against {plain} cropped ({ratio:F2}x, {expect:F2} expected); square {square} rows; −14 LUFS from {vrep.MixedLufs:F1}; clicks limited to {peak:F1} dBFS at {reached:F1} LUFS");
    }

    sealed class ClipViews : IViews
    {
        public readonly List<string> Calls = new();
        public string Shot(string path) => path;
        public string StartCapture(string path) => path;
        public string StopCapture() => "";
        public string Mark(string label) => label;
        public string Clip(string folder, ClipOptions o)
        {
            Calls.Add($"{Path.GetFileName(folder)} {o.Seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)} {o.Social ?? "-"} {(o.Ui ? "ui" : "no-ui")} {(o.Mp4 ? "mp4" : "-")}");
            return folder;
        }
    }

    sealed class NoClipViews : IViews
    {
        public string Shot(string path) => path;
        public string StartCapture(string path) => path;
        public string StopCapture() => "";
        public string Mark(string label) => label;
    }

    [Check("capture-clip-lines", Order = 24)]
    static void ClipLines()
    {
        string dir = Paths.Scratch("capture-clip-lines");
        KernelChecks.CopyMeadow(dir);
        using var k = Kettle.Kernel.Kernel.Open(dir);
        var views = new ClipViews();
        k.Views = views;
        Expect.That(k.Run("capture clip as best", Who.Script).Ok, "a clip");
        Expect.That(k.Run("capture clip 12.5 no-ui mp4 as short", Who.Script).Ok, "a clip with choices");
        Expect.That(k.Run("capture social vertical as tall", Who.Script).Ok, "a social clip");
        Expect.That(k.Run("capture social 1:1 20 as feed", Who.Script).Ok, "by its shape");
        Expect.Equal("best 30 - ui - | short 12.5 - no-ui mp4 | tall Infinity vertical ui - | feed 20 1:1 ui -", string.Join(" | ", views.Calls), "what the host was asked");
        Expect.That(Directory.Exists(Path.Combine(dir, "build", "clips", "tall")), "into build/clips");
        foreach (var bad in new[] { "capture social round", "capture clip forever", "capture clip as ../out", "capture social" })
        {
            var a = k.Run(bad, Who.Script);
            Expect.That(!a.Ok, $"{bad}: refused ({a.Text})");
        }
        k.Views = new NoClipViews();
        var none = k.Run("capture clip", Who.Script);
        Expect.That(!none.Ok && none.Text.Contains("replay buffer"), "a host with no replay buffer refuses: " + none.Text);
        Note.Add("capture clip / capture social through the kernel into build/clips; bad lines and hosts without a buffer refused");
    }

    [Check("capture-clip-command", Slow = true, Order = 79)]
    static void ClipCommand()
    {
        _ = RenderChecks.Device;   // skip without a GPU
        string dir = Paths.Scratch("capture-clip-command");
        KernelChecks.CopyMeadow(dir);
        var (made, said) = MeadowChecks.Kettle("do", "--project", dir,
            "create Hero with Shape mesh=capsule color=#D04A3A Hero speed=4 AudioSource playOnAwake=false",
            "set Hero.Transform.localPosition (-1, 1, -3)");
        Expect.Equal(0, made, "a hero in the scene\n" + said);
        // a played run, then its last second as a clip and as a vertical social clip without the UI
        File.WriteAllText(Path.Combine(dir, "checks", "clip.kcmd"),
            "hold Horizontal\nframes 90\nrelease all\npress Jump\nframes 60\ncapture clip 1 as last\ncapture social vertical 1 no-ui as tall\nframes 1\n");
        var (code, text) = MeadowChecks.Kettle("--headless", "--project", dir, "--script", "checks/clip.kcmd", "--size", "320x180", "--out", Path.Combine(dir, "script"));
        Expect.Equal(0, code, "the script\n" + text);
        Expect.That(text.Contains("rendering in the background"), "the clips start rendering\n" + text);
        // the script's session ends before the renders do (they're other programs): their manifests say when
        JsonElement Wait(string name)
        {
            string manifest = Path.Combine(dir, "build", "clips", name, "manifest.json");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                if (File.Exists(manifest))
                    try { return JsonDocument.Parse(File.ReadAllText(manifest)).RootElement; }
                    catch (Exception e) when (e is JsonException or IOException) { }   // written by an older renderer, not renamed into place
                if (clock.Elapsed.TotalSeconds > 600) throw new CheckFailed($"{name}: no manifest in 10 minutes");
                Thread.Sleep(250);
            }
        }
        var last = Wait("last");
        var o = last.GetProperty("outputs")[0];
        Expect.That(o.GetProperty("checks").GetProperty("ok").GetBoolean(), "the clip's checks pass: " + o.GetProperty("checks"));
        Expect.Equal(60, o.GetProperty("checks").GetProperty("frames").GetInt32(), "its last second");
        Expect.Equal("320x180", last.GetProperty("settings").GetProperty("size").GetString(), "at the view's size");
        Expect.Equal(150, last.GetProperty("outputs")[0].GetProperty("to").GetInt32(), "from a run of 150 frames");
        var tall = Wait("tall");
        var t = tall.GetProperty("outputs")[0];
        Expect.That(t.GetProperty("checks").GetProperty("ok").GetBoolean(), "the social clip's checks pass: " + t.GetProperty("checks"));
        Expect.Equal("1080x1920", tall.GetProperty("settings").GetProperty("size").GetString(), "vertical");
        Expect.Equal("no-ui", tall.GetProperty("settings").GetProperty("layers").GetString(), "without the UI");
        Expect.That(Math.Abs(tall.GetProperty("settings").GetProperty("framedAspect").GetDouble() - 16 / 9.0) < 1e-3, "reframed from 16:9");
        var y = Y4mWriter.ReadLuma(Path.Combine(dir, "build", "clips", "last", "render.y4m")).luma;
        Expect.That(y.Count == 60 && !y[0].AsSpan().SequenceEqual(y[59]), "moving pictures");
        Note.Add("capture clip and capture social from a headless editor's script: rendered in the background from the replay buffer");
    }

    /// <summary>The standby through the editor: a headless session plays long enough for the standby to start
    /// (KETTLE_CLIP_STANDBY 2,1.5: after 2 s, 1.5 s behind), `capture clip 1` is handed to it, and the clip is the same
    /// file, byte for byte, as the same run's clip rendered from the start (standby off).</summary>
    [Check("capture-clip-standby-command", Slow = true, Order = 80)]
    static void ClipStandbyCommand()
    {
        _ = RenderChecks.Device;   // skip without a GPU
        string dir = Paths.Scratch("capture-clip-standby-command");
        KernelChecks.CopyMeadow(dir);
        var (made, said) = MeadowChecks.Kettle("do", "--project", dir,
            "create Hero with Shape mesh=capsule color=#D04A3A Hero speed=4 AudioSource playOnAwake=false",
            "set Hero.Transform.localPosition (-1, 1, -3)");
        Expect.Equal(0, made, "a hero in the scene\n" + said);
        File.WriteAllText(Path.Combine(dir, "checks", "standby.kcmd"),
            "hold Horizontal\nframes 200\nrelease all\npress Jump\nframes 160\ncapture clip 1 as CLIP\nframes 1\n");
        (int, string) Play(string standby, string clip)
        {
            File.WriteAllText(Path.Combine(dir, "checks", "run.kcmd"), File.ReadAllText(Path.Combine(dir, "checks", "standby.kcmd")).Replace("CLIP", clip));
            var psi = new System.Diagnostics.ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { MeadowChecks.EditorPath(), "--headless", "--project", dir, "--script", "checks/run.kcmd", "--size", "320x180", "--out", Path.Combine(dir, "script-" + clip) })
                psi.ArgumentList.Add(a);
            psi.Environment["DOTNET_MODIFIABLE_ASSEMBLIES"] = "debug";
            psi.Environment["KETTLE_CLIP_STANDBY"] = standby;
            using var p = System.Diagnostics.Process.Start(psi)!;
            var err = p.StandardError.ReadToEndAsync();
            string o = p.StandardOutput.ReadToEnd() + err.Result;
            p.WaitForExit();
            return (p.ExitCode, o);
        }
        JsonElement Wait(string name)
        {
            string manifest = Path.Combine(dir, "build", "clips", name, "manifest.json");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                if (File.Exists(manifest))
                    try { return JsonDocument.Parse(File.ReadAllText(manifest)).RootElement; }
                    catch (Exception e) when (e is JsonException or IOException) { }
                if (clock.Elapsed.TotalSeconds > 600)
                {
                    string log = Path.Combine(dir, "build", "clips", name, "render.log");
                    throw new CheckFailed($"{name}: no manifest in 10 minutes\n" + (File.Exists(log) ? File.ReadAllText(log) : "(no render.log)"));
                }
                Thread.Sleep(250);
            }
        }
        var (code, text) = Play("2,1.5", "near");
        Expect.Equal(0, code, "the script with a standby\n" + text);
        Expect.That(text.Contains("from the standby re-run"), "the clip went to the standby\n" + text);
        var (code2, text2) = Play("off", "whole");
        Expect.Equal(0, code2, "the script without\n" + text2);
        Expect.That(!text2.Contains("standby re-run") && !text2.Contains("clip standby:"), "no standby when it's off\n" + text2);
        var near = Wait("near");
        var whole = Wait("whole");
        string nearLog = File.ReadAllText(Path.Combine(dir, "build", "clips", "near", "render.log"));
        Expect.That(near.GetProperty("outputs")[0].GetProperty("checks").GetProperty("ok").GetBoolean(), "the standby's clip passes its checks\n" + nearLog);
        Expect.That(near.GetProperty("settings").TryGetProperty("ranBefore", out var ran) && ran.GetInt32() > 0, "it ran on from the standby\n" + nearLog);
        Expect.That(!whole.GetProperty("settings").TryGetProperty("ranBefore", out _), "the other from the start");
        foreach (var f in new[] { "render.y4m", "render.wav" })
            Expect.That(File.ReadAllBytes(Path.Combine(dir, "build", "clips", "near", f)).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(dir, "build", "clips", "whole", f))),
                $"{f} is the same either way");
        Note.Add($"capture clip handed to the standby re-run (at frame {ran.GetInt32()} of 361): the same pictures and sound, byte for byte, as rendering from the start");
    }
}
