using System.Numerics;
using JoltShape = JoltPhysicsSharp.Shape;
using Kettle.Physics;
using Kettle.Render;

namespace Kettle.Terrain;

/// <summary>
/// Ground made from a heightmap, as Unity's Terrain: <see cref="data"/> is a <c>*.terrain.json</c> file in the project
/// (or a script sets <see cref="terrainData"/>). It draws itself, ground in <see cref="color"/> and slopes steeper
/// than <see cref="steepAngle"/> in <see cref="steepColor"/>, and is solid: it adds a static <see cref="TerrainCollider"/>
/// whose shape is its heightfield. The terrain starts at its object's position and runs along +x and +z; like Unity's,
/// it isn't meant to be rotated. A sculpted change shows, and collides, from the next frame.
/// </summary>
public sealed class Terrain : Behaviour, IDrawsMeshes, ICollisionShape
{
    /// <summary>The terrain file, relative to the project.</summary>
    [StartupOnly] public string data = "";
    public Color color = new(0.36f, 0.55f, 0.25f);
    public Color steepColor = new(0.47f, 0.44f, 0.40f);
    /// <summary>Slopes steeper than this many degrees are drawn in <see cref="steepColor"/>.</summary>
    public float steepAngle = 35;
    public float roughness = 0.9f;
    /// <summary>Solid (a static heightfield collider).</summary>
    [StartupOnly] public bool collide = true;

    /// <summary>The last terrain enabled (Unity's <c>Terrain.activeTerrain</c>).</summary>
    public static Terrain activeTerrain { get; private set; }

    TerrainData _data;
    /// <summary>The heights. Set it from code to use a terrain made in a script.</summary>
    public TerrainData terrainData { get => _data; set { Built(); _data = value; meshed = -1; collider?.Rebuild(); collided = value?.Version ?? -1; } }

    /// <summary>Cells a side of a chunk: the ground is drawn as square chunks of this many cells (fewer at the far
    /// edges), each two meshes with their own bounds, so the renderer culls the ones out of view and a dab re-sends
    /// only the chunks it touched.</summary>
    public const int ChunkCells = 128;

    /// <summary>A square of the ground: its flat and its steep triangles, and which vertex each of its samples is.</summary>
    internal sealed class Chunk
    {
        public readonly MeshData Flat, Steep;
        public readonly int X0, Z0, CellsX, CellsZ;   // its first cell, and how many it has each way
        public readonly int[] FlatRemap, SteepRemap;  // each of its samples' vertex in either mesh (-1: none), row by row
        public Chunk(int index, int x0, int z0, int cellsX, int cellsZ)
        {
            X0 = x0; Z0 = z0; CellsX = cellsX; CellsZ = cellsZ;
            Flat = new MeshData("terrain " + index); Steep = new MeshData("terrain-steep " + index);
            FlatRemap = new int[(cellsX + 1) * (cellsZ + 1)]; SteepRemap = new int[FlatRemap.Length];
        }
    }

    Chunk[] chunks = [];
    int chunksX;
    /// <summary>How many chunks the ground is drawn as (none before it is first drawn).</summary>
    public int ChunkCount { get { Built(); return chunks.Length; } }
    /// <summary>Chunk <paramref name="index"/>'s flat or steep mesh (rows of chunks from the terrain's corner).</summary>
    public MeshData ChunkMesh(int index, bool steep) { Built(); return steep ? chunks[index].Steep : chunks[index].Flat; }
    int meshed = -1, collided = -1, patched;
    float meshedAngle;
    Collider collider;
    bool[] triFlat;                // each triangle flat (two a cell, row by row)

    protected override void Awake()
    {
        if (_data == null && !string.IsNullOrEmpty(data)) _data = TerrainSystem.Of(this)?.Get(data);
        // the meshes start building now, beside the rest of the scene's start, rather than in the first frame's Draw
        if (_data?.Heights != null) building = Task.Run(Mesh);
    }

    Task building;   // the meshes being built in the background (from Awake), until something needs them
    static readonly Kettle.Platform.Zone waitZone = Kettle.Platform.Profiler.Zone("terrain mesh wait"),
        meshZone = Kettle.Platform.Profiler.Zone("terrain mesh build");

    /// <summary>The background build finished, before the meshes or the data are touched.</summary>
    void Built()
    {
        if (building == null) return;
        var b = building; building = null;
        if (b.IsCompleted) { b.Wait(); return; }   // (passes on what it threw)
        using var _ = waitZone.Begin();
        b.Wait();
    }

    static readonly List<Terrain> enabledTerrains = new();

    /// <summary>The switched-on terrains (a new array each call, as in Unity: prefer <see cref="GetActiveTerrains"/>).</summary>
    static Terrain[] activeArray;
    /// <summary>The enabled terrains; one array kept until they change (scripts read this every frame).</summary>
    public static Terrain[] activeTerrains => activeArray ??= enabledTerrains.ToArray();
    public static void GetActiveTerrains(List<Terrain> terrains) { terrains.Clear(); terrains.AddRange(enabledTerrains); }

    /// <summary>The terrain's corner in the world.</summary>
    public Vector3 GetPosition() => transform.position;

    /// <summary>Kept for scripts, and on "Kettle/Flat Terrain" drawn with that shader's look (else Kettle's two colours).</summary>
    public Material materialTemplate { get; set; }
    public bool drawInstanced { get; set; }
    public float basemapDistance { get; set; } = 1000;
    public float heightmapPixelError { get; set; } = 5;
    public float detailObjectDistance { get; set; } = 80;
    public float treeDistance { get; set; } = 5000;
    MaterialPropertyBlock splatBlock;
    public void SetSplatMaterialPropertyBlock(MaterialPropertyBlock properties)
    {
        if (properties == null) { splatBlock = null; return; }
        splatBlock ??= new MaterialPropertyBlock();
        splatBlock.Clear();
        properties.CopyTo(splatBlock);
    }
    public void GetSplatMaterialPropertyBlock(MaterialPropertyBlock dest) { dest.Clear(); splatBlock?.CopyTo(dest); }

    protected override void OnEnable()
    {
        if (!enabledTerrains.Contains(this)) { enabledTerrains.Add(this); activeArray = null; }
        activeTerrain = this;
        if (!collide) return;
        collider = GetComponent<TerrainCollider>() ?? entity.AddComponent<TerrainCollider>();
        collider.custom = this;
        collided = _data?.Version ?? -1;
    }

    protected override void OnDisable()
    {
        if (enabledTerrains.Remove(this)) activeArray = null;
        if (activeTerrain == this) activeTerrain = enabledTerrains.Count > 0 ? enabledTerrains[^1] : null;
    }

    protected override void OnDestroy() { Built(); TerrainSystem.Of(this)?.Forget(chunks); }

    protected override void LateUpdate()
    {
        if (collider != null && _data != null && collided != _data.Version) { collided = _data.Version; collider.Rebuild(); }
    }

    /// <summary>The ground's height under a world position, relative to the terrain's own height (as Unity's).</summary>
    public float SampleHeight(Vector3 worldPosition)
    {
        if (_data == null) return 0;
        var local = worldPosition - transform.position;
        var scale = transform.lossyScale;
        return _data.Height(local.X / scale.X, local.Z / scale.Z) * scale.Y;
    }

    /// <summary>The ground's normal under a world position.</summary>
    public Vector3 SampleNormal(Vector3 worldPosition)
    {
        if (_data == null) return Vector3.UnitY;
        var local = worldPosition - transform.position;
        var scale = transform.lossyScale;
        var n = _data.Normal(local.X / scale.X, local.Z / scale.Z);
        return Vector3.Normalize(new Vector3(n.X / scale.X, n.Y / scale.Y, n.Z / scale.Z));
    }

    // ---- drawing ----

    void IDrawsMeshes.Draw(SceneRenderer renderer, in Matrix4x4 world)
    {
        if (_data?.Heights == null) return;
        Built();
        if (meshed != _data.Version || meshedAngle != steepAngle) Mesh();
        else if (patched != _data.EditCount) Patch();
        // the flat terrain look when its material template is "Kettle/Flat Terrain" (the renderer's), with its first layer's picture
        var layer = _data.terrainLayers is { Length: > 0 } layers ? layers[0] : null;
        float tiling = layer != null && layer.tileSize.X > 0 ? _data.Size.X / layer.tileSize.X : 1;
        var ground = layer?.diffuseTexture;
        if (_data.PaintedGround != null) { ground = _data.PaintedGround; tiling = 1; }   // a tiled ground, laid out to be painted
        var all = chunks;
        if (all.Length == 0) return;
        if (renderer.DrawFlatTerrain(all[0].Flat, world, materialTemplate, color, ground, tiling))
        {
            for (int i = 1; i < all.Length; i++) renderer.DrawFlatTerrain(all[i].Flat, world, materialTemplate, color, ground, tiling);
            for (int i = 0; i < all.Length; i++) renderer.DrawFlatTerrain(all[i].Steep, world, materialTemplate, steepColor, ground, tiling);
            return;
        }
        for (int i = 0; i < all.Length; i++) renderer.DrawMesh(all[i].Flat, world, color, 0, roughness);
        for (int i = 0; i < all.Length; i++) renderer.DrawMesh(all[i].Steep, world, steepColor, 0, roughness);
    }

    /// <summary>The ground's meshes from the heights, a chunk at a time: in each, triangles flatter than
    /// <see cref="steepAngle"/> and the rest, with smooth normals (a sample on a chunk's edge is a vertex of each chunk
    /// that has it, the same vertex, so the chunks meet without seams). Which triangles are flat is worked out first,
    /// split by rows over the cores, then the chunks are built side by side. Allocates only when the heights change,
    /// and then only what the meshes hold (and the chunks, when the resolution changes).</summary>
    void Mesh()
    {
        using var zone = meshZone.Begin();
        var d = _data;   // one terrain throughout (this can run on a worker: see Awake)
        meshed = d.Version; meshedAngle = steepAngle; patched = d.EditCount;
        int res = d.Resolution, cells = res - 1;
        float sx = d.StepX, sz = d.StepZ, minY = MathF.Cos(steepAngle * MathF.PI / 180);
        if (triFlat == null || triFlat.Length != 2 * cells * cells) triFlat = new bool[2 * cells * cells];
        int across = (cells + ChunkCells - 1) / ChunkCells;
        if (chunks.Length != across * across || chunksX != across)
        {
            var old = chunks;
            var made = new Chunk[across * across];
            for (int cz = 0, i = 0; cz < across; cz++)
                for (int cx = 0; cx < across; cx++, i++)
                    made[i] = new Chunk(i, cx * ChunkCells, cz * ChunkCells, Math.Min(ChunkCells, cells - cx * ChunkCells), Math.Min(ChunkCells, cells - cz * ChunkCells));
            chunks = made; chunksX = across;
            if (old.Length > 0) TerrainSystem.Of(this)?.Forget(old);
        }
        var h = d.Heights;
        var flags = triFlat;

        // 1. each cell's two triangles, split from (x, z) to (x+1, z+1): A (x,z)(x,z+1)(x+1,z+1), B (x,z)(x+1,z+1)(x+1,z)
        Parallel.For(0, cells, z =>
        {
            for (int x = 0, k = 2 * z * cells; x < cells; x++, k += 2)
            {
                flags[k] = Flat(h, res, sx, sz, minY, x, z, x, z + 1, x + 1, z + 1);
                flags[k + 1] = Flat(h, res, sx, sz, minY, x, z, x + 1, z + 1, x + 1, z);
            }
        });
        // 2. each chunk's meshes
        var all = chunks;
        Parallel.For(0, all.Length, i => Build(all[i], d, flags));
    }

    /// <summary>One chunk's two meshes: which of its samples each uses (one of the chunk's own triangles touching it is
    /// in that mesh), numbered row by row, then the vertices, then the triangles (wound like the plane mesh, +y up).</summary>
    static void Build(Chunk c, TerrainData d, bool[] flags)
    {
        int res = d.Resolution, cells = res - 1;
        float sx = d.StepX, sz = d.StepZ;
        var h = d.Heights;
        int w = c.CellsX + 1;
        int[] fr = c.FlatRemap, sr = c.SteepRemap;
        int nf = 0, ns = 0, flatTris = 0;
        for (int lz = 0; lz <= c.CellsZ; lz++)
            for (int lx = 0; lx <= c.CellsX; lx++)
            {
                bool f = false, s = false;
                void Tri(int cx, int cz, int which)
                {
                    if ((uint)cx >= (uint)c.CellsX || (uint)cz >= (uint)c.CellsZ) return;   // not this chunk's cell
                    if (flags[2 * ((c.Z0 + cz) * cells + c.X0 + cx) + which]) f = true; else s = true;
                }
                Tri(lx, lz, 0); Tri(lx, lz, 1); Tri(lx - 1, lz, 1); Tri(lx, lz - 1, 0); Tri(lx - 1, lz - 1, 0); Tri(lx - 1, lz - 1, 1);
                int i = lz * w + lx;
                fr[i] = f ? nf++ : -1;
                sr[i] = s ? ns++ : -1;
            }
        for (int lz = 0; lz < c.CellsZ; lz++)
            for (int lx = 0, k = 2 * ((c.Z0 + lz) * cells + c.X0); lx < c.CellsX; lx++, k += 2)
                flatTris += (flags[k] ? 1 : 0) + (flags[k + 1] ? 1 : 0);
        Size(c.Flat, nf, flatTris * 3);
        Size(c.Steep, ns, (2 * c.CellsX * c.CellsZ - flatTris) * 3);

        var fs = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(c.Flat.Vertices);
        var ss = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(c.Steep.Vertices);
        for (int lz = 0; lz <= c.CellsZ; lz++)
        {
            int z = c.Z0 + lz;
            float v = 1 - z / (float)cells;   // uv across the whole terrain, v down (GPU)
            for (int lx = 0; lx <= c.CellsX; lx++)
            {
                int li = lz * w + lx;
                if (fr[li] < 0 && sr[li] < 0) continue;
                int x = c.X0 + lx, i = z * res + x;
                var vertex = new Vertex(new Vector3(x * sx, h[i], z * sz), d.SampleNormal(x, z), new Vector2(x / (float)cells, v));
                if (fr[li] >= 0) fs[fr[li]] = vertex;
                if (sr[li] >= 0) ss[sr[li]] = vertex;
            }
        }
        var fi = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(c.Flat.Indices);
        var si = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(c.Steep.Indices);
        int fo = 0, so = 0;
        for (int lz = 0; lz < c.CellsZ; lz++)
            for (int lx = 0, k = 2 * ((c.Z0 + lz) * cells + c.X0); lx < c.CellsX; lx++, k += 2)
            {
                int c00 = lz * w + lx, c01 = c00 + w, c11 = c01 + 1, c10 = c00 + 1;
                if (flags[k]) { fi[fo++] = (uint)fr[c00]; fi[fo++] = (uint)fr[c01]; fi[fo++] = (uint)fr[c11]; }
                else { si[so++] = (uint)sr[c00]; si[so++] = (uint)sr[c01]; si[so++] = (uint)sr[c11]; }
                if (flags[k + 1]) { fi[fo++] = (uint)fr[c00]; fi[fo++] = (uint)fr[c11]; fi[fo++] = (uint)fr[c10]; }
                else { si[so++] = (uint)sr[c00]; si[so++] = (uint)sr[c11]; si[so++] = (uint)sr[c10]; }
            }
        c.Flat.Version++; c.Steep.Version++;
    }

    /// <summary>A mesh's lists at exactly these sizes (grown to them, never doubled past).</summary>
    static void Size(MeshData m, int vertices, int indices)
    {
        if (m.Vertices.Capacity < vertices) m.Vertices.Capacity = vertices;
        if (m.Indices.Capacity < indices) m.Indices.Capacity = indices;
        System.Runtime.InteropServices.CollectionsMarshal.SetCount(m.Vertices, vertices);
        System.Runtime.InteropServices.CollectionsMarshal.SetCount(m.Indices, indices);
    }

    /// <summary>A brush's dabs moved some samples: their vertices (and their neighbours' normals) follow in place, in
    /// whichever chunks and meshes have them; each mesh marks only its own span to send again. Which triangles count
    /// as steep waits for the stroke to settle. Allocates nothing.</summary>
    void Patch()
    {
        if (!_data.EditsSince(patched, out var r)) { Mesh(); return; }
        patched = _data.EditCount;
        if (r.IsEmpty) return;
        int res = _data.Resolution, cells = res - 1;
        float sx = _data.StepX, sz = _data.StepZ;
        int x0 = Math.Max(0, r.X - 1), z0 = Math.Max(0, r.Z - 1), x1 = Math.Min(res - 1, r.XMax), z1 = Math.Min(res - 1, r.ZMax);
        var h = _data.Heights;
        // the chunks holding samples x0..x1, z0..z1 (a sample on a chunk's edge is in the chunks either side)
        int cx0 = Math.Max(0, (x0 - 1) / ChunkCells), cx1 = Math.Min(chunksX - 1, Math.Min(x1, cells - 1) / ChunkCells);
        int cz0 = Math.Max(0, (z0 - 1) / ChunkCells), cz1 = Math.Min(chunksX - 1, Math.Min(z1, cells - 1) / ChunkCells);
        for (int cz = cz0; cz <= cz1; cz++)
            for (int cx = cx0; cx <= cx1; cx++)
            {
                var c = chunks[cz * chunksX + cx];
                int lx0 = Math.Max(x0, c.X0) - c.X0, lx1 = Math.Min(x1, c.X0 + c.CellsX) - c.X0;
                int lz0 = Math.Max(z0, c.Z0) - c.Z0, lz1 = Math.Min(z1, c.Z0 + c.CellsZ) - c.Z0;
                if (lx1 < lx0 || lz1 < lz0) continue;
                int w = c.CellsX + 1;
                var fv = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(c.Flat.Vertices);
                var sv = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(c.Steep.Vertices);
                int fLo = int.MaxValue, fHi = -1, sLo = int.MaxValue, sHi = -1;
                for (int lz = lz0; lz <= lz1; lz++)
                    for (int lx = lx0; lx <= lx1; lx++)
                    {
                        int li = lz * w + lx;
                        int a = c.FlatRemap[li], b = c.SteepRemap[li];
                        if (a < 0 && b < 0) continue;
                        int x = c.X0 + lx, z = c.Z0 + lz;
                        var p = new Vector3(x * sx, h[z * res + x], z * sz);
                        var n = _data.SampleNormal(x, z);
                        if (a >= 0) { fv[a].Position = p; fv[a].Normal = n; fLo = Math.Min(fLo, a); fHi = Math.Max(fHi, a); }
                        if (b >= 0) { sv[b].Position = p; sv[b].Normal = n; sLo = Math.Min(sLo, b); sHi = Math.Max(sHi, b); }
                    }
                // only the span the dab moved goes to the GPU again (the renderer's ChangedVertices)
                c.Flat.MarkVertices(fLo, fHi - fLo + 1);
                c.Steep.MarkVertices(sLo, sHi - sLo + 1);
            }
    }

    static bool Flat(float[] h, int res, float sx, float sz, float minY, int ax, int az, int bx, int bz, int cx, int cz)
    {
        Vector3 a = new(ax * sx, h[az * res + ax], az * sz);
        var n = Vector3.Cross(new Vector3(bx * sx, h[bz * res + bx], bz * sz) - a, new Vector3(cx * sx, h[cz * res + cx], cz * sz) - a);
        return n.Y / MathF.Max(1e-12f, n.Length()) >= minY;
    }

    // ---- colliding ----

    JoltShape ICollisionShape.MakeShape(Vector3 scale) => ((ICollisionShape)this).PrepareShape(scale)?.Invoke();

    // the heights copied out (scaled, padded) here; the heightfield made from them by the work, on any thread
    Func<JoltShape> ICollisionShape.PrepareShape(Vector3 scale)
    {
        if (_data?.Heights == null) return static () => null;
        int res = _data.Resolution;
        int count = (res & 1) == 0 ? res : res + 1;   // Jolt wants an even count: pad with holes
        var heights = new float[count * count];
        var h = _data.Heights;
        for (int z = 0; z < count; z++)
            for (int x = 0; x < count; x++)
                heights[z * count + x] = x < res && z < res ? h[z * res + x] * scale.Y : Shapes.NoCollision;
        var step = new Vector3(_data.StepX * scale.X, 1, _data.StepZ * scale.Z);
        return () => Shapes.HeightField(heights, count, Vector3.Zero, step);
    }
}

/// <summary>Terrain files by path, loaded once (and terrains made in code, under a name).</summary>
public sealed partial class TerrainSystem : IRuntimeSystem
{
    public readonly string ProjectRoot;
    readonly Dictionary<string, TerrainData> loaded = new();
    internal readonly Runtime runtime;

    public TerrainSystem(Runtime runtime, string projectRoot)
    {
        this.runtime = runtime;
        ProjectRoot = Path.GetFullPath(projectRoot ?? ".");
        // the project's prop-field component, which scatter strokes fill (none: they place nothing)
        if (File.Exists(Path.Combine(ProjectRoot, Project.FileName))) PropFieldType = Project.Load(ProjectRoot).Scatter;
        runtime.SceneLoaded += SceneLoadedHere;   // props the terrains' scatter strokes place
    }

    internal static TerrainSystem Of(Behaviour b) => b.scene?.runtime.System<TerrainSystem>();

    /// <summary>The terrain at <paramref name="path"/> (relative to the project), or null with a warning.</summary>
    public TerrainData Get(string path)
    {
        if (loaded.TryGetValue(path, out var d)) return d;
        try
        {
            d = TerrainData.Load(Path.Combine(ProjectRoot, path));
            d.LoadPicture = picture => runtime.Asset<Texture2D>(picture);   // its paint's pictures, through the project's assets
            loaded[path] = d;
            Strokes(d);   // painted pictures and detail maps
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            Log.Warn($"terrain: can't read {path}: {e.Message}");
            d = null;
        }
        return loaded[path] = d;
    }

    /// <summary>A terrain made in code, under a name terrains can use as their <c>data</c>.</summary>
    public void Add(string path, TerrainData data) => loaded[path] = data;

    /// <summary>The meshes of a destroyed terrain: the renderer can let them go.</summary>
    public event Action<MeshData> MeshGone;
    internal void Forget(ReadOnlySpan<Terrain.Chunk> chunks) { foreach (var c in chunks) { MeshGone?.Invoke(c.Flat); MeshGone?.Invoke(c.Steep); } }
}

/// <summary>Registers the Terrain module with a runtime.</summary>
public static class TerrainModule
{
    public static TerrainSystem Register(Runtime runtime, string projectRoot)
    {
        runtime.Types.Register<Terrain>();
        return runtime.Add(new TerrainSystem(runtime, projectRoot));
    }
}
