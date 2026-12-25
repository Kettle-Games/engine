using System.Numerics;
using Kettle.Render;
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
        if (unityPath.EndsWith(".mat", StringComparison.OrdinalIgnoreCase))
        {
            if (dataAsked.Add(unityPath)) dataToWrite.Enqueue(unityPath);   // written as a Kettle material document
            return Value.Of(unityPath);
        }
        if (unityPath.EndsWith(".asset", StringComparison.OrdinalIgnoreCase) && MeshAsset(unityPath) != null)
        {
            if (dataAsked.Add(unityPath)) dataToWrite.Enqueue(unityPath);   // written as a one-mesh .kmodel
            return Value.Of(unityPath);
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
        while (dataToWrite.TryDequeue(out var unityPath)) Attempt("asset", unityPath, () => WriteAsset(unityPath));
    }

    void WriteAsset(string unityPath)
    {
        if (unityPath.EndsWith(".mat", StringComparison.OrdinalIgnoreCase)) { WriteMaterial(unityPath); return; }
        if (MeshAsset(unityPath) is { } meshObj) { WriteMesh(unityPath, meshObj); return; }
        var main = DataObject(unityPath, out string type);
        if (main == null) return;
        var fields = SavedFields(null, type, (YMap)main.Body);   // may ask for more
        var doc = Value.Object(
            ("kettle", Value.Of("asset")), ("version", Value.Of(1)), ("type", Value.Of(type)),
            ("name", Value.Of(main.Body["m_Name"]?.Text ?? Path.GetFileNameWithoutExtension(unityPath))),
            ("fields", Value.Object(fields)));
        string target = Path.Combine(Out, unityPath);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, Pretty(doc.ToJson()) + "\n");
        Report.Count("data asset");
    }

    /// <summary>The Mesh an .asset holds as its main object (Bards' generated tree and prop LODs), else null.</summary>
    UnityObject MeshAsset(string unityPath) => Project.FileAt(unityPath)?.Objects is { Count: > 0 } objects && objects[0].ClassId == 43 ? objects[0] : null;

    /// <summary>A mesh asset a script's field names (a <c>Mesh</c> field), as a .kmodel at the same path that the
    /// runtime loads as a Mesh object: one mesh, a plain material per sub-mesh (the script gives its own).</summary>
    void WriteMesh(string unityPath, UnityObject meshObj)
    {
        var mesh = UnityMesh.Read(meshObj, out var problem);
        if (mesh == null) { Report.Skip("Mesh", $"{unityPath}: {problem}"); return; }
        var data = new ModelData { Name = mesh.Mesh.Name };
        for (int s = 0; s < Math.Max(1, mesh.Mesh.SubMeshes.Count); s++) data.Materials.Add(new MaterialData { Name = $"{mesh.Mesh.Name} {s}" });
        data.Meshes.Add(mesh.Mesh);
        data.Nodes.Add(new ModelNode { Name = mesh.Mesh.Name, Parent = -1, Local = Matrix4x4.Identity, Mesh = 0 });
        string target = Path.Combine(Out, unityPath);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllBytes(target, ModelFormat.Write(data));
        Report.Count("mesh asset for a field");
    }

    /// <summary>A Unity .mat a script's field names, as the Kettle material document <see cref="MaterialFile"/> reads,
    /// at the same path: its shader's name, render queue, keywords, colours (Unity keeps vectors with them), floats,
    /// and textures (pictures copied over; a tiling or offset as the texture's <c>_ST</c> vector).</summary>
    void WriteMaterial(string unityPath)
    {
        var mat = Project.FileAt(unityPath)?.Objects.FirstOrDefault(o => o.ClassId == 21);
        if (mat == null) { Report.Skip("material", $"{unityPath}: no material in it"); return; }
        var b = mat.Body;
        var props = b["m_SavedProperties"];
        IEnumerable<(string key, YNode value)> List(string name) =>
            props?[name] is YSeq seq ? seq.Items.OfType<YMap>().Where(m => m.Items.Count == 1).Select(m => (m.Items[0].Key, m.Items[0].Value)) : [];

        var keywords = new SortedSet<string>(StringComparer.Ordinal);
        if (b["m_ValidKeywords"] is YSeq valid) foreach (var k in valid.Items) if (k.Text is { Length: > 0 } t) keywords.Add(t);
        if (b["m_ShaderKeywords"]?.Text is string old) foreach (var k in old.Split(' ', StringSplitOptions.RemoveEmptyEntries)) keywords.Add(k);
        var colors = List("m_Colors").Select(c => new KeyValuePair<string, Color>(c.key,
            new Color(c.value["r"].Float(), c.value["g"].Float(), c.value["b"].Float(), c.value["a"]?.Float(1) ?? 1))).ToList();
        var floats = List("m_Floats").Concat(List("m_Ints")).Select(f => new KeyValuePair<string, float>(f.key, f.value.Float())).ToList();
        var vectors = new List<KeyValuePair<string, Vector4>>();
        var textures = new List<KeyValuePair<string, string>>();
        foreach (var (key, env) in List("m_TexEnvs"))
        {
            var r = UnityRef.Of(env["m_Texture"]);
            string path = r.IsNone || r.BuiltIn ? null : Project.PathOf(r.Guid);
            if (path == null || !IsPicture(path)) continue;
            if (Picture(path) is string kettlePath) textures.Add(new(key, kettlePath));
            var scale = env["m_Scale"]; var offset = env["m_Offset"];
            var st = new Vector4(scale?["x"]?.Float(1) ?? 1, scale?["y"]?.Float(1) ?? 1, offset?["x"]?.Float() ?? 0, offset?["y"]?.Float() ?? 0);
            if (st != new Vector4(1, 1, 0, 0)) vectors.Add(new(key + "_ST", st));
        }
        float F(string name, float fallback) => floats.FirstOrDefault(f => f.Key == name) is { Key: not null } kv ? kv.Value : fallback;
        int queue = b["m_CustomRenderQueue"]?.Int(-1) ?? -1;
        if (queue < 0) queue = F("_Surface", 0) >= 0.5f ? 3000 : keywords.Contains("_ALPHATEST_ON") || F("_AlphaClip", 0) >= 0.5f ? 2450 : 2000;
        byte[] doc = MaterialFile.Write(b["m_Name"]?.Text ?? Path.GetFileNameWithoutExtension(unityPath), ShaderName(UnityRef.Of(b["m_Shader"])),
            queue, keywords, colors, floats, vectors, textures, enableInstancing: (b["m_EnableInstancingVariants"]?.Int() ?? 0) != 0);
        string target = Path.Combine(Out, unityPath);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllBytes(target, doc);
        Report.Count("material (for script fields)");
    }

    /// <summary>The name a shader goes by: a .shader file's <c>Shader "…"</c>, a Shader Graph's "Shader Graphs/file";
    /// URP's Lit when it can't be told (Unity's built-in shaders).</summary>
    string ShaderName(UnityRef shader)
    {
        string path = shader.IsNone || shader.BuiltIn ? null : Project.PathOf(shader.Guid);
        if (path == null) return "Universal Render Pipeline/Lit";
        if (path.EndsWith(".shadergraph", StringComparison.OrdinalIgnoreCase)) return "Shader Graphs/" + Path.GetFileNameWithoutExtension(path);
        return DeclaredShaderName(path) ?? "Universal Render Pipeline/Lit";
    }

    /// <summary>The Kettle shader a material's shader is drawn with: its name through the port's shader map.</summary>
    string KettleShader(UnityRef shader)
    {
        string name = ShaderName(shader);
        return Port?.ShaderNames.TryGetValue(name, out var kettle) == true ? kettle : name;
    }

    /// <summary>The name a .shader file declares (its <c>Shader "…"</c> line), or null.</summary>
    string DeclaredShaderName(string path)
    {
        try
        {
            foreach (var line in File.ReadLines(Project.FullPath(path)).Take(40))
            {
                var t = line.TrimStart();
                if (!t.StartsWith("Shader ", StringComparison.Ordinal)) continue;
                int a = t.IndexOf('"'), z = a < 0 ? -1 : t.IndexOf('"', a + 1);
                if (z > a) return t[(a + 1)..z];
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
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
                ProjectFiles.Copy(source, target);
            else
            {
                var image = StbImageSharp.ImageResult.FromMemory(File.ReadAllBytes(source), StbImageSharp.ColorComponents.RedGreenBlueAlpha);
                path = unityPath + ".png";
                using var png = File.Create(Path.Combine(Out, path));
                new StbImageWriteSharp.ImageWriter().WritePng(image.Data, image.Width, image.Height, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha, png);
            }
            Report.Count("picture");
        }
        catch (Exception e) when (ProjectFiles.OneFiles(e))   // the picture readers throw anything on a damaged file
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
        try
        {
            var text = new StringBuilder("--- !u!1 &1\nMeta:\n");
            foreach (var line in File.ReadLines(meta)) text.Append("  ").Append(line).Append('\n');
            return UnityYaml.Read(text.ToString(), unityPath + ".meta").FirstOrDefault()?.Body;
        }
        catch (Exception e) when (ProjectFiles.OneFiles(e)) { Project.Problems.TryAdd(unityPath + ".meta", e.Message); return null; }   // its picture comes over with the defaults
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
            Attempt("resource", unityPath, () =>
            {
                if (IsPicture(unityPath)) { path = Picture(unityPath); if (path != null) SpriteSidecar(unityPath, path, SpriteId); }
                else if (unityPath.EndsWith(".asset", StringComparison.OrdinalIgnoreCase) && DataScript(unityPath) != null)
                {
                    if (dataAsked.Add(unityPath)) dataToWrite.Enqueue(unityPath);
                    path = unityPath;
                }
                // a shader is found by the name it declares: "shader:Bards/Inspiration Glow" (the renderer's Shader.Find)
                else if (unityPath.EndsWith(".shader", StringComparison.OrdinalIgnoreCase) && DeclaredShaderName(unityPath) is { } shader)
                    path = "shader:" + shader;
            });
            if (path != null) names.TryAdd(name, path);
        }
        Attempt("TMP default font", "TMP Settings", () => ConvertTmpFont(names));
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
