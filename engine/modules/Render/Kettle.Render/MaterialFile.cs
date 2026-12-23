using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace Kettle.Render;

/// <summary>
/// A material saved in the project, at the path a script's <see cref="Material"/> field names (the converter writes
/// Unity's .mat files this way, at their own paths). A Kettle document:
/// <code>{"kettle": "material", "version": 1, "name": "Body", "shader": "Universal Render Pipeline/Lit",
///  "renderQueue": 2000, "keywords": ["_EMISSION"], "colors": {"_BaseColor": [r, g, b, a]}, "floats": {"_Metallic": 0},
///  "vectors": {"_Wind": [x, y, z, w]}, "textures": {"_BaseMap": "Assets/Art/body.png"}}</code>
/// Colours are sRGB, as Unity's .mat files have them. Texture paths load as the project's other pictures do.
/// </summary>
public static class MaterialFile
{
    public static bool Is(ReadOnlySpan<byte> data)
    {
        try
        {
            var r = new Utf8JsonReader(data);
            return r.Read() && r.TokenType == JsonTokenType.StartObject && r.Read() && r.TokenType == JsonTokenType.PropertyName && r.ValueTextEquals("kettle")
                && r.Read() && r.TokenType == JsonTokenType.String && r.ValueTextEquals("material");
        }
        catch (JsonException) { return false; }
    }

    /// <param name="texture">Loads a texture by its project path (null: textures are left out).</param>
    public static Material Read(ReadOnlySpan<byte> data, string name, Func<string, Texture> texture = null)
    {
        using var doc = JsonDocument.Parse(data.ToArray());
        var root = doc.RootElement;
        if (!root.TryGetProperty("kettle", out var k) || k.GetString() != "material") throw new FormatException($"{name}: not a Kettle material");
        string shader = root.TryGetProperty("shader", out var s) ? s.GetString() : "Universal Render Pipeline/Lit";
        var m = new Material(Shader.Find(shader)) { name = root.TryGetProperty("name", out var n) ? n.GetString() : name };
        if (root.TryGetProperty("renderQueue", out var q)) m.renderQueue = q.GetInt32();
        if (root.TryGetProperty("enableInstancing", out var gi)) m.enableInstancing = gi.GetBoolean();
        if (root.TryGetProperty("keywords", out var kw)) foreach (var w in kw.EnumerateArray()) m.EnableKeyword(w.GetString());
        if (root.TryGetProperty("colors", out var cs))
            foreach (var p in cs.EnumerateObject()) { var v = Vec(p.Value); m.SetColor(p.Name, new Color(v.X, v.Y, v.Z, v.W)); }
        if (root.TryGetProperty("floats", out var fs)) foreach (var p in fs.EnumerateObject()) m.SetFloat(p.Name, p.Value.GetSingle());
        if (root.TryGetProperty("vectors", out var vs)) foreach (var p in vs.EnumerateObject()) m.SetVector(p.Name, Vec(p.Value));
        if (texture != null && root.TryGetProperty("textures", out var ts))
            foreach (var p in ts.EnumerateObject())
                if (p.Value.GetString() is { Length: > 0 } path && texture(path) is { } t) m.SetTexture(p.Name, t);
        return m;
    }

    static Vector4 Vec(JsonElement e)
    {
        Span<float> v = stackalloc float[] { 0, 0, 0, 1 };
        int i = 0;
        foreach (var x in e.EnumerateArray()) if (i < 4) v[i++] = x.GetSingle();
        return new Vector4(v[0], v[1], v[2], v[3]);
    }

    /// <summary>A material document from its parts (what the converter writes for a Unity .mat).</summary>
    public static byte[] Write(string name, string shader, int renderQueue, IEnumerable<string> keywords,
        IEnumerable<KeyValuePair<string, Color>> colors, IEnumerable<KeyValuePair<string, float>> floats,
        IEnumerable<KeyValuePair<string, Vector4>> vectors, IEnumerable<KeyValuePair<string, string>> textures, bool enableInstancing = false)
    {
        var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("kettle", "material");
            w.WriteNumber("version", 1);
            w.WriteString("name", name ?? "");
            w.WriteString("shader", shader ?? "Universal Render Pipeline/Lit");
            w.WriteNumber("renderQueue", renderQueue);
            if (enableInstancing) w.WriteBoolean("enableInstancing", true);
            w.WriteStartArray("keywords");
            foreach (var k in keywords ?? []) w.WriteStringValue(k);
            w.WriteEndArray();
            w.WriteStartObject("colors");
            foreach (var (k, c) in colors ?? []) { w.WriteStartArray(k); w.WriteNumberValue(c.r); w.WriteNumberValue(c.g); w.WriteNumberValue(c.b); w.WriteNumberValue(c.a); w.WriteEndArray(); }
            w.WriteEndObject();
            w.WriteStartObject("floats");
            foreach (var (k, f) in floats ?? []) w.WriteNumber(k, f);
            w.WriteEndObject();
            w.WriteStartObject("vectors");
            foreach (var (k, v) in vectors ?? []) { w.WriteStartArray(k); w.WriteNumberValue(v.X); w.WriteNumberValue(v.Y); w.WriteNumberValue(v.Z); w.WriteNumberValue(v.W); w.WriteEndArray(); }
            w.WriteEndObject();
            w.WriteStartObject("textures");
            foreach (var (k, t) in textures ?? []) w.WriteString(k, t);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return ms.ToArray();
    }

    /// <summary>A material document read ahead on a worker (Runtime.AssetPreparers), its pictures started too.</summary>
    internal sealed class Prepared(byte[] bytes) { public readonly byte[] Bytes = bytes; }

    /// <summary>The worker's part: a .mat document's bytes kept for its load, and the pictures it names read ahead
    /// (decoded on workers while the scene is still being read); null for anything else.</summary>
    internal static object Prepare(string path, byte[] bytes)
    {
        if (!path.EndsWith(".mat", StringComparison.OrdinalIgnoreCase) || !Is(bytes)) return null;
        if (Runtime.Preparing is { } r)
        {
            using var doc = JsonDocument.Parse(bytes);
            if (doc.RootElement.TryGetProperty("textures", out var ts) && ts.ValueKind == JsonValueKind.Object)
                foreach (var p in ts.EnumerateObject())
                    if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: > 0 } picture) r.ReadAheadPath(picture);
        }
        return new Prepared(bytes);
    }

    /// <summary>The runtime's loader for <see cref="Material"/> fields: a material document at the path.</summary>
    internal static object Load(Runtime r, string path, Type type)
    {
        if (!type.IsAssignableFrom(typeof(Material)) || type == typeof(object)) return null;
        if (!path.EndsWith(".mat", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".material.json", StringComparison.OrdinalIgnoreCase)) return null;
        // read on a worker while the scene was read (Runtime.ReadAhead), its pictures with it; or here
        var bytes = r.TakePrepared(path) is Prepared ahead ? ahead.Bytes : r.ReadFile?.Invoke(path);
        if (bytes == null) return null;
        if (!Is(bytes))
            throw new FormatException(bytes.AsSpan().StartsWith("%YAML"u8) ? "a Unity .mat file (the converter writes Kettle material documents)" : "not a Kettle material document");
        return Read(bytes, Path.GetFileNameWithoutExtension(path), p => r.Asset(p, typeof(Texture2D)) as Texture);
    }

    /// <summary>A material file changed on disk: read again into the Material made of it (Runtime.AssetReloaders).</summary>
    internal static bool Reload(Runtime r, string path, object asset)
    {
        if (asset is not Material m || Load(r, path, typeof(Material)) is not Material fresh) return false;
        m.Take(fresh);
        return true;
    }
}
