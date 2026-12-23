namespace Kettle;

/// <summary>A module's part of the loop (physics, audio): one per runtime, called at fixed points of each frame.
/// Components find theirs with <see cref="Runtime.System{T}"/>. Calls must not allocate.</summary>
public interface IRuntimeSystem
{
    /// <summary>At the start of each frame that runs, after Start and before the fixed steps and Update (UI input is
    /// handled here, as Unity's EventSystem does before scripts' Update).</summary>
    void FrameStart(float dt) { }
    /// <summary>After every behaviour's FixedUpdate, once per fixed step (physics steps here, as in Unity).</summary>
    void FixedStep(float dt) { }
    /// <summary>After LateUpdate, once per frame that ran (audio follows its listener and sources here).</summary>
    void FrameEnd(float dt) { }
    /// <summary>A command wrote a live field, or moved an object to a new parent (field "parent"). Scripts' own writes
    /// aren't reported.</summary>
    void FieldWritten(Behaviour b, string field) { }
    /// <summary>An object is about to leave its parent for another (a script's SetParent, or a command); once it has,
    /// <see cref="FieldWritten"/> says "parent".</summary>
    void Reparenting(Entity e) { }
    /// <summary>A scene left the runtime (its components were already disabled and destroyed).</summary>
    void SceneUnloaded(LiveScene scene) { }
    /// <summary>The runtime is done (its scenes unloaded): a system that is some static's current one lets go of it, or it
    /// would keep the game, and through it the scripts' code.</summary>
    void RuntimeDone() { }
    /// <summary>Stop or Play: edits made for now (Live edit off) go back to how they were, as asset fields do.</summary>
    void PutBackForNow() { }
    /// <summary>What the system holds, as named counts (a long run's census: anything that only grows is a leak).</summary>
    void Census(Action<string, long> add) { }
}

public sealed partial class Runtime
{
    readonly List<IRuntimeSystem> systems = new();
    // each system's zones, made as it's added: its frame start, fixed step and frame end
    readonly List<(Kettle.Platform.Zone start, Kettle.Platform.Zone step, Kettle.Platform.Zone end)> systemZones = new();

    public IReadOnlyList<IRuntimeSystem> Systems => systems;

    /// <summary>Adds a module's system (once per type).</summary>
    public T Add<T>(T system) where T : class, IRuntimeSystem
    {
        var had = System<T>();
        if (had != null) return had;
        systems.Add(system);
        string name = system.GetType().Name;
        systemZones.Add((Kettle.Platform.Profiler.Named(name + " frame start"), Kettle.Platform.Profiler.Named(name + " fixed step"),
            Kettle.Platform.Profiler.Named(name + " frame end")));
        return system;
    }

    internal void Written(Behaviour b, string field)
    {
        for (int i = 0; i < systems.Count; i++) 
            try { systems[i].FieldWritten(b, field); } catch (Exception e) when (Caught(systems[i], "FieldWritten", e)) { }
    }

    void SystemsDone()
    {
        for (int i = 0; i < systems.Count; i++)
            try { systems[i].RuntimeDone(); } catch (Exception e) when (Caught(systems[i], "RuntimeDone", e)) { }
    }

    internal void Reparenting(Entity e)
    {
        for (int i = 0; i < systems.Count; i++)
            try { systems[i].Reparenting(e); } catch (Exception x) when (Caught(systems[i], "Reparenting", x)) { }
    }

    public T System<T>() where T : class, IRuntimeSystem
    {
        for (int i = 0; i < systems.Count; i++) if (systems[i] is T t) return t;
        return null;
    }
}

public sealed partial class Runtime
{
    /// <summary>A census of what the runtime holds, for a long run to watch (anything that only grows is a leak):
    /// each scene's objects, behaviours, coroutines and pending destroys, the caches, then each system's own counts.</summary>
    public void Census(Action<string, long> add)
    {
        long objects = 0, behaviourCount = 0, coroutineCount = 0, later = 0;
        foreach (var s in Scenes) { objects += s.Count; behaviourCount += s.BehaviourCount; coroutineCount += s.CoroutineCount; later += s.DestroyLaterCount; }
        add("scenes", Scenes.Count);
        add("objects", objects);
        add("behaviours", behaviourCount);
        add("coroutines", coroutineCount);
        add("destroy later", later);
        add("assets", assets.Count);
        add("prefabs", prefabRoots.Count);
        add("problems", Problems.Count);
        foreach (var s in systems) s.Census(add);
    }
}
