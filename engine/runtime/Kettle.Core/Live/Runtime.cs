using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Kettle;

/// <summary>
/// Owns the live scenes and runs the loop: each frame Start for new behaviours, FixedUpdate as many fixed steps as
/// the frame's time holds, Update, LateUpdate. Pause, step and speed are here; the kernel's playback commands call
/// them. In deterministic mode every frame is exactly <see cref="FrameStep"/> long whatever the real clock says, so a
/// recording replays the same. No allocation per frame.
/// </summary>
public sealed partial class Runtime : IDisposable
{
    public readonly ComponentTypes Types = new();
    public readonly List<LiveScene> Scenes = new();
    readonly List<SceneLoad> loads = new();

    public Game Game { get; private set; }
    public bool Deterministic;
    /// <summary>A frame's length in deterministic mode and for `step`.</summary>
    public float FrameStep = 1f / 60f;
    public float FixedStep = 1f / 50f;
    public int MaxFixedStepsPerFrame = 8;
    public bool Paused;
    public float Speed = 1f;
    public long Frame { get; private set; }
    public double Seconds { get; private set; }
    double accumulator, fixedSeconds;

    /// <summary>Behaviours switched off after throwing, and other warnings (each reported once).</summary>
    public readonly List<string> Problems = new();
    public event Action<LiveScene> SceneLoaded;

    // ---- scenes ----

    /// <summary>Builds a live scene from saved data now (Awake and OnEnable now, Start at the next frame).</summary>
    public LiveScene Load(SceneData data, string path, ulong seed = 0)
    {
        var s = new LiveScene(this, path, data.Name ?? path, seed != 0 ? seed : SeedOf(path));
        Scenes.Add(s);
        ReadAhead(data);   // its pictures decode (and assets parse) on workers while it's built
        try
        {
            using (buildZone.Begin()) s.Build(data);
            using (joinZone.Begin()) Loaded(s);
        }
        finally { ForgetAhead(); }   // every field is set by now: what no field took (a path kept as text) isn't kept
        MoveKept();
        return s;
    }

    /// <summary>Loads a scene in the background: <paramref name="read"/> runs on a worker; objects are then built
    /// <paramref name="perFrame"/> at a time at the start of each frame, so the game keeps running. The scene joins
    /// (Awake, OnEnable) when every section is in.</summary>
    public SceneLoad LoadInSections(string path, Func<SceneData> read, int perFrame = 256, ulong seed = 0)
    {
        var l = new SceneLoad(path, Task.Run(read), Math.Max(1, perFrame), seed != 0 ? seed : SeedOf(path));
        loads.Add(l);
        return l;
    }

    public void Unload(LiveScene s)
    {
        s.DestroyAll();
        s.EndFrame();
        Scenes.Remove(s);
        if (s == persistent) persistent = null;
        for (int i = 0; i < systems.Count; i++) 
            try { systems[i].SceneUnloaded(s); } catch (Exception e) when (Caught(systems[i], "SceneUnloaded", e)) { }
        SceneManager.Unloaded(s);
    }

    /// <summary>Throws the scene's live state away and builds it again from <paramref name="saved"/>.</summary>
    public LiveScene Restart(LiveScene s, SceneData saved)
    {
        int at = Scenes.IndexOf(s);
        Unload(s);
        var n = new LiveScene(this, s.path, saved.Name ?? s.name, SeedOf(s.path));
        Scenes.Insert(at < 0 ? Scenes.Count : at, n);
        n.Build(saved);
        Loaded(n);
        return n;
    }

    /// <summary>A scene of its own that is never loaded: not in <see cref="Scenes"/>, not updated, not saved. For objects
    /// the engine needs and no game sees (the editor view's camera).</summary>
    public LiveScene Offstage(string name) => new(this, "", name, 1);

    public LiveScene Scene(string path) { foreach (var s in Scenes) if (s.path == path) return s; return null; }

    void Loaded(LiveScene s)
    {
        Current = this;
        try { Game?.OnSceneLoaded(s); }
        catch (Exception e) { Error($"{Game.GetType().Name}.OnSceneLoaded threw {e.GetType().Name}: {e.Message}; the game keeps running", e); }
        if (SceneLoaded is { } told)
            foreach (var h in told.GetInvocationList())
                try { ((Action<LiveScene>)h)(s); } catch (Exception e) { CallbackThrew(h.Target, "Runtime.SceneLoaded", e); }
        SceneJoined(s);
    }

    /// <summary>A stable seed from the scene's path (FNV-1a), so each scene's random numbers repeat run to run.</summary>
    public static ulong SeedOf(string path)
    {
        ulong h = 14695981039346656037UL;
        foreach (char c in path ?? "") { h ^= c; h *= 1099511628211UL; }
        return h;
    }

    // ---- the game ----

    public void Boot(Game game)
    {
        Game = game;
        Current = this;
        if (game == null) return;
        game.runtime = this;
        if (!Playing) return;   // a stopped editor boots the game at Play
        try { game.Boot(); }
        catch (Exception e) { Error($"{game.GetType().Name}.Boot threw {e.GetType().Name}: {e.Message}", e); }
    }

    // ---- the loop ----

    /// <summary>One frame of <paramref name="realSeconds"/> wall-clock time (ignored in deterministic mode). Nothing
    /// happens while paused.</summary>
    public void Tick(double realSeconds)
    {
        float unscaled = Deterministic ? FrameStep : (float)Math.Min(realSeconds, 0.25);
        if (!Playing) { StoppedFrame(unscaled); return; }
        if (Paused) { Progress(); return; }
        RunFrame(unscaled * Speed, unscaled);
    }

    /// <summary>Runs <paramref name="frames"/> frames of <see cref="FrameStep"/> each, paused or not.</summary>
    public void Step(int frames = 1)
    {
        for (int i = 0; i < frames; i++) if (Playing) RunFrame(FrameStep * Speed, FrameStep); else StoppedFrame(FrameStep);
    }

    static readonly Kettle.Platform.Zone frameZone = Kettle.Platform.Profiler.Zone("game frame"), fixedZone = Kettle.Platform.Profiler.Zone("FixedUpdate"),
        updateZone = Kettle.Platform.Profiler.Zone("Update"), lateZone = Kettle.Platform.Profiler.Zone("LateUpdate"), systemsZone = Kettle.Platform.Profiler.Zone("systems"),
        coroutineZone = Kettle.Platform.Profiler.Zone("coroutines"),
        buildZone = Kettle.Platform.Profiler.Zone("scene build"), joinZone = Kettle.Platform.Profiler.Zone("scene joins (Awake, OnEnable)"),
        readZone = Kettle.Platform.Profiler.Zone("scene read");

    void RunFrame(float dt, float unscaled)
    {
        using var zone = frameZone.Begin();
        Current = this;
        LoadNamed();
        Progress();
        Frame++;
        Input.NewFrame(Frame);
        Seconds += dt;
        Time.frameCount = Frame;
        Time.time = Seconds;
        Time.deltaTime = dt;
        Time.unscaledDeltaTime = unscaled;
        Time.unscaledTime += unscaled;
        Time.timeScale = Speed;
        Time.SetFixedStep(FixedStep);
        var scenes = Scenes;
        for (int i = 0; i < scenes.Count; i++) scenes[i].StartPending();
        for (int i = 0; i < systems.Count; i++)
            using (systemZones[i].start.Begin())
                try { systems[i].FrameStart(dt); } catch (Exception e) when (Caught(systems[i], "FrameStart", e)) { }

        accumulator += dt;
        int steps = 0;
        Time.inFixedTimeStep = true;
        Time.deltaTime = FixedStep;
        while (accumulator >= FixedStep && steps < MaxFixedStepsPerFrame)
        {
            using var fixedScope = fixedZone.Begin();
            Time.time = Time.fixedTimeAsDouble = fixedSeconds;
            for (int i = 0; i < scenes.Count; i++) scenes[i].Run(Phase.FixedUpdate);
            for (int i = 0; i < systems.Count; i++)
                using (systemZones[i].step.Begin())
                    try { systems[i].FixedStep(FixedStep); } catch (Exception e) when (Caught(systems[i], "FixedStep", e)) { }
            accumulator -= FixedStep;
            fixedSeconds += FixedStep;
            steps++;
        }
        Time.time = Seconds;
        if (steps == MaxFixedStepsPerFrame && accumulator > FixedStep) accumulator = 0;   // too slow to catch up: drop time
        Time.inFixedTimeStep = false;
        Time.deltaTime = dt;

        using (updateZone.Begin()) for (int i = 0; i < scenes.Count; i++) scenes[i].Run(Phase.Update);
        using (coroutineZone.Begin()) for (int i = 0; i < scenes.Count; i++) scenes[i].RunCoroutines();
        using (lateZone.Begin()) for (int i = 0; i < scenes.Count; i++) scenes[i].Run(Phase.LateUpdate);
        for (int i = 0; i < scenes.Count; i++) scenes[i].EndFrame();
        MoveKept();
        using (systemsZone.Begin())
            for (int i = 0; i < systems.Count; i++)
                using (systemZones[i].end.Begin())
                    try { systems[i].FrameEnd(dt); } catch (Exception e) when (Caught(systems[i], "FrameEnd", e)) { }
    }

    /// <summary>Moves background loads along: builds the next section of each parsed scene.</summary>
    void Progress()
    {
        for (int i = loads.Count - 1; i >= 0; i--)
        {
            var l = loads[i];
            if (!l.Step(this)) continue;
            loads.Remove(l);
            if (l.Scene != null) { Scenes.Add(l.Scene); Loaded(l.Scene); }
        }
    }

    // ---- problems ----

    /// <summary>How many script callbacks are running inside one another (Awake making an object whose Awake...).</summary>
    internal int depth;
    /// <summary>More callbacks inside one another than any game means, or little stack left for another.</summary>
    internal bool TooDeep() => depth > 200 || !global::System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack();

    /// <summary>A component of this type, or null (said once) when its constructor or a field's initializer throws.</summary>
    internal Behaviour TryCreate(ComponentType type)
    {
        try { return type.Create(); }
        catch (Exception e)
        {
            var why = e is TargetInvocationException { InnerException: { } inner } ? inner : e;
            Error($"{type.Name} can't be made: {why.GetType().Name}: {why.Message}; its saved values are kept", why);
            return null;
        }
    }

    internal void Fault(Behaviour b, string phase, Exception e) =>
        Error($"{b} threw in {phase}: {e.GetType().Name}: {e.Message}; switched off, the game keeps running", e);

    /// <summary>A system (or game code it called: a UI listener, an input callback) threw during the frame: logged
    /// once as an error with where it came from, and the frame goes on with the next system. Always true (a filter, so
    /// the throw site's stack is intact for the log).</summary>
    bool Caught(IRuntimeSystem s, string phase, Exception e)
    {
        Error($"{s.GetType().Name}.{phase} threw {e.GetType().Name}: {e.Message}; the frame goes on", e);
        return true;
    }

    /// <summary>Game code called back from outside the behaviour phases threw (a listener on a UnityEvent):
    /// a behaviour that owns it is switched off, as a phase's throw does; the caller goes on with the next.</summary>
    public static void CallbackThrew(object owner, string what, Exception e)
    {
        if (owner is Behaviour { entity.scene.runtime: { } r } b && !b.faulted) { b.faulted = true; r.Fault(b, what, e); return; }
        if (Current is { } rt) rt.Error($"{owner?.GetType().Name ?? "a callback"} threw in {what}: {e.GetType().Name}: {e.Message}; the game keeps running", e);
        else Log.Error($"{what} threw {e.GetType().Name}: {e.Message}");
    }

    /// <summary>An error, logged once per text, with the innermost few frames of its stack the first time.</summary>
    internal void Error(string message, Exception e)
    {
        if (Problems.Contains(message)) return;
        Problems.Add(message);
        Log.Error(message);
        // where: the innermost few frames (the error's text stays one line, so repeats fold)
        if (e?.StackTrace is { } trace)
            Log.Info("  " + string.Join("\n  ", trace.Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(4).Select(l => l.Trim())));
    }

    internal void Warn(string message) => Problem(message);

    void Problem(string message)
    {
        if (Problems.Contains(message)) return;
        Problems.Add(message);
        Log.Warn(message);
    }

    // ---- statics (game code shouldn't keep game-wide state in them) ----

    List<(FieldInfo field, object value)> statics;

    /// <summary>Remembers every static field of the game's types, to warn when a restart leaves them changed.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "game assemblies are rooted in the player build")]
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "game assemblies are rooted in the player build")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "game assemblies are rooted in the player build")]
    public void WatchStatics(params Assembly[] gameAssemblies)
    {
        statics = new();
        foreach (var a in gameAssemblies)
            foreach (var t in a.GetTypes())
            {
                if (t.IsGenericTypeDefinition) continue;
                foreach (var f in t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (f.IsLiteral || f.Name.Contains('<') || t.Name.Contains('<')) continue;
                    // reading one runs the class's static initializer, which is the game's code
                    try { statics.Add((f, f.GetValue(null))); }
                    catch (Exception e) { Error($"{t.Name}'s statics can't be set up: {(e.InnerException ?? e).Message}", e.InnerException ?? e); break; }
                }
            }
    }

    /// <summary>Static fields that differ from when <see cref="WatchStatics"/> ran (value, or which object).</summary>
    public List<string> ChangedStatics()
    {
        var list = new List<string>();
        if (statics == null) return list;
        foreach (var (f, was) in statics)
        {
            object now;
            try { now = f.GetValue(null); } catch (Exception e) when (e is TypeInitializationException or TargetInvocationException) { continue; }
            bool same = was is null ? now is null : (f.FieldType.IsValueType || was is string) ? was.Equals(now) : ReferenceEquals(was, now);
            if (!same) list.Add($"{f.DeclaringType.Name}.{f.Name}");
        }
        return list;
    }

    /// <summary>`restart game`: every scene rebuilt from saved data and Boot run again. Warns about statics a
    /// restart can't reset.</summary>
    public void RestartGame(Func<string, SceneData> saved)
    {
        foreach (var name in ChangedStatics())
            Problem($"static {name} changed while playing; a restart can't reset it (keep game state on objects or the Game)");
        var paths = Scenes.Select(s => s.path).ToList();
        foreach (var s in Scenes.ToList()) Unload(s);
        accumulator = 0;
        depth = 0;
        if (Game != null) Boot(Game);
        foreach (var p in paths) Load(saved(p), p);
    }
}

/// <summary>A scene loading in sections (see <see cref="Runtime.LoadInSections"/>).</summary>
public sealed class SceneLoad
{
    public readonly string Path;
    readonly Task<SceneData> parse;
    readonly int perFrame;
    readonly ulong seed;
    List<ObjectData> order;
    readonly List<(Entity, ObjectData)> made = new();
    public LiveScene Scene { get; private set; }
    public int Sections { get; private set; }
    public bool Done { get; private set; }
    public string Error { get; private set; }
    public float Progress => order == null ? 0 : (float)made.Count / Math.Max(1, order.Count);

    internal SceneLoad(string path, Task<SceneData> parse, int perFrame, ulong seed) { Path = path; this.parse = parse; this.perFrame = perFrame; this.seed = seed; }

    /// <summary>Builds one section; true when finished (or failed).</summary>
    internal bool Step(Runtime r)
    {
        if (!parse.IsCompleted) return false;
        try { return Build(r); }
        catch (Exception e)
        {
            // half a scene isn't loaded: the game keeps the ones it has
            Error = e.Message;
            Scene = null;
            r.Error($"{Path}: {e.GetType().Name}: {e.Message}; the scene isn't loaded", e);
            return Done = true;
        }
    }

    bool Build(Runtime r)
    {
        if (parse.IsFaulted) { Error = parse.Exception?.InnerException?.Message ?? "failed"; Log.Error($"{Path}: {Error}"); Done = true; return true; }
        var data = parse.Result;
        if (order == null) { order = data.DepthFirst().ToList(); Scene = new LiveScene(r, Path, data.Name ?? Path, seed); }
        int end = Math.Min(order.Count, made.Count + perFrame);
        for (int i = made.Count; i < end; i++) made.Add((Scene.Make(order[i]), order[i]));
        Sections++;
        if (made.Count < order.Count) return false;
        Scene.Finish(made);
        Done = true;
        return true;
    }
}
