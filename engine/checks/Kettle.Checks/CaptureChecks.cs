using System.Numerics;
using System.Text.Json;
using Kettle.Audio;
using Kettle.Capture;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>At a given frame, turns the camera's background white for a few frames and plays a click: a picture and
/// a sound that must land on the same frame of a render.</summary>
public sealed class Flash : Behaviour
{
    public int at = 30;
    public string click = "sounds/click.wav";

    protected override void Update()
    {
        long f = Time.frameCount;
        var cam = GetComponent<Camera>();
        if (f == at) { cam.background = Color.white; GetComponent<AudioSource>().PlayOneShot(click); }
        if (f == at + 4) cam.background = new Color(0.25f, 0.25f, 0.3f);
        transform.Rotate(0, 0.5f, 0);
    }
}

/// <summary>Milestone 8b: capture. Offline renders replay a recording frame by frame with sound in lockstep; every
/// output is checked for dropped and black frames, loudness and A/V sync; live capture reads back without waiting.</summary>
static class CaptureChecks
{
    static float[] Sine(float hz, float amplitude, float seconds, int rate)
    {
        int n = (int)(seconds * rate);
        var d = new float[n * 2];
        for (int i = 0; i < n; i++) d[i * 2] = d[i * 2 + 1] = amplitude * MathF.Sin(2 * MathF.PI * hz * i / rate);
        return d;
    }

    static void Near(double expected, double actual, double tolerance, string what)
        => Expect.That(Math.Abs(expected - actual) <= tolerance, $"{what}: expected {expected:F3}, got {actual:F3}");

    [Check("capture-measures", Order = 74)]
    static void Measures()
    {
        // BS.1770's K-weighting at 48 kHz, as published
        var (sb, sa) = Loudness.HighShelf(48000);
        var (pb, pa) = Loudness.HighPass(48000);
        double[] wantSb = { 1.53512485958697, -2.69169618940638, 1.19839281085285 }, wantSa = { 1, -1.69065929318241, 0.73248077421585 };
        double[] wantPa = { 1, -1.99004745483398, 0.99007225036621 };
        for (int i = 0; i < 3; i++)
        {
            Near(wantSb[i], sb[i], 1e-9, "shelf b" + i); Near(wantSa[i], sa[i], 1e-9, "shelf a" + i);
            Near(wantPa[i], pa[i], 1e-9, "high pass a" + i); Near(i == 1 ? -2 : 1, pb[i], 0, "high pass b" + i);
        }
        // EBU Tech 3341 case 1 and 2: a stereo 1 kHz sine at −23 and −33 dBFS measures −23 and −33 LUFS (±0.1)
        foreach (var (db, rate) in new[] { (-23f, 48000), (-33f, 48000), (-23f, 44100) })
            Near(db, Loudness.Integrated(Sine(1000, MathF.Pow(10, db / 20), 20, rate), 2, rate), 0.1, $"{db} dBFS sine at {rate} Hz");
        Expect.That(double.IsNegativeInfinity(Loudness.Integrated(new float[96000 * 2], 2, 48000)), "silence is −∞");
        Near(-6.02, Loudness.PeakDb(new[] { 0.1f, -0.5f }), 0.01, "peak");
        Expect.Equal(3L, Loudness.Onset(new[] { 0f, 0, 0.01f, 0, 0, 0, 0.5f, 0.5f }, 2, 0.1f), "onset");

        // Y4M: limited-range luma, frames read back
        string dir = Paths.Scratch("capture-measures");
        var white = new byte[8 * 4 * 4]; Array.Fill(white, (byte)255);
        var black = new byte[8 * 4 * 4]; for (int i = 3; i < black.Length; i += 4) black[i] = 255;
        using (var y4m = new Y4mWriter(Path.Combine(dir, "t.y4m"), 8, 4, 60)) { y4m.Write(white); y4m.Write(black); y4m.Write(white); }
        var (w, h, fps, luma) = Y4mWriter.ReadLuma(Path.Combine(dir, "t.y4m"));
        Expect.That(w == 8 && h == 4 && fps == 60 && luma.Count == 3, "y4m header and frames");
        Expect.Equal(235, (int)luma[0][0], "white is 235"); Expect.Equal(16, (int)luma[1][5], "black is 16");
        Expect.Throws<ArgumentException>(() => new Y4mWriter(Path.Combine(dir, "odd.y4m"), 7, 4, 60), "odd sizes refused");

        // supersampling averages light, not sRGB numbers: black and white make 188, not 128
        var big = new byte[4 * 4 * 4];
        for (int i = 0; i < 16; i++) { byte v = (byte)(((i % 4) + (i / 4)) % 2 == 0 ? 255 : 0); big[i * 4] = big[i * 4 + 1] = big[i * 4 + 2] = v; big[i * 4 + 3] = 255; }
        var small = new byte[2 * 2 * 4];
        Pictures.Downsample(big, 2, 2, 2, small);
        Expect.Equal(188, (int)small[0], "linear-light box filter");
        Expect.That(Pictures.MeanLuma(white) > 254 && Pictures.MeanLuma(black) < 1, "mean luma");
        Expect.That(Pictures.Fingerprint(white) != Pictures.Fingerprint(black), "fingerprints differ");

        // camera paths: keys are hit exactly, the curve is smooth between them, the text round-trips
        var path = CameraPath.Parse("""
            kettle-camera 1
            # frame  position  rotation  fov
            key 0    0 2 -10   10 0 0    60
            key 60   10 2 0    10 90 0   40   5
            key 120  0 2 10    10 180 0  60
            """);
        Expect.That(Vector3.Distance(path.At(60).Position, new Vector3(10, 2, 0)) < 1e-4f, "on the key");
        Expect.That(Math.Abs(path.At(30).Fov - 50) < 1e-4f && Math.Abs(path.At(30).Focus - 2.5f) < 1e-4f, "fov and focus ease");
        Expect.That(Vector3.Distance(path.At(-5).Position, path.At(0).Position) < 1e-6f && path.At(500).Fov == 60, "holds outside the keys");
        Expect.That(Vector3.Distance(path.At(59.9f).Position, path.At(60.1f).Position) < 0.05f, "continuous through a key");
        Expect.Equal(path.ToText(), CameraPath.Parse(path.ToText()).ToText(), "camera text round-trips");
        Expect.Throws<FormatException>(() => CameraPath.Parse("kettle-camera 1\nkey 5 0 0 0 0 0 0 60\nkey 5 0 0 0 0 0 0 60"), "keys go forward");

        // shot lists: frames, marks, lengths
        var marks = new Dictionary<string, int> { ["jump"] = 40 };
        var shots = ShotList.Parse("kettle-shots 1\nshot wide from 0 to 60\nshot jump from mark:jump to +30 camera orbit.camera  # the jump\n", "shots", marks);
        Expect.That(shots.Shots.Count == 2 && shots.Shots[1].From == 40 && shots.Shots[1].To == 70 && shots.Shots[1].Camera == "orbit.camera", "shots parsed");
        Expect.Throws<FormatException>(() => ShotList.Parse("kettle-shots 1\nshot x from mark:nope to +5", "s", marks), "unknown mark", "nope");

        // recordings keep marks
        var rec = InputRecording.Parse("kettle-input 1\nnames Jump\n40 Jump=down\n41 Jump=up\nmark 40 jump\n");
        Expect.Equal(40, rec.Marks["jump"], "mark read");
        Expect.That(InputRecording.Parse(rec.ToText()).Marks["jump"] == 40 && rec.LastFrame == 41, "mark round-trips");
        Note.Add("EBU 3341 sines within 0.1 LU; y4m, linear supersampling, camera paths, shot lists, marks");
    }

    const string SyncScene = """
        {"kettle": "scene", "version": 2, "name": "Sync", "objects": [
          {"$id": "5379634300000001", "name": "Camera", "components": [
            {"$type": "Transform", "$id": "5379634300000002", "localPosition": [0, 1, -6]},
            {"$type": "Camera", "$id": "5379634300000003", "background": "#40404C"},
            {"$type": "AudioSource", "$id": "5379634300000004", "playOnAwake": false},
            {"$type": "AudioListener", "$id": "5379634300000005"},
            {"$type": "Flash", "$id": "5379634300000006", "at": 31}
          ]},
          {"$id": "5379634300000007", "name": "Sun", "components": [
            {"$type": "Transform", "$id": "5379634300000008", "localRotation": [50, -30, 0]},
            {"$type": "Light", "$id": "5379634300000009", "kind": "directional"}
          ]},
          {"$id": "537963430000000a", "name": "Box", "components": [
            {"$type": "Transform", "$id": "537963430000000b", "localPosition": [0, 1, 0]},
            {"$type": "Shape", "$id": "537963430000000c", "mesh": "cube", "color": "#C08040"}
          ]}
        ]}
        """;

    static (Runtime, LiveScene, AudioSystem) SyncGame(string dir)
    {
        var click = new float[2400 * 2];
        for (int i = 0; i < 2400; i++) click[i * 2] = click[i * 2 + 1] = 0.5f * MathF.Cos(2 * MathF.PI * 1000 * i / 48000f);
        AudioClip.FromSamples("click", click, 2, 48000).WriteWav(Path.Combine(dir, "sounds/click.wav"), 32);
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var audio = AudioModule.Register(r, dir, offline: true);
        r.Types.Register<Flash>();
        var scene = r.Load(SceneFormat.Read(SyncScene, "sync"), "sync");
        return (r, scene, audio);
    }

    [Check("capture-sync", Order = 75)]
    static void Sync()
    {
        string dir = Paths.Scratch("capture-sync");
        var (r, scene, audio) = SyncGame(dir);
        var renderer = RenderChecks.NewRenderer(320, 180);
        try
        {
            var settings = new Kettle.Capture.RenderSettings { Width = 160, Height = 90, Supersample = 2, Frames = 90, Pictures = true };
            var outDir = Path.Combine(dir, "out");
            var reports = new OfflineRender(r, () => scene, renderer, audio, settings, outDir).Run(new RenderSource { Project = "checks", Scene = "sync", Seed = scene.random.State });
            var rep = reports.Single();
            Expect.That(rep.Ok && rep.Problems.Count == 0, "render checks pass: " + string.Join("; ", rep.Problems));
            Expect.Equal(90, rep.Frames, "every frame written");
            Expect.Equal(90L * 800, rep.Samples, "exactly a frame of sound per picture");
            Expect.That(double.IsFinite(rep.LoudnessLufs) && rep.PeakDb < 0, $"loudness measured ({rep.LoudnessLufs:F1} LUFS, peak {rep.PeakDb:F1} dB)");
            Expect.That(File.Exists(Path.Combine(outDir, "render", "00089.png")), "PNG masters");

            // the flash's first picture and the click's first sample are the same frame
            var (_, _, fps, luma) = Y4mWriter.ReadLuma(Path.Combine(outDir, "render.y4m"));
            Expect.Equal(60, fps, "60 fps");
            var mean = luma.Select(l => l.Average(b => (double)b)).ToList();
            int flash = mean.FindIndex(m => m > 200);
            var wav = AudioClip.ReadWav(Path.Combine(outDir, "render.wav"));
            long onset = Loudness.Onset(wav.data, 2, 0.05f);
            Expect.Equal(30, flash, "the flash is picture 30 (frame 31)");
            Expect.Equal(30L, onset / 800, $"the click starts in picture 30's sound (sample {onset})");
            Expect.That(onset % 800 < 48, "within a millisecond of the frame's start");
            Expect.That(mean[33] > 200 && mean[34] < 200, "the flash lasts four frames");

            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "manifest.json")));
            var m = manifest.RootElement;
            Expect.Equal("render", m.GetProperty("kettle").GetString(), "manifest kind");
            Expect.Equal("160x90", m.GetProperty("settings").GetProperty("size").GetString(), "manifest settings");
            Expect.That(m.GetProperty("outputs")[0].GetProperty("checks").GetProperty("inSync").GetBoolean(), "manifest says in sync");

            // live capture of the same game at a game's pace (60 frames a second): async readback, a writer thread
            var cap = new LiveCapture(renderer, Path.Combine(dir, "live.y4m"));
            long before = 0;
            var pace = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 60; i++)
            {
                if (i == 10) before = GC.GetAllocatedBytesForCurrentThread();   // after the first frames' one-off setup
                r.Tick(0); renderer.Render(scene, cap.Readback); cap.Frame();
                while (pace.Elapsed.TotalSeconds < (i + 1) / 60.0) Thread.Sleep(1);
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            cap.Mark("end");
            cap.Dispose();
            Expect.Equal(60L, cap.Written + cap.Dropped, "every frame written or counted as dropped");
            Expect.That(cap.Written >= 50, $"most frames written ({cap.Written}; {cap.Readback.Dropped} with no free readback, {cap.Dropped - cap.Readback.Dropped} with the writer behind)");
            Expect.Equal((int)cap.Written, Y4mWriter.ReadLuma(Path.Combine(dir, "live.y4m")).luma.Count, "the file has them");
            Expect.That(File.ReadAllText(Path.Combine(dir, "live.marks")).StartsWith("mark 60 end"), "marks beside the capture");
            Expect.That(allocated < 4096, $"live capture allocates nothing a frame ({allocated} bytes over 50 frames)");
            Note.Add($"flash and click both on frame 31 (sample {onset}); {rep.LoudnessLufs:F1} LUFS; live {cap.Written}/60 frames, {allocated} bytes over 50 frames");
        }
        finally
        {
            renderer.Dispose();
        }
    }

    [Check("capture-replay", Slow = true, Order = 76)]
    static void Replay()
    {
        _ = RenderChecks.Device;   // skip without a GPU
        string dir = Paths.Scratch("capture-replay");
        KernelChecks.CopyMeadow(dir);
        // a hero the recording drives (as in checks/physics.kcmd), with its jump and landing sounds
        var (made, said) = MeadowChecks.Kettle("do", "--project", dir,
            "place prefabs/rock.prefab.json in World at (2, 0, -3) as Rock",
            "create Hero with Shape mesh=capsule color=#D04A3A Hero speed=4 AudioSource playOnAwake=false",
            "set Hero.Transform.localPosition (-1, 1, -3)");
        Expect.Equal(0, made, "a hero in the scene\n" + said);
        // the hero walks right, jumps (marked), walks back
        File.WriteAllText(Path.Combine(dir, "walk.input"), """
            kettle-input 1
            names Horizontal Jump
            10 Horizontal=1
            40 Jump=down
            42 Jump=up
            70 Horizontal=-1
            100 Horizontal=0
            mark 40 jump
            """.Replace("            ", ""));
        File.WriteAllText(Path.Combine(dir, "orbit.camera"), "kettle-camera 1\nkey 0  6 3 -4  20 -50 0  50\nkey 60  -2 3 -6  20 20 0  40\n");
        File.WriteAllText(Path.Combine(dir, "shots.txt"), "kettle-shots 1\nshot wide from 0 to 60\nshot jump from mark:jump to +60 camera orbit.camera\n");

        var (code, text) = MeadowChecks.Kettle("render", "--project", dir, "--replay", "walk.input", "--frames", "120", "--size", "320x180", "--supersample", "2", "--mp4", "--out", Path.Combine(dir, "out"));
        bool canEncode = Encoder.CanEncode;
        Expect.Equal(0, code, "kettle render\n" + text);
        using (var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "out", "manifest.json"))))
        {
            var m = manifest.RootElement;
            var o = m.GetProperty("outputs")[0];
            var c = o.GetProperty("checks");
            Expect.That(c.GetProperty("ok").GetBoolean(), "manifest checks pass\n" + text);
            Expect.Equal(120, c.GetProperty("frames").GetInt32(), "120 frames");
            Expect.Equal(0, c.GetProperty("black").GetInt32(), "no black frames");
            Expect.That(c.GetProperty("loudnessLufs").ValueKind == JsonValueKind.Number, "the jump and landing are heard");
            Expect.Equal("walk.input", m.GetProperty("recording").GetProperty("file").GetString(), "recording named");
            Expect.Equal(40, m.GetProperty("recording").GetProperty("marks").GetProperty("jump").GetInt32(), "its marks");
            Expect.Equal(64, m.GetProperty("recording").GetProperty("sha256").GetString().Length, "and its hash");
            Expect.Equal(canEncode, o.TryGetProperty("encoded", out var encoded), canEncode ? "encoded to MP4" : "no encoder here (Linux without ffmpeg): masters only");
            if (canEncode)
            {
                string by = o.GetProperty("encodedBy").GetString();
                Expect.Equal(Encoder.Platform ?? "ffmpeg", by, "the MP4 made by the platform's own encoder (ffmpeg only where there is none)");
                var mp4 = Mp4File.Read(Path.Combine(dir, "out", encoded.GetString()));
                Expect.Equal(120, mp4.Video.Samples, $"the MP4 has every picture ({by})");
                Expect.That(Math.Abs(mp4.Video.Seconds - 2.0) < 0.05, $"and lasts 2 s ({mp4.Video.Seconds:F3} s)");
                Expect.That(mp4.Sound != null && mp4.Sound.Codec == "mp4a", "with AAC sound");
            }
        }
        var first = Y4mWriter.ReadLuma(Path.Combine(dir, "out", "render.y4m")).luma;
        Expect.Equal(120, first.Count, "the video has every frame");
        Expect.That(!first[20].AsSpan().SequenceEqual(first[60]), "the hero moved");

        // the same replay renders the same pictures
        (code, text) = MeadowChecks.Kettle("render", "--project", dir, "--replay", "walk.input", "--frames", "60", "--size", "320x180", "--supersample", "2", "--out", Path.Combine(dir, "again"));
        Expect.Equal(0, code, "second render\n" + text);
        var again = Y4mWriter.ReadLuma(Path.Combine(dir, "again", "render.y4m")).luma;
        for (int i = 0; i < 60; i++) Expect.That(first[i].AsSpan().SequenceEqual(again[i]), $"frame {i} identical on a second render");

        // a shot list: each shot its own output; the jump shot starts at the mark, from the orbit camera
        (code, text) = MeadowChecks.Kettle("render", "--project", dir, "--replay", "walk.input", "--shots", "shots.txt", "--size", "160x90", "--out", Path.Combine(dir, "shots"));
        Expect.Equal(0, code, "shot list\n" + text);
        var wide = Y4mWriter.ReadLuma(Path.Combine(dir, "shots", "wide.y4m")).luma;
        var jump = Y4mWriter.ReadLuma(Path.Combine(dir, "shots", "jump.y4m")).luma;
        Expect.That(wide.Count == 60 && jump.Count == 60, "two shots of 60 frames");
        Expect.That(Math.Abs(jump[0].Average(b => (double)b) - wide[40].Average(b => (double)b)) > 1 || !jump[0].AsSpan().SequenceEqual(wide[40]), "the jump shot is from its own camera");

        // from a script: a live capture of the headless session, then a render of the recording
        File.WriteAllText(Path.Combine(dir, "checks", "capture.kcmd"), "capture start live.y4m\nframes 30\ncapture stop\nrender replay walk.input frames 30 size 160x90 to replay\n");
        (code, text) = MeadowChecks.Kettle("--headless", "--project", dir, "--script", "checks/capture.kcmd", "--out", Path.Combine(dir, "script"));
        Expect.Equal(0, code, "capture script\n" + text);
        Expect.Equal(30, Y4mWriter.ReadLuma(Path.Combine(dir, "script", "live.y4m")).luma.Count, "live capture in a script");
        Expect.That(File.Exists(Path.Combine(dir, "script", "replay", "render.y4m")), "render replay from a script");
        Note.Add($"120 frames at 320x180 (2x2 supersampled), same pictures twice, 2 shots, script capture; {(canEncode ? $"MP4 by {Encoder.Platform ?? "ffmpeg"}" : "no MP4 encoder here")}");
    }
}
