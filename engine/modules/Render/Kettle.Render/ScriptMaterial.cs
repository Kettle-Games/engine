using System.Numerics;

namespace Kettle.Render;

/// <summary>
/// A shader by name, with Unity's API. Kettle draws everything with its one lit shader, so a Shader is only a name
/// a <see cref="Material"/> carries; <see cref="Find"/> gives one for any name. Property IDs and global values work as
/// in Unity: the globals are kept for scripts to read back, and nothing draws with them yet.
/// </summary>
public sealed class Shader
{
    public readonly string name;
    Shader(string name) { this.name = name; }

    static readonly Dictionary<string, Shader> byName = new(StringComparer.Ordinal);
    static readonly Dictionary<string, int> ids = new(StringComparer.Ordinal);
    static readonly List<string> idNames = new();
    static readonly Dictionary<int, Vector4> globals = new();
    static readonly Dictionary<int, Vector4[]> globalArrays = new();
    static readonly Dictionary<int, Texture> globalTextures = new();
    static readonly HashSet<string> globalKeywords = new(StringComparer.Ordinal);
    static readonly Lock gate = new();

    public static Shader Find(string name)
    {
        if (name == null) return null;
        lock (gate)
        {
            if (!byName.TryGetValue(name, out var s)) byName[name] = s = new Shader(name);
            return s;
        }
    }

    /// <summary>The same number for the same name, for the life of the process.</summary>
    public static int PropertyToID(string name)
    {
        lock (gate)
        {
            if (ids.TryGetValue(name, out int id)) return id;
            ids[name] = id = idNames.Count;
            idNames.Add(name);
            return id;
        }
    }

    internal static string NameOf(int id) { lock (gate) return (uint)id < (uint)idNames.Count ? idNames[id] : null; }

    public static void SetGlobalFloat(int id, float value) => globals[id] = new Vector4(value, 0, 0, 0);
    public static void SetGlobalFloat(string name, float value) => SetGlobalFloat(PropertyToID(name), value);
    public static void SetGlobalInt(int id, int value) => SetGlobalFloat(id, value);
    public static void SetGlobalInt(string name, int value) => SetGlobalFloat(PropertyToID(name), value);
    public static void SetGlobalVector(int id, Vector4 value) => globals[id] = value;
    public static void SetGlobalVector(string name, Vector4 value) => SetGlobalVector(PropertyToID(name), value);
    public static void SetGlobalColor(int id, Color value) => globals[id] = value;
    public static void SetGlobalColor(string name, Color value) => SetGlobalColor(PropertyToID(name), value);
    public static void SetGlobalVectorArray(int id, Vector4[] values) => globalArrays[id] = (Vector4[])values.Clone();
    public static void SetGlobalVectorArray(string name, Vector4[] values) => SetGlobalVectorArray(PropertyToID(name), values);
    public static void SetGlobalVectorArray(int id, List<Vector4> values) => globalArrays[id] = values.ToArray();
    public static void SetGlobalVectorArray(string name, List<Vector4> values) => SetGlobalVectorArray(PropertyToID(name), values);

    public static void SetGlobalTexture(int id, Texture value) => globalTextures[id] = value;
    public static void SetGlobalTexture(string name, Texture value) => SetGlobalTexture(PropertyToID(name), value);
    public static Texture GetGlobalTexture(int id) => globalTextures.TryGetValue(id, out var t) ? t : null;
    public static Texture GetGlobalTexture(string name) => GetGlobalTexture(PropertyToID(name));

    public static float GetGlobalFloat(int id) => globals.TryGetValue(id, out var v) ? v.X : 0;
    public static float GetGlobalFloat(string name) => GetGlobalFloat(PropertyToID(name));
    public static int GetGlobalInt(int id) => (int)GetGlobalFloat(id);
    public static int GetGlobalInt(string name) => GetGlobalInt(PropertyToID(name));
    public static Vector4 GetGlobalVector(int id) => globals.TryGetValue(id, out var v) ? v : default;
    public static Vector4 GetGlobalVector(string name) => GetGlobalVector(PropertyToID(name));
    public static Color GetGlobalColor(int id) => GetGlobalVector(id);
    public static Color GetGlobalColor(string name) => GetGlobalVector(PropertyToID(name));
    public static Vector4[] GetGlobalVectorArray(int id) => globalArrays.TryGetValue(id, out var a) ? (Vector4[])a.Clone() : null;
    public static Vector4[] GetGlobalVectorArray(string name) => GetGlobalVectorArray(PropertyToID(name));

    public static void EnableKeyword(string keyword) => globalKeywords.Add(keyword);
    public static void DisableKeyword(string keyword) => globalKeywords.Remove(keyword);
    public static bool IsKeywordEnabled(string keyword) => globalKeywords.Contains(keyword);

    public override string ToString() => name;

    // the properties Kettle's lit shader reads, under the names Unity's built-in and URP shaders give them
    internal static readonly int BaseColor = PropertyToID("_BaseColor"), Color_ = PropertyToID("_Color"),
        Metallic = PropertyToID("_Metallic"), Smoothness = PropertyToID("_Smoothness"), Glossiness = PropertyToID("_Glossiness"),
        EmissionColor = PropertyToID("_EmissionColor"), BaseMap = PropertyToID("_BaseMap"), MainTex = PropertyToID("_MainTex");
}

/// <summary>Named values (floats, vectors, colours and textures) by property ID: what materials and property blocks
/// hold. Textures are kept for scripts to read back; Kettle's lit shader doesn't sample a script's textures yet.</summary>
public abstract class ShaderProperties
{
    internal readonly Dictionary<int, Vector4> values = new();
    internal readonly Dictionary<int, Texture> textures = new();
    internal int version;

    public void SetTexture(int id, Texture value) { textures[id] = value; version++; }
    public void SetTexture(string name, Texture value) => SetTexture(Shader.PropertyToID(name), value);
    public Texture GetTexture(int id) => textures.TryGetValue(id, out var t) ? t : null;
    public Texture GetTexture(string name) => GetTexture(Shader.PropertyToID(name));
    public bool HasTexture(int id) => textures.ContainsKey(id);
    public bool HasTexture(string name) => HasTexture(Shader.PropertyToID(name));

    public bool HasProperty(int id) => values.ContainsKey(id);
    public bool HasProperty(string name) => HasProperty(Shader.PropertyToID(name));

    public void SetFloat(int id, float value) { values[id] = new Vector4(value, 0, 0, 0); version++; }
    public void SetFloat(string name, float value) => SetFloat(Shader.PropertyToID(name), value);
    public void SetInt(int id, int value) => SetFloat(id, value);
    public void SetInt(string name, int value) => SetFloat(Shader.PropertyToID(name), value);
    public void SetInteger(int id, int value) => SetFloat(id, value);
    public void SetInteger(string name, int value) => SetFloat(Shader.PropertyToID(name), value);
    public void SetVector(int id, Vector4 value) { values[id] = value; version++; }
    public void SetVector(string name, Vector4 value) => SetVector(Shader.PropertyToID(name), value);
    public void SetColor(int id, Color value) { values[id] = value; version++; }
    public void SetColor(string name, Color value) => SetColor(Shader.PropertyToID(name), value);

    public float GetFloat(int id) => values.TryGetValue(id, out var v) ? v.X : 0;
    public float GetFloat(string name) => GetFloat(Shader.PropertyToID(name));
    public int GetInt(int id) => (int)GetFloat(id);
    public int GetInt(string name) => GetInt(Shader.PropertyToID(name));
    public int GetInteger(int id) => (int)GetFloat(id);
    public int GetInteger(string name) => GetInt(Shader.PropertyToID(name));
    public Vector4 GetVector(int id) => values.TryGetValue(id, out var v) ? v : default;
    public Vector4 GetVector(string name) => GetVector(Shader.PropertyToID(name));
    public Color GetColor(int id) => GetVector(id);
    public Color GetColor(string name) => GetVector(Shader.PropertyToID(name));

    /// <summary>Overwrites the lit shader's inputs with what is set here: base colour, metallic, smoothness (as 1 -
    /// roughness) and emission.</summary>
    internal void Apply(ref Color color, ref Color emissive, ref float metallic, ref float roughness)
    {
        if (values.TryGetValue(Shader.BaseColor, out var c) || values.TryGetValue(Shader.Color_, out c)) color = c;
        if (values.TryGetValue(Shader.Metallic, out var m)) metallic = m.X;
        if (values.TryGetValue(Shader.Smoothness, out var s) || values.TryGetValue(Shader.Glossiness, out s)) roughness = 1 - s.X;
        if (values.TryGetValue(Shader.EmissionColor, out var e)) emissive = e;
    }
}

/// <summary>
/// A material with Unity's API: a shader name and property values. Kettle's lit shader reads the base colour
/// (<c>_BaseColor</c> or <c>_Color</c>), <c>_Metallic</c>, <c>_Smoothness</c> (or <c>_Glossiness</c>) and
/// <c>_EmissionColor</c>; everything else is kept for scripts to read back.
/// </summary>
public sealed class Material : ShaderProperties
{
    public string name = "";
    public HideFlags hideFlags;
    public Shader shader;
    public int renderQueue = 2000;
    public bool enableInstancing;
    readonly HashSet<string> keywords = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> tags = new(StringComparer.Ordinal);

    public Material(Shader shader)
    {
        this.shader = shader;
        values[Shader.BaseColor] = Vector4.One;
        values[Shader.Smoothness] = new Vector4(0.5f, 0, 0, 0);
    }

    /// <summary>A copy of another material, with its shader and every value.</summary>
    public Material(Material source)
    {
        shader = source.shader; name = source.name; renderQueue = source.renderQueue; enableInstancing = source.enableInstancing;
        foreach (var kv in source.values) values[kv.Key] = kv.Value;
        foreach (var kv in source.textures) textures[kv.Key] = kv.Value;
        keywords.UnionWith(source.keywords);
        foreach (var kv in source.tags) tags[kv.Key] = kv.Value;
    }

    /// <summary>The main colour (<c>_BaseColor</c>, or <c>_Color</c> where only that is set).</summary>
    public Color color
    {
        get => values.TryGetValue(Shader.BaseColor, out var c) || values.TryGetValue(Shader.Color_, out c) ? c : Color.white;
        set { values[Shader.BaseColor] = value; values[Shader.Color_] = value; version++; }
    }

    /// <summary>The main texture (<c>_BaseMap</c>, or <c>_MainTex</c>).</summary>
    public Texture mainTexture
    {
        get => GetTexture(Shader.BaseMap) ?? GetTexture(Shader.MainTex);
        set { textures[Shader.BaseMap] = value; textures[Shader.MainTex] = value; version++; }
    }

    public void EnableKeyword(string keyword) => keywords.Add(keyword);
    public void DisableKeyword(string keyword) => keywords.Remove(keyword);
    public bool IsKeywordEnabled(string keyword) => keywords.Contains(keyword);
    public string[] shaderKeywords { get => keywords.ToArray(); set { keywords.Clear(); if (value != null) keywords.UnionWith(value); } }

    public void SetOverrideTag(string tag, string value) => tags[tag] = value;
    public string GetTag(string tag, bool searchFallbacks, string defaultValue = "") => tags.TryGetValue(tag, out var v) ? v : defaultValue;

    public void CopyPropertiesFromMaterial(Material other)
    {
        foreach (var kv in other.values) values[kv.Key] = kv.Value;
        foreach (var kv in other.textures) textures[kv.Key] = kv.Value;
        version++;
    }

    public override string ToString() => $"{name} (Material)";
}

/// <summary>Per-renderer values laid over its materials' (Unity's MaterialPropertyBlock): set them, then
/// <see cref="Renderer.SetPropertyBlock(MaterialPropertyBlock)"/>.</summary>
public sealed class MaterialPropertyBlock : ShaderProperties
{
    public bool isEmpty => values.Count == 0 && textures.Count == 0;
    /// <summary>Copies these values into <paramref name="other"/> (over what it has).</summary>
    public void CopyTo(MaterialPropertyBlock other)
    {
        foreach (var kv in values) other.values[kv.Key] = kv.Value;
        foreach (var kv in textures) other.textures[kv.Key] = kv.Value;
        other.version++;
    }
    public void Clear() { values.Clear(); textures.Clear(); version++; }
    internal void CopyFrom(ShaderProperties other)
    {
        values.Clear(); textures.Clear();
        if (other != null) foreach (var kv in other.values) values[kv.Key] = kv.Value;
        if (other != null) foreach (var kv in other.textures) textures[kv.Key] = kv.Value;
        version++;
    }
}
