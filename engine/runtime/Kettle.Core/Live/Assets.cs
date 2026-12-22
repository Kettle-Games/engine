using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Reflection;
using System.Text.Json;

namespace Kettle;

// Assets named in fields by their path in the project (Unity's references to textures, sprites and data assets): a
// field of an asset type is saved as the path, and the runtime loads the asset the first time a path is asked for,
// once per runtime. Pictures are PNG or JPEG files; a sprite reads its settings from a sidecar next to its picture
// (`<picture>.sprite.json`, from the texture's import settings); a data asset (a ScriptableObject) is a Kettle asset
// document, `{"kettle": "asset", "version": 1, "type": "<class>", "fields": {…}}`, at the path itself.
// `Resources.Load` finds assets by name through `resources.json` (`{"kettle": "resources", "names": {name: path}}`);
// a shader's path is "shader:" and the name it declares, for the renderer's loader.
public sealed partial class Runtime
{
    /// <summary>Reads a project file's bytes by its path in the project (the host sets it; null: no assets load).</summary>
    public Func<string, byte[]> ReadFile;

    /// <summary>Loads an asset of one kind from its path, or returns null to let the next loader try. Modules add
    /// theirs (audio clips, meshes); Kettle has pictures, sprites and data assets.</summary>
    public delegate object AssetLoader(Runtime runtime, string path, Type type);
    public static readonly List<AssetLoader> AssetLoaders = [LoadPicture, LoadSprite, LoadData];

    /// <summary>Types a saved field may name by an asset's path, beyond Kettle's own (pictures, sprites, data): a
    /// module adds its type here, with a loader for it, before the game's types are registered (the Render module's
    /// Material from a converted .mat).</summary>
    public static readonly List<Type> AssetTypes = [];

    readonly Dictionary<(string, Type), object> assets = new();
    readonly HashSet<string> assetPaths = new(StringComparer.Ordinal);   // every path in assets, as any type (the read-ahead asks)
    readonly object assetsLock = new();   // written on the main thread only; held there, and by ReadAhead on a worker
    /// <summary>The runtime whose data asset is having its fields set (they have no scene to say).</summary>
    [ThreadStatic] internal static Runtime loading;
    Dictionary<string, string> resourceNames;

    /// <summary>The asset at <paramref name="path"/> as a <paramref name="type"/> (loaded the first time), or null
    /// with a warning if the project has none.</summary>
    public object Asset(string path, Type type)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (assets.TryGetValue((path, type), out var known)) return known;
        object found = null;
        try
        {
            foreach (var load in AssetLoaders) if ((found = load(this, path, type)) != null) break;
        }
        catch (Exception e) when (e is IOException or FormatException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            Warn($"asset {path}: {e.Message}");
            found = null;
        }
        if (found == null) Warn($"no {type.Name} at {path}" + (ReadFile == null ? " (this host reads no assets)" : ""));
        else if (found is Object o) o.assetPath ??= path;
        lock (assetsLock) { assets[(path, type)] = found; assetPaths.Add(path); }
        return found;
    }

    public T Asset<T>(string path) where T : class => Asset(path, typeof(T)) as T;

    /// <summary>Reads an asset already loaded again from its changed file into the same object (a picture into its
    /// Texture2D, a material file into its Material), so everything holding it sees the change; false when it can't
    /// (the next loader is asked, and with none the asset is let go: <see cref="Asset"/> loads a new one).</summary>
    public delegate bool AssetReloader(Runtime runtime, string path, object asset);
    public static readonly List<AssetReloader> AssetReloaders = [ReloadPicture];

    /// <summary>A project file's content changed on disk (saved in another program, or that change undone): each asset
    /// loaded from it is read again in place where a reloader can (<see cref="AssetReloaders"/>), else let go so the
    /// next <see cref="Asset"/> loads it again; then <see cref="FileChanged"/> tells the modules that keep their own
    /// copies (the renderer's models, the audio's clips) to let theirs go.</summary>
    public void ChangedOnDisk(string path)
    {
        List<((string, Type) key, object asset)> had;
        lock (assetsLock) had = assets.Where(kv => kv.Key.Item1 == path).Select(kv => (kv.Key, kv.Value)).ToList();
        bool kept = false;
        foreach (var (key, asset) in had)
        {
            bool again = false;
            if (asset != null)
                try { foreach (var reload in AssetReloaders) if (again = reload(this, path, asset)) break; }
                catch (Exception e) when (e is IOException or FormatException or JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException)
                {
                    Warn($"asset {path} read again: {e.Message}");
                    again = false;
                }
            kept |= again;
            if (!again) lock (assetsLock) assets.Remove(key);
        }
        if (!kept) lock (assetsLock) assetPaths.Remove(path);
        FileChanged?.Invoke(path);
    }

    // a picture read again into the Texture2D made of it (its size may change): its version moves, renderers upload it again
    static bool ReloadPicture(Runtime r, string path, object asset)
    {
        if (asset is not Texture2D t || !IsPicture(path) || r.Read(path) is not { } bytes) return false;
        t.Take(Texture2D.Decode(bytes, t.name));
        return true;
    }

    /// <summary>Raised by <see cref="ChangedOnDisk"/>, with the file's path in the project.</summary>
    public event Action<string> FileChanged;

    /// <summary>Unity's Resources.Load: the asset a Resources folder holds under <paramref name="name"/> (its path
    /// there without the extension), or null.</summary>
    public object Resource(string name, Type type)
    {
        if (resourceNames == null)
        {
            resourceNames = new(StringComparer.Ordinal);
            if (Read("resources.json") is { } bytes)
            {
                using var doc = JsonDocument.Parse(bytes);
                if (doc.RootElement.TryGetProperty("names", out var names))
                    foreach (var n in names.EnumerateObject()) resourceNames[n.Name] = n.Value.GetString();
            }
        }
        if (!resourceNames.TryGetValue(name, out var path)) return null;
        return Asset(path, type == typeof(object) ? typeof(ScriptableObject) : type);
    }

    byte[] Read(string path)
    {
        try { return ReadFile?.Invoke(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Warn($"asset {path}: {e.Message}"); return null; }
    }

    static bool IsPicture(string path) =>
        path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase);

    static object LoadPicture(Runtime r, string path, Type type)
    {
        if (!type.IsAssignableFrom(typeof(Texture2D)) || !IsPicture(path)) return null;
        // read ahead on a worker as the scene was being built: taken once (a failed one is read again here, with its warning)
        if (r.picturesAhead.TryRemove(path, out var ahead))
            using (pictureWaitZone.Begin()) if (ahead.GetAwaiter().GetResult() is { } early) return early;
        using var zone = pictureZone.Begin();
        return r.Read(path) is { } bytes ? Texture2D.Decode(bytes, Path.GetFileNameWithoutExtension(path)) : null;
    }

    static readonly Kettle.Platform.Zone pictureZone = Kettle.Platform.Profiler.Zone("picture decoded"),
        pictureWaitZone = Kettle.Platform.Profiler.Zone("picture waited for");

    // "Assets/UI/icons.png" (the picture's one sprite) or "Assets/UI/icons.png#leaf" (one of a sheet's)
    static object LoadSprite(Runtime r, string path, Type type)
    {
        if (type != typeof(Sprite)) return null;
        int hash = path.IndexOf('#');
        string picture = hash < 0 ? path : path[..hash], part = hash < 0 ? null : path[(hash + 1)..];
        if (!IsPicture(picture) || r.Asset(picture, typeof(Texture2D)) is not Texture2D texture) return null;
        float ppu = 100;
        Vector2 pivot = new(0.5f, 0.5f);
        Vector4 border = default;
        var rect = new Rect(0, 0, texture.width, texture.height);
        string name = texture.name;
        if (r.Read(picture + ".sprite.json") is { } bytes)
        {
            using var doc = JsonDocument.Parse(bytes);
            var root = doc.RootElement;
            if (root.TryGetProperty("pixelsPerUnit", out var p)) ppu = p.GetSingle();
            Read(root, ref pivot, ref border);
            if (part != null && root.TryGetProperty("sprites", out var sheet))
            {
                bool found = false;
                foreach (var s in sheet.EnumerateArray())
                {
                    if (s.GetProperty("name").GetString() != part) continue;
                    var rc = s.GetProperty("rect");
                    rect = new Rect(rc[0].GetSingle(), rc[1].GetSingle(), rc[2].GetSingle(), rc[3].GetSingle());
                    Read(s, ref pivot, ref border);
                    name = part;
                    found = true;
                    break;
                }
                if (!found) return null;
            }
        }
        else if (part != null) return null;
        var sprite = Sprite.Create(texture, rect, pivot, ppu, 0, SpriteMeshType.FullRect, border);
        sprite.name = name;
        return sprite;

        static void Read(JsonElement e, ref Vector2 pivot, ref Vector4 border)
        {
            if (e.TryGetProperty("pivot", out var pv)) pivot = new Vector2(pv[0].GetSingle(), pv[1].GetSingle());
            if (e.TryGetProperty("border", out var b)) border = new Vector4(b[0].GetSingle(), b[1].GetSingle(), b[2].GetSingle(), b[3].GetSingle());
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "data asset types are the game's, rooted in the player build")]
    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "data asset types are the game's, rooted in the player build")]
    static object LoadData(Runtime r, string path, Type type)
    {
        if (!typeof(ScriptableObject).IsAssignableFrom(type)) return null;
        // parsed ahead on a worker (ReadAhead), else read now
        Value data;
        if (r.TakePrepared(path) is Value early) data = early;
        else if (r.Read(path) is { } bytes) data = Value.ParseUtf8(bytes);
        else return null;
        if (data.Get("kettle") is not { Kind: ValueKind.String } kind || kind.AsString != "asset")
            throw new FormatException("not a Kettle asset document");
        string typeName = data.Get("type")?.AsString;
        var made = typeName == null ? null : r.Types.AssetType(typeName);
        if (made == null) { r.Warn($"asset {path}: no data type \"{typeName}\" loaded"); return null; }
        if (!type.IsAssignableFrom(made))
        {
            // the same class from another load of the scripts (Play loads them afresh): code still running from the
            // other load asked for its own type, so it gets one of that (the editor's Windows test lost Bards' outfit
            // palettes, performance and wheel tables to this); the generation is logged to find who still runs
            if (type.FullName == made.FullName && !type.IsAbstract)
            {
                if (warnedGenerations.Add(type.FullName))
                    Log.Info($"asset {path}: {type.Name} asked for from {type.Assembly.GetName().Name} ({LoadContextName(type)}), the scripts loaded now are {LoadContextName(made)}");
                made = type;
            }
            else { r.Warn($"asset {path} is a {typeName}, not a {type.Name}"); return null; }
        }
        var asset = (ScriptableObject)Activator.CreateInstance(made, nonPublic: true)!;
        asset.name = data.Get("name")?.AsString ?? Path.GetFileNameWithoutExtension(path);
        asset.assetPath = path;
        // registered before its fields load, so an asset that names itself (or a loop of them) gets this one
        lock (r.assetsLock) { r.assets[(path, type)] = asset; r.assetPaths.Add(path); }
        var outer = loading;
        loading = r;   // the assets its fields name come from this runtime
        try
        {
            if (data.Get("fields") is { Kind: ValueKind.Object } fields)
                foreach (var f in FieldBinding.FieldsOf(made))
                {
                    var v = fields.Get(f.Name);
                    if (v == null) foreach (var former in f.FormerNames) if ((v = fields.Get(former)) != null) break;
                    if (v == null) continue;
                    try { f.SetOn(asset, v); }
                    catch (FormatException e) { r.Warn($"asset {path}: {e.Message}"); }
                }
        }
        finally { loading = outer; }
        asset.Awake();
        asset.OnEnable();
        return asset;
    }
}

public sealed partial class Runtime
{
    static readonly HashSet<string> warnedGenerations = new(StringComparer.Ordinal);

    static string LoadContextName(Type t) => global::System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(t.Assembly)?.Name ?? "default";
}

public sealed partial class ComponentTypes
{
    readonly Dictionary<string, Type> assetTypes = new(StringComparer.Ordinal);

    /// <summary>A data asset type (a ScriptableObject) by its class name, from the assemblies registered.</summary>
    public Type AssetType(string name) => assetTypes.TryGetValue(name, out var t) ? t : null;

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "game assemblies are rooted in the player build")]
    void RegisterAssets(Assembly assembly)
    {
        foreach (var t in assembly.GetTypes())
            if (typeof(ScriptableObject).IsAssignableFrom(t) && !t.IsAbstract && !t.IsGenericTypeDefinition)
                assetTypes[t.Name] = t;
    }
}
