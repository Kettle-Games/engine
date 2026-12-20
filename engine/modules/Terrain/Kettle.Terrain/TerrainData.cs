using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace Kettle.Terrain;

/// <summary>
/// A terrain's heights and how they were made, saved as <c>*.terrain.json</c>: a size, a resolution, a base (flat at
/// a height, or a 16-bit raw heightmap beside the file), then layers of sculpt strokes. Strokes are vector data, never
/// pixels: they are applied again on load at the terrain's resolution, and each one is a line of its own in the file,
/// so two people's strokes merge like text. Heights are in metres, row = z, sample 0 at the terrain's corner.
/// </summary>
public sealed class TerrainData : Object
{
    /// <summary>Samples a side (at least 2).</summary>
    public int Resolution = 129;
    /// <summary>Width (x), the height a raw base's full value means (y), and depth (z), in metres.</summary>
    public Vector3 Size = new(128, 32, 128);
    /// <summary>A flat base's height.</summary>
    public float BaseHeight;
    /// <summary>A raw base: 16-bit little-endian samples, Resolution², row = z, relative to the file (null: flat).</summary>
    public string BaseFile;
    public readonly List<TerrainEditLayer> Layers = new();

    /// <summary>The heights now, in metres (Resolution², row = z).</summary>
    public float[] Heights { get; private set; }
    /// <summary>Bumped on every change to the heights.</summary>
    public int Version { get; private set; }
    /// <summary>The folder the file was read from (raw bases are relative to it).</summary>
    public string Folder;

    readonly HeightRaster raster = new();
    float[] baseHeights;

    public float StepX => Size.X / (Resolution - 1);
    public float StepZ => Size.Z / (Resolution - 1);

    /// <summary>Works the heights out again: the base, then every visible layer's strokes in order.</summary>
    public void Rebuild()
    {
        if (Resolution < 2) throw new InvalidDataException($"a terrain needs at least 2 samples a side, not {Resolution}");
        int n = Resolution * Resolution;
        if (Heights == null || Heights.Length != n) Heights = new float[n];
        if (BaseFile != null)
        {
            if (baseHeights == null || baseHeights.Length != n)
            {
                var bytes = File.ReadAllBytes(Path.Combine(Folder ?? ".", BaseFile));
                if (bytes.Length < n * 2) throw new InvalidDataException($"{BaseFile}: {bytes.Length} bytes, a {Resolution}² raw heightmap needs {n * 2}");
                baseHeights = new float[n];
                for (int i = 0; i < n; i++) baseHeights[i] = (bytes[i * 2] | bytes[i * 2 + 1] << 8) / 65535f * Size.Y;
            }
            Array.Copy(baseHeights, Heights, n);
        }
        else Array.Fill(Heights, BaseHeight);
        foreach (var layer in Layers)
        {
            if (!layer.Visible) continue;
            foreach (var s in layer.Strokes) Rasterize(s, layer.Opacity);
        }
        Version++;
    }

    void Rasterize(TerrainStroke s, float opacity)
    {
        for (int i = 0; i < s.Dabs.Count; i++) raster.Apply(Heights, Resolution, StepX, StepZ, s, s.Dabs[i], opacity, out _);
    }

    /// <summary>Adds a stroke to a layer (made if missing) and applies it.</summary>
    public void AddStroke(TerrainStroke stroke, string layer = "Layer")
    {
        if (Heights == null) Rebuild();
        var l = Layers.Find(x => x.Name == layer);
        if (l == null) Layers.Add(l = new TerrainEditLayer { Name = layer });
        l.Strokes.Add(stroke);
        if (l.Visible) Rasterize(stroke, l.Opacity);
        Version++;
    }

    float H(int x, int z) => Heights[z * Resolution + x];

    /// <summary>The height (metres) at terrain-local x, z, on the same triangles the mesh and the collider use.
    /// Outside the terrain, the nearest edge.</summary>
    public float Height(float x, float z)
    {
        float fx = Math.Clamp(x / StepX, 0, Resolution - 1), fz = Math.Clamp(z / StepZ, 0, Resolution - 1);
        int ix = Math.Min((int)fx, Resolution - 2), iz = Math.Min((int)fz, Resolution - 2);
        float u = fx - ix, v = fz - iz;
        float h00 = H(ix, iz), h10 = H(ix + 1, iz), h01 = H(ix, iz + 1), h11 = H(ix + 1, iz + 1);
        // each cell is two triangles split from (x, z) to (x+1, z+1)
        return u >= v ? h00 + (h10 - h00) * u + (h11 - h10) * v : h00 + (h11 - h01) * u + (h01 - h00) * v;
    }

    // ---- Unity's names ----

    /// <summary>Width, height range and length in metres (Unity's TerrainData.size). Setting it rebuilds the heights.</summary>
    public Vector3 size { get => Size; set { if (Size != value) { Size = value; Rebuild(); } } }
    /// <summary>Height samples along each side.</summary>
    public int heightmapResolution => Resolution;
    public int holesResolution => Resolution - 1;
    /// <summary>Kettle's terrains have no holes.</summary>
    public bool IsHole(int x, int y) => false;
    /// <summary>The height at normalised x, y (0..1 across the terrain), in metres.</summary>
    public float GetInterpolatedHeight(float x, float y) => Height(x * Size.X, y * Size.Z);
    public Vector3 GetInterpolatedNormal(float x, float y) => Normal(x * Size.X, y * Size.Z);
    /// <summary>The height of sample (x, y), in metres.</summary>
    public float GetHeight(int x, int y) => H(Math.Clamp(x, 0, Resolution - 1), Math.Clamp(y, 0, Resolution - 1));
    /// <summary>Unity's GPU copy of the heights, normalised as Unity's: metres ÷ size.y × 32766/65535 (so the
    /// highest a terrain goes reads just under 0.5), one float a sample, row = z from the terrain's corner (as
    /// <see cref="GetHeight"/>). One per terrain, refreshed when the heights change (Bards' ground fog lies on it).</summary>
    public Texture heightmapTexture
    {
        get
        {
            if (Heights == null) Rebuild();
            if (heightTexture == null || heightTexture.width != Resolution)
            {
                heightTexture = new Kettle.Render.FloatTexture(Resolution, Resolution) { name = name + " heights" };
                heightTextureVersion = -1;
            }
            if (heightTextureVersion != Version)
            {
                float scale = Size.Y > 0 ? 32766f / 65535f / Size.Y : 0;
                var values = heightTexture.values;
                for (int i = 0; i < values.Length; i++) values[i] = Heights[i] * scale;
                heightTexture.Apply();
                heightTextureVersion = Version;
            }
            return heightTexture;
        }
    }
    Kettle.Render.FloatTexture heightTexture;
    int heightTextureVersion = -1;

    /// <summary>The terrain's box in its own space: from its corner across its size, as high as its heights reach.</summary>
    public Bounds bounds
    {
        get
        {
            float lo = 0, hi = Size.Y;
            if (Heights is { Length: > 0 } h)
            {
                lo = float.MaxValue; hi = float.MinValue;
                foreach (float v in h) { if (v < lo) lo = v; if (v > hi) hi = v; }
            }
            var b = new Bounds();
            b.SetMinMax(new Vector3(0, lo, 0), new Vector3(Size.X, hi, Size.Z));
            return b;
        }
    }

    /// <summary>The pictures painted over the terrain as the file names them (<c>"paint"</c>): the first covers it
    /// all (a converted Unity terrain's layers).</summary>
    public readonly List<TerrainPaint> Paint = new();

    /// <summary>Loads a picture by its project path, for <see cref="terrainLayers"/> (the terrain system sets it).</summary>
    public Func<string, Texture2D> LoadPicture;
    TerrainLayer[] layers;

    /// <summary>The surface pictures painted over the terrain (Unity's terrain layers): those <see cref="Paint"/> names,
    /// their pictures loaded the first time they're asked for, or ones set from code.</summary>
    public TerrainLayer[] terrainLayers
    {
        get => layers ??= Paint.Select(p => new TerrainLayer
        {
            name = p.Name ?? "",
            diffuseTexture = p.Diffuse != null ? LoadPicture?.Invoke(p.Diffuse) : null,
            tileSize = p.TileSize,
            tileOffset = p.TileOffset,
        }).ToArray();
        set => layers = value ?? [];
    }

    /// <summary>The smooth surface normal at sample (x, z) (central differences).</summary>
    public Vector3 SampleNormal(int x, int z)
    {
        int x0 = Math.Max(0, x - 1), x1 = Math.Min(Resolution - 1, x + 1);
        int z0 = Math.Max(0, z - 1), z1 = Math.Min(Resolution - 1, z + 1);
        float dx = (H(x1, z) - H(x0, z)) / ((x1 - x0) * StepX);
        float dz = (H(x, z1) - H(x, z0)) / ((z1 - z0) * StepZ);
        return Vector3.Normalize(new Vector3(-dx, 1, -dz));
    }

    /// <summary>The surface normal at terrain-local x, z (blended from the samples around it).</summary>
    public Vector3 Normal(float x, float z)
    {
        float fx = Math.Clamp(x / StepX, 0, Resolution - 1), fz = Math.Clamp(z / StepZ, 0, Resolution - 1);
        int ix = Math.Min((int)fx, Resolution - 2), iz = Math.Min((int)fz, Resolution - 2);
        float u = fx - ix, v = fz - iz;
        var n = Vector3.Lerp(Vector3.Lerp(SampleNormal(ix, iz), SampleNormal(ix + 1, iz), u),
                             Vector3.Lerp(SampleNormal(ix, iz + 1), SampleNormal(ix + 1, iz + 1), u), v);
        return Vector3.Normalize(n);
    }

    // ---- the file ----

    public static TerrainData Load(string path)
    {
        var d = Parse(File.ReadAllText(path), path);
        d.Folder = Path.GetDirectoryName(Path.GetFullPath(path));
        d.Rebuild();
        return d;
    }

    public void Save(string path) => File.WriteAllText(path, ToJson());

    /// <summary>Reads a terrain file (without working the heights out: call <see cref="Rebuild"/>).</summary>
    public static TerrainData Parse(string json, string where = "terrain")
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var r = doc.RootElement;
        if (!r.TryGetProperty("kettle", out var k) || k.GetString() != "terrain") throw new InvalidDataException($"{where}: not a terrain file (\"kettle\": \"terrain\")");
        int version = r.TryGetProperty("version", out var v) ? v.GetInt32() : 1;
        if (version != 1) throw new InvalidDataException($"{where}: terrain version {version} is newer than this engine reads (1)");
        var d = new TerrainData();
        if (r.TryGetProperty("resolution", out var res)) d.Resolution = res.GetInt32();
        if (r.TryGetProperty("size", out var size)) d.Size = new Vector3(size[0].GetSingle(), size[1].GetSingle(), size[2].GetSingle());
        if (r.TryGetProperty("base", out var b))
        {
            if (b.TryGetProperty("height", out var bh)) d.BaseHeight = bh.GetSingle();
            if (b.TryGetProperty("heights", out var bf)) d.BaseFile = bf.GetString();
        }
        if (r.TryGetProperty("paint", out var paint))
            foreach (var p in paint.EnumerateArray())
            {
                var tp = new TerrainPaint();
                if (p.TryGetProperty("name", out var pn)) tp.Name = pn.GetString();
                if (p.TryGetProperty("diffuse", out var pd)) tp.Diffuse = pd.GetString();
                if (p.TryGetProperty("tileSize", out var ts)) tp.TileSize = new Vector2(ts[0].GetSingle(), ts[1].GetSingle());
                if (p.TryGetProperty("tileOffset", out var to)) tp.TileOffset = new Vector2(to[0].GetSingle(), to[1].GetSingle());
                d.Paint.Add(tp);
            }
        if (r.TryGetProperty("layers", out var layers))
            foreach (var l in layers.EnumerateArray())
            {
                var layer = new TerrainEditLayer();
                if (l.TryGetProperty("name", out var n)) layer.Name = n.GetString();
                if (l.TryGetProperty("visible", out var vis)) layer.Visible = vis.GetBoolean();
                if (l.TryGetProperty("opacity", out var op)) layer.Opacity = op.GetSingle();
                if (l.TryGetProperty("strokes", out var strokes))
                    foreach (var s in strokes.EnumerateArray()) layer.Strokes.Add(ReadStroke(s, where));
                d.Layers.Add(layer);
            }
        return d;
    }

    static TerrainStroke ReadStroke(JsonElement s, string where)
    {
        var t = new TerrainStroke();
        string tool = s.GetProperty("tool").GetString();
        if (!Enum.TryParse(tool, out TerrainTool parsed)) throw new InvalidDataException($"{where}: no terrain tool \"{tool}\"");
        t.Tool = parsed;
        float F(string name, float fallback) => s.TryGetProperty(name, out var e) ? e.GetSingle() : fallback;
        string S(string name) => s.TryGetProperty(name, out var e) ? e.GetString() : null;
        t.Radius = F("radius", t.Radius); t.Strength = F("strength", t.Strength); t.Hardness = F("hardness", t.Hardness);
        t.Target = F("target", 0); t.PlaneX = F("planeX", 0); t.PlaneZ = F("planeZ", 0); t.Step = F("step", 0);
        t.OffsetX = F("offsetX", 0); t.OffsetZ = F("offsetZ", 0); t.Density = F("density", 0);
        t.Color = S("color"); t.Paint = S("paint"); t.Kind = S("kind");
        if (s.TryGetProperty("dabs", out var dabs))
            foreach (var a in dabs.EnumerateArray())
            {
                int n = a.GetArrayLength();
                t.Dabs.Add(new TerrainDab
                {
                    X = a[0].GetSingle(), Z = a[1].GetSingle(), P = n > 2 ? a[2].GetSingle() : 1,
                    DX = n > 4 ? a[3].GetSingle() : 0, DZ = n > 4 ? a[4].GetSingle() : 0,
                });
            }
        return t;
    }

    static string N(float f) => Value.FormatNumber(Math.Round(f, 4));

    /// <summary>The file's text: one line per stroke.</summary>
    public string ToJson()
    {
        var sb = new StringBuilder();
        sb.Append("{\n  \"kettle\": \"terrain\",\n  \"version\": 1,\n");
        sb.Append($"  \"size\": [{N(Size.X)}, {N(Size.Y)}, {N(Size.Z)}],\n");
        sb.Append($"  \"resolution\": {Resolution},\n");
        sb.Append("  \"base\": ");
        if (BaseFile != null) { sb.Append("{\"heights\": "); Value.WriteString(sb, BaseFile); sb.Append("},\n"); }
        else sb.Append($"{{\"height\": {N(BaseHeight)}}},\n");
        if (Paint.Count > 0)
        {
            sb.Append("  \"paint\": [");
            for (int i = 0; i < Paint.Count; i++)
            {
                var p = Paint[i];
                sb.Append(i == 0 ? "\n    {" : ",\n    {");
                if (p.Name != null) { sb.Append("\"name\": "); Value.WriteString(sb, p.Name); sb.Append(", "); }
                if (p.Diffuse != null) { sb.Append("\"diffuse\": "); Value.WriteString(sb, p.Diffuse); sb.Append(", "); }
                sb.Append($"\"tileSize\": [{N(p.TileSize.X)}, {N(p.TileSize.Y)}], \"tileOffset\": [{N(p.TileOffset.X)}, {N(p.TileOffset.Y)}]}}");
            }
            sb.Append("\n  ],\n");
        }
        sb.Append("  \"layers\": [");
        for (int li = 0; li < Layers.Count; li++)
        {
            var l = Layers[li];
            sb.Append(li == 0 ? "\n" : ",\n").Append("    {\"name\": ");
            Value.WriteString(sb, l.Name);
            if (!l.Visible) sb.Append(", \"visible\": false");
            sb.Append($", \"opacity\": {N(l.Opacity)}, \"strokes\": [");
            for (int si = 0; si < l.Strokes.Count; si++)
            {
                sb.Append(si == 0 ? "\n      " : ",\n      ");
                WriteStroke(sb, l.Strokes[si]);
            }
            sb.Append(l.Strokes.Count > 0 ? "\n    ]}" : "]}");
        }
        sb.Append(Layers.Count > 0 ? "\n  ]\n}\n" : "]\n}\n");
        return sb.ToString();
    }

    static void WriteStroke(StringBuilder sb, TerrainStroke s)
    {
        sb.Append($"{{\"tool\": \"{s.Tool}\", \"radius\": {N(s.Radius)}, \"strength\": {N(s.Strength)}, \"hardness\": {N(s.Hardness)}");
        void Opt(string name, float v) { if (v != 0) sb.Append($", \"{name}\": {N(v)}"); }
        void OptS(string name, string v) { if (v != null) { sb.Append($", \"{name}\": "); Value.WriteString(sb, v); } }
        if (s.Tool == TerrainTool.Flatten) sb.Append($", \"target\": {N(s.Target)}"); else Opt("target", s.Target);
        Opt("planeX", s.PlaneX); Opt("planeZ", s.PlaneZ); Opt("step", s.Step);
        Opt("offsetX", s.OffsetX); Opt("offsetZ", s.OffsetZ); Opt("density", s.Density);
        OptS("color", s.Color); OptS("paint", s.Paint); OptS("kind", s.Kind);
        sb.Append(", \"dabs\": [");
        for (int i = 0; i < s.Dabs.Count; i++)
        {
            var d = s.Dabs[i];
            if (i > 0) sb.Append(", ");
            sb.Append($"[{N(d.X)}, {N(d.Z)}, {N(d.P)}");
            if (d.DX != 0 || d.DZ != 0) sb.Append($", {N(d.DX)}, {N(d.DZ)}");
            sb.Append(']');
        }
        sb.Append("]}");
    }
}

/// <summary>A picture painted over a terrain, as its file names it: the picture's project path, tiled every
/// <see cref="TileSize"/> metres from <see cref="TileOffset"/>.</summary>
public sealed class TerrainPaint
{
    public string Name, Diffuse;
    public Vector2 TileSize = new(15, 15), TileOffset;
}

/// <summary>One picture painted over a terrain (Unity's TerrainLayer): a texture tiled every <see cref="tileSize"/>
/// metres.</summary>
public sealed class TerrainLayer : Object
{
    public Texture2D diffuseTexture;
    public Texture2D normalMapTexture;
    public Texture2D maskMapTexture;
    public Vector2 tileSize = new(15, 15);
    public Vector2 tileOffset;
    public float metallic, smoothness, normalScale = 1;
}
