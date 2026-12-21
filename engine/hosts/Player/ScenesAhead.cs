using System.Collections.Concurrent;
using Kettle;

/// <summary>The build's other scenes, read and parsed on workers while the first one plays, so loading one (Bards'
/// Play Offline into its 3.7 MB Overworld) doesn't read and parse it on the frame it's asked for, and its pictures are
/// decoded by then too, and the prefabs it names parsed. A player never edits a scene's saved data (the live scene is built from it and kept apart), so
/// each is parsed once and kept for every later load. Only scenes up to <see cref="MostSceneBytes"/> between them are
/// read ahead, and their pictures up to <see cref="MostPictureBytes"/> of files; the rest are read when asked for.</summary>
sealed class ScenesAhead
{
    /// <summary>How much scene file is read ahead and kept, at most (a game's scenes past it load as before).</summary>
    public const long MostSceneBytes = 64L << 20;
    /// <summary>How much picture file is decoded ahead, at most: a game with many levels doesn't decode every level's
    /// pictures at its title; the first scenes to finish reading take it.</summary>
    public const long MostPictureBytes = 32L << 20;

    readonly string root;
    readonly Runtime runtime;
    readonly Dictionary<string, Task<SceneData>> ahead = new(StringComparer.Ordinal);
    long pictureBudget = MostPictureBytes;

    public ScenesAhead(string root, Runtime runtime) { this.root = root; this.runtime = runtime; }

    /// <summary>Starts reading every scene in <paramref name="scenes"/> but <paramref name="except"/>, smallest first,
    /// while they fit in <see cref="MostSceneBytes"/>. Returns how many were started.</summary>
    public int Start(IEnumerable<string> scenes, string except)
    {
        long total = 0;
        int started = 0;
        foreach (var (path, size) in scenes.Where(p => p != except && !ahead.ContainsKey(p))
                     .Select(p => (p, Size(p))).Where(x => x.Item2 >= 0).OrderBy(x => x.Item2).ToList())
        {
            if (total + size > MostSceneBytes) break;
            total += size;
            ahead[path] = Task.Run(() => Read(path));
            started++;
        }
        return started;
    }

    /// <summary>The scene at <paramref name="path"/>: the one read ahead (waiting for its worker if it's still at it),
    /// else read now. A read ahead that failed is read again here, where its error is reported.</summary>
    public SceneData Load(string path)
    {
        using var zone = waitZone.Begin();
        if (ahead.TryGetValue(path, out var task))
        {
            try { return task.GetAwaiter().GetResult(); }
            catch (Exception e) when (e is IOException or FormatException or UnauthorizedAccessException) { ahead.Remove(path); }
        }
        return SceneFormat.Load(Path.Combine(root, path));
    }

    SceneData Read(string path)
    {
        var data = SceneFormat.Load(Path.Combine(root, path));
        // the prefabs its fields name (and theirs) are parsed here too, and every picture any of them names decodes on
        // workers, if their files fit in what's left of the budget
        var read = new List<SceneData> { data };
        var named = new HashSet<string>(StringComparer.Ordinal);
        long pictures = 0;
        for (int i = 0; i < read.Count; i++)
            foreach (var o in read[i].Objects)
                foreach (var c in o.Components)
                    foreach (var f in c.Fields) Named(f.Value);
        if (pictures > 0 && Interlocked.Add(ref pictureBudget, -pictures) >= 0)
            foreach (var d in read) runtime.ReadAhead(d);
        return data;

        void Named(Value v)
        {
            if (v.Kind is ValueKind.Array or ValueKind.Object) { for (int i = 0; i < v.Count; i++) Named(v[i]); return; }
            if (v.Kind != ValueKind.String || v.AsString is not { Length: > 0 } s || !named.Add(s)) return;
            if (IsPicture(s)) pictures += Math.Max(0, Size(s));
            else if (s.EndsWith(".prefab.json", StringComparison.Ordinal) && prefabsSeen.TryAdd(s, 0) && Size(s) >= 0)
            {
                try { var prefab = SceneFormat.Load(Path.Combine(root, s)); prefabs[s] = prefab; read.Add(prefab); }
                catch (Exception e) when (e is IOException or FormatException or UnauthorizedAccessException) { }   // read again when asked for, with its error
            }
        }
    }

    readonly ConcurrentDictionary<string, SceneData> prefabs = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, byte> prefabsSeen = new(StringComparer.Ordinal);

    /// <summary>A prefab a scene read ahead named, parsed then (handed over once: the runtime keeps its template), or
    /// read now.</summary>
    public SceneData Prefab(string path) =>
        prefabs.TryRemove(path, out var data) ? data : Size(path) >= 0 ? SceneFormat.Load(Path.Combine(root, path)) : null;

    static bool IsPicture(string path) =>
        path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase);

    long Size(string path)
    {
        try { return new FileInfo(Path.Combine(root, path)).Length; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return -1; }
    }

    static readonly Kettle.Platform.Zone waitZone = Kettle.Platform.Profiler.Zone("scene read (or waited for)");
}
