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
        lock (assetsLock) assets[(path, type)] = found;
        return found;
    }

    public T Asset<T>(string path) where T : class => Asset(path, typeof(T)) as T;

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
        if (r.picturesAhead.TryRemove(path, out var ahead) && ahead.GetAwaiter().GetResult() is { } early) return early;
        return r.Read(path) is { } bytes ? Texture2D.Decode(bytes, Path.GetFileNameWithoutExtension(path)) : null;
    }

    readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task<Texture2D>> picturesAhead = new(StringComparer.Ordinal);

    /// <summary>Starts reading and decoding, on workers, every picture a scene's saved fields name that isn't loaded yet,
    /// so building the scene doesn't wait for them one after another (Unity's scene load brings its textures in with
    /// it). Each is handed over the first time the picture is asked for. Returns how many were started. Any thread may
    /// call it (a host reading a scene ahead on a worker starts its pictures there too).</summary>
    public int ReadAhead(SceneData scene)
    {
        if (ReadFile == null) return 0;
        var read = ReadFile;
        int started = 0;
        foreach (var o in scene.Objects)
            foreach (var c in o.Components)
                foreach (var f in c.Fields)
                    if (f.Value is { Kind: ValueKind.String } v && v.AsString is var path && IsPicture(path)
                        && !Known(path) && !picturesAhead.ContainsKey(path)
                        && picturesAhead.TryAdd(path, Task.Run(() => Decoded(read, path)))) started++;
        return started;

        bool Known(string path) { lock (assetsLock) return assets.ContainsKey((path, typeof(Texture2D))); }

        static Texture2D Decoded(Func<string, byte[]> read, string path)
        {
            try { return read(path) is { } bytes ? Texture2D.Decode(bytes, Path.GetFileNameWithoutExtension(path)) : null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or InvalidOperationException or ArgumentException) { return null; }
        }
    }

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
    static object LoadData(Runtime r, string path, Type type)
    {
        if (!typeof(ScriptableObject).IsAssignableFrom(type) || r.Read(path) is not { } bytes) return null;
        var data = Value.ParseJson(global::System.Text.Encoding.UTF8.GetString(bytes));
        if (data.Get("kettle") is not { Kind: ValueKind.String } kind || kind.AsString != "asset")
            throw new FormatException("not a Kettle asset document");
        string typeName = data.Get("type")?.AsString;
        var made = typeName == null ? null : r.Types.AssetType(typeName);
        if (made == null) { r.Warn($"asset {path}: no data type \"{typeName}\" loaded"); return null; }
        if (!type.IsAssignableFrom(made)) { r.Warn($"asset {path} is a {typeName}, not a {type.Name}"); return null; }
        var asset = (ScriptableObject)Activator.CreateInstance(made, nonPublic: true)!;
        asset.name = data.Get("name")?.AsString ?? Path.GetFileNameWithoutExtension(path);
        asset.assetPath = path;
        // registered before its fields load, so an asset that names itself (or a loop of them) gets this one
        lock (r.assetsLock) r.assets[(path, type)] = asset;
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
