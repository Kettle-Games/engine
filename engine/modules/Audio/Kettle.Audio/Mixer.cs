using System.Numerics;

namespace Kettle.Audio;

/// <summary>Everything the main thread says about a voice. Copied to the mixer under a short lock once per frame
/// (<see cref="Mixer.Commit"/>) and latched by the mixer once per block, so no field is read half-written.</summary>
internal struct VoiceControl
{
    public bool Active;               // in use; inactive voices are skipped
    public bool WantPlaying, Paused, Loop;
    public AudioClip Clip;
    public float Volume, Pitch, SpatialBlend, MinDistance, MaxDistance;
    public bool Linear;               // linear rolloff (else logarithmic)
    /// <summary>The source's OnAudioFilterRead methods and filter components, in order; with no clip it generates.</summary>
    public Action<float[], int> Filter;
    public Vector3 Position;
    public int PlaySerial;            // bumped by Play: the mixer restarts the voice
    public long StartSample;          // the mixer sample to start at; -1 = the next block

    public static VoiceControl Default => new() { Volume = 1, Pitch = 1, MinDistance = 1, MaxDistance = 50, StartSample = -1 };
}

/// <summary>One playing sound: a source's own voice, or a one-shot on it.</summary>
internal sealed class Voice
{
    public int Index;
    // ---- main thread ----
    public bool InUse, OneShot;
    public AudioSource Owner;
    public float Scale = 1;           // one-shot volume scale
    public VoiceControl C;
    // ---- mixer ----
    public int AppliedPlay;
    public bool Playing, Fresh;
    public double Pos;
    public long StartSample = -1;
    public float gLL, gLR, gRL, gRR;  // last pan/gain matrix (ramped towards the next)
    // what it sounded last block, so a stop, pause or restart can fade it out (a tail) instead of cutting it
    public bool Audible;
    public AudioClip LastClip;
    public double LastStep;
    public bool LastLoop;
    public int FadeIn;                // frames of fade-in left (resumed mid-clip)
    public AudioClip TailClip;
    public double TailPos, TailStep;
    public bool TailLoop;
    public int TailLeft;              // frames of the tail left to render
    public float TailLL, TailLR, TailRL, TailRR;
    public volatile bool FilterFailed;
    public bool FilterReported;
    public string FilterError;
    // ---- mixer -> main ----
    int finishedSerial;
    double posOut;
    public void SetFinished(int serial) => Volatile.Write(ref finishedSerial, serial);
    public void SetPos(double p) => Volatile.Write(ref posOut, p);
    public int FinishedSerial => Volatile.Read(ref finishedSerial);
    public double PositionFrames => Volatile.Read(ref posOut);
    /// <summary>Main thread: started (or scheduled), not paused, not run off the end of its clip.</summary>
    public bool IsPlaying => InUse && C.WantPlaying && !C.Paused && FinishedSerial != C.PlaySerial;
    public bool Finished => !C.WantPlaying || FinishedSerial == C.PlaySerial;
}

/// <summary>The software mixer: stereo float at <see cref="SampleRate"/>, rendered in blocks of up to
/// <see cref="MaxBlock"/> frames by whoever pulls it (the SDL feeder thread live, the main thread offline). Each block
/// latches the committed voice controls, renders every playing voice (linear resampling with pitch), and pans and
/// attenuates it for the listener. Rendering allocates nothing.</summary>
internal sealed class Mixer
{
    public const int MaxVoices = 256;
    public const int MaxBlock = 1024;
    public const int Channels = 2;
    public readonly int SampleRate;
    /// <summary>A sound that stops, pauses or restarts fades out over this many frames (4 ms), and one resumed
    /// mid-clip fades in over as many, so neither clicks.</summary>
    public readonly int FadeFrames;

    readonly object sync = new();
    public readonly Voice[] Voices = new Voice[MaxVoices];
    readonly VoiceControl[] committed = new VoiceControl[MaxVoices];
    readonly VoiceControl[] working = new VoiceControl[MaxVoices];
    int voiceCount, committedCount;

    public struct ListenerState { public Vector3 Position, Right; public float Volume; }
    public ListenerState Listener = new() { Right = Vector3.UnitX, Volume = 1 };
    ListenerState listenerCommitted = new() { Right = Vector3.UnitX, Volume = 1 }, listenerWorking;
    float lastMasterVolume = 1;

    readonly float[] mix = new float[MaxBlock * Channels];
    readonly float[] scratch = new float[MaxBlock * Channels];
    long samplesMixed;

    public Mixer(int sampleRate)
    {
        SampleRate = sampleRate;
        FadeFrames = Math.Max(1, sampleRate / 250);
        for (int i = 0; i < MaxVoices; i++) Voices[i] = new Voice { Index = i, C = VoiceControl.Default };
    }

    /// <summary>Frames rendered so far (the mixer's clock).</summary>
    public long SamplesMixed => Volatile.Read(ref samplesMixed);

    // ================= main thread =================

    public int InUse { get { int n = 0; for (int i = 0; i < voiceCount; i++) if (Voices[i].InUse) n++; return n; } }

    public Voice Allocate()
    {
        for (int i = 0; i < MaxVoices; i++)
        {
            var v = Voices[i];
            if (v.InUse) continue;
            int serial = v.C.PlaySerial;
            v.InUse = true; v.OneShot = false; v.Owner = null; v.Scale = 1;
            v.FilterFailed = false; v.FilterReported = false; v.FilterError = null;
            v.C = VoiceControl.Default;
            v.C.Active = true;
            v.C.PlaySerial = serial + 1;      // whatever the mixer kept for this slot is stale
            if (i >= voiceCount) voiceCount = i + 1;
            return v;
        }
        return null;
    }

    public void Free(Voice v)
    {
        if (v == null || !v.InUse) return;
        v.InUse = false; v.Owner = null; v.OneShot = false;
        v.C.Active = false; v.C.WantPlaying = false; v.C.Clip = null;
    }

    /// <summary>Publishes the voice controls and the listener to the mixer.</summary>
    public void Commit()
    {
        lock (sync)
        {
            int n = voiceCount;
            for (int i = 0; i < n; i++)
            {
                committed[i] = Voices[i].InUse ? Voices[i].C : default;
                Settle(ref committed[i]);
            }
            for (int i = n; i < committedCount; i++) committed[i] = default;
            committedCount = n;
            listenerCommitted = Listener;
            if (!Near(Listener.Position) || !Near(Listener.Right)) { listenerCommitted.Position = default; listenerCommitted.Right = Vector3.UnitX; }
        }
    }

    /// <summary>Numbers the mixer can work with: a source's NaN or infinity (its volume, pitch, or an object that's
    /// nowhere) silences that source; mixed in, it would silence everything from then on. Usable ones pass unchanged.</summary>
    static void Settle(ref VoiceControl c)
    {
        bool fine = MathF.Abs(c.Volume) <= 1e6f && !float.IsNaN(c.Pitch) && !float.IsNaN(c.SpatialBlend) && !float.IsNaN(c.MinDistance) && !float.IsNaN(c.MaxDistance);
        if (!fine || !Near(c.Position)) { c.Volume = 0; c.SpatialBlend = 0; c.Position = default; }
        c.Pitch = float.IsNaN(c.Pitch) ? 0 : MathF.Min(c.Pitch, 1000);   // (faster, a place in the clip has no fraction left)
    }

    static bool Near(Vector3 v) => MathF.Abs(v.X) < 1e9f && MathF.Abs(v.Y) < 1e9f && MathF.Abs(v.Z) < 1e9f;

    // ================= mixer (audio thread live, main thread offline) =================

    /// <summary>Renders the next <paramref name="frames"/> (≤ <see cref="MaxBlock"/>) into the returned interleaved
    /// stereo buffer (valid until the next call).</summary>
    public float[] Render(int frames)
    {
        int B = Math.Clamp(frames, 0, MaxBlock), rate = SampleRate;
        long blockStart = samplesMixed;
        int count;
        lock (sync)
        {
            count = committedCount;
            Array.Copy(committed, working, count);
            listenerWorking = listenerCommitted;
        }
        var mx = mix;
        Array.Clear(mx, 0, B * 2);
        ref var L = ref listenerWorking;

        for (int i = 0; i < count; i++)
        {
            ref var c = ref working[i];
            var v = Voices[i];
            // what it was sounding stops being heard this block: fade that out rather than cut it
            bool goesOn = c.Active && c.PlaySerial == v.AppliedPlay && c.WantPlaying && !c.Paused && c.Clip == v.LastClip;
            if (v.Audible && !goesOn) StartTail(v);
            if (v.TailLeft > 0) RenderTail(v, mx, B);
            bool wasAudible = v.Audible;
            v.Audible = false;
            if (!c.Active) { v.Playing = false; v.LastClip = null; continue; }
            if (c.PlaySerial != v.AppliedPlay)
            {
                v.AppliedPlay = c.PlaySerial;
                v.Playing = c.WantPlaying; v.Pos = 0; v.Fresh = true;
                v.StartSample = c.StartSample;
            }
            if (!c.WantPlaying) v.Playing = false;
            if (!v.Playing || c.Paused) continue;

            int offset = 0;
            if (v.StartSample >= 0)
            {
                if (v.StartSample >= blockStart + B) continue;                 // not yet
                offset = v.StartSample > blockStart ? (int)(v.StartSample - blockStart) : 0;
                v.StartSample = -1;
            }

            var vb = scratch;
            Array.Clear(vb, 0, B * 2);
            bool generator = c.Filter != null && !v.FilterFailed;
            bool clip = c.Clip?.data != null && c.Clip.samples > 0;
            if (clip && !wasAudible && v.Pos > 0) v.FadeIn = FadeFrames;   // resumed mid-clip
            bool ended = !clip ? !generator : RenderClip(v, ref c, vb, offset, B, rate);
            if (v.FadeIn > 0) FadeInto(v, vb, offset, B);
            if (generator) RunFilter(v, c.Filter, vb, B);
            Spatialise(v, ref c, ref L, vb, mx, B);
            v.SetPos(v.Pos);
            if (ended) { v.Playing = false; v.SetFinished(c.PlaySerial); }
            v.Audible = clip && !ended && !generator;   // a generator's sound can't be carried on: it stops as it did
            v.LastClip = c.Clip; v.LastLoop = c.Loop;
            if (clip) v.LastStep = c.Clip.frequency / (double)rate * Math.Max(0f, c.Pitch);
        }

        float g0 = lastMasterVolume, g1 = L.Volume, dg = B > 0 ? (g1 - g0) / B : 0;
        if (g0 != 1 || g1 != 1)
            for (int f = 0, j = 0; f < B; f++, j += 2) { g0 += dg; mx[j] *= g0; mx[j + 1] *= g0; }
        lastMasterVolume = g1;

        Volatile.Write(ref samplesMixed, blockStart + B);
        return mx;
    }

    /// <summary>Keeps where the voice was in its clip, and its last gains, to fade out over the next blocks.</summary>
    void StartTail(Voice v)
    {
        v.TailClip = v.LastClip; v.TailPos = v.Pos; v.TailStep = v.LastStep; v.TailLoop = v.LastLoop;
        v.TailLL = v.gLL; v.TailLR = v.gLR; v.TailRL = v.gRL; v.TailRR = v.gRR;
        v.TailLeft = FadeFrames;
        v.Audible = false;
    }

    /// <summary>The tail: the clip carried on from where it was, its gain falling linearly to nothing.</summary>
    void RenderTail(Voice v, float[] mx, int B)
    {
        var clip = v.TailClip;
        var data = clip?.data;
        if (data == null) { v.TailLeft = 0; return; }
        int frames = clip.samples, ch = clip.channels, n = Math.Min(B, v.TailLeft);
        double pos = v.TailPos;
        float inv = 1f / FadeFrames;
        for (int f = 0, j = 0; f < n; f++, j += 2)
        {
            if (pos >= frames)
            {
                if (!v.TailLoop) { v.TailLeft = 0; break; }
                pos -= frames * Math.Floor(pos / frames);
            }
            int i0 = (int)pos;
            float fr = (float)(pos - i0);
            int i1 = i0 + 1;
            if (i1 >= frames) i1 = v.TailLoop ? 0 : i0;
            float l, r;
            if (ch == 1) { float a = data[i0]; l = r = a + (data[i1] - a) * fr; }
            else
            {
                int p0 = i0 * 2, p1 = i1 * 2;
                l = data[p0] + (data[p1] - data[p0]) * fr;
                r = data[p0 + 1] + (data[p1 + 1] - data[p0 + 1]) * fr;
            }
            float g = (v.TailLeft - f - 1) * inv;
            mx[j] += (l * v.TailLL + r * v.TailLR) * g;
            mx[j + 1] += (l * v.TailRL + r * v.TailRR) * g;
            pos += v.TailStep;
        }
        v.TailPos = pos;
        v.TailLeft = Math.Max(0, v.TailLeft - n);
        if (v.TailLeft == 0) v.TailClip = null;
    }

    /// <summary>Raises the voice's first frames from silence (a clip resumed where it was paused).</summary>
    void FadeInto(Voice v, float[] vb, int offset, int B)
    {
        float inv = 1f / FadeFrames;
        int done = FadeFrames - v.FadeIn;
        for (int f = offset, j = offset * 2; f < B && v.FadeIn > 0; f++, j += 2, done++, v.FadeIn--)
        {
            float g = (done + 1) * inv;
            vb[j] *= g; vb[j + 1] *= g;
        }
    }

    readonly float[][] filterBuffers = new float[MaxBlock + 1][];

    /// <summary>Hands the voice's block to its filters (Unity's OnAudioFilterRead: an array exactly the block's size,
    /// interleaved stereo at the mixer's rate), on this thread. A filter that throws is switched off.</summary>
    void RunFilter(Voice v, Action<float[], int> filter, float[] vb, int B)
    {
        if (B == 0) return;
        var buf = filterBuffers[B] ??= new float[B * Channels];
        Array.Copy(vb, buf, B * Channels);
        try { filter(buf, Channels); }
        catch (Exception e) { v.FilterError = $"{e.GetType().Name}: {e.Message}"; v.FilterFailed = true; return; }
        for (int i = 0; i < buf.Length; i++) vb[i] = MathF.Abs(buf[i]) < 1e6f ? buf[i] : 0;   // (NaN too: it would stay in the mix)
    }

    /// <summary>Reads the clip at its own rate × pitch (linear interpolation). True when it ran off the end.</summary>
    static bool RenderClip(Voice v, ref VoiceControl c, float[] vb, int offset, int B, int rate)
    {
        var clip = c.Clip;
        var data = clip.data;
        int frames = clip.samples, ch = clip.channels;
        double step = clip.frequency / (double)rate * Math.Max(0f, c.Pitch);
        double pos = v.Pos;
        bool loop = c.Loop;
        for (int f = offset, j = offset * 2; f < B; f++, j += 2)
        {
            if (pos >= frames)
            {
                if (!loop) { v.Pos = frames; return true; }
                pos -= frames * Math.Floor(pos / frames);
            }
            int i0 = (int)pos;
            float fr = (float)(pos - i0);
            int i1 = i0 + 1;
            if (i1 >= frames) i1 = loop ? 0 : i0;
            if (ch == 1)
            {
                float a = data[i0];
                vb[j] = vb[j + 1] = a + (data[i1] - a) * fr;
            }
            else
            {
                int p0 = i0 * 2, p1 = i1 * 2;
                vb[j] = data[p0] + (data[p1] - data[p0]) * fr;
                vb[j + 1] = data[p0 + 1] + (data[p1 + 1] - data[p0 + 1]) * fr;
            }
            pos += step;
        }
        v.Pos = pos;
        return false;
    }

    /// <summary>Volume, distance attenuation (Unity's logarithmic rolloff: minDistance / distance, held beyond
    /// maxDistance) and an equal-power pan from the listener's right axis, blended with the 2D path by spatialBlend;
    /// applied as a 2×2 matrix ramped across the block so changes don't click.</summary>
    static void Spatialise(Voice v, ref VoiceControl c, ref ListenerState L, float[] vb, float[] mx, int B)
    {
        float vol = c.Volume;
        float s = Math.Clamp(c.SpatialBlend, 0f, 1f);
        float g3L = 0, g3R = 0;
        if (s > 0)
        {
            var to = c.Position - L.Position;
            float d = to.Length();
            float min = Math.Max(0.0001f, c.MinDistance), max = Math.Max(min, c.MaxDistance);
            float att = c.Linear ? 1 - Math.Clamp((d - min) / Math.Max(1e-4f, max - min), 0, 1) : min / Math.Clamp(d, min, max);
            float pan = d > 1e-4f ? Math.Clamp(Vector3.Dot(to, L.Right) / d, -1f, 1f) : 0f;
            float ang = (pan + 1f) * (MathF.PI / 4f);
            // mono-summed input (both channels feed each side), so the centre gain is 1
            g3L = MathF.Cos(ang) * 0.70710678f * att * s;
            g3R = MathF.Sin(ang) * 0.70710678f * att * s;
        }
        float d2 = (1 - s) * vol;
        float tLL = d2 + g3L * vol, tLR = g3L * vol, tRL = g3R * vol, tRR = d2 + g3R * vol;
        float aLL, aLR, aRL, aRR;
        if (v.Fresh) { aLL = tLL; aLR = tLR; aRL = tRL; aRR = tRR; v.Fresh = false; }
        else { aLL = v.gLL; aLR = v.gLR; aRL = v.gRL; aRR = v.gRR; }
        float inv = B > 0 ? 1f / B : 0, dLL = (tLL - aLL) * inv, dLR = (tLR - aLR) * inv, dRL = (tRL - aRL) * inv, dRR = (tRR - aRR) * inv;
        for (int j = 0, end = B * 2; j < end; j += 2)
        {
            aLL += dLL; aLR += dLR; aRL += dRL; aRR += dRR;
            float l = vb[j], r = vb[j + 1];
            mx[j] += l * aLL + r * aLR;
            mx[j + 1] += l * aRL + r * aRR;
        }
        v.gLL = tLL; v.gLR = tLR; v.gRL = tRL; v.gRR = tRR;
    }
}
