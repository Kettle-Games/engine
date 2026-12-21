using System.Collections.Concurrent;

namespace Kettle;

// A scene's assets made ahead, on workers, while it's read and built (Unity's scene load brings its textures and
// meshes in with it): every path its saved fields name, in arrays and nested values too, and the paths the data assets
// it names name in turn. Pictures are decoded; data assets are parsed (and walked); other files go to the modules'
// preparers (render: a .kmodel or mesh .asset parsed, a .mat read). Each result is handed over once, to the first
// loader that asks for that path (TakePrepared), waiting for its worker if it's still at it. What no load took is
// dropped once the scene is built (ForgetAhead).
public sealed partial class Runtime
{
    /// <summary>A module's slow part of loading an asset, run on a worker ahead of the load: given the path and its
    /// file's bytes, what its loader will take back with <see cref="TakePrepared"/>, or null when it isn't one of its
    /// (the next preparer tries). It must touch nothing but its arguments (no runtime state, no GPU).</summary>
    public delegate object AssetPreparer(string path, byte[] bytes);
    /// <summary>The modules' preparers, tried in order for each named path with one of <see cref="PreparedExtensions"/>.</summary>
    public static readonly List<AssetPreparer> AssetPreparers = [];
    /// <summary>The file extensions read ahead for the preparers (data assets' .asset is Kettle's; modules add theirs).</summary>
    public static readonly HashSet<string> PreparedExtensions = new(StringComparer.OrdinalIgnoreCase) { ".asset" };

    /// <summary>The runtime a preparer is running for, on its worker: call <see cref="ReadAheadPath"/> on it for the
    /// paths the file names (a material's pictures). Null outside a preparer.</summary>
    [ThreadStatic] public static Runtime Preparing;

    readonly ConcurrentDictionary<string, Task<Texture2D>> picturesAhead = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, Task<object>> preparedAhead = new(StringComparer.Ordinal);
    int aheadGeneration;

    /// <summary>Starts reading ahead, on workers, every asset a scene's saved fields name that isn't loaded yet (see
    /// above). Returns how many were started from the scene itself (those its data assets name follow on the workers).
    /// Any thread may call it (a host reading a scene ahead on a worker starts its assets there too).</summary>
    public int ReadAhead(SceneData scene)
    {
        if (ReadFile == null) return 0;
        int started = 0, generation = Volatile.Read(ref aheadGeneration);
        foreach (var o in scene.Objects)
            foreach (var c in o.Components)
                foreach (var f in c.Fields) started += Ahead(f.Value, generation, 0);
        return started;
    }

    /// <summary>Starts reading one more path ahead, as if a scene's field named it (a picture decoded, a data asset parsed,
    /// a module's file prepared): for a preparer whose file names others (a material's pictures). Any thread may call it.
    /// Whether it started (false: not an asset kind read ahead, already loaded, or already started).</summary>
    public bool ReadAheadPath(string path) =>
        ReadFile != null && path != null && Ahead(Value.Of(path), Volatile.Read(ref aheadGeneration), 0) > 0;

    /// <summary>What a load asks for first: the result prepared ahead for <paramref name="path"/> (a module's, or a data
    /// asset's parsed document), handed over once; null if none was (or it failed: the loader reads it again, and
    /// reports why).</summary>
    public object TakePrepared(string path) =>
        preparedAhead.TryRemove(path, out var task) ? task.GetAwaiter().GetResult() : null;

    /// <summary>Drops what was read ahead and not taken (a scene was built: its loads are done).</summary>
    void ForgetAhead()
    {
        Interlocked.Increment(ref aheadGeneration);
        picturesAhead.Clear();
        preparedAhead.Clear();
    }

    /// <summary>The paths in one saved value (a string, or arrays and objects of them), started; how many.</summary>
    int Ahead(Value v, int generation, int depth)
    {
        if (v == null || depth > 8) return 0;
        if (v.Kind is ValueKind.Array or ValueKind.Object)
        {
            int n = 0;
            for (int i = 0; i < v.Count; i++) n += Ahead(v[i], generation, depth + 1);
            return n;
        }
        if (v.Kind != ValueKind.String || v.AsString is not { Length: > 4 } path || generation != Volatile.Read(ref aheadGeneration)) return 0;
        if (IsPicture(path))
        {
            if (Known(path, typeof(Texture2D)) || picturesAhead.ContainsKey(path)) return 0;
            return StartPicture(ReadFile, path);
        }
        if (!Prepares(path) || KnownAny(path) || preparedAhead.ContainsKey(path)) return 0;
        return StartPrepared(ReadFile, path, generation, depth);
    }

    // the workers' lambdas are made here, not in Ahead: a closure there is made on every call (every value of a scene)
    int StartPicture(Func<string, byte[]> read, string path)
    {
        var task = new Task<Texture2D>(() => Decoded(read, path));
        if (!picturesAhead.TryAdd(path, task)) return 0;
        task.Start();
        return 1;
    }

    int StartPrepared(Func<string, byte[]> read, string path, int generation, int depth)
    {
        var task = new Task<object>(() => Prepared(read, path, generation, depth));
        if (!preparedAhead.TryAdd(path, task)) return 0;
        task.Start();
        return 1;
    }

    /// <summary>Whether a path ends in one of <see cref="PreparedExtensions"/> (without cutting its extension out: a
    /// scene's every string is asked).</summary>
    static bool Prepares(string path)
    {
        foreach (var extension in PreparedExtensions) if (path.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    object Prepared(Func<string, byte[]> read, string path, int generation, int depth)
    {
        try
        {
            if (read(path) is not { } bytes) return null;
            if (path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase) && IsDataAsset(bytes))   // a module's JSON (a .mat) goes to its preparer
            {
                var doc = Value.ParseUtf8(bytes);
                if (doc.Get("fields") is { } fields) Ahead(fields, generation, depth + 1);   // what it names comes too
                return doc;
            }
            var outer = Preparing;
            Preparing = this;   // a preparer reads what its file names ahead through it (ReadAheadPath)
            try { foreach (var prepare in AssetPreparers) if (prepare(path, bytes) is { } made) return made; }
            finally { Preparing = outer; }
            return null;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }   // read again by its loader, which reports it
    }

    /// <summary>A Kettle data asset document (JSON) rather than a module's file.</summary>
    static bool IsDataAsset(byte[] bytes)
    {
        int i = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        while (i < bytes.Length && bytes[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') i++;
        return i < bytes.Length && bytes[i] == (byte)'{';
    }

    bool Known(string path, Type type) { lock (assetsLock) return assets.ContainsKey((path, type)); }

    bool KnownAny(string path) { lock (assetsLock) return assetPaths.Contains(path); }

    static Texture2D Decoded(Func<string, byte[]> read, string path)
    {
        try { return read(path) is { } bytes ? Texture2D.Decode(bytes, Path.GetFileNameWithoutExtension(path)) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or InvalidOperationException or ArgumentException) { return null; }
    }
}
