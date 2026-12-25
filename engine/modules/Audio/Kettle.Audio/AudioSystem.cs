namespace Kettle.Audio;

/// <summary>
/// The runtime's audio: owns the mixer, the clip cache and the live AudioSources and AudioListeners. Each frame
/// (<see cref="FrameEnd"/>) it pushes the sources' fields and positions and the listener to the mixer.
/// <para><b>Offline</b> (headless, capture): the frame's audio is rendered right there, exactly the frame's scaled
/// delta of samples (with a fractional carry, so 60 fps at 48 kHz is exactly 800 frames each), into a growable
/// capture buffer (<see cref="Captured"/>, <see cref="WriteWav"/>). <b>Live</b>: SDL's audio thread pulls the mixer;
/// with no device the system warns once and renders silently on the main thread instead, so clocks and isPlaying
/// still move.</para>
/// Nothing allocates per frame in steady state (capture growth is in big chunks).
/// </summary>
public sealed class AudioSystem : IRuntimeSystem, IDisposable
{
    public readonly string ProjectRoot;
    public readonly bool Offline;
    public int SampleRate => mixer.SampleRate;
    /// <summary>Offline: keep what's rendered (on by default).</summary>
    public bool Capture = true;

    internal readonly Mixer mixer;
    readonly SdlOutput output;
    readonly Dictionary<string, AudioClip> clips = new(StringComparer.Ordinal);
    readonly HashSet<string> missing = new(StringComparer.Ordinal);
    internal readonly List<AudioListener> listeners = new();
    double owed;                              // offline: samples owed (fractional carry)
    float[] capture = Array.Empty<float>();
    long capturedFrames;

    /// <param name="projectRoot">Clip paths are relative to this folder.</param>
    /// <param name="offline">Render in lockstep with frames on the main thread (headless, capture) instead of
    /// playing on a device.</param>
    /// <param name="runtime">Live: the paused runtime goes silent. Optional.</param>
    /// <param name="driver">Live: an SDL audio driver to ask for ("dummy", "pipewire" …); null = SDL's choice
    /// (the SDL_AUDIO_DRIVER environment variable still applies).</param>
    public AudioSystem(string projectRoot, bool offline, Runtime runtime = null, int sampleRate = 48000, string driver = null)
    {
        ProjectRoot = Path.GetFullPath(projectRoot ?? ".");
        Offline = offline;
        mixer = new Mixer(Math.Clamp(sampleRate, 8000, 192000));
        // offline capture grows on its first captured block (30 s at once), so a run with Capture off keeps nothing
        if (!offline) output = SdlOutput.Open(mixer, runtime, driver);
        this.runtime = runtime;
        if (runtime != null) runtime.FileChanged += FileChanged;
    }

    readonly Runtime runtime;

    /// <summary>Moves when a cached clip's file changes on disk, so sources that loaded it load it again.</summary>
    internal int ClipsVersion;

    // a sound file saved in another program (or that change undone): the next play reads it again; a voice playing it
    // keeps the samples it has until its source picks the new clip up
    void FileChanged(string path)
    {
        bool had = clips.Remove(path) | missing.Remove(path);
        if (had) ClipsVersion++;
    }

    /// <summary>Live and a device is playing (false offline or when running silent).</summary>
    public bool Live => output != null;
    public string Device => output?.Device;
    public string Driver => output?.Driver;
    /// <summary>The mixer's clock in seconds (Unity's AudioSettings.dspTime).</summary>
    public double dspTime => mixer.SamplesMixed / (double)mixer.SampleRate;
    /// <summary>Frames the mixer has rendered.</summary>
    public long SamplesRendered => mixer.SamplesMixed;
    public int VoicesInUse => mixer.InUse;
    public int ClipsLoaded => clips.Count;

    void IRuntimeSystem.Census(Action<string, long> add)
    {
        // a source keeps its voice between plays, so "voices" counts sources that have played; "playing" is now
        int playing = 0;
        foreach (var v in mixer.Voices) if (v.IsPlaying) playing++;
        add("voices", mixer.InUse);
        add("voices playing", playing);
        add("clips", clips.Count);
        add("listeners", listeners.Count);
        if (Capture) add("captured samples", capturedFrames);
    }

    /// <summary>The listener's master volume (Unity's AudioListener.volume).</summary>
    public float Volume { get => mixer.Listener.Volume; set { if (float.IsFinite(value)) mixer.Listener.Volume = Math.Max(0, value); } }

    // ---- clips ----

    /// <summary>The clip at <paramref name="path"/> (relative to the project root), loaded once and cached. Null
    /// (with one warning) when it can't be read.</summary>
    public AudioClip Clip(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (clips.TryGetValue(path, out var c)) return c;
        if (missing.Contains(path)) return null;
        try
        {
            c = AudioClip.Loaded(AudioClip.ReadWav(Path.Combine(ProjectRoot, path)), path);
            clips[path] = c;
            return c;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or ArgumentException or NotSupportedException)
        {
            missing.Add(path);
            Log.Warn($"audio: can't load {path}: {e.Message}");
            return null;
        }
    }

    /// <summary>Adds a clip made in code under a name sources can use as their <c>clip</c>.</summary>
    public void AddClip(string path, AudioClip clip) { clips[path] = clip; missing.Remove(path); }

    /// <summary>Forgets cached clips (a file changed); playing voices keep the data they have.</summary>
    public void ForgetClips() { clips.Clear(); missing.Clear(); }

    // ---- voices (main thread) ----

    internal Voice Allocate(AudioSource owner, bool oneShot)
    {
        var v = mixer.Allocate();
        if (v == null) { Log.Warn($"audio: all {Mixer.MaxVoices} voices busy; {owner} not played"); return null; }
        v.Owner = owner; v.OneShot = oneShot;
        return v;
    }

    internal void Free(Voice v) => mixer.Free(v);

    /// <summary>Frees every voice of <paramref name="owner"/> (one-shots too).</summary>
    internal void FreeAll(AudioSource owner)
    {
        var vs = mixer.Voices;
        for (int i = 0; i < vs.Length; i++) if (vs[i].InUse && vs[i].Owner == owner) mixer.Free(vs[i]);
    }

    /// <summary>Stops the one-shots of <paramref name="owner"/>.</summary>
    internal void StopOneShots(AudioSource owner)
    {
        var vs = mixer.Voices;
        for (int i = 0; i < vs.Length; i++) if (vs[i].InUse && vs[i].OneShot && vs[i].Owner == owner) mixer.Free(vs[i]);
    }

    /// <summary>The sample a play asked for now starts at: the next block, plus <paramref name="delay"/>.</summary>
    internal long StartAt(double delaySeconds) => delaySeconds <= 0 ? -1 : mixer.SamplesMixed + (long)Math.Round(delaySeconds * mixer.SampleRate);
    internal long StartAtDsp(double dsp) => Math.Max(0, (long)Math.Round(dsp * mixer.SampleRate));

    // ---- the frame ----

    public void FrameEnd(float dt)
    {
        Push();
        mixer.Commit();
        if (output == null)
        {
            // quantised to 1/1024 sample so a float frame step (1/60f is 800.00004 samples) doesn't drift
            owed += Math.Round(dt * (double)mixer.SampleRate * 1024.0) / 1024.0;
            int n = (int)owed;
            owed -= n;
            Render(n);
        }
        Reap();
    }

    void Push()
    {
        ref var L = ref mixer.Listener;
        AudioListener listener = null;
        for (int i = 0; i < listeners.Count; i++) if (!listeners[i].isDestroyed) { listener = listeners[i]; break; }
        if (listener != null)
        {
            var t = listener.transform;
            L.Position = t.position;
            L.Right = t.right;
        }
        else { L.Position = default; L.Right = System.Numerics.Vector3.UnitX; }

        var vs = mixer.Voices;
        for (int i = 0; i < vs.Length; i++)
        {
            var v = vs[i];
            if (!v.InUse) continue;
            var s = v.Owner;
            if (s == null || s.isDestroyed) { mixer.Free(v); continue; }
            ref var c = ref v.C;
            c.Volume = s.mute ? 0 : Math.Max(0, s.volume) * v.Scale;
            c.Pitch = s.pitch;
            if (!v.OneShot) c.Loop = s.loop;
            c.SpatialBlend = s.spatialBlend;
            c.Linear = s.rolloffMode == AudioRolloffMode.Linear;
            if (!v.OneShot) c.Filter = s.Filters();
            if (v.FilterFailed && !v.FilterReported) { v.FilterReported = true; Log.Error($"audio: {s}'s OnAudioFilterRead threw {v.FilterError}; its filters are off until it plays again"); }
            c.MinDistance = s.minDistance;
            c.MaxDistance = s.maxDistance;
            if (s.spatialBlend > 0) c.Position = s.transform.position;
        }
    }

    void Render(int frames)
    {
        while (frames > 0)
        {
            int n = Math.Min(frames, Mixer.MaxBlock);
            var mx = mixer.Render(n);
            if (Offline && Capture)
            {
                long need = (capturedFrames + n) * Mixer.Channels;
                if (need > capture.Length) Grow(need);
                Array.Copy(mx, 0, capture, capturedFrames * Mixer.Channels, n * Mixer.Channels);
                capturedFrames += n;
            }
            frames -= n;
        }
    }

    /// <summary>Frees one-shots that ran out.</summary>
    void Reap()
    {
        var vs = mixer.Voices;
        for (int i = 0; i < vs.Length; i++)
        {
            var v = vs[i];
            if (v.InUse && v.OneShot && v.Finished) mixer.Free(v);
        }
    }

    public void SceneUnloaded(LiveScene scene)
    {
        // components were disabled and destroyed already (their voices freed); sweep anything left
        var vs = mixer.Voices;
        for (int i = 0; i < vs.Length; i++)
            if (vs[i].InUse && (vs[i].Owner == null || vs[i].Owner.isDestroyed || vs[i].Owner.entity?.scene == scene)) mixer.Free(vs[i]);
        for (int i = listeners.Count - 1; i >= 0; i--) if (listeners[i].isDestroyed || listeners[i].entity?.scene == scene) listeners.RemoveAt(i);
        mixer.Commit();
    }

    // ---- capture (offline) ----

    /// <summary>The captured mix: interleaved stereo float, <see cref="CapturedFrames"/> frames.</summary>
    public ReadOnlySpan<float> Captured => new(capture, 0, (int)(capturedFrames * Mixer.Channels));
    public long CapturedFrames => capturedFrames;
    public void ClearCapture() => capturedFrames = 0;

    /// <summary>Makes room for <paramref name="seconds"/> of capture so steady frames never grow the buffer.</summary>
    public void ReserveCapture(double seconds)
    {
        long need = (long)Math.Ceiling(seconds * mixer.SampleRate) * Mixer.Channels;
        if (need > capture.Length) Grow(need);
    }

    void Grow(long need)
    {
        long size = Math.Max(need, Math.Max(capture.Length * 2L, 30L * mixer.SampleRate * Mixer.Channels));
        if (size > Array.MaxLength) size = Math.Max(need, Array.MaxLength);
        if (need > Array.MaxLength) throw new InvalidOperationException("audio capture full");
        var bigger = new float[size];
        Array.Copy(capture, bigger, capturedFrames * Mixer.Channels);
        capture = bigger;
    }

    /// <summary>Writes the capture as a WAV (32-bit float by default, or 16-bit PCM).</summary>
    public void WriteWav(string path, int bits = 32) => Wav.Write(path, Captured, Mixer.Channels, mixer.SampleRate, bits);

    public void Dispose()
    {
        if (runtime != null) runtime.FileChanged -= FileChanged;
        output?.Dispose();
    }
}
