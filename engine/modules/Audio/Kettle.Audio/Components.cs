namespace Kettle.Audio;

/// <summary>Plays a clip, as Unity's AudioSource does. <c>clip</c> is a WAV path relative to the project. With
/// <see cref="playOnAwake"/> it starts when enabled; disabling or destroying it stops it. Fields are read every
/// frame, so changing volume, pitch or position while it plays is heard at once.</summary>
public sealed class AudioSource : Behaviour
{
    public string clip;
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

    AudioSystem system;
    Voice voice;
    AudioClip resolved;
    string resolvedPath;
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

    /// <summary>The clip <see cref="clip"/> names (loaded on first use).</summary>
    public AudioClip Clip
    {
        get
        {
            if (!ReferenceEquals(resolvedPath, clip)) { resolvedPath = clip; resolved = Sys?.Clip(clip); }
            return resolved;
        }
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
        if (c == null) { if (clip == null) Log.Warn($"{this}: Play with no clip"); return; }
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
    public void PlayOneShot(string clipPath, float volumeScale = 1)
    {
        var s = Sys;
        if (s == null || isDestroyed || !enabled) return;   // as in Unity, a disabled source doesn't play
        var c = s.Clip(clipPath);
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
        if (playOnAwake) Play();
    }

    protected override void OnDisable() => Release();
    protected override void OnDestroy() => Release();

    void Release()
    {
        if (system != null) system.FreeAll(this);
        voice = null;
    }

    protected override void OnFieldChanged(string field)
    {
        if (field == nameof(clip) && voice != null && voice.IsPlaying) Play();   // a new clip while playing: play it
    }
}

/// <summary>Where the sound is heard from (Unity's AudioListener): 3D sources are attenuated by their distance to
/// this object and panned by its right axis. The first enabled one counts; with none, the origin facing +Z.</summary>
public sealed class AudioListener : Behaviour
{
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
