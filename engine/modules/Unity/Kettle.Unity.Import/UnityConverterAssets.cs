using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Kettle.Unity.Import;

// Data assets and pictures named in fields (and everything in a Resources folder): a ScriptableObject's .asset
// becomes a Kettle asset document at the same path; a picture is copied to the same path (PNG and JPEG as they are,
// other formats as PNG next to them), with its sprite settings beside it when a field names its sprite. The
// runtime loads them by those paths (Runtime.Asset) and Resources.Load by resources.json.
public sealed partial class UnityConverter
{
    readonly Queue<string> dataToWrite = new();
    readonly HashSet<string> dataAsked = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> pictures = new(StringComparer.Ordinal);   // Unity path → Kettle path
    readonly HashSet<string> spriteSidecars = new(StringComparer.Ordinal);

    const long TextureId = 2800000, SpriteId = 21300000;

    static readonly string[] PictureExtensions = [".png", ".jpg", ".jpeg", ".tga", ".psd", ".bmp", ".tif", ".tiff", ".gif"];
    static bool IsPicture(string p) => PictureExtensions.Any(e => p.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    /// <summary>A field's reference to a picture, a sprite or a data asset, as the path the runtime loads (the asset
    /// is written when the project is); null for anything else.</summary>
    Value AssetReference(string unityPath, long fileId)
    {
        if (IsPicture(unityPath))
        {
            string path = Picture(unityPath);
            if (path == null) return Value.Null;
            if (fileId == TextureId) return Value.Of(path);
            if (fileId == SpriteId || fileId != 0 && SpriteSidecar(unityPath, path, fileId)) { SpriteSidecar(unityPath, path, SpriteId); return Value.Of(path); }
            Report.Skip("sprite", $"{unityPath}: one sprite of a sheet (only whole-picture sprites come over)");
            return Value.Null;
        }
        if (unityPath.EndsWith(".asset", StringComparison.OrdinalIgnoreCase) && DataScript(unityPath) != null)
        {
            if (dataAsked.Add(unityPath)) dataToWrite.Enqueue(unityPath);
            return Value.Of(unityPath);
        }
        return null;
    }

    /// <summary>The class of the ScriptableObject an .asset holds (its main object's script), else null.</summary>
    string DataScript(string unityPath) => DataObject(unityPath, out var type) != null ? type : null;

    UnityObject DataObject(string unityPath, out string type)
    {
        type = null;
        var file = Project.FileAt(unityPath);
        var main = file?.Objects.FirstOrDefault(o => o.ClassId == 114);
        if (main == null) return null;
        string script = Project.PathOf(UnityRef.Of(main.Body["m_Script"]).Guid);
        if (script == null || !script.EndsWith(".cs", StringComparison.Ordinal)) return null;
        type = Path.GetFileNameWithoutExtension(script);
        return main;
    }

    void ConvertReferencedAssets()
    {
        while (dataToWrite.TryDequeue(out var unityPath))
        {
            var main = DataObject(unityPath, out string type);
            if (main == null) continue;
            var fields = new List<KeyValuePair<string, Value>>();
            foreach (var kv in ((YMap)main.Body).Items)
                if (!UnitySerializedFields.Contains(kv.Key)) fields.Add(new(kv.Key, TypedField(null, type, kv.Key, kv.Value)));   // may ask for more
            var doc = Value.Object(
                ("kettle", Value.Of("asset")), ("version", Value.Of(1)), ("type", Value.Of(type)),
                ("name", Value.Of(main.Body["m_Name"]?.Text ?? Path.GetFileNameWithoutExtension(unityPath))),
                ("fields", Value.Object(fields)));
            string target = Path.Combine(Out, unityPath);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, Pretty(doc.ToJson()) + "\n");
            Report.Count("data asset");
        }
    }

    /// <summary>Copies a picture into the converted project; its path there (a PNG beside it for formats the
    /// runtime doesn't read), or null if it can't be read.</summary>
    string Picture(string unityPath)
    {
        if (pictures.TryGetValue(unityPath, out var known)) return known;
        string source = Project.FullPath(unityPath), path = unityPath;
        try
        {
            string target = Path.Combine(Out, unityPath);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (unityPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || unityPath.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                || unityPath.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase))
                File.Copy(source, target, overwrite: true);
            else
            {
                var image = StbImageSharp.ImageResult.FromMemory(File.ReadAllBytes(source), StbImageSharp.ColorComponents.RedGreenBlueAlpha);
                path = unityPath + ".png";
                using var png = File.Create(Path.Combine(Out, path));
                new StbImageWriteSharp.ImageWriter().WritePng(image.Data, image.Width, image.Height, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha, png);
            }
            Report.Count("picture");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            Report.Skip("picture", $"{unityPath}: {e.Message}");
            path = null;
        }
        pictures[unityPath] = path;
        return path;
    }

    /// <summary>Writes the picture's sprite settings next to it (from its .meta). False when <paramref name="fileId"/>
    /// isn't the picture's one sprite.</summary>
    bool SpriteSidecar(string unityPath, string path, long fileId)
    {
        if (fileId != SpriteId) return false;
        if (!spriteSidecars.Add(path)) return true;
        var importer = Meta(unityPath)?["TextureImporter"];
        if (importer == null) return true;
        static string N(float f) => Math.Round(f, 5).ToString(CultureInfo.InvariantCulture);
        float ppu = importer["spritePixelsToUnits"]?.Float(100) ?? 100;
        var pivot = importer["spritePivot"];
        var border = importer["spriteBorder"];
        var sb = new StringBuilder("{\"kettle\": \"sprite\", \"version\": 1");
        sb.Append($", \"pixelsPerUnit\": {N(ppu)}");
        if (pivot != null) sb.Append($", \"pivot\": [{N(pivot["x"].Float())}, {N(pivot["y"].Float())}]");
        if (border != null) sb.Append($", \"border\": [{N(border["x"].Float())}, {N(border["y"].Float())}, {N(border["z"].Float())}, {N(border["w"].Float())}]");
        sb.Append("}\n");
        File.WriteAllText(Path.Combine(Out, path + ".sprite.json"), sb.ToString());
        return true;
    }

    /// <summary>An asset's .meta as a mapping (its importer's settings), or null.</summary>
    YNode Meta(string unityPath)
    {
        string meta = Project.FullPath(unityPath) + ".meta";
        if (!File.Exists(meta)) return null;
        var text = new StringBuilder("--- !u!1 &1\nMeta:\n");
        foreach (var line in File.ReadLines(meta)) text.Append("  ").Append(line).Append('\n');
        return UnityYaml.Read(text.ToString(), meta).FirstOrDefault()?.Body;
    }

    /// <summary>Everything in a Resources folder that Kettle loads (data assets and pictures), and resources.json,
    /// which names them as Resources.Load does: the path under the folder without its extension.</summary>
    void ConvertResources()
    {
        var names = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var unityPath in Project.Paths.Order(StringComparer.Ordinal))
        {
            int at = unityPath.IndexOf("/Resources/", StringComparison.Ordinal);
            if (at < 0 || Directory.Exists(Project.FullPath(unityPath))) continue;
            string name = unityPath[(at + "/Resources/".Length)..];
            name = name[..^Path.GetExtension(name).Length];
            string path = null;
            if (IsPicture(unityPath)) { path = Picture(unityPath); if (path != null) SpriteSidecar(unityPath, path, SpriteId); }
            else if (unityPath.EndsWith(".asset", StringComparison.OrdinalIgnoreCase) && DataScript(unityPath) != null)
            {
                if (dataAsked.Add(unityPath)) dataToWrite.Enqueue(unityPath);
                path = unityPath;
            }
            if (path != null) names.TryAdd(name, path);
        }
        if (names.Count == 0) return;
        var doc = Value.Object(("kettle", Value.Of("resources")), ("version", Value.Of(1)),
            ("names", Value.Object(names.Select(kv => new KeyValuePair<string, Value>(kv.Key, Value.Of(kv.Value))).ToList())));
        File.WriteAllText(Path.Combine(Out, "resources.json"), Pretty(doc.ToJson()) + "\n");
        Report.Count("Resources entry", names.Count);
    }

    // one value a line at most nesting levels, as people read JSON
    static string Pretty(string json)
    {
        using var doc = JsonDocument.Parse(json);
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            doc.RootElement.WriteTo(w);
        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
