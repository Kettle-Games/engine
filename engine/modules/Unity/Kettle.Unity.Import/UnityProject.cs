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

    /// <param name="packageRoots">Folders holding git-sourced packages by name, searched before
    /// <see cref="PackagesVariable"/>'s (<c>kettle convert-unity --packages</c>).</param>
    public UnityProject(string root, IEnumerable<string> packageRoots = null)
    {
        Root = Path.GetFullPath(root);
        extraRoots = packageRoots?.Where(r => !string.IsNullOrWhiteSpace(r)).Select(Path.GetFullPath).ToArray() ?? Array.Empty<string>();
        if (!Directory.Exists(Path.Combine(Root, "Assets"))) throw new DirectoryNotFoundException($"{root}: not a Unity project (no Assets folder)");
        foreach (var dir in new[] { "Assets", "Packages" })
        {
            foreach (var meta in ProjectFiles.Under(Path.Combine(Root, dir), "*.meta"))
            {
                string guid = GuidOf(meta);
                if (guid != null) pathOf.TryAdd(guid, Path.GetRelativePath(Root, meta[..^5]).Replace('\\', '/'));
            }
        }
        foreach (var (name, dir) in PackageFolders())
        {
            packages["Packages/" + name] = dir;
            foreach (var meta in ProjectFiles.Under(dir, "*.meta"))
            {
                string guid = GuidOf(meta);
                if (guid != null) pathOf.TryAdd(guid, "Packages/" + name + "/" + Path.GetRelativePath(dir, meta[..^5]).Replace('\\', '/'));
            }
        }
    }

    // "Packages/<name>" → where the package's files are, for packages that aren't in the project's own folder
    readonly Dictionary<string, string> packages = new(StringComparer.Ordinal);
    readonly string[] extraRoots;

    /// <summary>Environment variable: folders holding Unity packages by name (a clone of a package repository), for
    /// packages the project fetches from git and Unity's package cache (Library/PackageCache) doesn't hold.</summary>
    public const string PackagesVariable = "KETTLE_UNITY_PACKAGES";

    /// <summary>The project's packages (Packages/manifest.json) found in Unity's package cache or in the folders
    /// <see cref="PackagesVariable"/> names, Unity's own packages left out.</summary>
    IEnumerable<(string name, string dir)> PackageFolders()
    {
        string manifest = Path.Combine(Root, "Packages", "manifest.json");
        if (!System.IO.File.Exists(manifest)) yield break;
        List<string> names;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(manifest));
            names = doc.RootElement.GetProperty("dependencies").EnumerateObject().Select(p => p.Name).Where(n => !n.StartsWith("com.unity.", StringComparison.Ordinal)).ToList();
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException or IOException or UnauthorizedAccessException) { yield break; }
        var roots = extraRoots.Concat((Environment.GetEnvironmentVariable(PackagesVariable) ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)).ToArray();
        string cache = Path.Combine(Root, "Library", "PackageCache");
        foreach (var name in names)
        {
            if (Directory.Exists(Path.Combine(Root, "Packages", name))) continue;   // embedded: indexed with Packages
            string dir = Directory.Exists(cache) ? Directory.EnumerateDirectories(cache, name + "@*").FirstOrDefault() : null;
            dir ??= roots.Select(r => Path.Combine(r, name)).FirstOrDefault(d => System.IO.File.Exists(Path.Combine(d, "package.json")));
            if (dir != null) yield return (name, Path.GetFullPath(dir));
        }
    }

    /// <summary>Where one of the project's packages is (Unity's package cache or <see cref="PackagesVariable"/>), or null.</summary>
    public string PackageFolder(string name) => PackageFolders().FirstOrDefault(p => p.name == name).dir;

    public int AssetCount => pathOf.Count;
    /// <summary>Every asset's path ("Assets/…"), folders included.</summary>
    public IEnumerable<string> Paths => pathOf.Values;
    /// <summary>Every asset: its GUID and its path.</summary>
    public IEnumerable<KeyValuePair<string, string>> Assets => pathOf;
    /// <summary>The asset if it was already read (see <see cref="File"/>), else null.</summary>
    public UnityFile Loaded(string guid) => guid != null && files.TryGetValue(guid, out var f) ? f : null;

    /// <summary>Files that couldn't be read (damaged, locked, no permission) and why: the conversion goes on without
    /// them and its report names them.</summary>
    public readonly SortedDictionary<string, string> Problems = new(StringComparer.Ordinal);

    /// <summary>The scenes in the build (ProjectSettings/EditorBuildSettings.asset), in order, switched-off ones left
    /// out, and those that are gone or can't be read (<see cref="Problems"/>). A project whose build names none has every
    /// scene under Assets instead.</summary>
    public List<string> BuildScenes()
    {
        var list = new List<string>();
        string settings = Path.Combine(Root, "ProjectSettings", "EditorBuildSettings.asset");
        foreach (var o in TryRead(settings, "ProjectSettings/EditorBuildSettings.asset", null)?.Objects ?? [])
            if (o.Body["m_Scenes"] is YSeq scenes)
                foreach (var sc in scenes.Items)
                    if (sc["enabled"]?.Int(1) != 0 && sc["path"]?.Text is string path && path.Length > 0 && !list.Contains(path)) list.Add(path);
        list.RemoveAll(s => !Readable(s));
        if (list.Count == 0) list.AddRange(pathOf.Values.Where(p => p.StartsWith("Assets/", StringComparison.Ordinal) && p.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal).Where(Readable));
        return list;
    }

    bool Readable(string scene)
    {
        if (FileAt(scene) != null) return true;
        Problems.TryAdd(scene, System.IO.File.Exists(FullPath(scene)) ? "not a scene Kettle can read" : "in the build settings, but there's no such file");
        return false;
    }

    UnityFile TryRead(string fullPath, string relative, string guid)
    {
        try { return UnityFile.TryRead(fullPath, relative, guid); }
        catch (Exception e) when (ProjectFiles.OneFiles(e)) { Problems.TryAdd(relative, e.Message); return null; }   // damaged in any way a file can be
    }

    string GuidOf(string meta)
    {
        try
        {
            foreach (var line in System.IO.File.ReadLines(meta))
                if (line.StartsWith("guid: ", StringComparison.Ordinal)) return line[6..].Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Problems.TryAdd(Path.GetRelativePath(Root, meta).Replace('\\', '/'), e.Message); }
        return null;
    }

    /// <summary>The asset's path relative to the project ("Assets/…"), or null.</summary>
    /// <summary>The project's C# scripts (under Assets), relative paths.</summary>
    public IEnumerable<string> Scripts() => pathOf.Values.Where(p => p.StartsWith("Assets/", StringComparison.Ordinal) && p.EndsWith(".cs", StringComparison.Ordinal));

    public string PathOf(string guid) => guid != null && pathOf.TryGetValue(guid, out var p) ? p : null;
    public string FullPath(string relative)
    {
        if (relative.StartsWith("Packages/", StringComparison.Ordinal))
        {
            int slash = relative.IndexOf('/', "Packages/".Length);
            string key = slash < 0 ? relative : relative[..slash];
            if (packages.TryGetValue(key, out var dir)) return slash < 0 ? dir : Path.Combine(dir, relative[(slash + 1)..]);
        }
        return Path.Combine(Root, relative);
    }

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
        f = rel == null ? null : TryRead(FullPath(rel), rel, guid);
        if (f == null && rel != null && UnityFbx.Handles(rel))
        {
            // a model file: the prefab Unity makes of it
            var model = UnityFbx.Read(this, rel, guid, out string problem);
            if (model == null) Problems.TryAdd(rel, problem);
            else if (model.Problems.Count > 0) Problems.TryAdd(rel, string.Join("; ", model.Problems.Distinct()));
            f = model?.File;
        }
        files[guid] = f;
        return f;
    }

    Dictionary<string, List<string>> byFileName;

    /// <summary>The project's assets with this file name (any folder; case ignored), as Unity's searches find them.</summary>
    public IReadOnlyList<string> ByFileName(string name)
    {
        if (byFileName == null)
        {
            byFileName = new(StringComparer.OrdinalIgnoreCase);
            foreach (var p in pathOf.Values)
            {
                string n = System.IO.Path.GetFileName(p);
                if (!byFileName.TryGetValue(n, out var list)) byFileName[n] = list = new();
                list.Add(p);
            }
        }
        return byFileName.TryGetValue(name, out var found) ? found : Array.Empty<string>();
    }

    public UnityFile FileAt(string relative)
    {
        string guid = GuidOfPath(relative);
        if (guid != null) return File(guid);
        return TryRead(FullPath(relative), relative, null);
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
    /// <summary>For a model file: what was read from it (its meshes and clips), else null.</summary>
    public UnityFbx Native { get; init; }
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
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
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
