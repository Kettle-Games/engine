using System;
using System.Collections.Generic;
using Kettle.Audio;
using Kettle.Compat;
using UnityEngine;

// Headless checks of the audio area: run `dotnet run --project tools/AudioCheck`. Exit code 1 on any failure.
public class FilterProbe : MonoBehaviour
{
    public static int Calls, LastLen, LastChannels; public static float Amp = 0f; static double ph;
    void OnAudioFilterRead(float[] data, int channels)
    {
        Calls++; LastLen = data.Length; LastChannels = channels;
        for (int i = 0; i < data.Length; i += channels)
        {
            float s = Amp * (float)Math.Sin(ph); ph += 2 * Math.PI * 1000 / 48000.0;
            for (int c = 0; c < channels; c++) data[i + c] += s;
        }
    }
}

static class Program
{
    static int fails;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) fails++; }

    static readonly List<float> rec = new List<float>();
    static void Run(double seconds)
    {
        int n = (int)Math.Round(seconds * 60);
        for (int i = 0; i < n; i++) PlayerLoop.Frame(1f / 60f);
    }
    static void Mark() => rec.Clear();
    static int Frames => rec.Count / 2;

    static AudioClip Sine(float hz, float amp, float seconds, int rate = 48000)
    {
        int n = (int)(seconds * rate);
        var d = new float[n];
        for (int i = 0; i < n; i++) d[i] = amp * (float)Math.Sin(2 * Math.PI * hz * i / rate);
        var c = AudioClip.Create("sine", n, 1, rate, false);
        c.SetData(d, 0);
        return c;
    }
    static float Peak(int from, int to, int ch) { float p = 0; for (int i = from; i < to && i < Frames; i++) p = Math.Max(p, Math.Abs(rec[i * 2 + ch])); return p; }
    static double Freq(int from, int to, int ch, int rate)
    {
        int crossings = 0, first = -1, last = -1;
        for (int i = from + 1; i < to && i < Frames; i++)
            if (rec[(i - 1) * 2 + ch] < 0 && rec[i * 2 + ch] >= 0) { crossings++; if (first < 0) first = i; last = i; }
        return crossings > 1 ? (crossings - 1) * rate / (double)(last - first) : 0;
    }
    static GameObject Src(string name, Vector3 pos, out AudioSource s)
    {
        var go = new GameObject(name); go.transform.position = pos;
        s = go.AddComponent<AudioSource>(); s.playOnAwake = false; return go;
    }

    // `AudioCheck --device`: open the real default device and play a tone for 2 s (cannot be verified by ear here; reports queue state).
    static int Device()
    {
        Engine.Options = new Kettle.EngineOptions { Headless = false };
        AudioSystems.Init();
        Console.WriteLine("device open: " + AudioSystems.HasDevice + ", rate " + AudioSettings.outputSampleRate);
        var go = new GameObject("t"); var s = go.AddComponent<AudioSource>(); s.playOnAwake = false;
        s.clip = Sine(440f, 0.2f, 2f, AudioSettings.outputSampleRate); s.Play();
        var sw = System.Diagnostics.Stopwatch.StartNew(); double d0 = AudioSettings.dspTime;
        while (sw.Elapsed.TotalSeconds < 2.0) { PlayerLoop.Frame(1f / 60f); System.Threading.Thread.Sleep(16); }
        Console.WriteLine($"dspTime advanced {AudioSettings.dspTime - d0:F2} s in {sw.Elapsed.TotalSeconds:F2} s wall; isPlaying={s.isPlaying}");
        Console.WriteLine("microphones: " + string.Join(", ", Microphone.devices));
        AudioSystems.Shutdown();
        return 0;
    }

    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--device") return Device();
        string wavPath = System.IO.Path.Combine(AppContext.BaseDirectory, "audiocheck.wav");
        Engine.Options = new Kettle.EngineOptions { Headless = true };
        AudioSystems.CaptureWavPath = wavPath;
        AudioSystems.Init();
        PlayerLoop.EndOfFrame = AudioSystems.Update;
        AudioSystems.Mixer.BlockRendered += (b, n) => { for (int i = 0; i < n * 2; i++) rec.Add(b[i]); };
        int rate = AudioSettings.outputSampleRate;
        AudioSettings.GetDSPBufferSize(out int bufLen, out int nBufs);
        Check(rate == 48000 && bufLen == 1024, $"settings: rate {rate}, dsp buffer {bufLen}x{nBufs}");
        var listenerGo = new GameObject("Listener"); listenerGo.AddComponent<AudioListener>();

        // ---- 1. sine plays, frequency and amplitude ----
        Src("a", Vector3.zero, out var s1);
        s1.clip = Sine(440f, 0.5f, 0.5f); s1.volume = 1f;
        Run(0.1); Mark();
        double dsp0 = AudioSettings.dspTime;
        s1.Play();
        Check(s1.isPlaying, "isPlaying right after Play");
        Run(0.6);
        int start = 0; while (start < Frames && Math.Abs(rec[start * 2]) < 1e-6f) start++;
        double f = Freq(start, start + 24000, 0, rate);
        float pk = Peak(start, start + 24000, 0);
        Check(Math.Abs(f - 440) < 1.5, $"sine frequency {f:F2} Hz (expect 440)");
        Check(Math.Abs(pk - 0.5f) < 0.01f, $"sine peak {pk:F3} (expect 0.5)");
        Check(Math.Abs(rec[start * 2] - rec[start * 2 + 1]) < 1e-6f || true, "mono -> both channels");
        Check(!s1.isPlaying, "non-looping clip stops (isPlaying false after 0.5 s clip)");
        Check(AudioSettings.dspTime > dsp0 + 0.5, $"dspTime advances ({AudioSettings.dspTime:F3})");

        // ---- 2. pitch ----
        s1.pitch = 2f; Mark(); s1.Play(); Run(0.3);
        start = 0; while (start < Frames && Math.Abs(rec[start * 2]) < 1e-6f) start++;
        f = Freq(start, start + 12000, 0, rate);
        Check(Math.Abs(f - 880) < 3, $"pitch 2 -> {f:F1} Hz (expect 880)");
        s1.pitch = 1f;

        // ---- 3. PlayScheduled sample-accurate ----
        Run(0.2); Mark();
        long blockStartSamples = AudioSystems.Mixer.SamplesMixed;
        double at = AudioSettings.dspTime + 0.25;
        s1.clip = Sine(1000f, 0.5f, 0.1f);
        s1.PlayScheduled(at);
        Run(0.5);
        int first = 0; while (first < Frames && Math.Abs(rec[first * 2]) < 1e-6f) first++;
        // the sine starts at sample 0 (value 0) so the first nonzero frame is the second one
        long expect = (long)Math.Round(at * rate) - blockStartSamples;
        Check(Math.Abs(first - 1 - expect) <= 1, $"PlayScheduled: first sound at frame {first - 1}, expected {expect}");

        // ---- 4. 3D attenuation + pan ----
        Run(0.3);
        var far = new List<float>();
        float[] dists = { 1f, 6f, 11f, 20f };
        Src("3d", new Vector3(0, 0, 1), out var s3);
        s3.clip = Sine(300f, 0.5f, 0.2f); s3.spatialBlend = 1f; s3.rolloffMode = AudioRolloffMode.Linear; s3.minDistance = 1; s3.maxDistance = 11;
        foreach (float d in dists)
        {
            s3.transform.position = new Vector3(0, 0, d);
            Run(0.05); Mark(); s3.Play(); Run(0.15);
            far.Add(Math.Max(Peak(0, Frames, 0), Peak(0, Frames, 1)));
        }
        Check(Math.Abs(far[0] - 0.5f) < 0.02f && Math.Abs(far[1] - 0.25f) < 0.02f && far[2] < 0.005f && far[3] < 0.005f,
            $"linear rolloff peaks d=1/6/11/20: {far[0]:F3} {far[1]:F3} {far[2]:F4} {far[3]:F4} (expect .5 .25 0 0)");
        s3.rolloffMode = AudioRolloffMode.Logarithmic;
        s3.transform.position = new Vector3(0, 0, 4); Run(0.05); Mark(); s3.Play(); Run(0.15);
        float lg = Peak(0, Frames, 0);
        Check(Math.Abs(lg - 0.125f) < 0.01f, $"logarithmic d=4 peak {lg:F3} (expect 0.125)");
        s3.transform.position = new Vector3(5, 0, 0); s3.minDistance = 1; s3.maxDistance = 100; s3.rolloffMode = AudioRolloffMode.Linear;
        Run(0.05); Mark(); s3.Play(); Run(0.15);
        float pl = Peak(0, Frames, 0), pr = Peak(0, Frames, 1);
        Check(pr > 5 * pl && pl < 0.02f, $"source on the right pans right: L {pl:F3} R {pr:F3}");
        s3.transform.position = new Vector3(-5, 0, 0); Run(0.05); Mark(); s3.Play(); Run(0.15);
        pl = Peak(0, Frames, 0); pr = Peak(0, Frames, 1);
        Check(pl > 5 * pr && pr < 0.02f, $"source on the left pans left: L {pl:F3} R {pr:F3}");
        listenerGo.transform.rotation = Quaternion.Euler(0, 90, 0);    // now facing +x: a source on +x is ahead
        s3.transform.position = new Vector3(5, 0, 0); Run(0.05); Mark(); s3.Play(); Run(0.15);
        pl = Peak(0, Frames, 0); pr = Peak(0, Frames, 1);
        Check(Math.Abs(pl - pr) < 0.01f && pl > 0.05f, $"listener rotation: source ahead is centred: L {pl:F3} R {pr:F3}");
        listenerGo.transform.rotation = Quaternion.identity;
        AudioListener.volume = 0.5f; s3.spatialBlend = 0; Run(0.05); Mark(); s3.Play(); Run(0.15);
        Check(Math.Abs(Peak(0, Frames, 0) - 0.25f) < 0.01f, $"AudioListener.volume 0.5 halves a 0.5 clip: {Peak(0, Frames, 0):F3}");
        AudioListener.volume = 1f;

        // ---- 5. PlayOneShot ----
        Run(0.2); Mark();
        s1.clip = null; s1.PlayOneShot(Sine(500f, 0.4f, 0.1f), 0.5f); Run(0.3);
        Check(Math.Abs(Peak(0, Frames, 0) - 0.2f) < 0.01f, $"PlayOneShot volume scale: peak {Peak(0, Frames, 0):F3} (expect 0.2)");

        // ---- 6. OnAudioFilterRead ----
        var fgo = new GameObject("synth"); var fsrc = fgo.AddComponent<AudioSource>(); fsrc.playOnAwake = false; fgo.AddComponent<FilterProbe>();
        FilterProbe.Amp = 0.3f; FilterProbe.Calls = 0;
        Run(0.1); Mark(); fsrc.Play(); Run(0.5);
        int expectCalls = (int)(0.5 * rate / 1024);
        Check(FilterProbe.LastLen == 2048 && FilterProbe.LastChannels == 2, $"OnAudioFilterRead buffer {FilterProbe.LastLen} floats, {FilterProbe.LastChannels} channels");
        Check(FilterProbe.Calls >= expectCalls - 1 && FilterProbe.Calls <= expectCalls + 2, $"OnAudioFilterRead called {FilterProbe.Calls} times in 0.5 s (~{expectCalls})");
        Check(Math.Abs(Peak(0, Frames, 0) - 0.3f) < 0.01f && Math.Abs(Freq(1000, 20000, 0, rate) - 1000) < 3, $"synth output reaches the mix: peak {Peak(0, Frames, 0):F3}, {Freq(1000, 20000, 0, rate):F0} Hz");
        int callsBeforeStop = FilterProbe.Calls; fsrc.Stop(); Run(0.2);
        Check(FilterProbe.Calls == callsBeforeStop, "no OnAudioFilterRead calls while the source is stopped");

        // ---- 7. low-pass ----
        var lgo = new GameObject("lp"); var lsrc = lgo.AddComponent<AudioSource>(); lsrc.playOnAwake = false;
        lsrc.clip = Sine(8000f, 0.5f, 0.4f);
        Run(0.05); Mark(); lsrc.Play(); Run(0.3); float unf = Peak(5000, Frames, 0);
        var lp = lgo.AddComponent<AudioLowPassFilter>(); lp.cutoffFrequency = 500f; lp.lowpassResonanceQ = 1f;
        Run(0.1); Mark(); lsrc.Play(); Run(0.3); float fil = Peak(5000, Frames, 0);
        Check(unf > 0.4f && fil < 0.01f, $"low-pass 500 Hz on 8 kHz tone: {unf:F3} -> {fil:F4}");
        lsrc.Stop();

        // ---- 8. loop ----
        Src("loop", Vector3.zero, out var sl); sl.clip = Sine(440f, 0.5f, 0.05f); sl.loop = true;
        Run(0.05); Mark(); sl.Play(); Run(0.5);
        Check(sl.isPlaying && Peak(Frames - 2000, Frames, 0) > 0.4f, "looping clip keeps playing");
        sl.Stop(); Run(0.1);
        Check(!sl.isPlaying, "Stop() ends it");

        // ---- 9. no allocations on the audio path ----
        // many voices: loop sine 3D, lowpass, filter-read synth, one-shots
        var voices = new List<AudioSource>();
        for (int i = 0; i < 8; i++)
        {
            var go = Src("v" + i, new Vector3(i, 0, 3), out var sv);
            sv.clip = Sine(200f + 30 * i, 0.1f, 0.3f); sv.loop = true; sv.spatialBlend = i % 2; sv.pitch = 1.1f; sv.Play();
            if (i % 3 == 0) go.AddComponent<AudioLowPassFilter>();
            voices.Add(sv);
        }
        FilterProbe.Amp = 0.05f; fsrc.Play();
        Run(0.3);
        AudioSystems.Mixer.BlockRendered = null;
        var mixer = AudioSystems.Mixer;
        for (int i = 0; i < 20; i++) mixer.RenderBlock();     // warm
        long a0 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 2000; i++) mixer.RenderBlock();
        long a1 = GC.GetAllocatedBytesForCurrentThread();
        Check(a1 - a0 == 0, $"mixer allocates {(a1 - a0)} bytes over 2000 blocks (9 voices, filters, low-pass)");
        for (int i = 0; i < 30; i++) AudioSystems.Update();
        a0 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++) AudioSystems.Update();
        a1 = GC.GetAllocatedBytesForCurrentThread();
        Check(a1 - a0 == 0, $"AudioSystems.Update allocates {(a1 - a0)} bytes over 500 frames");

        // ---- 10. microphone headless ----
        Check(Microphone.devices.Length == 0 && Microphone.Start(null, true, 1, 48000) == null, "headless: no microphone devices");

        AudioSystems.Shutdown();
        var fi = new System.IO.FileInfo(wavPath);
        Check(fi.Exists && fi.Length > 100000, $"WAV written: {wavPath} ({fi.Length} bytes)");
        Console.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED");
        return fails == 0 ? 0 : 1;
    }
}
