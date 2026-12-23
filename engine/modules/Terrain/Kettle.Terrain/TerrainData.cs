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
    /// <summary>The most samples a side (its heights alone are a gigabyte then).</summary>
    public const int MaxResolution = 16385;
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
        if (Resolution > MaxResolution) throw new InvalidDataException($"a terrain of {Resolution} samples a side is too fine (at most {MaxResolution})");
        if (!(Size.X > 0 && Size.Z > 0 && float.IsFinite(Size.X + Size.Y + Size.Z))) throw new InvalidDataException($"a terrain can't be {Size.X} by {Size.Z} metres");
        int n = Resolution * Resolution;
        if (Heights == null || Heights.Length != n) Heights = new float[n];
        if (BaseFile != null)
        {
            if (baseHeights == null || baseHeights.Length != n)
            {
                // read in pieces on the stack: the file is only needed long enough to turn into heights
                using var file = File.OpenHandle(Path.Combine(Folder ?? ".", BaseFile));
                long length = RandomAccess.GetLength(file);
                if (length < n * 2L) throw new InvalidDataException($"{BaseFile}: {length} bytes, a {Resolution}² raw heightmap needs {n * 2}");
                var heights = new float[n];
                Span<byte> chunk = stackalloc byte[16384];
                for (int at = 0; at < n;)
                {
                    var part = chunk[..(int)Math.Min(chunk.Length, (n - at) * 2L)];
                    for (int got = 0, more; got < part.Length; got += more)
                        if ((more = RandomAccess.Read(file, part[got..], at * 2L + got)) == 0) throw new EndOfStreamException(BaseFile);
                    for (int k = 0; k < part.Length; k += 2) heights[at++] = (part[k] | part[k + 1] << 8) / 65535f * Size.Y;
                }
                baseHeights = heights;
            }
            Array.Copy(baseHeights, Heights, n);
        }
        else Array.Fill(Heights, BaseHeight);
        foreach (var layer in Layers)
        {
            if (!layer.Visible || layer.Opacity <= 0) continue;
            if (layer.Opacity >= 1) { foreach (var s in layer.Strokes) Rasterize(s, 1); continue; }
            // a faded layer: drawn whole, then mixed with the ground under it by its opacity (as a picture layer is), so
            // set, flatten and smooth fade too (their many dabs would each ease back to the full height)
            if (!layer.Strokes.Any(x => HeightRaster.Shapes(x.Tool))) continue;
            if (under == null || under.Length != n) under = new float[n];
            Array.Copy(Heights, under, n);
            foreach (var s in layer.Strokes) Rasterize(s, 1);
            float o = layer.Opacity;
            for (int i = 0; i < n; i++) Heights[i] = under[i] + (Heights[i] - under[i]) * o;
        }
        Version++;
    }

    float[] under;   // the ground under a faded layer, while it is drawn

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
        if (!l.Visible) { Version++; return; }
        if (l.Opacity >= 1 && l == Layers[^1]) { Rasterize(stroke, 1); Version++; }
        else Rebuild();
    }

    /// <summary>The layer named <paramref name="name"/>; made at the end when missing and <paramref name="make"/>.</summary>
    public TerrainEditLayer Layer(string name, bool make)
    {
        foreach (var l in Layers) if (l.Name == name) return l;
        if (!make) return null;
        var n = new TerrainEditLayer { Name = name };
        Layers.Add(n);
        return n;
    }

    /// <summary>Puts a stroke in at <paramref name="index"/> of a layer (-1: at its end). The heights follow: drawn at
    /// once when it goes last of all, else worked out again. Strokes that don't shape the ground leave them be.</summary>
    public void InsertStroke(string layer, int index, TerrainStroke stroke)
    {
        if (Heights == null) Rebuild();
        var l = Layer(layer, true);
        if (index < 0 || index > l.Strokes.Count) index = l.Strokes.Count;
        l.Strokes.Insert(index, stroke);
        if (!HeightRaster.Shapes(stroke.Tool) || !l.Visible) return;
        if (l == Layers[^1] && index == l.Strokes.Count - 1 && l.Opacity >= 1) { Rasterize(stroke, 1); Version++; }
        else Rebuild();
    }

    /// <summary>Takes out the stroke at <paramref name="index"/> of a layer; the heights are worked out again when it
    /// shaped them. Null when there is none.</summary>
    public TerrainStroke RemoveStroke(string layer, int index)
    {
        var l = Layer(layer, false);
        if (l == null || index < 0 || index >= l.Strokes.Count) return null;
        var s = l.Strokes[index];
        l.Strokes.RemoveAt(index);   // the layer stays (its file says when it goes: Take)
        if (HeightRaster.Shapes(s.Tool) && l.Visible && Heights != null) Rebuild();
        return s;
    }

    /// <summary>Takes a file's paint, detail maps and layers (read again from disk), and works the heights out again.</summary>
    public void Take(TerrainFile f)
    {
        Paint.Clear(); Paint.AddRange(f.Paint);
        Detail.Clear(); Detail.AddRange(f.Detail);
        Layers.Clear(); Layers.AddRange(f.Layers);
        layers = null;
        Rebuild();
    }

    // ---- a stroke drawn dab by dab ----

    const int EditRing = 64;
    readonly GridRect[] edits = new GridRect[EditRing];

    /// <summary>Goes up with each dab drawn straight into the heights (<see cref="DrawDab"/>); <see cref="Version"/>
    /// doesn't, so what reads the heights whole (the collider, the mesh's split into flat and steep) waits for
    /// <see cref="Settle"/>, while the mesh moves the samples the dabs changed.</summary>
    public int EditCount { get; private set; }

    /// <summary>The samples the dabs since <paramref name="since"/> (an <see cref="EditCount"/>) changed, joined. False
    /// when more have gone by than are remembered: take the heights whole.</summary>
    public bool EditsSince(int since, out GridRect changed)
    {
        changed = default;
        if (since > EditCount || EditCount - since > EditRing) return false;
        int x0 = int.MaxValue, z0 = int.MaxValue, x1 = -1, z1 = -1;
        for (int i = since; i < EditCount; i++)
        {
            var r = edits[i % EditRing];
            x0 = Math.Min(x0, r.X); z0 = Math.Min(z0, r.Z); x1 = Math.Max(x1, r.XMax); z1 = Math.Max(z1, r.ZMax);
        }
        if (x1 >= 0) changed = new GridRect(x0, z0, x1 - x0, z1 - z0);
        return true;
    }

    /// <summary>Draws one dab of a stroke being drawn into the heights at once. Allocates nothing.</summary>
    public void DrawDab(TerrainStroke stroke, TerrainDab dab, float opacity = 1)
    {
        if (Heights == null || !HeightRaster.Shapes(stroke.Tool)) return;
        raster.Apply(Heights, Resolution, StepX, StepZ, stroke, dab, opacity, out var rect);
        if (rect.IsEmpty) return;
        edits[EditCount % EditRing] = rect;
        EditCount++;
    }

    /// <summary>The dabs drawn are settled: everything that reads the heights whole takes them now.</summary>
    public void Settle() => Version++;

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

    /// <summary>The heights changed: a <see cref="heightmapTexture"/> already handed out takes them now (a script that
    /// set it on a material once, as Bards' ground fog does, sees the new ground).</summary>
    public void RefreshHeightTexture()
    {
        if (heightTexture != null && heightTextureVersion != Version) _ = heightmapTexture;
    }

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
    /// <summary>Detail maps the file names (<c>"detail"</c>): grass and the like, painted by detail strokes.</summary>
    public readonly List<TerrainDetail> Detail = new();

    /// <summary>The ground as painted, when its first layer's picture tiles: that picture laid out over the whole
    /// terrain once, with paint strokes painted into it. The terrain draws this in place of the tiled picture. Null
    /// until a paint stroke needs it (a ground that covers the terrain once is painted in place).</summary>
    public Texture2D PaintedGround { get; internal set; }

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

    /// <summary>The file's text read; one of another shape (a missing number, a word for a list) is an
    /// <see cref="InvalidDataException"/>, as one that isn't a terrain is.</summary>
    internal static TerrainFile Read(string json, string where)
    {
        try { return TerrainFile.Parse(json, where); }
        catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or FormatException or IndexOutOfRangeException or ArgumentException)
        { throw new InvalidDataException($"{where}: {e.Message}", e); }
    }

    /// <summary>Reads a terrain file (without working the heights out: call <see cref="Rebuild"/>).</summary>
    public static TerrainData Parse(string json, string where = "terrain")
    {
        var f = Read(json, where);
        var d = new TerrainData { Resolution = f.Resolution, Size = f.Size, BaseHeight = f.BaseHeight, BaseFile = f.BaseFile };
        d.Paint.AddRange(f.Paint); d.Detail.AddRange(f.Detail); d.Layers.AddRange(f.Layers);
        return d;
    }

    /// <summary>The file's text: one line per stroke.</summary>
    public string ToJson()
    {
        var f = new TerrainFile { Resolution = Resolution, Size = Size, BaseHeight = BaseHeight, BaseFile = BaseFile };
        f.Paint.AddRange(Paint); f.Detail.AddRange(Detail); f.Layers.AddRange(Layers);
        return f.ToJson();
    }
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
