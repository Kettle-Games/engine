using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Kettle;
using Kettle.Audio;
using Kettle.Compat;
using UnityEngine.Audio;

namespace UnityEngine
{
    public sealed class AudioSource : Behaviour
    {
        internal static new readonly List<AudioSource> live = new List<AudioSource>();

        Voice voice;
        bool liveFlag;
        AudioClip clipRef;
        float vol = 1f, pitchV = 1f, blend, minD = 1f, maxD = 500f, doppler = 1f, spreadV, panV;
        bool loopV, muteV, playOnAwakeV = true;
        AudioRolloffMode rolloff = AudioRolloffMode.Logarithmic;
        double pendingSeekFrames;
        internal FilterRead[] filters;
        internal AudioLowPassFilter lowpass;

        public AudioClip clip { get => clipRef; set { clipRef = value; if (voice != null) voice.C.Clip = value != null ? value.pcm : null; } }
        public float volume { get => vol; set => vol = Mathf.Clamp01(value); }
        public float pitch { get => pitchV; set => pitchV = value; }
        public bool loop { get => loopV; set => loopV = value; }
        public bool mute { get => muteV; set => muteV = value; }
        public bool playOnAwake { get => playOnAwakeV; set => playOnAwakeV = value; }
        public float spatialBlend { get => blend; set => blend = Mathf.Clamp01(value); }
        public bool spatialize { get; set; }
        public AudioRolloffMode rolloffMode { get => rolloff; set => rolloff = value; }
        public float minDistance { get => minD; set => minD = Mathf.Max(0f, value); }
        public float maxDistance { get => maxD; set => maxD = Mathf.Max(0.01f, value); }
        public float dopplerLevel { get => doppler; set => doppler = value; }
        public float spread { get => spreadV; set => spreadV = value; }
        public float panStereo { get => panV; set => panV = Mathf.Clamp(value, -1f, 1f); }
        public float reverbZoneMix { get; set; } = 1f;
        public int priority { get; set; } = 128;
        public bool bypassEffects { get; set; }
        public bool bypassListenerEffects { get; set; }
        public bool bypassReverbZones { get; set; }
        public bool ignoreListenerVolume { get; set; }
        public bool ignoreListenerPause { get; set; }
        public AudioVelocityUpdateMode velocityUpdateMode { get; set; }
        public AudioMixerGroup outputAudioMixerGroup { get; set; }
        public bool isVirtual => false;

        public bool isPlaying => voice != null && liveFlag && voice.IsPlaying;

        /// <summary>Seconds into the clip.</summary>
        public float time
        {
            get { var f = FramesNow(); return clipRef != null ? (float)(f / clipRef.frequency) : 0f; }
            set { if (clipRef != null) SeekFrames(value * (double)clipRef.frequency); }
        }
        public int timeSamples { get => (int)FramesNow(); set => SeekFrames(value); }

        double FramesNow() => voice != null && voice.IsPlaying ? voice.PositionFrames : pendingSeekFrames;
        void SeekFrames(double f)
        {
            if (clipRef != null && clipRef.samples > 0) f = Math.Max(0, Math.Min(f, clipRef.samples - 1));
            pendingSeekFrames = f;
            if (voice != null && voice.IsPlaying) { voice.C.SeekFrames = f; voice.C.SeekSerial++; }
        }

        Voice EnsureVoice()
        {
            if (voice == null)
            {
                voice = AudioSystems.Mixer.Allocate();
                if (voice == null) Log.NotYet("AudioSource: more than " + Kettle.Audio.AudioMixer.MaxVoices + " voices");
            }
            return voice;
        }

        // ---- playback ----
        public void Play() => Start(0.0);
        public void Play(ulong delay) => Start(delay > 0 ? AudioSettings.dspTime + delay / (double)AudioSettings.outputSampleRate : 0.0);
        public void PlayDelayed(float delay) => Start(delay > 0 ? AudioSettings.dspTime + delay : 0.0);
        public void PlayScheduled(double time) => Start(time);

        void Start(double dsp)
        {
            if (!liveFlag) return;          // a disabled source does not play
            var v = EnsureVoice();
            if (v == null) return;
            FillControl(ref v.C);
            v.C.PlaySerial++;
            v.C.WantPlaying = true; v.C.Paused = false;
            v.C.StartDsp = dsp > AudioSettings.dspTime ? dsp : 0.0;
            v.C.SeekFrames = pendingSeekFrames; v.C.SeekSerial++;
            pendingSeekFrames = 0;
        }

        public void Stop() { if (voice != null) { voice.C.WantPlaying = false; voice.C.Paused = false; } pendingSeekFrames = 0; }
        public void Pause() { if (voice != null) voice.C.Paused = true; }
        public void UnPause() { if (voice != null) voice.C.Paused = false; }

        public void PlayOneShot(AudioClip clip) => PlayOneShot(clip, 1f);
        public void PlayOneShot(AudioClip clip, float volumeScale)
        {
            if (clip == null || clip.pcm == null || !liveFlag) return;
            AudioSystems.StartOneShot(this, clip, volumeScale);
        }

        public static void PlayClipAtPoint(AudioClip clip, Vector3 position) => PlayClipAtPoint(clip, position, 1f);
        public static void PlayClipAtPoint(AudioClip clip, Vector3 position, float volume)
        {
            if (clip == null) return;
            var go = new GameObject("One shot audio") { hideFlags = HideFlags.HideAndDontSave };
            go.transform.position = position;
            var s = go.AddComponent<AudioSource>();
            s.clip = clip; s.spatialBlend = 1f; s.volume = volume; s.Play();
            Destroy(go, clip.length * (Time.timeScale < 0.01f ? 0.01f : Time.timeScale) + 0.1f);
        }

        public void SetScheduledStartTime(double time) => Log.NotYet("AudioSource.SetScheduledStartTime");
        public void SetScheduledEndTime(double time) => Log.NotYet("AudioSource.SetScheduledEndTime");
        public void GetOutputData(float[] samples, int channel) { Log.NotYet("AudioSource.GetOutputData"); Array.Clear(samples, 0, samples.Length); }
        public void GetSpectrumData(float[] samples, int channel, FFTWindow window) { Log.NotYet("AudioSource.GetSpectrumData"); Array.Clear(samples, 0, samples.Length); }

        // ---- engine side ----
        /// <summary>Copies the source's properties (not its play state) into a voice control block.</summary>
        internal void FillControl(ref VoiceControl c)
        {
            c.Active = true;
            c.Clip = clipRef != null ? clipRef.pcm : null;
            c.Loop = loopV; c.Mute = muteV; c.Volume = vol; c.Pitch = pitchV; c.PanStereo = panV;
            c.SpatialBlend = blend; c.MinDistance = minD; c.MaxDistance = maxD;
            c.Rolloff = (int)rolloff;
            var p = go.transform.position;
            c.X = p.x; c.Y = p.y; c.Z = p.z;
            c.Filters = filters;
            c.LowPass = lowpass != null;
            if (lowpass != null) { c.Cutoff = lowpass.cutoffFrequency; c.Q = lowpass.lowpassResonanceQ; }
        }
        internal Voice VoiceOrNull => voice;
        internal void Sync()
        {
            if (voice == null) return;
            AudioSystems.Gather(go, ref filters);
            FillControl(ref voice.C);
        }

        internal override void OnEngineEnable()
        {
            live.Remove(this); live.Add(this); liveFlag = true;
            if (playOnAwakeV && clipRef != null && Application.isPlaying) Play();
        }
        internal override void OnEngineDisable()
        {
            live.Remove(this); liveFlag = false;
            if (voice != null) { voice.C.WantPlaying = false; voice.C.Active = false; }
        }
        internal override void OnEngineDestroy()
        {
            live.Remove(this);
            if (voice != null) { AudioSystems.Mixer.Free(voice); voice = null; }
        }
        internal override void CopyTo(Component target, Cloner.Map map)
        {
            base.CopyTo(target, map);
            var t = (AudioSource)target;
            t.liveFlag = false; t.voice = null; t.filters = null; t.lowpass = null;
        }
    }

    public enum FFTWindow { Rectangular, Triangle, Hamming, Hanning, Blackman, BlackmanHarris }
}
