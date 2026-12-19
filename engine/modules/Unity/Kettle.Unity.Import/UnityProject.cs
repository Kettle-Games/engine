namespace Kettle.Unity.Import;

/// <summary>A reference as Unity writes it: <c>{fileID: …, guid: …, type: …}</c>. No GUID means "in this file".</summary>
public readonly record struct UnityRef(long FileId, string Guid)
{
    public bool IsNone => FileId == 0;
    public bool Local => string.IsNullOrEmpty(Guid);
    /// <summary>Unity's built-in resources (meshes such as the cube) and its default resources.</summary>
    public bool BuiltIn => Guid is "0000000000000000e000000000000000" or "0000000000000000f000000000000000";

    public static UnityRef Of(YNode n) => n == null ? default : new(n["fileID"]?.Long() ?? 0, n["guid"]?.Text);
}

/// <summary>
/// A Unity project read in place: every <c>.meta</c> under Assets (and Packages) gives an asset's GUID, and files are
/// read once and kept. Nothing here writes to the project.
/// </summary>
public sealed class UnityProject
{
    public readonly string Root;
    readonly Dictionary<string, string> pathOf = new(StringComparer.Ordinal);
    readonly Dictionary<string, UnityFile> files = new(StringComparer.Ordinal);

    public UnityProject(string root)
    {
        Root = Path.GetFullPath(root);
        if (!Directory.Exists(Path.Combine(Root, "Assets"))) throw new DirectoryNotFoundException($"{root}: not a Unity project (no Assets folder)");
        foreach (var dir in new[] { "Assets", "Packages" })
        {
            var at = Path.Combine(Root, dir);
            if (!Directory.Exists(at)) continue;
            foreach (var meta in Directory.EnumerateFiles(at, "*.meta", SearchOption.AllDirectories))
            {
                string guid = GuidOf(meta);
                if (guid != null) pathOf.TryAdd(guid, Path.GetRelativePath(Root, meta[..^5]).Replace('\\', '/'));
            }
        }
    }

    public int AssetCount => pathOf.Count;

    /// <summary>The scenes in the build (ProjectSettings/EditorBuildSettings.asset), in order, switched-off ones left out.</summary>
    public List<string> BuildScenes()
    {
        var list = new List<string>();
        string settings = Path.Combine(Root, "ProjectSettings", "EditorBuildSettings.asset");
        if (!System.IO.File.Exists(settings) || !UnityFile.IsText(settings)) return list;
        foreach (var o in UnityYaml.ReadFile(settings))
            if (o.Body["m_Scenes"] is YSeq scenes)
                foreach (var sc in scenes.Items)
                    if (sc["enabled"]?.Int(1) != 0 && sc["path"]?.Text is string path && path.Length > 0) list.Add(path);
        return list;
    }

    static string GuidOf(string meta)
    {
        foreach (var line in System.IO.File.ReadLines(meta))
            if (line.StartsWith("guid: ", StringComparison.Ordinal)) return line[6..].Trim();
        return null;
    }

    /// <summary>The asset's path relative to the project ("Assets/…"), or null.</summary>
    public string PathOf(string guid) => guid != null && pathOf.TryGetValue(guid, out var p) ? p : null;
    public string FullPath(string relative) => Path.Combine(Root, relative);

    public string GuidOfPath(string relative)
    {
        foreach (var kv in pathOf) if (kv.Value == relative) return kv.Key;
        return null;
    }

    /// <summary>The asset as Unity YAML (null if it isn't text: a binary asset, an image, a model file).</summary>
    public UnityFile File(string guid)
    {
        if (guid == null) return null;
        if (files.TryGetValue(guid, out var f)) return f;
        string rel = PathOf(guid);
        f = rel == null ? null : UnityFile.TryRead(FullPath(rel), rel, guid);
        files[guid] = f;
        return f;
    }

    public UnityFile FileAt(string relative)
    {
        string guid = GuidOfPath(relative);
        if (guid != null) return File(guid);
        return UnityFile.TryRead(FullPath(relative), relative, null);
    }

    /// <summary>The object a reference points at (in <paramref name="from"/> when it carries no GUID).</summary>
    public UnityObject Resolve(UnityRef r, UnityFile from)
    {
        if (r.IsNone) return null;
        var f = r.Local ? from : File(r.Guid);
        return f?.Get(r.FileId);
    }
}

/// <summary>One text-serialized Unity file: its objects by fileID, in file order.</summary>
public sealed class UnityFile
{
    public readonly string Path, Guid;
    public readonly List<UnityObject> Objects;
    readonly Dictionary<long, UnityObject> byId = new();

    public UnityFile(string path, string guid, List<UnityObject> objects)
    {
        Path = path; Guid = guid; Objects = objects;
        foreach (var o in objects) byId[o.FileId] = o;
    }

    public UnityObject Get(long fileId) => byId.TryGetValue(fileId, out var o) ? o : null;

    public static bool IsText(string fullPath)
    {
        try
        {
            using var s = System.IO.File.OpenRead(fullPath);
            Span<byte> head = stackalloc byte[5];
            return s.Read(head) == 5 && head.SequenceEqual("%YAML"u8);
        }
        catch (IOException) { return false; }
    }

    /// <summary>The file's objects if it is Unity's YAML or its binary serialized format (null for images, models, …).</summary>
    public static UnityFile TryRead(string fullPath, string relative, string guid)
    {
        if (!System.IO.File.Exists(fullPath)) return null;
        if (IsText(fullPath)) return new UnityFile(relative, guid, UnityYaml.ReadFile(fullPath));
        string ext = System.IO.Path.GetExtension(fullPath).ToLowerInvariant();
        if (ext is not (".asset" or ".unity" or ".prefab" or ".mat")) return null;
        var bytes = System.IO.File.ReadAllBytes(fullPath);
        return UnityBinary.Is(bytes) ? new UnityFile(relative, guid, UnityBinary.Read(bytes, relative)) : null;
    }
}
