using System.Numerics;
using Kettle.Audio;

namespace Kettle.Checks;

/// <summary>Plays, stops or disables its object's AudioSource at given frames (a game script would look like this).</summary>
public sealed class AudioCue : Behaviour
{
    public int playAt = -1;
    /// <summary>With playAt: PlayDelayed by this many seconds instead of Play.</summary>
    public float delay;
    public int stopAt = -1;
    public int disableAt = -1;
    public int oneShotAt = -1;
    public string oneShot;
    public int pauseAt = -1, resumeAt = -1;
    [LiveOnly] public long askedAt = -1;   // the frame Play was called in

    protected override void Update()
    {
        var src = GetComponent<AudioSource>();
        long f = Time.frameCount;
        if (f == playAt) { askedAt = f; if (delay > 0) src.PlayDelayed(delay); else src.Play(); }
        if (f == oneShotAt) src.PlayOneShot(oneShot, 0.5f);
        if (f == stopAt) src.Stop();
        if (f == pauseAt) src.Pause();
        if (f == resumeAt) src.UnPause();
        if (f == disableAt) src.enabled = false;
    }
}

/// <summary>Splits frames' allocations by stage, allocating nothing itself. <see cref="First"/> goes in before the
/// audio system, <see cref="Last"/> after it; <see cref="Tick"/> and <see cref="Ticked"/> go around each frame.</summary>
sealed class AllocationProbe
{
    public readonly Stage First, Last;
    /// <summary>Bytes in the runtime's start of frame (loads, input), the scripts, the audio system, and after.</summary>
    public long Start, Scripts, Audio, After;
    public long FirstFrame = -1, LastFrame = -1;
    long frameBegin, mark;

    public AllocationProbe() { First = new Stage(this, true); Last = new Stage(this, false); }
    static long Now => GC.GetAllocatedBytesForCurrentThread();
    void Cut(ref long into) { long now = Now; into += now - mark; mark = now; }
    public void Clear() { Start = Scripts = Audio = After = 0; FirstFrame = LastFrame = -1; }
    public void Tick() => frameBegin = mark = Now;
    public void Ticked(long frame)
    {
        Cut(ref After);
        if (mark != frameBegin) { if (FirstFrame < 0) FirstFrame = frame; LastFrame = frame; }
    }
    public string Where() => FirstFrame < 0 ? "no frame allocated"
        : $"frames {FirstFrame} to {LastFrame}: start of frame {Start} B, scripts {Scripts} B, audio {Audio} B, after {After} B";

    public sealed class Stage(AllocationProbe p, bool first) : IRuntimeSystem
    {
        public void FrameStart(float dt) { if (first) p.Cut(ref p.Start); }
        public void FrameEnd(float dt) { if (first) p.Cut(ref p.Scripts); else p.Cut(ref p.Audio); }
    }
}

/// <summary>Milestone 8: sound plays in order, offline in lockstep with deterministic frames.</summary>
static class AudioChecks
{
    const int Rate = 48000, PerFrame = 800, Fade = Rate / 250;   // 60 fps at 48 kHz; stops fade over 4 ms
    const float Amp = 0.5f;

    /// <summary>A cosine tone (full amplitude on its first sample, so its onset is sharp).</summary>
    static float[] Cos(float hz, float seconds, int rate, int channels)
    {
        int n = (int)Math.Round(seconds * rate);
        var d = new float[n * channels];
        for (int i = 0; i < n; i++)
            for (int c = 0; c < channels; c++) d[i * channels + c] = Amp * MathF.Cos(2 * MathF.PI * hz * i / rate);
        return d;
    }

    static ObjectData Obj(string name, Vector3 at, params (string type, (string k, Value v)[] fields)[] comps)
    {
        var o = new ObjectData { Id = ObjectId.New(), Name = name };
        var t = new ComponentData { Id = ObjectId.New(), Type = "Transform" };
        t.Set("localPosition", Value.Of(at));
        o.Components.Add(t);
        foreach (var (type, fields) in comps)
        {
            var c = new ComponentData { Id = ObjectId.New(), Type = type };
            foreach (var (k, v) in fields) c.Set(k, v);
            o.Components.Add(c);
        }
        return o;
    }

    static ObjectData Sound(string name, string clip, int playAt, Vector3 at = default, float delay = 0, int stopAt = -1, int disableAt = -1,
        float volume = 1, float pitch = 1, bool loop = false, float spatial = 0, bool awake = false)
        => Obj(name, at,
            ("AudioSource", new[] { ("clip", Value.Of(clip)), ("volume", Value.Of(volume)), ("pitch", Value.Of(pitch)), ("loop", Value.Of(loop)),
                ("spatialBlend", Value.Of(spatial)), ("playOnAwake", Value.Of(awake)) }),
            ("AudioCue", new[] { ("playAt", Value.Of(playAt)), ("delay", Value.Of(delay)), ("stopAt", Value.Of(stopAt)), ("disableAt", Value.Of(disableAt)) }));

    // ---- reading the capture (left channel) ----

    static float L(ReadOnlySpan<float> cap, long frame) => cap[(int)(frame * 2)];

    static long Onset(ReadOnlySpan<float> cap, long from, long to, float threshold = 1e-3f)
    {
        for (long f = from; f < to; f++) if (MathF.Abs(L(cap, f)) > threshold) return f;
        return -1;
    }

    static long LastSound(ReadOnlySpan<float> cap, long from, long to, float threshold = 1e-3f)
    {
        for (long f = to - 1; f >= from; f--) if (MathF.Abs(L(cap, f)) > threshold) return f;
        return -1;
    }

    /// <summary>The largest jump between neighbouring samples (left): a click is a big one.</summary>
    static float MaxStep(ReadOnlySpan<float> cap, long from, long to)
    {
        float m = 0;
        for (long f = Math.Max(1, from); f < to; f++) m = MathF.Max(m, MathF.Abs(L(cap, f) - L(cap, f - 1)));
        return m;
    }

    static float Peak(ReadOnlySpan<float> cap, long from, long to)
    {
        float p = 0;
        for (long f = from; f < to; f++) p = MathF.Max(p, MathF.Abs(L(cap, f)));
        return p;
    }

    /// <summary>Frequency from zero crossings over [from, to).</summary>
    static float Hz(ReadOnlySpan<float> cap, long from, long to)
    {
        int crossings = 0;
        for (long f = from + 1; f < to; f++) if ((L(cap, f - 1) < 0) != (L(cap, f) < 0)) crossings++;
        return crossings / 2f / ((to - from) / (float)Rate);
    }

    [Check("audio-order", Order = 70)]
    static void Order()
    {
        string dir = Paths.Scratch("audio-order");
        // three distinct clips in three encodings and rates; the mixer resamples them to 48 kHz
        AudioClip.FromSamples("a", Cos(440, 0.05f, 44100, 1), 1, 44100).WriteWav(Path.Combine(dir, "sounds/a.wav"), 16);
        AudioClip.FromSamples("b", Cos(660, 0.05f, 22050, 2), 2, 22050).WriteWav(Path.Combine(dir, "sounds/b.wav"), 32);
        AudioClip.FromSamples("c", Cos(880, 0.05f, 48000, 1), 1, 48000).WriteWav(Path.Combine(dir, "sounds/c.wav"), 16);

        var r = new Runtime { Deterministic = true };
        // where a frame's bytes go, if any: probes before and after the audio system split it into the runtime's own
        // start (loads, input), the scene's scripts and the audio
        var probe = new AllocationProbe();
        r.Add(probe.First);
        var audio = AudioModule.Register(r, dir, offline: true);
        r.Add(probe.Last);
        r.Types.Register<AudioCue>();
        var data = new SceneData { Name = "audio" };
        // frame f renders samples [(f-1)*800, f*800): a Play in frame f starts at (f-1)*800
        var scene = new (ObjectData o, long expect)[]
        {
            (Sound("Awake", "sounds/b.wav", -1, awake: true), 0),                                   // playOnAwake: the first sample
            (Sound("A", "sounds/a.wav", 5), 4 * PerFrame),
            (Sound("B", "sounds/b.wav", 10), 9 * PerFrame),
            (Sound("C", "sounds/c.wav", 2, delay: 0.25f), 1 * PerFrame + Rate / 4),                 // asked first, plays third
            (Sound("Pitch", "sounds/a.wav", 21, pitch: 2), 20 * PerFrame),
            (Sound("Quiet", "sounds/c.wav", 25, volume: 0.25f), 24 * PerFrame),
            (Sound("Loop", "sounds/a.wav", 30, loop: true, stopAt: 40), 29 * PerFrame),
            (Sound("Near", "sounds/c.wav", 45, at: new Vector3(0, 0, 2), spatial: 1), 44 * PerFrame),
            (Sound("Far", "sounds/c.wav", 50, at: new Vector3(0, 0, 30), spatial: 1), 49 * PerFrame),
            (Sound("Hum", "sounds/c.wav", 60, loop: true, disableAt: 300), 59 * PerFrame),
        };
        foreach (var (o, _) in scene) data.Insert(o, -1);
        data.Insert(Obj("Ears", Vector3.Zero, ("AudioListener", Array.Empty<(string, Value)>())), -1);
        var live = r.Load(data, "audio");
        AudioSource Src(string name) => live.Find(name).GetComponent<AudioSource>();

        Expect.That(Src("Awake").isPlaying, "playOnAwake source is playing after load");
        for (int f = 1; f <= 41; f++)
        {
            r.Tick(1 / 60.0);
            if (f == 35) Expect.That(Src("Loop").isPlaying, "the loop still plays past its clip's end");
            if (f == 39) Expect.That(!Src("A").isPlaying && !Src("Awake").isPlaying, "finished clips aren't playing");
        }
        Expect.That(!Src("Loop").isPlaying, "a stopped source isn't playing");
        for (int f = 42; f <= 70; f++) r.Tick(1 / 60.0);
        Expect.Equal(3, audio.ClipsLoaded, "clips loaded once per path");

        // steady state: one looping source, nothing allocates
        probe.Clear();
        long before = GC.GetAllocatedBytesForCurrentThread();
        int gcs = GC.CollectionCount(0);
        for (int f = 71; f <= 270; f++) { probe.Tick(); r.Tick(1 / 60.0); probe.Ticked(f); }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Expect.Equal(0L, bytes, $"bytes allocated in 200 frames of audio ({probe.Where()}; {GC.CollectionCount(0) - gcs} collections ran)");
        for (int f = 271; f <= 310; f++) r.Tick(1 / 60.0);   // Hum disabled at 300

        var cap = audio.Captured;
        Expect.Equal(310L * PerFrame, audio.CapturedFrames, "captured length = frames × 800");

        // onsets: each within one frame of when it was asked for (here: exactly), in order, silent just before
        var report = new List<string>();
        long prev = -1;
        foreach (var (o, expect) in scene.OrderBy(s => s.expect))
        {
            long on = Onset(cap, Math.Max(0, expect - 400), expect + 2 * PerFrame);
            Expect.That(on >= expect && on - expect <= PerFrame, $"{o.Name}: onset at sample {on}, asked for {expect}");
            Expect.That(on > prev, $"{o.Name} starts after the sound before it");
            Expect.That(expect == 0 || Peak(cap, expect - 400, expect) == 0, $"{o.Name}: silence before its onset");
            prev = on;
            report.Add($"{o.Name}@{on}");
        }

        // which sound is which: pitch from zero crossings (440, 660, 880 after resampling to 48 kHz)
        float hzA = Hz(cap, 4 * PerFrame, 4 * PerFrame + 2000), hzB = Hz(cap, 9 * PerFrame, 9 * PerFrame + 2000);
        float hzC = Hz(cap, 12800, 12800 + 2000), hzP = Hz(cap, 20 * PerFrame, 20 * PerFrame + 1000);
        Expect.That(MathF.Abs(hzA - 440) < 25, $"A sounds at {hzA:F0} Hz, not 440");
        Expect.That(MathF.Abs(hzB - 660) < 25, $"B sounds at {hzB:F0} Hz, not 660");
        Expect.That(MathF.Abs(hzC - 880) < 25, $"C sounds at {hzC:F0} Hz, not 880");
        Expect.That(MathF.Abs(hzP - 880) < 50, $"A at pitch 2 sounds at {hzP:F0} Hz, not 880");
        // lengths: 0.05 s clips (2400 samples), halved at pitch 2
        long lenA = LastSound(cap, 4 * PerFrame, 9 * PerFrame) - 4 * PerFrame, lenP = LastSound(cap, 20 * PerFrame, 24 * PerFrame) - 20 * PerFrame;
        Expect.That(Math.Abs(lenA - 2400) < 30, $"A lasts {lenA} samples, not 2400");
        Expect.That(Math.Abs(lenP - 1200) < 30, $"A at pitch 2 lasts {lenP} samples, not 1200");
        // volume
        float full = Peak(cap, 12800, 12800 + 2400), quiet = Peak(cap, 24 * PerFrame, 24 * PerFrame + 2400);
        Expect.That(MathF.Abs(full - Amp) < 0.01f, $"C peaks at {full:F3}, not {Amp}");
        Expect.That(MathF.Abs(quiet - Amp * 0.25f) < 0.01f, $"Quiet (volume 0.25) peaks at {quiet:F3}");
        // loop: sound throughout frames 30–39 (four times its clip's length), silent from the Stop in frame 40
        Expect.That(Peak(cap, 29 * PerFrame + 7000, 29 * PerFrame + 7800) > 0.4f, "the loop sounds past its clip's end");
        long loopEnd = LastSound(cap, 29 * PerFrame, 44 * PerFrame);
        Expect.That(loopEnd >= 38 * PerFrame && loopEnd < 39 * PerFrame + PerFrame, $"the stopped loop ends at {loopEnd}, within the frame of its Stop (31200)");
        // 3D: distance 2 → 1/2, distance 30 → 1/30 (min 1)
        float near = Peak(cap, 44 * PerFrame, 44 * PerFrame + 2400), far = Peak(cap, 49 * PerFrame, 49 * PerFrame + 2400);
        Expect.That(MathF.Abs(near - Amp / 2) < 0.01f, $"near source (2 m) peaks at {near:F3}, not {Amp / 2}");
        Expect.That(far < near / 10 && far > 0, $"far source (30 m) peaks at {far:F4}: quieter than near ({near:F3})");
        // the disabled looping source: sounding until frame 300, silent after
        Expect.That(Peak(cap, 298 * PerFrame, 299 * PerFrame) > 0.4f, "Hum loops until disabled");
        // it fades out over 4 ms (192 samples) from the frame it was disabled in, then is silent: no click
        Expect.Equal(0f, Peak(cap, 299 * PerFrame + Fade, 310 * PerFrame), "a disabled source is silent 4 ms into the frame it was disabled in");
        Expect.That(Peak(cap, 299 * PerFrame + Fade - 20, 299 * PerFrame + Fade) < 0.06f && MaxStep(cap, 298 * PerFrame, 300 * PerFrame) < 0.1f,
            $"and fades out rather than stopping dead (largest step {MaxStep(cap, 298 * PerFrame, 300 * PerFrame):F3})");
        Expect.That(!Src("Hum").isPlaying, "a disabled source isn't playing");

        // unloading frees every voice
        Expect.That(audio.VoicesInUse > 0, "voices held by the scene's sources");
        r.Unload(live);
        Expect.Equal(0, audio.VoicesInUse, "voices after unload");

        audio.WriteWav(Path.Combine(dir, "capture.wav"));
        Note.Add(string.Join(" ", report));
        Note.Add($"near {near:F2} far {far:F3}; 0 bytes over 200 frames; {audio.CapturedFrames} samples = 310 × 800");
    }

    /// <summary>A sound that stops, pauses, restarts or resumes mid-clip doesn't click: a 4 ms fade out (or in).</summary>
    [Check("audio-fades", Order = 71)]
    static void Fades()
    {
        string dir = Paths.Scratch("audio-fades");
        // a sine (silent on its first sample, so starting it doesn't click by itself), 44 whole cycles: it loops smoothly
        var sine = new float[2400];
        for (int i = 0; i < sine.Length; i++) sine[i] = Amp * MathF.Sin(2 * MathF.PI * 880 * i / 48000f);
        AudioClip.FromSamples("c", sine, 1, 48000).WriteWav(Path.Combine(dir, "c.wav"), 16);
        var r = new Runtime { Deterministic = true };
        var audio = AudioModule.Register(r, dir, offline: true);
        r.Types.Register<AudioCue>();
        var data = new SceneData { Name = "fades" };
        var o = Sound("Hum", "c.wav", 2, loop: true, stopAt: 20);
        var cue = o.GetComponent("AudioCue");
        cue.Set("pauseAt", Value.Of(9));   // two thirds through a cycle: a cut would step by about 0.4
        cue.Set("resumeAt", Value.Of(12));
        cue.Set("oneShotAt", Value.Of(15));   // a one-shot over the loop, then the loop's own Play again (a restart)
        cue.Set("oneShot", Value.Of("c.wav"));
        data.Insert(o, -1);
        var live = r.Load(data, "fades");
        var src = live.Find("Hum").GetComponent<AudioSource>();
        for (int f = 1; f <= 30; f++)
        {
            if (f == 17) src.Play();
            r.Tick(1 / 60.0);
        }
        var cap = audio.Captured;
        // the tone's own steepest step is 0.5 × 2π × 880 / 48000 = 0.058 (0.15 with the one-shot and a restart's tail
        // over it); cutting it would step by its value at that moment (0.43 at the pause, here)
        float worst = MaxStep(cap, PerFrame, 30 * PerFrame);
        float atPause = MaxStep(cap, 8 * PerFrame - 10, 8 * PerFrame + Fade + 10), atStop = MaxStep(cap, 19 * PerFrame - 10, 19 * PerFrame + Fade + 10);
        Expect.That(worst < 0.15f && atPause < 0.07f && atStop < 0.07f, $"no clicks: the largest step is {worst:F3}; {atPause:F3} at the pause, {atStop:F3} at the stop");
        Expect.That(Peak(cap, 8 * PerFrame, 8 * PerFrame + 100) > 0.2f && Peak(cap, 8 * PerFrame + Fade, 11 * PerFrame) == 0, "paused: a fade, then silence");
        Expect.That(Peak(cap, 11 * PerFrame, 11 * PerFrame + 20) < 0.06f && Peak(cap, 11 * PerFrame + Fade, 11 * PerFrame + Fade + 200) > 0.4f, "resumed: up from silence over 4 ms");
        Expect.That(Peak(cap, 19 * PerFrame + Fade, 30 * PerFrame) == 0, "stopped: silent 4 ms on");
        Note.Add($"pause, resume, a one-shot, restart and stop of a looping tone: largest step {worst:F3}, {atPause:F3} at the pause (cut, it would be 0.40)");
    }

    [Check("audio-oneshot", Order = 71)]
    static void OneShot()
    {
        string dir = Paths.Scratch("audio-oneshot");
        AudioClip.FromSamples("c", Cos(880, 0.05f, 48000, 1), 1, 48000).WriteWav(Path.Combine(dir, "c.wav"), 16);
        var r = new Runtime { Deterministic = true };
        var audio = AudioModule.Register(r, dir, offline: true);
        r.Types.Register<AudioCue>();
        var data = new SceneData { Name = "oneshot" };
        var o = Sound("Shot", "c.wav", -1);
        o.GetComponent("AudioCue").Set("oneShotAt", Value.Of(3));
        o.GetComponent("AudioCue").Set("oneShot", Value.Of("c.wav"));
        data.Insert(o, -1);
        var live = r.Load(data, "oneshot");
        for (int f = 1; f <= 10; f++) r.Tick(1 / 60.0);
        var cap = audio.Captured;
        long on = Onset(cap, 0, 10 * PerFrame);
        Expect.Equal(2L * PerFrame, on, "one-shot onset");
        Expect.That(MathF.Abs(Peak(cap, on, on + 2400) - Amp * 0.5f) < 0.01f, "one-shot at volumeScale 0.5");
        Expect.Equal(0, audio.VoicesInUse, "the one-shot's voice is freed when it ends");
        Expect.Equal(0L, audio.CapturedFrames - 10 * PerFrame, "lockstep length");

        // a paused runtime renders nothing; `step` renders its frames
        r.Paused = true;
        for (int i = 0; i < 5; i++) r.Tick(1 / 60.0);
        Expect.Equal(10L * PerFrame, audio.CapturedFrames, "nothing rendered while paused");
        r.Step(2);
        Expect.Equal(12L * PerFrame, audio.CapturedFrames, "step renders its frames");

        // PlayScheduled on the mixer's clock: sample-exact
        r.Paused = false;
        var src = live.Find("Shot").GetComponent<AudioSource>();
        Expect.Equal(12.0 * PerFrame / Rate, audio.dspTime, "dspTime is the samples rendered");
        src.PlayScheduled(audio.dspTime + 0.05);
        Expect.That(src.isPlaying, "a scheduled source counts as playing");
        for (int i = 0; i < 6; i++) r.Tick(1 / 60.0);
        Expect.Equal(12L * PerFrame + 2400, Onset(audio.Captured, 12 * PerFrame, 18 * PerFrame), "scheduled onset");
        r.Unload(live);
        Expect.Equal(0, audio.VoicesInUse, "voices after unload");
        Note.Add("PlayOneShot, pause and step, PlayScheduled");
    }

    [Check("audio-wav", Order = 72)]
    static void WavRoundTrip()
    {
        string dir = Paths.Scratch("audio-wav");
        var tone = AudioClip.Tone(440, 0.1f, 44100);
        var stereo = AudioClip.FromSamples("s", Cos(330, 0.1f, 22050, 2), 2, 22050);
        foreach (var (clip, bits) in new[] { (tone, 16), (tone, 32), (stereo, 16), (stereo, 32) })
        {
            string p = Path.Combine(dir, $"{clip.name}-{bits}.wav");
            clip.WriteWav(p, bits);
            var back = AudioClip.ReadWav(p);
            Expect.Equal(clip.samples, back.samples, $"{p}: frames");
            Expect.Equal(clip.channels, back.channels, $"{p}: channels");
            Expect.Equal(clip.frequency, back.frequency, $"{p}: rate");
            float worst = 0;
            for (int i = 0; i < clip.data.Length; i++) worst = MathF.Max(worst, MathF.Abs(clip.data[i] - back.data[i]));
            Expect.That(worst <= (bits == 32 ? 0 : 2f / 32768), $"{p}: samples differ by {worst}");
        }
        string bad = Path.Combine(dir, "bad.wav");
        File.WriteAllText(bad, "not a wav");
        Expect.Throws<FormatException>(() => AudioClip.ReadWav(bad), "a text file", "not a WAV");

        // a capture writes out at its own length; a missing clip warns and stays silent
        var r = new Runtime { Deterministic = true };
        var audio = AudioModule.Register(r, dir, offline: true);
        audio.AddClip("tone", tone);
        var data = new SceneData { Name = "wav" };
        data.Insert(Sound("T", "tone", -1, awake: true), -1);
        data.Insert(Sound("Missing", "nope.wav", -1, awake: true), -1);
        r.Types.Register<AudioCue>();
        var live = r.Load(data, "wav");
        r.Step(30);
        string cap = Path.Combine(dir, "capture.wav");
        audio.WriteWav(cap, 16);
        var c = AudioClip.ReadWav(cap);
        Expect.Equal(audio.CapturedFrames, (long)c.samples, "capture WAV frames");
        Expect.Equal(2, c.channels, "capture is stereo");
        Expect.Equal(1, audio.ClipsLoaded, "the missing clip isn't cached as a clip");

        // a sound file saved in another program: the cached clip is let go and the source loads the file again
        var missing = live.Find("Missing").GetComponent<AudioSource>();
        Expect.That(missing.Clip == null, "no clip before its file exists");
        tone.WriteWav(Path.Combine(dir, "nope.wav"));
        r.ChangedOnDisk("nope.wav");
        Expect.Equal(tone.samples, missing.Clip?.samples ?? 0, "the source picks up the file that appeared");
        AudioClip.Tone(220, 0.2f, 44100).WriteWav(Path.Combine(dir, "nope.wav"));
        Expect.Equal(tone.samples, missing.Clip.samples, "nothing changes until the file is reported changed");
        r.ChangedOnDisk("nope.wav");
        Expect.Equal(8820, missing.Clip.samples, "the source plays the file as it is now");
        r.Step(5);
        Note.Add($"16-bit and float, mono and stereo; capture {c.samples} frames; a changed file heard at once");
    }

    [Check("audio-live", Order = 73)]
    static void LiveOutput()
    {
        // no driver at all: a warning, then silent rendering on the main thread (clocks and isPlaying still move)
        int warnings = Log.Warnings;
        var r = new Runtime();
        var audio = AudioModule.Register(r, Paths.Scratch("audio-live"), offline: false, driver: "no-such-driver");
        Expect.That(!audio.Live, "no device with a driver that doesn't exist");
        Expect.That(Log.Warnings > warnings, "running silent is warned about");
        audio.AddClip("tone", AudioClip.Tone(440, 0.05f));
        r.Types.Register<AudioCue>();
        var data = new SceneData { Name = "live" };
        data.Insert(Sound("T", "tone", -1, awake: true), -1);
        var s = r.Load(data, "live");
        var src = s.Find("T").GetComponent<AudioSource>();
        for (int i = 0; i < 10; i++) r.Tick(1 / 60.0);
        Expect.That(!src.isPlaying && audio.SamplesRendered >= 7000, $"silent mode still plays clips through ({audio.SamplesRendered} samples)");
        audio.Dispose();

        // SDL's dummy driver: a real stream whose callback pulls the mixer on SDL's thread
        var r2 = new Runtime();
        var a2 = AudioModule.Register(r2, Paths.Scratch("audio-live"), offline: false, driver: "dummy");
        if (!a2.Live) { a2.Dispose(); throw new SkipCheck("SDL's dummy audio driver isn't available"); }
        try
        {
            a2.AddClip("tone", AudioClip.Tone(440, 1f));
            r2.Types.Register<AudioCue>();
            var d2 = new SceneData { Name = "live2" };
            d2.Insert(Sound("T", "tone", -1, awake: true, loop: true), -1);
            r2.Load(d2, "live2");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 400) { r2.Tick(1 / 60.0); Thread.Sleep(16); }
            Expect.That(a2.SamplesRendered > 4800, $"the SDL callback pulled {a2.SamplesRendered} samples in 0.4 s");
            Note.Add($"{a2.Driver}: {a2.SamplesRendered} samples pulled in 0.4 s; no driver → silent with a warning");
        }
        finally { a2.Dispose(); }
    }
}
