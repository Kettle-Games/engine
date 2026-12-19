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
    public readonly FileIndex Files;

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
        d = new SceneDoc { Path = path, Data = data, Dirty = report.Repairs.Count > 0 };
        Scenes[path] = d;
        return d;
    }

    /// <summary>Adds an in-memory scene (checks, new scenes before their first save).</summary>
    public SceneDoc Add(string path, SceneData data)
    {
        var d = new SceneDoc { Path = path, Data = data, Dirty = true };
        Scenes[path] = d;
        return d;
    }

    public string Abs(string relative) => Root == null ? throw new CommandError("this workspace has no folder") : System.IO.Path.Combine(Root, relative);

    public bool UsesComponentId(string scene, ObjectId id)
    {
        foreach (var o in Scene(scene).Data.Objects)
            foreach (var c in o.Components) if (c.Id == id) return true;
        return false;
    }

    /// <summary>Writes every changed scene and the file index.</summary>
    public int Save()
    {
        int n = 0;
        foreach (var d in Scenes.Values)
        {
            if (!d.Dirty) continue;
            SceneFormat.Save(d.Data, Abs(d.Path), Files.PathOf);
            d.Dirty = false;
            n++;
        }
        if (Files.Dirty) { Files.Save(); n++; }
        return n;
    }
}
