using System.Numerics;

namespace Kettle.Render;

/// <summary>
/// A shader by name, with Unity's API. Kettle draws everything with its one lit shader, so a Shader is only a name
/// a <see cref="Material"/> carries; <see cref="Find"/> gives one for any name. Property IDs and global values work as
/// in Unity: the globals are kept for scripts to read back, and nothing draws with them yet.
/// </summary>
public sealed class Shader : Object
{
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
        Shader s;
        lock (gate)
        {
            if (byName.TryGetValue(name, out s)) return s;
            if (shaderAliases.TryGetValue(name, out var to)) name = to;
            if (byName.TryGetValue(name, out s)) return s;
            byName[name] = s = new Shader(name);
        }
        Material.NotYet(name);   // once per name: what a game asks for and doesn't get drawn as its own
        return s;
    }

    /// <summary>The same number for the same name, for the life of the process.</summary>
    public static int PropertyToID(string name)
    {
        lock (gate)
        {
            if (ids.TryGetValue(name, out int id)) return id;
            if (propertyAliases.TryGetValue(name, out var to))
            {
                if (!ids.TryGetValue(to, out id)) { ids[to] = id = idNames.Count; idNames.Add(to); }
                ids[name] = id;   // the game's name, the same id
                return id;
            }
            ids[name] = id = idNames.Count;
            idNames.Add(name);
            return id;
        }
    }

    static readonly Dictionary<string, string> shaderAliases = new(StringComparer.Ordinal), propertyAliases = new(StringComparer.Ordinal);

    /// <summary>Kettle: a game's own name for one of Kettle's shaders, or for a property or global ("_GameWind" for
    /// "_Wind"). Find and PropertyToID then give the same shader and id for either name, so a game's materials and
    /// scripts keep their names (a game's <c>shader-map.json</c>, <see cref="ShaderMap"/>). Made before the name is
    /// first used; false (and nothing changed) when <paramref name="from"/> already has a shader or an id of its own.</summary>
    public static bool Alias(string from, string to, bool property)
    {
        lock (gate)
        {
            if (property)
            {
                if (ids.TryGetValue(from, out int had)) return ids.TryGetValue(to, out int want) && had == want;
                propertyAliases[from] = to;
            }
            else
            {
                if (byName.TryGetValue(from, out var had)) return had.name == to;
                shaderAliases[from] = to;
            }
            return true;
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
    /// <summary>Copied in: into the array already held when the length is the same (Bards' benders, every frame).</summary>
    public static void SetGlobalVectorArray(int id, Vector4[] values)
    {
        if (globalArrays.TryGetValue(id, out var had) && had.Length == values.Length) values.CopyTo(had, 0);
        else globalArrays[id] = (Vector4[])values.Clone();
    }
    public static void SetGlobalVectorArray(string name, Vector4[] values) => SetGlobalVectorArray(PropertyToID(name), values);
    public static void SetGlobalVectorArray(int id, List<Vector4> values)
    {
        if (globalArrays.TryGetValue(id, out var had) && had.Length == values.Count) values.CopyTo(had);
        else globalArrays[id] = values.ToArray();
    }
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
    internal static bool TryGetGlobalVector(int id, out Vector4 v) => globals.TryGetValue(id, out v);
    public static Vector4 GetGlobalVector(string name) => GetGlobalVector(PropertyToID(name));
    public static Color GetGlobalColor(int id) => GetGlobalVector(id);
    public static Color GetGlobalColor(string name) => GetGlobalVector(PropertyToID(name));
    public static Vector4[] GetGlobalVectorArray(int id) => globalArrays.TryGetValue(id, out var a) ? (Vector4[])a.Clone() : null;
    /// <summary>The global array as stored (no copy): for the renderer, which only reads it.</summary>
    internal static Vector4[] GlobalArray(int id) => globalArrays.TryGetValue(id, out var a) ? a : null;
    public static Vector4[] GetGlobalVectorArray(string name) => GetGlobalVectorArray(PropertyToID(name));

    public static void EnableKeyword(string keyword) => globalKeywords.Add(keyword);
    public static void DisableKeyword(string keyword) => globalKeywords.Remove(keyword);
    public static bool IsKeywordEnabled(string keyword) => globalKeywords.Contains(keyword);

    /// <summary>Every shader draws here (with Kettle's lit shader).</summary>
    public bool isSupported => true;

    public override string ToString() => name;

    // the properties Kettle's lit shader reads, under the names Unity's built-in and URP shaders give them
    internal static readonly int BaseColor = PropertyToID("_BaseColor"), Color_ = PropertyToID("_Color"),
        Metallic = PropertyToID("_Metallic"), Smoothness = PropertyToID("_Smoothness"), Glossiness = PropertyToID("_Glossiness"),
        EmissionColor = PropertyToID("_EmissionColor"), BaseMap = PropertyToID("_BaseMap"), MainTex = PropertyToID("_MainTex");
}

/// <summary>Named values (floats, vectors, colours and textures) by property ID: what materials and property blocks
/// hold. Textures are kept for scripts to read back; Kettle's lit shader doesn't sample a script's textures yet.</summary>
public abstract class ShaderProperties : Object
{
    internal readonly Dictionary<int, Vector4> values = new();
    internal readonly Dictionary<int, Texture> textures = new();
    internal readonly Dictionary<int, Matrix4x4> matrices = new();
    internal readonly Dictionary<int, Array> arrays = new();   // float[], Vector4[] or Matrix4x4[], copies
    internal int version;

    public void SetMatrix(int id, Matrix4x4 value) { matrices[id] = value; version++; }
    public void SetMatrix(string name, Matrix4x4 value) => SetMatrix(Shader.PropertyToID(name), value);
    public Matrix4x4 GetMatrix(int id) => matrices.TryGetValue(id, out var m) ? m : Matrix4x4.Identity;
    public Matrix4x4 GetMatrix(string name) => GetMatrix(Shader.PropertyToID(name));
    public bool HasMatrix(int id) => matrices.ContainsKey(id);
    public bool HasMatrix(string name) => HasMatrix(Shader.PropertyToID(name));

    // arrays: kept as copies (Unity copies too); setting the same length again reuses the copy
    void SetArray<T>(int id, ReadOnlySpan<T> values)
    {
        if (!arrays.TryGetValue(id, out var a) || a is not T[] old || old.Length != values.Length) arrays[id] = a = new T[values.Length];
        values.CopyTo((T[])a);
        version++;
    }
    T[] GetArray<T>(int id) => arrays.TryGetValue(id, out var a) && a is T[] t ? (T[])t.Clone() : null;
    void GetArray<T>(int id, List<T> into) { into.Clear(); if (arrays.TryGetValue(id, out var a) && a is T[] t) into.AddRange(t); }

    public void SetFloatArray(int id, float[] values) => SetArray<float>(id, values);
    public void SetFloatArray(string name, float[] values) => SetArray<float>(Shader.PropertyToID(name), values);
    public void SetFloatArray(int id, List<float> values) => SetArray<float>(id, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(values));
    public void SetFloatArray(string name, List<float> values) => SetFloatArray(Shader.PropertyToID(name), values);
    public void SetVectorArray(int id, Vector4[] values) => SetArray<Vector4>(id, values);
    public void SetVectorArray(string name, Vector4[] values) => SetArray<Vector4>(Shader.PropertyToID(name), values);
    public void SetVectorArray(int id, List<Vector4> values) => SetArray<Vector4>(id, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(values));
    public void SetVectorArray(string name, List<Vector4> values) => SetVectorArray(Shader.PropertyToID(name), values);
    public void SetMatrixArray(int id, Matrix4x4[] values) => SetArray<Matrix4x4>(id, values);
    public void SetMatrixArray(string name, Matrix4x4[] values) => SetArray<Matrix4x4>(Shader.PropertyToID(name), values);
    public void SetMatrixArray(int id, List<Matrix4x4> values) => SetArray<Matrix4x4>(id, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(values));
    public void SetMatrixArray(string name, List<Matrix4x4> values) => SetMatrixArray(Shader.PropertyToID(name), values);
    public float[] GetFloatArray(int id) => GetArray<float>(id);
    public float[] GetFloatArray(string name) => GetArray<float>(Shader.PropertyToID(name));
    public void GetFloatArray(int id, List<float> values) => GetArray(id, values);
    public void GetFloatArray(string name, List<float> values) => GetArray(Shader.PropertyToID(name), values);
    public Vector4[] GetVectorArray(int id) => GetArray<Vector4>(id);
    public Vector4[] GetVectorArray(string name) => GetArray<Vector4>(Shader.PropertyToID(name));
    public void GetVectorArray(int id, List<Vector4> values) => GetArray(id, values);
    public void GetVectorArray(string name, List<Vector4> values) => GetArray(Shader.PropertyToID(name), values);
    public Matrix4x4[] GetMatrixArray(int id) => GetArray<Matrix4x4>(id);
    public Matrix4x4[] GetMatrixArray(string name) => GetArray<Matrix4x4>(Shader.PropertyToID(name));

    /// <summary>Whether a value was set under this id: a float, an integer, a colour and a vector are one store, as
    /// they are to a shader.</summary>
    public bool HasFloat(int id) => values.ContainsKey(id);
    public bool HasFloat(string name) => HasFloat(Shader.PropertyToID(name));
    public bool HasInt(int id) => values.ContainsKey(id);
    public bool HasInt(string name) => HasInt(Shader.PropertyToID(name));
    public bool HasInteger(int id) => values.ContainsKey(id);
    public bool HasInteger(string name) => HasInteger(Shader.PropertyToID(name));
    public bool HasColor(int id) => values.ContainsKey(id);
    public bool HasColor(string name) => HasColor(Shader.PropertyToID(name));
    public bool HasVector(int id) => values.ContainsKey(id);
    public bool HasVector(string name) => HasVector(Shader.PropertyToID(name));

    internal void CopyAll(ShaderProperties from)
    {
        foreach (var kv in from.values) values[kv.Key] = kv.Value;
        if (from.values.ContainsKey(Shader.BaseColor) || from.values.ContainsKey(Shader.Color_)) ColourSet();
        foreach (var kv in from.textures) textures[kv.Key] = kv.Value;
        foreach (var kv in from.matrices) matrices[kv.Key] = kv.Value;
        foreach (var kv in from.arrays) arrays[kv.Key] = (Array)kv.Value.Clone();
        version++;
    }

    internal void ClearAll() { values.Clear(); textures.Clear(); matrices.Clear(); arrays.Clear(); version++; }

    public void SetTexture(int id, Texture value) { textures[id] = value; version++; }
    public void SetTexture(string name, Texture value) => SetTexture(Shader.PropertyToID(name), value);
    public Texture GetTexture(int id) => textures.TryGetValue(id, out var t) ? t : null;
    public Texture GetTexture(string name) => GetTexture(Shader.PropertyToID(name));
    public bool HasTexture(int id) => textures.ContainsKey(id);
    public bool HasTexture(string name) => HasTexture(Shader.PropertyToID(name));

    public bool HasProperty(int id) => values.ContainsKey(id) || textures.ContainsKey(id) || matrices.ContainsKey(id) || arrays.ContainsKey(id);
    public bool HasProperty(string name) => HasProperty(Shader.PropertyToID(name));

    public void SetFloat(int id, float value) { values[id] = new Vector4(value, 0, 0, 0); version++; }
    public void SetFloat(string name, float value) => SetFloat(Shader.PropertyToID(name), value);
    public void SetInt(int id, int value) => SetFloat(id, value);
    public void SetInt(string name, int value) => SetFloat(Shader.PropertyToID(name), value);
    public void SetInteger(int id, int value) => SetFloat(id, value);
    public void SetInteger(string name, int value) => SetFloat(Shader.PropertyToID(name), value);
    public void SetVector(int id, Vector4 value) { values[id] = value; version++; if (id == Shader.BaseColor || id == Shader.Color_) ColourSet(); }
    public void SetVector(string name, Vector4 value) => SetVector(Shader.PropertyToID(name), value);
    public void SetColor(int id, Color value) { values[id] = value; version++; if (id == Shader.BaseColor || id == Shader.Color_) ColourSet(); }
    private protected virtual void ColourSet() { }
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
    internal virtual void Apply(ref Color color, ref Color emissive, ref float metallic, ref float roughness)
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
    protected override Object Copy() => new Material(this);
    public Shader shader;
    public int renderQueue = 2000;
    /// <summary>Drawn see-through: a queue past <see cref="RenderQueue.GeometryLast"/>, as in Unity.</summary>
    internal bool Transparent => renderQueue > (int)RenderQueue.GeometryLast;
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
        CopyAll(source);
        colourSet = source.colourSet;
        keywords.UnionWith(source.keywords);
        foreach (var kv in source.tags) tags[kv.Key] = kv.Value;
    }

    /// <summary>Takes another material's shader and every value as its own, in place (its file read again): what
    /// holds this material draws the new one.</summary>
    internal void Take(Material from)
    {
        shader = from.shader; renderQueue = from.renderQueue; enableInstancing = from.enableInstancing;
        ClearAll();
        CopyAll(from);
        colourSet = from.colourSet;
        keywords.Clear(); keywords.UnionWith(from.keywords);
        tags.Clear(); foreach (var kv in from.tags) tags[kv.Key] = kv.Value;
    }

    /// <summary>The main colour (<c>_BaseColor</c>, or <c>_Color</c> where only that is set).</summary>
    public Color color
    {
        get => values.TryGetValue(Shader.BaseColor, out var c) || values.TryGetValue(Shader.Color_, out c) ? c : Color.white;
        set { values[Shader.BaseColor] = value; values[Shader.Color_] = value; version++; colourSet = true; }
    }

    // ---- shaders Kettle can't run: drawn with the lit shader, coloured sensibly rather than white ----

    bool colourSet;   // a base colour set by a script or a material file (not the white every material starts with)
    private protected override void ColourSet() => colourSet = true;
    static readonly HashSet<string> warned = new(StringComparer.Ordinal);

    /// <summary>Shaders the lit shader stands in for (Unity's and URP's, sprites, UI, particles) or that Kettle draws
    /// with its own (the "Kettle/…" shaders, docs/Shaders.md).</summary>
    internal static bool Runs(string shader) => shader == null || shader.Length == 0
        || shader.StartsWith("Universal Render Pipeline/", StringComparison.Ordinal) || shader.StartsWith("Standard", StringComparison.Ordinal)
        || shader.StartsWith("Unlit/", StringComparison.Ordinal) || shader.StartsWith("Sprites/", StringComparison.Ordinal)
        || shader.StartsWith("UI/", StringComparison.Ordinal) || shader.StartsWith("Particles/", StringComparison.Ordinal)
        || shader.StartsWith("Legacy Shaders/", StringComparison.Ordinal) || shader.StartsWith("Mobile/", StringComparison.Ordinal)
        || shader.StartsWith("Kettle", StringComparison.Ordinal) || shader.StartsWith("Hidden/", StringComparison.Ordinal)
        // UI: GameUI draws text as MSDF and clips the map with its round mask; a Graphic's material isn't used
        || shader.StartsWith("TextMeshPro/", StringComparison.Ordinal)
        || shader == "Lit";

    /// <summary>Logs once per name that a shader isn't drawn as its own (Shader.Find of it, or a material on it).</summary>
    internal static void NotYet(string shader)
    {
        if (Runs(shader)) return;
        bool first;
        lock (warned) first = warned.Add(shader);
        if (first) Log.Info($"not yet: shader \"{shader}\" draws with Kettle's lit shader");
    }

    internal override void Apply(ref Color color, ref Color emissive, ref float metallic, ref float roughness)
    {
        base.Apply(ref color, ref emissive, ref metallic, ref roughness);
        var s = shader?.name;
        if (Runs(s)) return;
        NotYet(s);
        if (colourSet) return;
        // no base colour: the first colour it has (a tint, a ground or top colour), else a mid grey
        color = new Color(0.5f, 0.5f, 0.5f, 1);
        foreach (var kv in values)
        {
            if (kv.Key == Shader.BaseColor) continue;
            var n = Shader.NameOf(kv.Key);
            if (n != null && (n.Contains("Color", StringComparison.Ordinal) || n.Contains("Colour", StringComparison.Ordinal) || n.Contains("Tint", StringComparison.Ordinal)))
            { color = kv.Value; break; }
        }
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

    public void CopyPropertiesFromMaterial(Material other) => CopyAll(other);

    public override string ToString() => $"{name} (Material)";
}

/// <summary>Per-renderer values laid over its materials' (Unity's MaterialPropertyBlock): set them, then
/// <see cref="Renderer.SetPropertyBlock(MaterialPropertyBlock)"/>.</summary>
public sealed class MaterialPropertyBlock : ShaderProperties
{
    public bool isEmpty => values.Count == 0 && textures.Count == 0 && matrices.Count == 0 && arrays.Count == 0;
    /// <summary>Copies these values into <paramref name="other"/> (over what it has).</summary>
    public void CopyTo(MaterialPropertyBlock other) => other.CopyAll(this);
    public void Clear() => ClearAll();
    internal void CopyFrom(ShaderProperties other)
    {
        ClearAll();
        if (other != null) CopyAll(other);
    }
}
