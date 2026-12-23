using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Kettle.Platform;

namespace Kettle.Render;

/// <summary>A surface detail's values as the shader reads them (<c>DetailValue[32]</c> at b2 space3).</summary>
[InlineArray(32)]
struct DetailValues { Vector4 first; }

/// <summary>
/// A game's surface detail (docs/Shaders.md, "Surface details"): <c>shaders/details/NAME.hlsli</c> changes the colour
/// and normal of a surface inside one of Kettle's shaders, and <c>NAME.json</c> beside it says which shader it
/// extends, what switches it on, and what fills its values and textures:
/// <code>
/// {
///   "extends": "Kettle/Flat Lit",
///   "on": {"keyword": "_TILES_ON", "float": "_Tiles"},       // or {"global": "_Paths", "component": "x"}
///   "defaults": {"_TileSize": [0.5, 0.5, 0, 0], "_GroutColor": [0.4, 0.4, 0.4, 1]},
///   "values": [["_TileSize.xy", "_GroutWidth", 0], ["_GroutColor.rgb linear", 1]],
///   "textures": [{"name": "_TileMask", "data": true}]
/// }
/// </code>
/// A value is a number, or a property with an optional swizzle (.x … .w, .r … .a, up to four) and <c>linear</c> (sRGB
/// colour to linear); <c>global:</c> before a name reads the global rather than the material's property. A detail
/// switched on by a material reads its material's properties (their defaults when the material hasn't them); one
/// switched on by a global reads globals. It is on only while every texture it names is set. The ids are resolved
/// once, when the project's details are read; gathering the values allocates nothing.
/// </summary>
sealed class SurfaceDetail
{
    public const int MaxValues = 32, MaxTextures = 4;

    struct Component { public byte Kind; public byte Channel; public bool Linear; public int Id; public float Value; }
    const byte Constant = 0, FromMaterial = 1, FromGlobal = 2;

    struct TextureInput { public int Id; public bool Global, Data; }

    public string Name, Extends, Variant;
    int keywordFloat, onGlobal, onChannel;
    string keyword;
    Component[] components;
    TextureInput[] textures;
    public GpuPipeline[] Pipelines;   // made when first drawn: culled and two-sided (Flat Lit), or one (Flat Terrain)
    public bool Failed;               // its program couldn't be loaded (logged once)

    public bool ByGlobal => onGlobal != 0;
    public int TextureCount => textures.Length;

    /// <summary>The Kettle shaders a detail can extend, and the program that draws each (as the pipeline's
    /// ShaderCompiler.DetailProgram: the shader-details check holds them the same).</summary>
    public static string ProgramOf(string shader) => shader switch
    {
        SceneRenderer.FlatLitShader => "foliage",
        SceneRenderer.FlatTerrainShader => "terrain",
        _ => null,
    };

    /// <summary>Reads a project's details (<c>shaders/details/*.json</c>); one that can't be read is logged and left out.</summary>
    public static List<SurfaceDetail> Load(string projectRoot)
    {
        var list = new List<SurfaceDetail>();
        string dir = Path.Combine(projectRoot ?? ".", "shaders", "details");
        if (!Directory.Exists(dir)) return list;
        foreach (var json in Directory.EnumerateFiles(dir, "*.json").Order(StringComparer.Ordinal))
        {
            string name = Path.GetFileNameWithoutExtension(json);
            try { list.Add(Parse(name, File.ReadAllText(json))); }
            catch (Exception e) when (e is JsonException or FormatException or InvalidDataException or KeyNotFoundException or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                Log.Error($"surface detail {name}: {e.Message}");
            }
        }
        return list;
    }

    public static SurfaceDetail Parse(string name, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var d = new SurfaceDetail { Name = name };
        d.Extends = root.TryGetProperty("extends", out var ex) ? ex.GetString() : null;
        string program = ProgramOf(d.Extends ?? "")
            ?? throw new InvalidDataException($"\"extends\": \"{d.Extends}\" isn't a Kettle shader that takes a detail ({SceneRenderer.FlatLitShader}, {SceneRenderer.FlatTerrainShader})");
        d.Variant = program + "+" + name;

        if (!root.TryGetProperty("on", out var on)) throw new InvalidDataException("no \"on\": what switches it on");
        if (on.TryGetProperty("global", out var g))
        {
            d.onGlobal = Shader.PropertyToID(g.GetString());
            d.onChannel = on.TryGetProperty("component", out var c) ? Channel(c.GetString()) : 0;
        }
        else
        {
            if (on.TryGetProperty("keyword", out var k)) d.keyword = k.GetString();
            if (on.TryGetProperty("float", out var f)) d.keywordFloat = Shader.PropertyToID(f.GetString());
            if (d.keyword == null && d.keywordFloat == 0) throw new InvalidDataException("\"on\" names no keyword, float or global");
        }

        var defaults = new Dictionary<string, Vector4>(StringComparer.Ordinal);
        if (root.TryGetProperty("defaults", out var defs))
            foreach (var p in defs.EnumerateObject()) defaults[p.Name] = Vec(p.Value);

        var comps = new List<Component>();
        if (root.TryGetProperty("values", out var values))
            foreach (var slot in values.EnumerateArray())
            {
                int start = comps.Count;
                foreach (var e in slot.EnumerateArray())
                {
                    if (e.ValueKind == JsonValueKind.Number) { comps.Add(new Component { Kind = Constant, Value = e.GetSingle() }); continue; }
                    string text = e.GetString() ?? "";
                    var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (words.Length == 0) throw new FormatException($"an empty value in slot {start / 4}");
                    bool linear = words.Length > 1 && words[1] == "linear";
                    if (words.Length > 2 || words.Length == 2 && !linear) throw new FormatException($"\"{text}\": a property, a swizzle and \"linear\" only");
                    string prop = words[0];
                    bool global = d.ByGlobal;
                    if (prop.StartsWith("global:", StringComparison.Ordinal)) { global = true; prop = prop[7..]; }
                    string swizzle = "x";
                    int dot = prop.IndexOf('.');
                    if (dot > 0) { swizzle = prop[(dot + 1)..]; prop = prop[..dot]; }
                    if (swizzle.Length is < 1 or > 4) throw new FormatException($"\"{text}\": a swizzle of one to four");
                    int id = Shader.PropertyToID(prop);
                    var def = defaults.TryGetValue(prop, out var dv) ? dv : Vector4.Zero;
                    foreach (char ch in swizzle)
                    {
                        int channel = Channel(ch.ToString());
                        comps.Add(new Component { Kind = global ? FromGlobal : FromMaterial, Channel = (byte)channel, Linear = linear, Id = id, Value = def[channel] });
                    }
                }
                int used = comps.Count - start;
                if (used > 4) throw new FormatException($"slot {start / 4} holds {used} numbers (four at most)");
                for (; used < 4; used++) comps.Add(new Component { Kind = Constant });
            }
        if (comps.Count > MaxValues * 4) throw new FormatException($"{comps.Count / 4} slots of values ({MaxValues} at most)");
        d.components = comps.ToArray();

        var texs = new List<TextureInput>();
        if (root.TryGetProperty("textures", out var tx))
            foreach (var t in tx.EnumerateArray())
            {
                string tn = t.ValueKind == JsonValueKind.String ? t.GetString() : t.GetProperty("name").GetString();
                bool global = d.ByGlobal;
                if (tn.StartsWith("global:", StringComparison.Ordinal)) { global = true; tn = tn[7..]; }
                bool data = t.ValueKind == JsonValueKind.Object && t.TryGetProperty("data", out var dd) && dd.GetBoolean();
                texs.Add(new TextureInput { Id = Shader.PropertyToID(tn), Global = global, Data = data });
            }
        if (texs.Count > MaxTextures) throw new FormatException($"{texs.Count} textures ({MaxTextures} at most)");
        // Flat Terrain's fourth map is the ground's own (coarser chunks' normals: SceneRenderer.TerrainShading)
        if (d.Extends == SceneRenderer.FlatTerrainShader && texs.Count > MaxTextures - 1)
            throw new FormatException($"{texs.Count} textures ({MaxTextures - 1} at most on {SceneRenderer.FlatTerrainShader})");
        d.textures = texs.ToArray();
        return d;
    }

    static int Channel(string c) => c switch
    {
        "x" or "r" => 0, "y" or "g" => 1, "z" or "b" => 2, "w" or "a" => 3,
        _ => throw new FormatException($"\"{c}\" isn't a component (x, y, z, w or r, g, b, a)"),
    };

    static Vector4 Vec(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Number) return new Vector4(e.GetSingle(), 0, 0, 0);
        var v = Vector4.Zero;
        int i = 0;
        foreach (var x in e.EnumerateArray()) { if (i < 4) v = v.WithElement(i, x.GetSingle()); i++; }
        return v;
    }

    /// <summary>Whether it's on for a draw with this material (null: a global detail).</summary>
    public bool On(Material m)
    {
        if (ByGlobal)
        {
            if (Shader.GetGlobalVector(onGlobal)[onChannel] <= 0) return false;
        }
        else
        {
            if (m == null) return false;
            bool on = keywordFloat != 0 && m.values.TryGetValue(keywordFloat, out var f) && f.X > 0.5f;
            if (!on && (keyword == null || !m.IsKeywordEnabled(keyword))) return false;
        }
        foreach (var t in textures)
            if ((t.Global ? Shader.GetGlobalTexture(t.Id) : m?.GetTexture(t.Id)) is not Texture2D) return false;
        return true;
    }

    /// <summary>Its values for a draw (no allocation).</summary>
    public void Gather(Material m, ref DetailValues into)
    {
        into = default;
        for (int i = 0; i < components.Length; i++)
        {
            ref readonly var c = ref components[i];
            float x;
            if (c.Kind == Constant) x = c.Value;
            else if (c.Kind == FromGlobal) x = Shader.TryGetGlobalVector(c.Id, out var gv) ? gv[c.Channel] : c.Value;
            else x = m != null && m.values.TryGetValue(c.Id, out var mv) ? mv[c.Channel] : c.Value;
            if (c.Linear) x = x <= 0.04045f ? x / 12.92f : MathF.Pow((x + 0.055f) / 1.055f, 2.4f);
            into[i >> 2] = into[i >> 2].WithElement(i & 3, x);
        }
    }

    /// <summary>Its texture in slot <paramref name="i"/> (null when it isn't set), and whether it's data (linear,
    /// clamped) rather than colour.</summary>
    public Texture2D Texture(Material m, int i, out bool data)
    {
        var t = textures[i];
        data = t.Data;
        return (t.Global ? Shader.GetGlobalTexture(t.Id) : m?.GetTexture(t.Id)) as Texture2D;
    }
}
