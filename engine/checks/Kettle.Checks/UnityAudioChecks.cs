using System.Numerics;
using Kettle.Audio;

namespace Kettle.Checks;

/// <summary>A clip-less synth as Bards writes one: reads the output rate in Awake, plays in Start, and fills the
/// mixer's buffer from OnAudioFilterRead on the audio thread.</summary>
public sealed class ToneSynth : Behaviour
{
    public float hz = 1000, amplitude = 0.3f;
    int rate;
    double phase;
    [LiveOnly] public int calls;

    protected override void Awake() => rate = AudioSettings.outputSampleRate;
    protected override void Start() => GetComponent<AudioSource>().Play();

    void OnAudioFilterRead(float[] data, int channels)
    {
        calls++;
        double step = 2 * Math.PI * hz / rate;
        for (int i = 0; i < data.Length; i += channels)
        {
            float v = amplitude * (float)Math.Sin(phase);
            phase += step;
            for (int c = 0; c < channels; c++) data[i + c] = v;
        }
        if (phase > 2 * Math.PI) phase %= 2 * Math.PI;
    }
}

/// <summary>A filter that throws: the mixer switches it off and goes on.</summary>
public sealed class BrokenFilter : Behaviour
{
    void OnAudioFilterRead(float[] data, int channels) => throw new InvalidOperationException("broken on purpose");
}

/// <summary>Milestone 13: the Unity audio Bards uses: OnAudioFilterRead synths, clips made in code, linear
/// rolloff, low-pass filters, mute, the listener's volume, AudioSettings and PlayClipAtPoint.</summary>
static class UnityAudioChecks
{
    const int Rate = 48000, PerFrame = 800;

    static float Peak(ReadOnlySpan<float> cap, long from, long to)
    {
        float p = 0;
        for (long f = from; f < to; f++) p = MathF.Max(p, MathF.Abs(cap[(int)(f * 2)]));
        return p;
    }

    static float Hz(ReadOnlySpan<float> cap, long from, long to)
    {
        int crossings = 0;
        for (long f = from + 1; f < to; f++) if ((cap[(int)((f - 1) * 2)] < 0) != (cap[(int)(f * 2)] < 0)) crossings++;
        return crossings / 2f / ((to - from) / (float)Rate);
    }

    [Check("unity-audio", Order = 49, Errors = ["broken on purpose"])]
    static void Audio()
    {
        string dir = Paths.Scratch("unity-audio");
        var r = new Runtime { Deterministic = true };
        var audio = AudioModule.Register(r, dir, offline: true);
        r.Types.Register<ToneSynth>();
        r.Types.Register<BrokenFilter>();
        var live = r.Load(new SceneData { Name = "audio" }, "audio");
        Expect.Equal(Rate, AudioSettings.outputSampleRate, "AudioSettings.outputSampleRate");
        AudioSettings.GetDSPBufferSize(out int bufferLength, out int buffers);
        Expect.That(bufferLength > 0 && buffers > 0, "GetDSPBufferSize");

        long frame = 0;
        void Run(int frames) { for (int i = 0; i < frames; i++) { r.Tick(1 / 60.0); frame++; } }
        // the last n frames of sound, from the left channel
        float PeakLast(int n) => Peak(audio.Captured, (frame - n) * PerFrame, frame * PerFrame);
        float HzLast(int n) => Hz(audio.Captured, (frame - n) * PerFrame, frame * PerFrame);
        AudioSource Source(string name, Vector3 at = default, AudioClip clip = null, bool loop = true, params Type[] before)
        {
            var e = live.Spawn(name);
            e.transform.position = at;
            foreach (var t in before) e.AddComponent(t);
            var s = e.AddComponent<AudioSource>();
            s.playOnAwake = false;
            s.loop = loop;
            s.clip = clip;
            return s;
        }

        // 1. a synth from OnAudioFilterRead on a source with no clip (SoundFontSynth's way)
        var synthSrc = Source("Synth", before: typeof(ToneSynth));
        Run(10);
        Expect.That(synthSrc.isPlaying, "a clip-less source with a filter plays");
        float synthPeak = PeakLast(8), synthHz = HzLast(8);
        Expect.That(MathF.Abs(synthPeak - 0.3f) < 0.01f, $"the synth peaks at {synthPeak:F3}, not 0.3");
        Expect.That(MathF.Abs(synthHz - 1000) < 20, $"the synth sounds at {synthHz:F0} Hz, not 1000");
        var synth = synthSrc.GetComponent<ToneSynth>();
        Expect.That(synth.calls > 0, "OnAudioFilterRead was called");

        // nothing allocates while it plays
        long before = GC.GetAllocatedBytesForCurrentThread();
        Run(100);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Expect.Equal(0L, bytes, "bytes allocated in 100 frames of a synth");
        double dsp = AudioSettings.dspTime;
        Expect.Equal(frame * PerFrame / (double)Rate, dsp, "AudioSettings.dspTime is the samples rendered");

        // mute silences it; the listener's volume scales everything
        synthSrc.mute = true;
        Run(3);
        Expect.Equal(0f, PeakLast(2), "a muted source is silent");
        synthSrc.mute = false;
        synth.enabled = false;
        Run(3);
        Expect.Equal(0f, PeakLast(2), "a switched-off OnAudioFilterRead isn't called");
        synth.enabled = true;
        AudioListener.volume = 0.5f;
        Run(3);
        float halved = PeakLast(2);
        Expect.That(MathF.Abs(halved - 0.15f) < 0.01f, $"AudioListener.volume 0.5 halves the synth to {halved:F3}");
        AudioListener.volume = 1;
        synthSrc.Stop();
        Run(2);
        Expect.Equal(0f, PeakLast(1), "a stopped synth is silent");

        // 2. a clip made in code: AudioClip.Create, SetData, GetData
        var made = AudioClip.Create("made", Rate / 10, 1, Rate, false);
        var samples = new float[made.samples];
        for (int i = 0; i < samples.Length; i++) samples[i] = 0.5f * MathF.Cos(2 * MathF.PI * 440 * i / Rate);
        Expect.That(made.SetData(samples, 0), "SetData");
        var back = new float[100];
        made.GetData(back, 50);
        Expect.That(back[0] == samples[50] && back[99] == samples[149], "GetData reads what SetData wrote");
        Expect.Equal(0.1f, made.length, "the made clip's length");
        Expect.Equal(AudioDataLoadState.Loaded, made.loadState, "a made clip is loaded");
        var madeSrc = Source("Made", clip: made);
        madeSrc.Play();
        Run(6);
        float madePeak = PeakLast(5), madeHz = HzLast(5);
        Expect.That(MathF.Abs(madePeak - 0.5f) < 0.01f, $"the made clip peaks at {madePeak:F3}, not 0.5");
        Expect.That(MathF.Abs(madeHz - 440) < 20, $"the made clip sounds at {madeHz:F0} Hz, not 440");
        madeSrc.Stop();

        // 3. rolloff: 6 m away, heard between 1 m and 11 m: linear gives half, logarithmic 1/6
        var far = Source("Far", new Vector3(0, 0, 6), made);
        far.spatialBlend = 1;
        far.minDistance = 1;
        far.maxDistance = 11;
        far.rolloffMode = AudioRolloffMode.Linear;
        far.Play();
        Run(6);
        float linear = PeakLast(4);
        Expect.That(MathF.Abs(linear - 0.25f) < 0.01f, $"linear rolloff at the middle: {linear:F3}, not 0.25");
        far.rolloffMode = AudioRolloffMode.Logarithmic;
        Run(4);
        float log = PeakLast(2);
        Expect.That(MathF.Abs(log - 0.5f / 6) < 0.01f, $"logarithmic rolloff at 6 m: {log:F3}, not {0.5f / 6:F3}");
        far.transform.position = new Vector3(0, 0, 20);
        far.rolloffMode = AudioRolloffMode.Linear;
        Run(4);
        Expect.Equal(0f, PeakLast(2), "linear rolloff past maxDistance is silent");
        far.Stop();

        // 4. low-pass: 500 Hz takes off an 8 kHz tone, keeps a 200 Hz one
        var high = Source("High", clip: AudioClip.Tone(8000, 0.5f), before: typeof(AudioLowPassFilter));
        high.GetComponent<AudioLowPassFilter>().cutoffFrequency = 500;
        high.Play();
        Run(6);
        float highPeak = PeakLast(4);
        high.Stop();
        var low = Source("Low", clip: AudioClip.Tone(200, 0.5f), before: typeof(AudioLowPassFilter));
        low.GetComponent<AudioLowPassFilter>().cutoffFrequency = 500;
        low.Play();
        Run(10);
        float lowPeak = PeakLast(6);
        low.Stop();
        Expect.That(highPeak < 0.03f, $"8 kHz through a 500 Hz low-pass peaks at {highPeak:F3}");
        Expect.That(lowPeak > 0.45f, $"200 Hz through a 500 Hz low-pass peaks at {lowPeak:F3}");

        // 5. a filter that throws is switched off; the rest plays on
        var broken = Source("Broken", clip: made, before: typeof(BrokenFilter));
        synthSrc.Play();
        broken.Play();
        Run(4);
        float withBroken = PeakLast(2);
        Expect.That(withBroken > 0.25f, $"sound goes on past a filter that throws ({withBroken:F3})");
        broken.Stop();
        synthSrc.Stop();
        Run(2);

        // 6. PlayClipAtPoint: a one-shot from a new object, removed once it has played
        AudioSource.PlayClipAtPoint(made, new Vector3(0, 0, 2));
        Expect.That(live.Find("One shot audio") != null, "PlayClipAtPoint makes an object");
        Run(5);
        float point = PeakLast(4);
        Expect.That(MathF.Abs(point - 0.25f) < 0.01f, $"PlayClipAtPoint 2 m away peaks at {point:F3}, not 0.25");
        Run(20);
        Expect.That(live.Find("One shot audio") == null, "PlayClipAtPoint's object is removed after its clip");

        r.Unload(live);
        Expect.Equal(0, audio.VoicesInUse, "voices after unload");
        audio.WriteWav(Path.Combine(dir, "capture.wav"));
        Note.Add($"OnAudioFilterRead synth {synthHz:F0} Hz at {synthPeak:F2}, 0 B over 100 frames; mute, a switched-off filter, listener volume; AudioClip.Create/SetData/GetData; " +
            $"linear {linear:F2} vs log {log:F3} at 6 m; low-pass 8 kHz {highPeak:F3}, 200 Hz {lowPeak:F2}; a throwing filter switched off; PlayClipAtPoint");
    }
}
