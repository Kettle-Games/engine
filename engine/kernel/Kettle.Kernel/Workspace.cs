namespace Kettle.Kernel;

/// <summary>An open scene: its saved data and whether it differs from its file.</summary>
public sealed class SceneDoc
{
    public string Path;          // relative to the project, '/' separators
    public SceneData Data;
    public bool Dirty;
    /// <summary>Its file as this workspace last read or wrote it (size, time, and the content's hash; no hash: never):
    /// a save that finds another there keeps a copy of it first.</summary>
    internal (long Size, long Time, string Hash) OnDisk;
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
        byte[] bytes = Disk.Read(Abs(path), path);
        var data = SceneFormat.Read(bytes, Abs(path), report);
        foreach (var r in report.Repairs) Log.Warn(r);
        // a file it uses was moved outside the editor: the stored path is refreshed on the next save
        bool stale = Root != null && StaleAssetPath(data);
        d = new SceneDoc { Path = path, Data = data, Dirty = report.Repairs.Count > 0 || stale };
        Scenes[path] = d;
        order.Add(path); OpenVersion++;
        Saw(d, bytes);
        return d;
    }

    /// <summary>Notes the scene's file as it is now: <paramref name="bytes"/> were just read from it or written to it.</summary>
    internal void Saw(SceneDoc d, byte[] bytes)
    {
        var info = new FileInfo(Abs(d.Path));
        d.OnDisk = info.Exists ? (info.Length, info.LastWriteTimeUtc.Ticks, FileVersions.Hash(bytes)) : default;
    }

    /// <summary>Before a save replaces a scene's file: if another program changed it since this workspace read or wrote it
    /// (git, a second Kettle), a copy of it is kept.</summary>
    void KeepIfChanged(SceneDoc d, byte[] writing)
    {
        var info = new FileInfo(Abs(d.Path));
        if (!info.Exists || (d.OnDisk.Hash != null && info.Length == d.OnDisk.Size && info.LastWriteTimeUtc.Ticks == d.OnDisk.Time)) return;
        byte[] there = Disk.Read(Abs(d.Path), d.Path);
        if (there.AsSpan().SequenceEqual(writing) || FileVersions.Hash(there) == d.OnDisk.Hash) return;
        string kept = Disk.KeepAside(Root, d.Path, there);
        Log.Warn($"{d.Path} was changed by another program while it was open here with edits: this save replaces it{(kept == null ? "" : $"; the other version is {kept}")}");
    }

    /// <summary>A scene's file moved: the open scene goes with it.</summary>
    internal void Renamed(string from, string to)
    {
        if (!Scenes.Remove(from, out var doc)) return;
        doc.Path = to;
        Scenes[to] = doc;
        int at = order.IndexOf(from);
        if (at >= 0) order[at] = to;
        OpenVersion++;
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
    /// any is written (the history notes the save first, so a save cut short is known as one). A file that can't be
    /// written throws <see cref="CommandError"/>; everything then still counts as changed, and the next save writes it
    /// all (the history's note of this one stays unfinished, as for a save cut short).</summary>
    public int Save(Action<IReadOnlyList<(string path, string text)>> before = null)
    {
        var texts = new List<(string path, string text)>();
        foreach (var d in Scenes.Values)
            if (d.Dirty) texts.Add((d.Path, SceneFormat.Write(d.Data, Files.PathOf)));
        before?.Invoke(texts);
        foreach (var (path, text) in texts)
        {
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(text);
            KeepIfChanged(Scenes[path], bytes);
            Disk.Write(Abs(path), bytes, path);
            Saw(Scenes[path], bytes);
        }
        int n = texts.Count;
        if (Files.Dirty) { Files.Save(); n++; }
        foreach (var (path, _) in texts) Scenes[path].Dirty = false;
        return n;
    }
}
