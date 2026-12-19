namespace Kettle;

// Prefabs referenced from fields (Unity's `public GameObject playerPrefab`): a field saved as the path of a prefab
// file (`…prefab.json`) holds the prefab's root as a template object. Templates are built once per runtime in a scene
// of their own that never runs, draws or is searched: their fields are set, but nothing wakes (as a Unity prefab
// asset). Instantiate copies one into the active scene.
public sealed partial class Runtime
{
    /// <summary>Reads a prefab file by its path in the project (the host sets it; null: none are read).</summary>
    public Func<string, SceneData> FindPrefab;

    LiveScene prefabs;
    readonly Dictionary<string, Entity> prefabRoots = new(StringComparer.Ordinal);

    /// <summary>Whether a saved string names a prefab file.</summary>
    public static bool IsPrefabPath(string s) => s != null && s.EndsWith(".prefab.json", StringComparison.OrdinalIgnoreCase);

    /// <summary>The template object of the prefab at <paramref name="path"/> (built the first time), or null if the
    /// host can't read it.</summary>
    public Entity Prefab(string path)
    {
        if (path == null) return null;
        if (prefabRoots.TryGetValue(path, out var root)) return root;
        SceneData data;
        try { data = FindPrefab?.Invoke(path); }
        catch (Exception e) when (e is IOException or FormatException or UnauthorizedAccessException) { Warn($"prefab {path}: {e.Message}"); data = null; }
        if (data == null)
        {
            Warn($"no prefab {path}" + (FindPrefab == null ? " (this host reads none)" : ""));
            prefabRoots[path] = null;
            return null;
        }
        prefabs ??= new LiveScene(this, "(prefabs)", "(prefabs)", 1) { holdsPrefabs = true };
        root = prefabs.Template(data, path);
        prefabRoots[path] = root;
        return root;
    }
}

public sealed partial class LiveScene
{
    /// <summary>The runtime's scene of prefab templates: never run, drawn or searched.</summary>
    public bool holdsPrefabs { get; internal set; }
    readonly Dictionary<Entity, string> templatePaths = new();

    /// <summary>The prefab file a template object was built from (null for any other object).</summary>
    public string PrefabPath(Entity e) => holdsPrefabs && templatePaths.TryGetValue(e, out var p) ? p : null;

    internal Entity Template(SceneData data, string path)
    {
        var made = new List<(Entity e, ObjectData o)>(data.Count);
        foreach (var o in data.DepthFirst())
        {
            if (entities.ContainsKey(o.Id)) { runtime.Warn($"prefab {path}: object {o.Id} is already in another prefab (skipped)"); continue; }
            made.Add((Make(o), o));
        }
        if (made.Count == 0) return null;
        foreach (var (e, o) in made)
            foreach (var c in o.Components) { var b = e.GetComponent(c.Id); if (b != null) ApplySaved(b, c); }
        templatePaths[made[0].e] = path;
        return made[0].e;
    }
}
