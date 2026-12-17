using System;
using System.Threading;

namespace Kettle.Audio
{
    /// <summary>The software mixer. One block (<see cref="BlockFrames"/> frames of interleaved stereo float) at a time:
    /// latch the control blocks under a short lock, render every voice, run filters, mix, apply the master volume.
    /// The render path allocates nothing. Blocks are pulled by the SDL feeder thread, or by the main thread when headless.</summary>
    public sealed class AudioMixer
    {
        public const int MaxVoices = 512;
        public int BlockFrames { get; private set; } = 1024;
        public int SampleRate { get; private set; } = 48000;
        public const int Channels = 2;

        readonly object sync = new object();
        readonly Voice[] voices = new Voice[MaxVoices];
        readonly VoiceControl[] committed = new VoiceControl[MaxVoices];
        readonly VoiceControl[] working = new VoiceControl[MaxVoices];
        int voiceCount;                       // highest allocated index + 1 (main thread writes, under sync)
        int committedCount;

        // listener (committed under sync, latched per block)
        public struct ListenerState { public float X, Y, Z, RX, RY, RZ, FX, FY, FZ, Volume; public FilterRead[] Filters; }
        ListenerState listenerMain = new ListenerState { RX = 1, FZ = 1, Volume = 1 };
        ListenerState listenerCommitted, listenerWorking;
        float lastMasterVolume = 1;

        float[] mix, scratch;
        long samplesMixed;                    // completed frames; read by main for dspTime
        long lastBlockStart;
        public bool Headless { get; set; }
        public Action<float[], int> BlockRendered;   // (interleaved stereo, frames) after each block, on the rendering thread
        public int FilterFaults;

        public AudioMixer()
        {
            for (int i = 0; i < MaxVoices; i++) { voices[i] = new Voice { Index = i }; voices[i].C = VoiceControl.Default; }
            Configure(48000, 1024);
        }

        public void Configure(int sampleRate, int blockFrames)
        {
            lock (sync)
            {
                SampleRate = Math.Max(8000, sampleRate); BlockFrames = Math.Max(64, blockFrames);
                mix = new float[BlockFrames * Channels];
                scratch = new float[BlockFrames * Channels];
            }
        }

        public double DspTime => Volatile.Read(ref samplesMixed) / (double)SampleRate;
        public long SamplesMixed => Volatile.Read(ref samplesMixed);
        public float[] LastBlock => mix;

        // ================= main thread =================

        public Voice Allocate()
        {
            for (int i = 0; i < MaxVoices; i++)
            {
                var v = voices[i];
                if (v.InUse) continue;
                v.InUse = true;
                int serial = v.C.PlaySerial;
                v.C = VoiceControl.Default;
                v.C.PlaySerial = serial + 1;      // any state the audio thread kept for this slot is stale
                v.C.WantPlaying = false;
                if (i >= voiceCount) voiceCount = i + 1;
                return v;
            }
            return null;
        }

        public void Free(Voice v)
        {
            if (v == null || !v.InUse) return;
            v.InUse = false; v.C.Active = false; v.C.WantPlaying = false; v.C.Clip = null; v.C.Filters = null;
        }

        public ref ListenerState Listener => ref listenerMain;

        /// <summary>Publishes the main-thread control blocks and listener to the audio thread.</summary>
        public void Commit()
        {
            lock (sync)
            {
                int n = voiceCount;
                for (int i = 0; i < n; i++) committed[i] = voices[i].InUse ? voices[i].C : default;
                for (int i = n; i < committedCount; i++) committed[i] = default;
                committedCount = Math.Max(n, 0);
                listenerCommitted = listenerMain;
            }
        }

        // ================= audio thread (or main thread when headless) =================

        /// <summary>Renders the next block into <see cref="LastBlock"/>.</summary>
        public float[] RenderBlock()
        {
            int B = BlockFrames, rate = SampleRate;
            long blockStart = samplesMixed;
            int count;
            lock (sync)
            {
                count = committedCount;
                for (int i = 0; i < count; i++) working[i] = committed[i];
                listenerWorking = listenerCommitted;
            }
            var mx = mix;
            Array.Clear(mx, 0, B * 2);
            ref var L = ref listenerWorking;

            for (int i = 0; i < count; i++)
            {
                ref var c = ref working[i];
                var v = voices[i];
                if (!c.Active) { v.Playing = false; continue; }
                if (c.PlaySerial != v.AppliedPlay)
                {
                    v.AppliedPlay = c.PlaySerial; v.AppliedSeek = c.SeekSerial;
                    v.Playing = c.WantPlaying; v.Pos = c.SeekFrames; v.Fresh = true;
                    v.StartSample = c.StartDsp > 0 ? (long)Math.Round(c.StartDsp * rate) : -1;
                    v.z1L = v.z2L = v.z1R = v.z2R = 0;
                }
                else if (c.SeekSerial != v.AppliedSeek) { v.AppliedSeek = c.SeekSerial; v.Pos = c.SeekFrames; }
                if (!c.WantPlaying) v.Playing = false;
                if (!v.Playing || c.Paused) continue;

                int offset = 0;
                if (v.StartSample >= 0)
                {
                    if (v.StartSample >= blockStart + B) continue;           // not yet
                    offset = v.StartSample > blockStart ? (int)(v.StartSample - blockStart) : 0;
                    v.StartSample = -1;
                }

                var vb = scratch;
                Array.Clear(vb, 0, B * 2);
                bool ended = false;
                if (c.Clip != null && c.Clip.Frames > 0) ended = RenderClip(v, ref c, vb, offset, B, rate);

                var fl = c.Filters;
                if (fl != null && !v.filterFaulted)
                {
                    for (int k = 0; k < fl.Length; k++)
                    {
                        try { fl[k](vb, 2); }
                        catch (Exception e) { v.filterFaulted = true; FilterFaults++; Kettle.Log.Exception(e, "OnAudioFilterRead"); break; }
                    }
                }
                if (c.LowPass) LowPass(v, ref c, vb, B, rate);
                Spatialise(v, ref c, ref L, vb, mx, B);
                v.SetPos(v.Pos);
                if (ended) { v.Playing = false; v.SetFinished(c.PlaySerial); }
            }

            var lf = L.Filters;
            if (lf != null)
                for (int k = 0; k < lf.Length; k++)
                {
                    try { lf[k](mx, 2); } catch (Exception e) { FilterFaults++; Kettle.Log.Exception(e, "listener OnAudioFilterRead"); L.Filters = null; break; }
                }

            float g0 = lastMasterVolume, g1 = L.Volume, dg = (g1 - g0) / B;
            for (int f = 0, j = 0; f < B; f++, j += 2) { g0 += dg; mx[j] *= g0; mx[j + 1] *= g0; }
            lastMasterVolume = g1;

            Volatile.Write(ref samplesMixed, blockStart + B);
            BlockRendered?.Invoke(mx, B);
            return mx;
        }

        static bool RenderClip(Voice v, ref VoiceControl c, float[] vb, int offset, int B, int rate)
        {
            var clip = c.Clip;
            var data = clip.Data; int frames = clip.Frames, ch = clip.Channels;
            double step = clip.Frequency / (double)rate * Math.Max(0f, c.Pitch);
            double pos = v.Pos; bool loop = c.Loop;
            for (int f = offset, j = offset * 2; f < B; f++, j += 2)
            {
                if (pos >= frames)
                {
                    if (!loop) { v.Pos = frames; return true; }
                    pos -= frames * Math.Floor(pos / frames);
                }
                int i0 = (int)pos; float fr = (float)(pos - i0);
                int i1 = i0 + 1; if (i1 >= frames) i1 = loop ? 0 : i0;
                float l, r;
                if (ch == 1) { float a = data[i0], b = data[i1]; l = r = a + (b - a) * fr; }
                else
                {
                    int p0 = i0 * ch, p1 = i1 * ch;
                    l = data[p0] + (data[p1] - data[p0]) * fr;
                    r = data[p0 + 1] + (data[p1 + 1] - data[p0 + 1]) * fr;
                }
                vb[j] = l; vb[j + 1] = r;
                pos += step;
            }
            v.Pos = pos;
            return false;
        }

        // RBJ biquad low-pass
        static void LowPass(Voice v, ref VoiceControl c, float[] vb, int B, int rate)
        {
            float cut = Math.Clamp(c.Cutoff, 10f, rate * 0.49f), q = Math.Max(0.05f, c.Q);
            if (cut != v.lastCut || q != v.lastQ)
            {
                v.lastCut = cut; v.lastQ = q;
                double w0 = 2 * Math.PI * cut / rate, cs = Math.Cos(w0), al = Math.Sin(w0) / (2 * q), a0 = 1 + al;
                v.b0 = (float)((1 - cs) / 2 / a0); v.b1 = (float)((1 - cs) / a0); v.b2 = v.b0;
                v.a1 = (float)(-2 * cs / a0); v.a2 = (float)((1 - al) / a0);
            }
            float b0 = v.b0, b1 = v.b1, b2 = v.b2, a1 = v.a1, a2 = v.a2, z1L = v.z1L, z2L = v.z2L, z1R = v.z1R, z2R = v.z2R;
            for (int j = 0, end = B * 2; j < end; j += 2)
            {
                float x = vb[j], y = b0 * x + z1L; z1L = b1 * x - a1 * y + z2L; z2L = b2 * x - a2 * y; vb[j] = y;
                x = vb[j + 1]; y = b0 * x + z1R; z1R = b1 * x - a1 * y + z2R; z2R = b2 * x - a2 * y; vb[j + 1] = y;
            }
            v.z1L = Flush(z1L); v.z2L = Flush(z2L); v.z1R = Flush(z1R); v.z2R = Flush(z2R);
        }
        static float Flush(float x) => Math.Abs(x) < 1e-20f ? 0 : x;

        /// <summary>Distance attenuation + equal-power pan from the listener, as a 2x2 matrix ramped across the block.</summary>
        static void Spatialise(Voice v, ref VoiceControl c, ref ListenerState L, float[] vb, float[] mx, int B)
        {
            float vol = c.Mute ? 0 : c.Volume;
            float s = c.SpatialBlend < 0 ? 0 : c.SpatialBlend > 1 ? 1 : c.SpatialBlend;
            float g3L = 0, g3R = 0;
            if (s > 0)
            {
                float dx = c.X - L.X, dy = c.Y - L.Y, dz = c.Z - L.Z;
                float d = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
                float min = Math.Max(0.0001f, c.MinDistance), max = Math.Max(min, c.MaxDistance);
                float att;
                if (c.Rolloff == RolloffMode.Linear) att = 1 - (Math.Clamp(d, min, max) - min) / Math.Max(1e-6f, max - min);
                else att = min / Math.Clamp(d, min, max);
                float pan = d > 1e-4f ? Math.Clamp((dx * L.RX + dy * L.RY + dz * L.RZ) / d, -1f, 1f) : 0f;
                float ang = (pan + 1f) * (MathF.PI / 4f);
                g3L = MathF.Cos(ang) * 1.41421356f * att * s * 0.5f;
                g3R = MathF.Sin(ang) * 1.41421356f * att * s * 0.5f;
            }
            float d2 = (1 - s) * vol;
            // outL = vL*(d2 + g3L*vol) + vR*(g3L*vol); outR = vL*(g3R*vol) + vR*(d2 + g3R*vol)
            float tLL = d2 + g3L * vol, tLR = g3L * vol, tRL = g3R * vol, tRR = d2 + g3R * vol;
            if (c.PanStereo != 0 && s < 1)
            {
                float p = Math.Clamp(c.PanStereo, -1f, 1f);
                float lm = p > 0 ? 1 - p : 1, rm = p < 0 ? 1 + p : 1;
                tLL *= lm; tLR *= lm; tRL *= rm; tRR *= rm;
            }
            float aLL, aLR, aRL, aRR;
            if (v.Fresh) { aLL = tLL; aLR = tLR; aRL = tRL; aRR = tRR; v.Fresh = false; }
            else { aLL = v.gLL; aLR = v.gLR; aRL = v.gRL; aRR = v.gRR; }
            float inv = 1f / B, dLL = (tLL - aLL) * inv, dLR = (tLR - aLR) * inv, dRL = (tRL - aRL) * inv, dRR = (tRR - aRR) * inv;
            for (int j = 0, end = B * 2; j < end; j += 2)
            {
                float l = vb[j], r = vb[j + 1];
                mx[j] += l * aLL + r * aLR;
                mx[j + 1] += l * aRL + r * aRR;
                aLL += dLL; aLR += dLR; aRL += dRL; aRR += dRR;
            }
            v.gLL = tLL; v.gLR = tLR; v.gRL = tRL; v.gRR = tRR;
        }

        // ================= headless pull =================

        double owedFrames;
        /// <summary>Headless: render as many whole blocks as <paramref name="seconds"/> of real/fixed time owes.</summary>
        public int Pump(double seconds)
        {
            owedFrames += seconds * SampleRate;
            int n = 0;
            while (owedFrames >= BlockFrames) { RenderBlock(); owedFrames -= BlockFrames; n++; }
            return n;
        }
    }
}
