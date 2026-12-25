using System.Reflection;

namespace Kettle;

public enum LoadSceneMode { Single, Additive }

/// <summary>When Unity calls a <see cref="RuntimeInitializeOnLoadMethodAttribute"/> method; Kettle keeps the order:
/// the first four before the first scene loads, AfterSceneLoad once it has (after its Awake and OnEnable, before Start).</summary>
public enum RuntimeInitializeLoadType { AfterSceneLoad, BeforeSceneLoad, AfterAssembliesLoaded, BeforeSplashScreen, SubsystemRegistration }

/// <summary>A static method the runtime calls once when the game's code is loaded (see <see cref="Runtime.InitializeOnLoad"/>).</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RuntimeInitializeOnLoadMethodAttribute : Attribute
{
    public RuntimeInitializeLoadType loadType { get; }
    public RuntimeInitializeOnLoadMethodAttribute() : this(RuntimeInitializeLoadType.AfterSceneLoad) { }
    public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType loadType) { this.loadType = loadType; }
}

/// <summary>
/// Unity's SceneManager for code with no object of its own (statics, ScriptableObjects): the running game's active
/// scene, the loaded scenes, loading by name and the load events. "The running game" is the runtime that last ran
/// a frame or loaded a scene (<see cref="Runtime.Current"/>); a behaviour should use its own <c>scene</c>.
/// </summary>
public static class SceneManager
{
    /// <summary>A scene finished loading (built, Awake and OnEnable run).</summary>
    public static event Action<LiveScene, LoadSceneMode> sceneLoaded;
    public static event Action<LiveScene> sceneUnloaded;
    public static event Action<LiveScene, LiveScene> activeSceneChanged;

    static SceneManager() => ScriptHandlers.Owner(a =>
    {
        sceneLoaded = ScriptHandlers.Without(sceneLoaded, a);
        sceneUnloaded = ScriptHandlers.Without(sceneUnloaded, a);
        activeSceneChanged = ScriptHandlers.Without(activeSceneChanged, a);
    });

    /// <summary>The active scene; before any scene has loaded, the persistent one (so objects made by a
    /// BeforeSceneLoad method have somewhere to be).</summary>
    public static LiveScene GetActiveScene() => Runtime.Current is { } r ? r.ActiveScene ?? r.PersistentScene : null;
    public static bool SetActiveScene(LiveScene scene)
    {
        if (scene == null || !scene.IsValid()) return false;
        scene.runtime.ActiveScene = scene;
        return true;
    }
    public static int sceneCount => Runtime.Current?.LoadedSceneCount ?? 0;
    public static int loadedSceneCount => sceneCount;
    public static LiveScene GetSceneAt(int index) => Runtime.Current.LoadedSceneAt(index);
    /// <summary>Moves a top-level object to another loaded scene, at the next point between phases.</summary>
    public static void MoveGameObjectToScene(Entity e, LiveScene scene) { if (e?.scene != null && scene != null) e.scene.runtime.Move(e, scene); }
    public static LiveScene GetSceneByName(string name)
    {
        var r = Runtime.Current;
        if (r != null) foreach (var s in r.Scenes) if (s.name == name || Runtime.SceneName(s.path) == name) return s;
        return null;
    }

    /// <summary>Loads a scene by name (or path) at the start of the next frame, as Unity does; Single unloads the
    /// others first.</summary>
    public static void LoadScene(string name, LoadSceneMode mode = LoadSceneMode.Single) => Runtime.Current?.LoadByName(name, mode);
    public static void UnloadSceneAsync(LiveScene scene) { if (scene != null && scene.IsValid()) scene.runtime.UnloadLater(scene); }

    internal static void Loaded(LiveScene s, LoadSceneMode mode) 
    {
        // each handler on its own: one that throws doesn't keep the scene, or the others, from going on
        if (sceneLoaded is { } told)
            foreach (var h in told.GetInvocationList())
                try { ((Action<LiveScene, LoadSceneMode>)h)(s, mode); } catch (Exception e) { Runtime.CallbackThrew(h.Target, "SceneManager.sceneLoaded", e); }
    }
    internal static void Unloaded(LiveScene s) 
    {
        if (sceneUnloaded is { } told)
            foreach (var h in told.GetInvocationList())
                try { ((Action<LiveScene>)h)(s); } catch (Exception e) { Runtime.CallbackThrew(h.Target, "SceneManager.sceneUnloaded", e); }
    }
    internal static void ActiveChanged(LiveScene from, LiveScene to) 
    {
        if (activeSceneChanged is { } told)
            foreach (var h in told.GetInvocationList())
                try { ((Action<LiveScene, LiveScene>)h)(from, to); } catch (Exception e) { Runtime.CallbackThrew(h.Target, "SceneManager.activeSceneChanged", e); }
    }
}

public sealed partial class Runtime
{
    /// <summary>The runtime that last ran a frame, loaded a scene or booted (what static Unity-style code reaches).</summary>
    public static Runtime Current { get; private set; }

    LiveScene active;
    /// <summary>Where objects made by code with no scene of its own go: the one set, else the first loaded.</summary>
    public LiveScene ActiveScene
    {
        get
        {
            if (active != null && active != persistent && Scenes.Contains(active)) return active;
            for (int i = 0; i < Scenes.Count; i++) if (Scenes[i] != persistent) return Scenes[i];
            return null;
        }
        set
        {
            var was = ActiveScene;
            active = value;
            if (was != ActiveScene) SceneManager.ActiveChanged(was, ActiveScene);
        }
    }

    /// <summary>Reads a scene by its name or path for <see cref="SceneManager.LoadScene"/>: the host sets it (the player
    /// reads the project's scenes). Returns the scene's path and data, or null if there's no such scene.</summary>
    public Func<string, (string path, SceneData data)?> FindScene;

    readonly List<(string name, LoadSceneMode mode)> byName = new();
    readonly List<LiveScene> unloadLater = new();
    LoadSceneMode loadingMode = LoadSceneMode.Single;

    internal void LoadByName(string name, LoadSceneMode mode) => byName.Add((name, mode));
    internal void UnloadLater(LiveScene s) { if (!unloadLater.Contains(s)) unloadLater.Add(s); }

    /// <summary>"scenes/Town.scene.json" → "Town".</summary>
    public static string SceneName(string path)
    {
        string f = Path.GetFileName(path ?? "");
        int dot = f.IndexOf('.');
        return dot < 0 ? f : f[..dot];
    }

    void LoadNamed()
    {
        MoveKept();
        for (int i = 0; i < unloadLater.Count; i++) if (Scenes.Contains(unloadLater[i])) Unload(unloadLater[i]);
        unloadLater.Clear();
        if (byName.Count == 0) return;
        // each is taken off the list first (one that fails isn't tried again every frame); scenes that load one another as
        // they wake go on at the next frame
        for (int loaded = 0; loaded < 16 && byName.Count > 0; loaded++)
        {
            var (name, mode) = byName[0];
            byName.RemoveAt(0);
            (string path, SceneData data)? found;
            try { using (readZone.Begin()) found = FindScene?.Invoke(name); }
            catch (Exception e) { Error($"scene {name} can't be read: {e.Message}; the game stays where it is", e); continue; }
            if (found is not { } f) { Problem($"no scene called {name} to load" + (FindScene == null ? " (this host reads none)" : "")); continue; }
            ReadAhead(f.data);   // started before the old scenes unload (Load starts what's left)
            if (mode == LoadSceneMode.Single) foreach (var s in Scenes.ToList()) if (s != persistent) Unload(s);
            loadingMode = mode;
            LiveScene made;
            try { made = Load(f.data, f.path); }
            catch (Exception e) { Error($"scene {name} didn't load: {e.GetType().Name}: {e.Message}", e); loadingMode = LoadSceneMode.Single; continue; }
            if (mode == LoadSceneMode.Single) active = made;
            loadingMode = LoadSceneMode.Single;
        }
    }

    // ---- RuntimeInitializeOnLoadMethod ----

    readonly List<MethodInfo> afterSceneLoad = new();

    /// <summary>Runs the game code's [RuntimeInitializeOnLoadMethod] statics: every kind but AfterSceneLoad now (call it
    /// before the first scene loads), AfterSceneLoad once the next scene has loaded. Returns how many it found.</summary>
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "the game's own types are kept")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "the game's own types are kept")]
    public int InitializeOnLoad(Assembly game)
    {
        Current = this;
        var found = new List<(MethodInfo m, RuntimeInitializeLoadType when)>();
        foreach (var t in game.GetTypes())
            foreach (var m in t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if (m.GetCustomAttribute<RuntimeInitializeOnLoadMethodAttribute>() is { } a && m.GetParameters().Length == 0 && !m.ContainsGenericParameters)
                    found.Add((m, a.loadType));
        foreach (var when in new[] { RuntimeInitializeLoadType.SubsystemRegistration, RuntimeInitializeLoadType.AfterAssembliesLoaded,
                                     RuntimeInitializeLoadType.BeforeSplashScreen, RuntimeInitializeLoadType.BeforeSceneLoad })
            foreach (var (m, w) in found) if (w == when) Call(m);
        foreach (var (m, w) in found) if (w == RuntimeInitializeLoadType.AfterSceneLoad) afterSceneLoad.Add(m);
        return found.Count;
    }

    void Call(MethodInfo m)
    {
        try { m.Invoke(null, null); }
        catch (TargetInvocationException e) { Problem($"{m.DeclaringType?.Name}.{m.Name} threw {e.InnerException?.GetType().Name}: {e.InnerException?.Message}"); }
    }

    void SceneJoined(LiveScene s)
    {
        Current = this;
        SceneManager.Loaded(s, LoadedSceneCount == 1 ? LoadSceneMode.Single : loadingMode);
        if (afterSceneLoad.Count == 0) return;
        var now = afterSceneLoad.ToArray();
        afterSceneLoad.Clear();
        foreach (var m in now) Call(m);
    }
}
