namespace Kettle.Audio;

/// <summary>How a 3D source fades with distance (Unity's AudioRolloffMode; Custom fades as Logarithmic).</summary>
public enum AudioRolloffMode { Logarithmic, Linear, Custom }

/// <summary>Plays a clip, as Unity's AudioSource does. <c>clip</c> is saved as its WAV path relative to the project, or
/// made in code. With <see cref="playOnAwake"/> it starts when enabled; disabling or destroying it stops it. Fields
/// are read every frame, so changing volume, pitch or position while it plays is heard at once. Behaviours on its
/// object with Unity's <c>OnAudioFilterRead(float[] data, int channels)</c> get its sound on the audio thread to
/// change, or to make: played with no clip, a source is a generator.</summary>
[PlayOnly]   // waits for Play: stopped, the editor shows it but it doesn't act
public sealed class AudioSource : Behaviour
{
    public AudioClip clip;
    public float volume = 1;
    public float pitch = 1;
    public bool loop;
    public bool playOnAwake = true;
    /// <summary>0 = 2D (no position), 1 = fully 3D (attenuated and panned from the listener).</summary>
    public float spatialBlend;
    /// <summary>3D: full volume inside this distance; beyond it the volume falls as minDistance / distance.</summary>
    public float minDistance = 1;
    /// <summary>3D: the attenuation stops falling beyond this distance.</summary>
    public float maxDistance = 50;
    public AudioRolloffMode rolloffMode = AudioRolloffMode.Logarithmic;
    public bool mute;
    public int priority = 128;
    public float panStereo, dopplerLevel = 1, spread, reverbZoneMix = 1;
    public bool bypassEffects, bypassListenerEffects, bypassReverbZones, ignoreListenerVolume, ignoreListenerPause;
    /// <summary>Unity's mixer group: kept and copied, not yet heard (Kettle mixes every source on one bus).</summary>
    public AudioMixerGroup outputAudioMixerGroup;

    AudioSystem system;
    Voice voice;
    AudioClip resolved, resolvedFrom;
    static bool warnedNoSystem;

    AudioSystem Sys
    {
        get
        {
            if (system == null && entity?.scene != null) system = scene.runtime.System<AudioSystem>();
            if (system == null && !warnedNoSystem) { warnedNoSystem = true; Log.Warn("audio: no AudioSystem in this runtime (AudioModule.Register); sources are silent"); }
            return system;
        }
    }

    /// <summary>The clip with its samples: <see cref="clip"/> itself, or the file it names (loaded on first use).</summary>
    public AudioClip Clip
    {
        get
        {
            // a clip named by its path is loaded again when its file changed (ClipsVersion moved)
            if (!ReferenceEquals(resolvedFrom, clip) || (system != null && resolvedVersion != system.ClipsVersion && clip?.data == null))
            {
                resolvedFrom = clip;
                resolved = Resolve(clip);
                resolvedVersion = system?.ClipsVersion ?? 0;
            }
            return resolved;
        }
    }

    int resolvedVersion;

    AudioClip Resolve(AudioClip c) => c == null ? null : c.data != null ? c : Sys?.Clip(c.assetName);

    // the behaviours' OnAudioFilterRead methods (found by name, as Unity does) and filter components, in order
    Action<float[], int> filters;
    int filtersFor = -1;
    // weak: a script's type kept here would keep its whole assembly after a reload
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Type, System.Reflection.MethodInfo> filterMethods = new();
    static AudioSource() => ScriptHandlers.Cache(filterMethods.Clear);

    /// <summary>The filters on one object, each skipped while its behaviour is switched off (read on the audio
    /// thread; a change lands at the next block).</summary>
    sealed class FilterChain(Behaviour[] owners, Action<float[], int>[] run)
    {
        public void Run(float[] data, int channels)
        {
            for (int i = 0; i < run.Length; i++)
                if (owners[i].enabled && !owners[i].isDestroyed) run[i](data, channels);
        }
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "the game's behaviour types are rooted in the player build")]
    internal Action<float[], int> Filters()
    {
        var cs = entity.components;
        if (filtersFor == cs.Count) return filters;
        filtersFor = cs.Count;
        filters = null;
        var owners = new List<Behaviour>();
        var run = new List<Action<float[], int>>();
        foreach (var b in cs)
        {
            if (b.isDestroyed || b == this) continue;
            if (b is IAudioFilter f) { owners.Add(b); run.Add(f.Process); continue; }
            var t = b.GetType();
            if (!filterMethods.TryGetValue(t, out var m))
                filterMethods.AddOrUpdate(t, m = t.GetMethod("OnAudioFilterRead", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic,
                    null, new[] { typeof(float[]), typeof(int) }, null));
            if (m != null) { owners.Add(b); run.Add((Action<float[], int>)Delegate.CreateDelegate(typeof(Action<float[], int>), b, m)); }
        }
        if (run.Count > 0) filters = new FilterChain(owners.ToArray(), run.ToArray()).Run;
        return filters;
    }

    /// <summary>Playing (or scheduled), not paused, not at the end of a non-looping clip.</summary>
    public bool isPlaying => voice != null && voice.IsPlaying;

    /// <summary>Seconds into the clip.</summary>
    public float time => voice == null || voice.C.Clip == null ? 0 : (float)(voice.PositionFrames / voice.C.Clip.frequency);

    /// <summary>Starts (or restarts) the clip from the beginning at the next audio block.</summary>
    public void Play() => Begin(-1);

    /// <summary>Starts the clip <paramref name="delay"/> seconds of audio time from now.</summary>
    public void PlayDelayed(float delay) { var s = Sys; if (s != null) Begin(s.StartAt(delay)); }

    /// <summary>Starts the clip when the mixer's clock reaches <paramref name="time"/> (see
    /// <see cref="AudioSystem.dspTime"/>).</summary>
    public void PlayScheduled(double time) { var s = Sys; if (s != null) Begin(s.StartAtDsp(time)); }

    void Begin(long at)
    {
        var s = Sys;
        if (s == null || isDestroyed || !enabled) return;   // as in Unity, a disabled source doesn't play
        var c = Clip;
        if (c == null && Filters() == null) { if (clip == null) Log.Warn($"{this}: Play with no clip"); return; }
        voice ??= s.Allocate(this, oneShot: false);
        if (voice == null) return;
        voice.C.Clip = c;
        voice.C.WantPlaying = true;
        voice.C.Paused = false;
        voice.C.StartSample = at;
        voice.C.PlaySerial++;
    }

    /// <summary>Stops the clip and this source's one-shots.</summary>
    public void Stop()
    {
        if (voice != null) { voice.C.WantPlaying = false; voice.C.Paused = false; }
        system?.StopOneShots(this);
    }

    public void Pause() { if (voice != null && voice.IsPlaying) voice.C.Paused = true; }
    public void UnPause() { if (voice != null) voice.C.Paused = false; }

    /// <summary>Plays <paramref name="clipPath"/> once on its own voice, over whatever this source is playing,
    /// with this source's settings and <paramref name="volumeScale"/>.</summary>
    public void PlayOneShot(AudioClip oneShot, float volumeScale = 1)
    {
        var s = Sys;
        if (s == null || isDestroyed || !enabled) return;   // as in Unity, a disabled source doesn't play
        var c = Resolve(oneShot);
        if (c == null) return;
        var v = s.Allocate(this, oneShot: true);
        if (v == null) return;
        v.Scale = Math.Max(0, volumeScale);
        v.C.Clip = c;
        v.C.Loop = false;
        v.C.WantPlaying = true;
        v.C.PlaySerial++;
    }

    protected override void OnEnable()
    {
        if (playOnAwake && (clip != null || Filters() != null)) Play();   // nothing to play: quietly nothing (as in Unity)
    }

    protected override void OnDisable() => Release();
    protected override void OnDestroy() => Release();

    void Release()
    {
        if (system != null) system.FreeAll(this);
        voice = null;
    }

    /// <summary>Unity's static PlayClipAtPoint: a one-shot from a new object at <paramref name="position"/>, removed
    /// once it has played.</summary>
    public static void PlayClipAtPoint(AudioClip clip, System.Numerics.Vector3 position, float volume = 1)
    {
        var scene = SceneManager.GetActiveScene();
        if (scene == null || clip == null) return;
        var e = scene.Spawn("One shot audio");
        e.transform.position = position;
        var s = e.AddComponent<AudioSource>();
        s.playOnAwake = false;
        s.spatialBlend = 1;
        s.clip = clip;
        s.volume = volume;
        s.Play();
        float seconds = s.Clip?.length ?? 0;
        Destroy(e, seconds + 0.1f);
    }

    protected override void OnFieldChanged(string field)
    {
        if (field == nameof(clip) && voice != null && voice.IsPlaying) Play();   // a new clip while playing: play it
    }
}

/// <summary>A component that changes its object's AudioSource sound on the audio thread (Kettle's own filters).</summary>
public interface IAudioFilter
{
    void Process(float[] data, int channels);
}

/// <summary>Unity's AudioLowPassFilter: takes the highs off its source above <see cref="cutoffFrequency"/> (a
/// resonant two-pole filter, <see cref="lowpassResonanceQ"/> its sharpness).</summary>
public sealed class AudioLowPassFilter : Behaviour, IAudioFilter
{
    public float cutoffFrequency = 5000;
    public float lowpassResonanceQ = 1;
    float l1, l2, r1, r2, x1l, x2l, x1r, x2r;

    void IAudioFilter.Process(float[] data, int channels)
    {
        float rate = AudioSettings.outputSampleRate;
        float cutoff = cutoffFrequency, sharp = lowpassResonanceQ;
        if (!float.IsFinite(cutoff) || !float.IsFinite(sharp)) return;
        if (!float.IsFinite(l1 + l2 + r1 + r2)) l1 = l2 = r1 = r2 = x1l = x2l = x1r = x2r = 0;   // a NaN it was given once would ring for ever
        float f = Math.Clamp(cutoff, 10, rate * 0.45f), q = Math.Max(0.1f, sharp * 0.7071f);
        float w = 2 * MathF.PI * f / rate, alpha = MathF.Sin(w) / (2 * q), cw = MathF.Cos(w);
        float a0 = 1 + alpha, b0 = (1 - cw) / 2 / a0, b1 = (1 - cw) / a0, b2 = b0, a1 = -2 * cw / a0, a2 = (1 - alpha) / a0;
        for (int i = 0; i + 1 < data.Length; i += channels)
        {
            float x = data[i];
            float y = b0 * x + b1 * x1l + b2 * x2l - a1 * l1 - a2 * l2;
            x2l = x1l; x1l = x; l2 = l1; l1 = y; data[i] = y;
            if (channels < 2) continue;
            x = data[i + 1];
            y = b0 * x + b1 * x1r + b2 * x2r - a1 * r1 - a2 * r2;
            x2r = x1r; x1r = x; r2 = r1; r1 = y; data[i + 1] = y;
        }
    }
}

/// <summary>Where the sound is heard from (Unity's AudioListener): 3D sources are attenuated by their distance to
/// this object and panned by its right axis. The first enabled one counts; with none, the origin facing +Z.</summary>
public sealed class AudioListener : Behaviour
{
    /// <summary>The master volume of the running game's audio (Unity's static AudioListener.volume).</summary>
    public static float volume
    {
        get => AudioSettings.System?.Volume ?? 1;
        set { if (AudioSettings.System is { } s) s.Volume = value; }
    }
    /// <summary>Unity's AudioListener.pause: kept, but the audio pauses with the runtime here.</summary>
    public static bool pause { get; set; }

    AudioSystem system;

    protected override void OnEnable()
    {
        system = scene.runtime.System<AudioSystem>();
        if (system != null && !system.listeners.Contains(this)) system.listeners.Add(this);
    }

    protected override void OnDisable() => system?.listeners.Remove(this);
    protected override void OnDestroy() => system?.listeners.Remove(this);
}

/// <summary>Registers the module with a runtime.</summary>
public static class AudioModule
{
    /// <summary>The component types only (tools that list components without playing sound).</summary>
    public static void Register(ComponentTypes types)
    {
        types.Register<AudioSource>();
        types.Register<AudioListener>();
    }

    /// <summary>Registers the components and adds the <see cref="AudioSystem"/>. <paramref name="offline"/>: render in
    /// lockstep with frames into a capture buffer (headless, capture); otherwise play on the default device (silent
    /// with a warning when there is none). Dispose the returned system when the program ends.</summary>
    public static AudioSystem Register(Runtime runtime, string projectRoot, bool offline, int sampleRate = 48000, string driver = null)
    {
        Register(runtime.Types);
        var had = runtime.System<AudioSystem>();
        if (had != null) return had;
        return runtime.Add(new AudioSystem(projectRoot, offline, runtime, sampleRate, driver));
    }
}

public enum AudioSpeakerMode { Mono = 1, Stereo = 2, Quad = 3, Surround = 4, Mode5point1 = 5, Mode7point1 = 6, Prologic = 7 }

/// <summary>Unity's AudioConfiguration: what the mixer runs at.</summary>
public struct AudioConfiguration
{
    public AudioSpeakerMode speakerMode;
    public int dspBufferSize, sampleRate, numRealVoices, numVirtualVoices;
}

/// <summary>Unity's AudioSettings for the running game's audio: its rate, its clock and its configuration. Kettle's
/// mixer is stereo float at a fixed rate; <see cref="Reset"/> reopens nothing and keeps it.</summary>
public static class AudioSettings
{
    internal static AudioSystem System => Runtime.Current?.System<AudioSystem>();

    public delegate void AudioConfigurationChangeHandler(bool deviceWasChanged);
    public static event AudioConfigurationChangeHandler OnAudioConfigurationChanged;
    static AudioSettings() => ScriptHandlers.Owner(a => OnAudioConfigurationChanged = ScriptHandlers.Without(OnAudioConfigurationChanged, a));

    /// <summary>The mixer's rate in Hz (48000 when no audio is running).</summary>
    public static int outputSampleRate => System?.SampleRate ?? 48000;
    /// <summary>The mixer's clock in seconds: samples rendered over the rate.</summary>
    public static double dspTime => System?.dspTime ?? 0;
    public static AudioSpeakerMode speakerMode => AudioSpeakerMode.Stereo;
    public static AudioSpeakerMode driverCapabilities => AudioSpeakerMode.Stereo;

    /// <summary>The largest block the mixer renders at once, and how many it keeps queued.</summary>
    public static void GetDSPBufferSize(out int bufferLength, out int numBuffers) { bufferLength = Mixer.MaxBlock; numBuffers = 2; }

    public static AudioConfiguration GetConfiguration() => new()
    {
        speakerMode = AudioSpeakerMode.Stereo, dspBufferSize = Mixer.MaxBlock, sampleRate = outputSampleRate,
        numRealVoices = Mixer.MaxVoices, numVirtualVoices = Mixer.MaxVoices,
    };

    /// <summary>Unity restarts its audio with the configuration; Kettle's mixer keeps running (the device it plays on is
    /// the system's choice), so this only tells listeners. True when the configuration is the one running.</summary>
    public static bool Reset(AudioConfiguration config)
    {
        OnAudioConfigurationChanged?.Invoke(false);
        return config.sampleRate == outputSampleRate || config.sampleRate == 0;
    }
}
