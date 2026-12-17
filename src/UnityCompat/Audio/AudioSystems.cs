using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Kettle;
using Kettle.Audio;
using UnityEngine;

namespace Kettle.Compat
{
    /// <summary>Audio hookup for the host. <c>Init()</c> before scripts run (so AudioSettings.outputSampleRate is real in Awake),
    /// <c>Update()</c> once per frame after LateUpdate (PlayerLoop.EndOfFrame is the natural place; or right after PlayerLoop.Frame),
    /// <c>Shutdown()</c> at exit.
    ///
    /// Threading: scripts/main thread own the voice control blocks; <c>Update()</c> copies listener + sources + one-shots into the mixer
    /// (<see cref="AudioMixer.Commit"/>, one short lock) and the audio thread latches that copy at the start of each 1024-frame block.
    /// Headless (or no device): there is no thread; Update() pulls whole blocks by elapsed frame time so dspTime advances and
    /// OnAudioFilterRead still runs.</summary>
    public static class AudioSystems
    {
        public static readonly AudioMixer Mixer = new AudioMixer();
        static SdlOutput output;
        static WavWriter wav;
        static bool inited;

        /// <summary>Headless output capture: set before Init (or env KETTLE_AUDIO_WAV) to write the mix as a float WAV.</summary>
        public static string CaptureWavPath;
        public static bool HasDevice => output != null;

        struct OneShot { public Voice V; public AudioSource Src; public AudioClip Clip; public float Scale; }
        static readonly OneShot[] oneShots = new OneShot[128];
        static int oneShotCount;

        public static void Init()
        {
            if (inited) return;
            inited = true;
            bool headless = Engine.Options != null && Engine.Options.Headless;
            if (Environment.GetEnvironmentVariable("KETTLE_AUDIO") == "off") headless = true;
            Mixer.Headless = true;
            if (!headless) OpenDevice();
            if (output == null) Mixer.Configure(48000, 1024);
            var path = CaptureWavPath ?? Environment.GetEnvironmentVariable("KETTLE_AUDIO_WAV");
            if (!string.IsNullOrEmpty(path) && output == null)
            {
                wav = new WavWriter(path, Mixer.SampleRate);
                Mixer.BlockRendered = (b, n) => wav.Write(b, n);
            }
            Log.Info(output != null ? $"audio: '{output.DeviceName}' {Mixer.SampleRate} Hz, {Mixer.BlockFrames}-frame blocks" : $"audio: headless mixer {Mixer.SampleRate} Hz");
        }

        static bool OpenDevice()
        {
            var o = new SdlOutput(Mixer);
            if (!o.Open()) { o.Dispose(); Log.Warn("audio: no playback device; mixing headless"); return false; }
            output = o;
            Mixer.Headless = false;
            Mixer.Configure(o.SampleRate, 1024);
            Mixer.Commit();
            o.Start();
            return true;
        }

        internal static bool RestartDevice()
        {
            if (output == null) return true;
            output.Dispose(); output = null;
            return OpenDevice();
        }

        public static void Update()
        {
            if (!inited) Init();
            // listener
            ref var L = ref Mixer.Listener;
            AudioListener active = null;
            if (AudioListener.live.Count > 0) active = AudioListener.live[AudioListener.live.Count - 1];
            if (active != null)
            {
                var t = active.transform; var p = t.position; var r = t.right; var f = t.forward;
                L.X = p.x; L.Y = p.y; L.Z = p.z; L.RX = r.x; L.RY = r.y; L.RZ = r.z; L.FX = f.x; L.FY = f.y; L.FZ = f.z;
                Gather(active.gameObject, ref active.filters);
                L.Filters = active.filters;
            }
            else L.Filters = null;
            L.Volume = AudioListener.pause ? 0f : AudioListener.volume;

            // low-pass filters attach to the source on their GameObject
            var srcs = AudioSource.live;
            for (int i = 0; i < srcs.Count; i++) srcs[i].lowpass = null;
            var lps = AudioLowPassFilter.live;
            for (int i = 0; i < lps.Count; i++)
            {
                var f = lps[i];
                if (f.source == null || f.source.gameObject != f.gameObject) f.source = f.GetComponent<AudioSource>();
                if (f.source != null) f.source.lowpass = f;
            }
            for (int i = 0; i < srcs.Count; i++) srcs[i].Sync();

            UpdateOneShots();
            Mixer.Commit();
            MicrophoneSystem.Update();

            if (output == null)
            {
                float dt = Mathf.Min(Time.unscaledDt, 0.25f);
                Mixer.Pump(dt);
            }
            if (Time.frameCount % 300 == 150) LogState(srcs);
        }

        static void LogState(List<AudioSource> srcs)
        {
            int playing = 0, filtered = 0, muted = 0;
            for (int i = 0; i < srcs.Count; i++)
            {
                var s = srcs[i];
                if (s.isPlaying) playing++;
                if (s.filters != null && s.filters.Length > 0) filtered++;
                if (s.mute || s.volume <= 0) muted++;
            }
            float peak = 0;
            var b = Mixer.LastBlock;
            if (b != null) for (int i = 0; i < b.Length; i++) peak = MathF.Max(peak, MathF.Abs(b[i]));
            Log.Info($"audio: {AudioListener.live.Count} listener(s), {srcs.Count} sources ({playing} playing, {filtered} with OnAudioFilterRead, {muted} muted/silent), {oneShotCount} one-shots, last block peak {peak:0.000}, listener volume {AudioListener.volume}");
        }

        public static void Shutdown()
        {
            output?.Dispose(); output = null;
            MicrophoneSystem.Shutdown();
            if (wav != null) { Mixer.BlockRendered = null; wav.Dispose(); wav = null; }
            inited = false;
        }

        // ---- one-shots ----
        internal static void StartOneShot(AudioSource src, AudioClip clip, float scale)
        {
            if (oneShotCount >= oneShots.Length) { Log.NotYet("AudioSource.PlayOneShot: more than 128 concurrent one-shots"); return; }
            var v = Mixer.Allocate();
            if (v == null) return;
            ref var o = ref oneShots[oneShotCount++];
            o.V = v; o.Src = src; o.Clip = clip; o.Scale = scale;
            ConfigureOneShot(ref o);
            v.C.WantPlaying = true; v.C.PlaySerial++; v.C.StartDsp = 0;
        }

        static void ConfigureOneShot(ref OneShot o)
        {
            if (o.Src == null) { o.V.C.Active = true; }
            else o.Src.FillControl(ref o.V.C);
            o.V.C.Clip = o.Clip.pcm; o.V.C.Volume *= o.Scale; o.V.C.Loop = false; o.V.C.Filters = null;
        }

        static void UpdateOneShots()
        {
            for (int i = oneShotCount - 1; i >= 0; i--)
            {
                ref var o = ref oneShots[i];
                if (o.V.FinishedSerial == o.V.C.PlaySerial || !o.V.C.WantPlaying)
                {
                    Mixer.Free(o.V);
                    oneShots[i] = oneShots[--oneShotCount];
                    oneShots[oneShotCount] = default;
                    continue;
                }
                if (o.Src != null && o.Src.gameObject != null) ConfigureOneShot(ref o);
            }
        }

        // ---- OnAudioFilterRead discovery ----
        static readonly ConditionalWeakTable<MonoBehaviour, FilterRead> delegates = new ConditionalWeakTable<MonoBehaviour, FilterRead>();
        static readonly List<FilterRead> gatherScratch = new List<FilterRead>(8);

        /// <summary>Finds the enabled MonoBehaviours on a GameObject that declare OnAudioFilterRead (in component order)
        /// and replaces <paramref name="current"/> only when the set changed (so steady state allocates nothing).</summary>
        internal static void Gather(GameObject go, ref FilterRead[] current)
        {
            gatherScratch.Clear();
            var comps = go.components;
            for (int i = 0; i < comps.Count; i++)
            {
                if (!(comps[i] is MonoBehaviour mb) || mb.destroyed || !mb.enabledFlag || !mb.enabledCalled) continue;
                var mi = ScriptMessages.For(mb.GetType()).OnAudioFilterRead;
                if (mi == null) continue;
                if (!delegates.TryGetValue(mb, out var d))
                {
                    d = (FilterRead)Delegate.CreateDelegate(typeof(FilterRead), mb, mi);
                    delegates.Add(mb, d);
                }
                gatherScratch.Add(d);
            }
            int n = gatherScratch.Count;
            if (n == 0) { current = null; return; }
            if (current != null && current.Length == n)
            {
                bool same = true;
                for (int i = 0; i < n; i++) if (!ReferenceEquals(current[i], gatherScratch[i])) { same = false; break; }
                if (same) return;
            }
            current = gatherScratch.ToArray();
        }
    }
}
