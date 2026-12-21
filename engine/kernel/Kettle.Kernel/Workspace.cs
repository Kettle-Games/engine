namespace Kettle.Kernel;

/// <summary>An open scene: its saved data and whether it differs from its file.</summary>
public sealed class SceneDoc
{
    public string Path;          // relative to the project, '/' separators
    public SceneData Data;
    public bool Dirty;
}

/// <summary>What the kernel's commands edit: the project's open scenes and its file index. Saved data only; the live
/// game is derived from it (the live bridge, milestone 3).</summary>
public sealed class Workspace
{
    public readonly string Root;                  // project folder, or null for an in-memory workspace
    public readonly Dictionary<string, SceneDoc> Scenes = new();
    readonly List<string> order = new();
    /// <summary>The open scenes' paths, in the order they were opened.</summary>
    public IReadOnlyList<string> OpenScenes => order;
    /// <summary>Goes up when a scene opens or closes (shells cache on it).</summary>
    public int OpenVersion { get; private set; }
    public readonly FileIndex Files;
    /// <summary>Versions of project files kept for undo across changes made outside Kettle (null: in memory).</summary>
    public FileVersions Versions;

    public Workspace(string root)
    {
        Root = root == null ? null : System.IO.Path.GetFullPath(root);
        Files = new FileIndex(Root);
    }

    public SceneDoc Scene(string path)
        => path != null && Scenes.TryGetValue(path, out var d) ? d : throw new CommandError($"scene {path ?? "(none)"} isn't open");

    public SceneDoc Open(string path)
    {
        if (Scenes.TryGetValue(path, out var d)) return d;
        var report = new SceneFormat.ReadReport();
        var data = SceneFormat.Load(Abs(path), report);
        foreach (var r in report.Repairs) Log.Warn(r);
        // a file it uses was moved outside the editor: the stored path is refreshed on the next save
        bool stale = Root != null && StaleAssetPath(data);
        d = new SceneDoc { Path = path, Data = data, Dirty = report.Repairs.Count > 0 || stale };
        Scenes[path] = d;
        order.Add(path); OpenVersion++;
        return d;
    }

    /// <summary>Adds an in-memory scene (checks, new scenes before their first save).</summary>
    public SceneDoc Add(string path, SceneData data)
    {
        var d = new SceneDoc { Path = path, Data = data, Dirty = true };
        if (Scenes.TryAdd(path, d)) { order.Add(path); OpenVersion++; } else Scenes[path] = d;
        return d;
    }

    /// <summary>Takes a scene out of the open set (its data is dropped: save it first if it changed).</summary>
    internal void Close(string path)
    {
        if (!Scenes.Remove(path)) throw new CommandError($"scene {path} isn't open");
        order.Remove(path); OpenVersion++;
    }

    /// <summary>Whether a file reference in <paramref name="data"/> names a path the file index no longer has for its ID.</summary>
    bool StaleAssetPath(SceneData data)
    {
        bool Stale(Value v)
        {
            if (v == null) return false;
            if (v.IsAsset) return Files.PathOf(v.AssetId) is { } p && p != v.AssetPath;
            if (v.Kind is not (ValueKind.Array or ValueKind.Object)) return false;
            for (int i = 0; i < v.Count; i++) if (Stale(v[i])) return true;
            return false;
        }
        foreach (var o in data.Objects) foreach (var c in o.Components) foreach (var f in c.Fields) if (Stale(f.Value)) return true;
        return false;
    }

    public string Abs(string relative) => Root == null ? throw new CommandError("this workspace has no folder") : System.IO.Path.Combine(Root, relative);

    public bool UsesComponentId(string scene, ObjectId id) => Scene(scene).Data.UsesComponentId(id);

    /// <summary>Writes every changed scene and the file index. <paramref name="before"/> sees each scene's text before
    /// any is written (the history notes the save first, so a save cut short is known as one).</summary>
    public int Save(Action<IReadOnlyList<(string path, string text)>> before = null)
    {
        var texts = new List<(string path, string text)>();
        foreach (var d in Scenes.Values)
            if (d.Dirty) texts.Add((d.Path, SceneFormat.Write(d.Data, Files.PathOf)));
        before?.Invoke(texts);
        foreach (var (path, text) in texts)
        {
            string abs = Abs(path);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(abs)!);
            AtomicFile.Write(abs, text);
            Scenes[path].Dirty = false;
        }
        int n = texts.Count;
        if (Files.Dirty) { Files.Save(); n++; }
        return n;
    }
}
