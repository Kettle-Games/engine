namespace Kettle;

/// <summary>
/// Stopped or running (PLAN.md decision 6). A built game always runs. The editor opens stopped: the scene is its base
/// state, built live so it can be seen, with engine components on (renderers, cameras, lights, UI) and only the game
/// scripts marked [ExecuteAlways] awake, as in Unity's edit mode. Play builds a fresh running copy from the base and
/// runs everything; Stop throws the running copy away and builds the base again, stopped.
/// </summary>
public sealed partial class Runtime
{
    /// <summary>True in a built game and while the editor plays; false while it's stopped (<c>Application.isPlaying</c>).</summary>
    public bool Playing { get; private set; } = true;
    /// <summary>The editor runs this game (set by its host): OnValidate runs as behaviours load and on each edit, as in
    /// Unity's editor. A built game never calls it.</summary>
    public bool Editing;
    /// <summary>Goes up at each Play and Stop (shells cache on it).</summary>
    public int PlayVersion { get; private set; }
    long playFrame;
    /// <summary>The script whose code runs now (a phase, OnFieldChanged or a coroutine step), in any scene: what it
    /// spawns is marked as its (<see cref="Entity.spawnedBy"/>).</summary>
    internal Behaviour running;

    /// <summary>Game time since the last Play (<c>Time.time</c>); 0 while stopped.</summary>
    public double PlaySeconds => Playing ? Seconds : 0;
    /// <summary>Frames run since the last Play; 0 while stopped.</summary>
    public long PlayFrames => Playing ? Frame - playFrame : 0;

    /// <summary>Stops: every scene is unloaded (OnDisable and OnDestroy for what was awake) and nothing runs but what a
    /// stopped editor runs. The caller builds the base again (<see cref="Load"/>); nothing ticks meanwhile.</summary>
    public void Stop()
    {
        Current = this;
        if (!Playing) return;
        UnloadAll();
        Playing = false;
        Paused = false;
        ResetClock();
        PlayVersion++;
    }

    /// <summary>Plays: every scene is unloaded, the clock starts at 0 and the game boots. The caller then loads the
    /// scenes to play from their base state (<see cref="Load"/>), which wakes every behaviour.</summary>
    /// <summary>Called by <see cref="Play"/> with every scene unloaded, before the game boots: the editor loads the
    /// game's scripts afresh here, so their statics start over (Unity reloads the domain on entering Play; a static
    /// left from the run before, or from stopped scripts, would otherwise carry over). Null in a built game.</summary>
    public Action FreshStatics;

    public void Play()
    {
        Current = this;
        UnloadAll();
        Playing = true;
        Paused = false;
        ResetClock();
        playFrame = Frame;
        PlayVersion++;
        // the editor: the game's code loaded afresh, as Unity's domain reload does
        try { FreshStatics?.Invoke(); }
        catch (Exception e) { Error($"the scripts couldn't start afresh ({e.GetType().Name}: {e.Message}); playing the ones loaded", e); }
        if (Game != null) Boot(Game);
    }

    /// <summary>Done with this runtime (a host closing, a check ending): every scene is unloaded and it stops being
    /// <see cref="Current"/>, so nothing static keeps the game's objects, and through them its script types, alive
    /// (an unloaded script context can then be collected). Its systems are their owners' to dispose.</summary>
    public void Dispose()
    {
        UnloadAll();
        Playing = false;
        SystemsDone();
        if (Current == this) Current = null;
        if (Resources.Loader?.Target == this) Resources.Loader = null;
        ScriptHandlers.Forget();   // the game's scripts' handlers on static events
        FieldBinding.Forget(null);   // and the saved-field lists of their types
    }

    void UnloadAll()
    {
        PutBackForNow();   // asset fields set for now (Live edit off) last until Stop
        for (int i = loads.Count - 1; i >= 0; i--) loads.RemoveAt(i);
        for (int i = Scenes.Count - 1; i >= 0; i--) Unload(Scenes[i]);
    }

    void ResetClock()
    {
        Seconds = 0; accumulator = 0; fixedSeconds = 0;
        Time.time = 0; Time.fixedTimeAsDouble = 0; Time.deltaTime = 0;
    }

    /// <summary>A stopped editor's frame: Start, Update and LateUpdate for what is awake (engine components and
    /// [ExecuteAlways] scripts), the systems' frame start and end. No fixed steps (no physics), no coroutines, and game
    /// time stays at 0.</summary>
    void StoppedFrame(float unscaled)
    {
        using var zone = frameZone.Begin();
        Current = this;
        LoadNamed();
        Progress();
        Frame++;
        Input.NewFrame(Frame);
        Time.frameCount = Frame;
        Time.time = 0;
        Time.deltaTime = unscaled;
        Time.unscaledDeltaTime = unscaled;
        Time.unscaledTime += unscaled;
        Time.timeScale = Speed;
        var scenes = Scenes;
        for (int i = 0; i < scenes.Count; i++) scenes[i].StartPending();
        for (int i = 0; i < systems.Count; i++) using (systemZones[i].start.Begin()) 
                try { systems[i].FrameStart(unscaled); } catch (Exception e) when (Caught(systems[i], "FrameStart", e)) { }
        using (updateZone.Begin()) for (int i = 0; i < scenes.Count; i++) scenes[i].Run(Phase.Update);
        using (lateZone.Begin()) for (int i = 0; i < scenes.Count; i++) scenes[i].Run(Phase.LateUpdate);
        for (int i = 0; i < scenes.Count; i++) scenes[i].EndFrame();
        MoveKept();
        using (systemsZone.Begin()) for (int i = 0; i < systems.Count; i++) using (systemZones[i].end.Begin()) 
                try { systems[i].FrameEnd(unscaled); } catch (Exception e) when (Caught(systems[i], "FrameEnd", e)) { }
    }
}
