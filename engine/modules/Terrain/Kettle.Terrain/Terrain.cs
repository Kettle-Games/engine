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

    /// <summary>Levels of detail a chunk has: every sample, then every 2nd, 4th and 8th.</summary>
    internal const int Levels = 4;

    /// <summary>A square of the ground: at each level of detail its flat and its steep triangles (level 0 every
    /// sample; coarser levels hang skirts down their edges, so a coarser chunk beside a finer one shows no crack), the
    /// most any coarser level is off the heights, and which vertex each of its samples is at level 0.</summary>
    internal sealed class Chunk
    {
        public readonly MeshData[] Flat = new MeshData[Levels], Steep = new MeshData[Levels];
        public readonly float[] Error = new float[Levels];   // metres
        public readonly int X0, Z0, CellsX, CellsZ;   // its first cell, and how many it has each way
        public readonly int LevelCount;               // the steps that divide its cells both ways
        public readonly int[][] FlatRemap = new int[Levels][], SteepRemap = new int[Levels][];   // each of a level's samples' vertex in either mesh (-1: none), row by row
        public readonly bool[][] FlatTris = new bool[Levels][];   // each of a level's triangles flat, while it's built
        public float Low, High;                       // its heights' range
        public bool Stale;                            // a stroke moved it: drawn at level 0 until the stroke settles
        public int TouchedAt;                         // the edit count when a stroke last moved it
        public int Left;                              // its levels still to build after a stroke (a few a frame)
        public bool Rebuild;                          // being built again (its heights moved)
        public Chunk(int index, int x0, int z0, int cellsX, int cellsZ)
        {
            X0 = x0; Z0 = z0; CellsX = cellsX; CellsZ = cellsZ;
            int levels = 1;
            while (levels < Levels && cellsX % (1 << levels) == 0 && cellsZ % (1 << levels) == 0) levels++;
            LevelCount = levels;
            for (int l = 0; l < levels; l++)
            {
                Flat[l] = new MeshData(l == 0 ? "terrain " + index : $"terrain {index} lod{l}");
                Steep[l] = new MeshData(l == 0 ? "terrain-steep " + index : $"terrain-steep {index} lod{l}");
            }
            for (int l = 0; l < levels; l++)
            {
                int nx = cellsX >> l, nz = cellsZ >> l;
                FlatRemap[l] = new int[(nx + 1) * (nz + 1)]; SteepRemap[l] = new int[(nx + 1) * (nz + 1)];
                FlatTris[l] = new bool[2 * nx * nz];
            }
        }
    }

    Chunk[] chunks = [];
    int chunksX;
    /// <summary>How many chunks the ground is drawn as (none before it is first drawn).</summary>
    public int ChunkCount { get { Built(); return chunks.Length; } }
    /// <summary>Chunk <paramref name="index"/>'s flat or steep mesh (rows of chunks from the terrain's corner).</summary>
    public MeshData ChunkMesh(int index, bool steep, int level = 0) { Built(); Settle(); return steep ? chunks[index].Steep[level] : chunks[index].Flat[level]; }
    /// <summary>A stroke's end is still being built, a few chunk levels a frame (its chunks drawn at every sample till then).</summary>
    public bool Settling => pendingAt < pendingCount;
    /// <summary>Builds what a stroke's end left to build, now.</summary>
    public void Settle() { while (Settling) Continue(long.MaxValue); }
    /// <summary>The level of detail each chunk was last drawn at (0: every sample).</summary>
    public int ChunkLevel(int index) => index < drawnLevel.Length ? drawnLevel[index] : 0;
    int[] drawnLevel = [];
    readonly TerrainShading shading = new();
    int meshed = -1, collided = -1, patched;
    float meshedAngle;
    Collider collider;

    protected override void Awake()
    {
        if (_data == null && !string.IsNullOrEmpty(data)) _data = TerrainSystem.Of(this)?.Get(data);
        // the meshes start building now, beside the rest of the scene's start, rather than in the first frame's Draw
        if (Whole) building = Task.Run(Mesh);
    }

    /// <summary>The data has heights for its resolution (a script that sets a new resolution has yet to rebuild it).</summary>
    bool Whole => _data?.Heights is { } h && h.Length == (long)_data.Resolution * _data.Resolution;

    Task building;   // the meshes being built in the background (from Awake), until something needs them
    static readonly Kettle.Platform.Zone waitZone = Kettle.Platform.Profiler.Zone("terrain mesh wait"),
        meshZone = Kettle.Platform.Profiler.Zone("terrain mesh build");

    /// <summary>The background build finished, before the meshes or the data are touched.</summary>
    void Built()
    {
        if (building == null) return;
        var b = building; building = null;
        try
        {
            if (b.IsCompleted) { b.Wait(); return; }
            using var _ = waitZone.Begin();
            b.Wait();
        }
        catch (AggregateException)
        {
            // the terrain changed shape under it (a script gave it another size as it woke): built whole when next drawn
            meshed = -1; builtHeights = null; chunks = []; chunksX = 0; pendingAt = pendingCount = 0;
        }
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
    public Material materialTemplate { get => material; set => material = value; }
    /// <summary>The material a Kettle scene gives the terrain (a material file, e.g. on "Kettle/Flat Terrain"): Unity's
    /// materialTemplate, kept as a field so a scene can name it.</summary>
    public Material material;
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
        if (!Whole) return;
        Built();
        if (meshed != _data.Version || meshedAngle != steepAngle) Mesh();
        else if (patched != _data.EditCount) Patch();
        if (Settling) { if (renderer.Still) Settle(); else Continue(SettleSamples); }   // a picture read: settled
        // the flat terrain look when its material template is "Kettle/Flat Terrain" (the renderer's), with its first layer's picture
        var layer = _data.terrainLayers is { Length: > 0 } layers ? layers[0] : null;
        float tiling = layer != null && layer.tileSize.X > 0 ? _data.Size.X / layer.tileSize.X : 1;
        var ground = layer?.diffuseTexture;
        if (_data.PaintedGround != null) { ground = _data.PaintedGround; tiling = 1; }   // a tiled ground, laid out to be painted
        var all = chunks;
        if (all.Length == 0) return;
        ChooseLevels(renderer, world);
        var levels = drawnLevel;
        // a coarser chunk lights its pixels from the full-resolution ground (only its outline is coarser)
        shading.Heights = _data.Heights; shading.Resolution = _data.Resolution; shading.Version = _data.Version;
        shading.StepX = _data.StepX; shading.StepZ = _data.StepZ;
        TerrainShading Fine(int i) => levels[i] > 0 ? shading : null;
        if (renderer.DrawFlatTerrain(all[0].Flat[levels[0]], world, materialTemplate, color, ground, tiling, Fine(0)))
        {
            for (int i = 1; i < all.Length; i++) renderer.DrawFlatTerrain(all[i].Flat[levels[i]], world, materialTemplate, color, ground, tiling, Fine(i));
            for (int i = 0; i < all.Length; i++) renderer.DrawFlatTerrain(all[i].Steep[levels[i]], world, materialTemplate, steepColor, ground, tiling, Fine(i));
            return;
        }
        for (int i = 0; i < all.Length; i++) renderer.DrawMesh(all[i].Flat[levels[i]], world, color, 0, roughness);
        for (int i = 0; i < all.Length; i++) renderer.DrawMesh(all[i].Steep[levels[i]], world, steepColor, 0, roughness);
    }

    /// <summary>Each chunk's level of detail this frame: the coarsest whose error, seen from the eye at the chunk's
    /// nearest point, is at most <see cref="heightmapPixelError"/> pixels (0: every chunk at every sample). A chunk a
    /// stroke is moving stays at level 0.</summary>
    void ChooseLevels(SceneRenderer renderer, in Matrix4x4 world)
    {
        var all = chunks;
        if (drawnLevel.Length != all.Length) drawnLevel = new int[all.Length];
        float pixels = renderer.LodPixelsPerMetre, allowed = heightmapPixelError;
        if (allowed <= 0 || pixels <= 0) { Array.Clear(drawnLevel); return; }
        Matrix4x4.Invert(world, out var toLocal);
        var eye = Vector3.Transform(renderer.LodEye, toLocal);   // in the terrain's own space (its scale, if any, ignored for the error)
        float sx = _data.StepX, sz = _data.StepZ;
        for (int i = 0; i < all.Length; i++)
        {
            var c = all[i];
            int level = 0;
            if (!c.Stale)
            {
                float dx = Math.Max(Math.Max(c.X0 * sx - eye.X, eye.X - (c.X0 + c.CellsX) * sx), 0);
                float dy = Math.Max(Math.Max(c.Low - eye.Y, eye.Y - c.High), 0);
                float dz = Math.Max(Math.Max(c.Z0 * sz - eye.Z, eye.Z - (c.Z0 + c.CellsZ) * sz), 0);
                float distance = Math.Max(MathF.Sqrt(dx * dx + dy * dy + dz * dz), 1e-3f);
                while (level + 1 < c.LevelCount && c.Error[level + 1] * pixels / distance <= allowed) level++;
            }
            drawnLevel[i] = level;
        }
    }

    /// <summary>The ground's meshes from the heights, a chunk at a time and side by side over the cores: in each, at
    /// each level of detail, triangles flatter than <see cref="steepAngle"/> and the rest, with smooth normals (a
    /// sample on a chunk's edge is a vertex of each chunk that has it, the same vertex, so the chunks meet without
    /// seams). Allocates only when the heights change, and then only what the meshes hold (and the chunks, when the
    /// resolution changes).</summary>
    void Mesh()
    {
        using var zone = meshZone.Begin();
        var d = _data;   // one terrain throughout (this can run on a worker: see Awake)
        meshed = d.Version; meshedAngle = steepAngle; patched = d.EditCount;
        int cells = d.Resolution - 1;
        float minY = MathF.Cos(steepAngle * MathF.PI / 180);
        int across = (cells + ChunkCells - 1) / ChunkCells;
        if (chunks.Length != across * across || chunksX != across)
        {
            var old = chunks;
            var made = new Chunk[across * across];
            for (int cz = 0, i = 0; cz < across; cz++)
                for (int cx = 0; cx < across; cx++, i++)
                    made[i] = new Chunk(i, cx * ChunkCells, cz * ChunkCells, Math.Min(ChunkCells, cells - cx * ChunkCells), Math.Min(ChunkCells, cells - cz * ChunkCells));
            chunks = made; chunksX = across; builtFresh = true;
            if (old.Length > 0) TerrainSystem.Of(this)?.Forget(old);
        }
        var all = chunks;
        // only the chunks whose heights (or a neighbour's, which their normals read) changed since they were built,
        // and those a stroke moved or left to build: a stroke's end rebuilds what it touched, not the whole ground
        var h = d.Heights;
        bool every = builtHeights == null || builtHeights.Length != h.Length || builtAngle != steepAngle || builtFresh;
        var was = builtHeights;
        int res = d.Resolution;
        Parallel.For(0, all.Length, i => all[i].Rebuild = every || all[i].Stale || all[i].Left > 0 || Moved(all[i], h, was, res));
        // each level of each chunk to build, every chunk's level 0 first (its steep and flat sides), then the coarser
        if (work.Length < all.Length * Levels) work = new int[all.Length * Levels];
        int jobs = 0;
        for (int l = 0; l < Levels; l++)
            for (int i = 0; i < all.Length; i++)
                if (all[i].Rebuild && l < all[i].LevelCount) work[jobs++] = i * Levels + l;
        for (int i = 0; i < all.Length; i++) all[i].Left = all[i].Rebuild ? all[i].LevelCount : 0;
        pendingAt = 0; pendingCount = jobs; meshEdit = d.EditCount;
        // the heights as they are before any chunk is built: a stroke drawn while this builds (on a worker, from
        // Awake) is then a change the next Mesh sees and rebuilds; taken after, it would count as built when the
        // chunks built before it never had it
        if (builtHeights == null || builtHeights.Length != h.Length) builtHeights = new float[h.Length];
        Array.Copy(h, builtHeights, h.Length);
        builtAngle = steepAngle; builtFresh = false;
        // a first build (or a new shape) all at once; a stroke's end a core's worth of chunk levels a frame (Continue),
        // its chunks drawn at every sample, as during the stroke, till theirs are done: no hitch as a stroke ends
        if (every) Continue(long.MaxValue);
    }

    /// <summary>The samples a frame rebuilds as a stroke's end settles: about one chunk at every sample (129², its
    /// meshes some 1.2 MB to send to the GPU). Not the cores: three chunks a frame built in 2 ms on Linux but sent
    /// 3.6 MB, the likely cost of the 30-40 ms settle frames on the Mac runner (whose frame while stroking takes 3).</summary>
    const long SettleSamples = (ChunkCells + 1) * (ChunkCells + 1);

    /// <summary>Builds the chunk levels left to build, side by side, up to <paramref name="samples"/> samples' worth (at
    /// least one level); a chunk whose levels are all built (and no stroke has moved since) is drawn at its own level
    /// again.</summary>
    void Continue(long samples)
    {
        var all = chunks; var d = _data; var todo = work;
        int from = pendingAt, n = 0;
        for (long taken = 0; from + n < pendingCount; n++)
        {
            int j = todo[from + n], step = 1 << (j % Levels);
            var c = all[j / Levels];
            long size = (long)(c.CellsX / step + 1) * (c.CellsZ / step + 1);
            if (n > 0 && taken + size > samples) break;
            taken += size;
        }
        if (n <= 0) return;
        float minY = MathF.Cos(steepAngle * MathF.PI / 180);
        using (meshZone.Begin()) Parallel.For(from, from + n, j => Build(all[todo[j] / Levels], d, todo[j] % Levels, minY));
        pendingAt += n;
        for (int j = from; j < from + n; j++)
        {
            var c = all[todo[j] / Levels];
            if (--c.Left == 0 && c.TouchedAt <= meshEdit) c.Stale = false;
        }
    }

    int pendingAt, pendingCount, meshEdit;   // the chunk levels in work[] built so far, and how many there are
    int[] work = [];        // the chunk levels a build makes (chunk * Levels + level)
    float[] builtHeights;   // the heights the chunks were built from
    float builtAngle;
    bool builtFresh;        // new chunks (a new resolution): every one is built

    /// <summary>Any sample of the chunk, or one beside it, different from when it was built.</summary>
    static bool Moved(Chunk c, float[] now, float[] was, int res)
    {
        int x0 = Math.Max(0, c.X0 - 1), x1 = Math.Min(res - 1, c.X0 + c.CellsX + 1);
        int z0 = Math.Max(0, c.Z0 - 1), z1 = Math.Min(res - 1, c.Z0 + c.CellsZ + 1);
        for (int z = z0; z <= z1; z++)
            if (!now.AsSpan(z * res + x0, x1 - x0 + 1).SequenceEqual(was.AsSpan(z * res + x0, x1 - x0 + 1))) return true;
        return false;
    }

    /// <summary>One chunk's two meshes at one level (a sample every 2^level): which of the level's samples each uses
    /// (one of the chunk's own triangles touching it is in that mesh), numbered row by row, then the vertices, then the
    /// triangles (wound like the plane mesh, +y up); past level 0, skirts down its edges in the steep mesh and how far
    /// the level is off the heights.</summary>
    static void Build(Chunk c, TerrainData d, int level, float minY)
    {
        int res = d.Resolution, cells = res - 1, step = 1 << level;
        float sx = d.StepX, sz = d.StepZ;
        var h = d.Heights;
        int nx = c.CellsX / step, nz = c.CellsZ / step, w = nx + 1;   // the level's cells each way
        int[] fr = c.FlatRemap[level], sr = c.SteepRemap[level];
        // each cell's two triangles flat or not, once: A (x,z)(x,z+1)(x+1,z+1), B (x,z)(x+1,z+1)(x+1,z), in the level's own samples
        var flags = c.FlatTris[level];
        int flatTris = 0;
        for (int lz = 0, k = 0; lz < nz; lz++)
            for (int lx = 0; lx < nx; lx++, k += 2)
            {
                int x = c.X0 + lx * step, z = c.Z0 + lz * step;
                flags[k] = Flat(h, res, sx, sz, minY, x, z, x, z + step, x + step, z + step);
                flags[k + 1] = Flat(h, res, sx, sz, minY, x, z, x + step, z + step, x + step, z);
                flatTris += (flags[k] ? 1 : 0) + (flags[k + 1] ? 1 : 0);
            }
        bool IsFlat(int lx, int lz, int which) => flags[2 * (lz * nx + lx) + which];
        int nf = 0, ns = 0;
        for (int lz = 0; lz <= nz; lz++)
            for (int lx = 0; lx <= nx; lx++)
            {
                bool f = false, s = false;
                void Tri(int cx, int cz, int which)
                {
                    if ((uint)cx >= (uint)nx || (uint)cz >= (uint)nz) return;   // not this chunk's cell
                    if (IsFlat(cx, cz, which)) f = true; else s = true;
                }
                Tri(lx, lz, 0); Tri(lx, lz, 1); Tri(lx - 1, lz, 1); Tri(lx, lz - 1, 0); Tri(lx - 1, lz - 1, 0); Tri(lx - 1, lz - 1, 1);
                int i = lz * w + lx;
                fr[i] = f ? nf++ : -1;
                sr[i] = s ? ns++ : -1;
            }
        int edge = level == 0 ? 0 : 2 * (nx + nz);   // skirt segments round the chunk: four vertices and four triangles each
        Size(c.Flat[level], nf, flatTris * 3);
        Size(c.Steep[level], ns + edge * 4, (2 * nx * nz - flatTris) * 3 + edge * 12);

        var fs = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(c.Flat[level].Vertices);
        var ss = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(c.Steep[level].Vertices);
        float low = float.MaxValue, high = float.MinValue;
        Vertex At(int lx, int lz)
        {
            int x = c.X0 + lx * step, z = c.Z0 + lz * step, i = z * res + x;
            return new Vertex(new Vector3(x * sx, h[i], z * sz), d.SampleNormal(x, z), new Vector2(x / (float)cells, 1 - z / (float)cells));   // uv across the whole terrain, v down (GPU)
        }
        for (int lz = 0; lz <= nz; lz++)
            for (int lx = 0; lx <= nx; lx++)
            {
                int li = lz * w + lx;
                if (fr[li] < 0 && sr[li] < 0) continue;
                var vertex = At(lx, lz);
                if (fr[li] >= 0) fs[fr[li]] = vertex;
                if (sr[li] >= 0) ss[sr[li]] = vertex;
            }
        var fi = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(c.Flat[level].Indices);
        var si = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(c.Steep[level].Indices);
        int fo = 0, so = 0;
        for (int lz = 0; lz < nz; lz++)
            for (int lx = 0; lx < nx; lx++)
            {
                int c00 = lz * w + lx, c01 = c00 + w, c11 = c01 + 1, c10 = c00 + 1;
                if (IsFlat(lx, lz, 0)) { fi[fo++] = (uint)fr[c00]; fi[fo++] = (uint)fr[c01]; fi[fo++] = (uint)fr[c11]; }
                else { si[so++] = (uint)sr[c00]; si[so++] = (uint)sr[c01]; si[so++] = (uint)sr[c11]; }
                if (IsFlat(lx, lz, 1)) { fi[fo++] = (uint)fr[c00]; fi[fo++] = (uint)fr[c11]; fi[fo++] = (uint)fr[c10]; }
                else { si[so++] = (uint)sr[c00]; si[so++] = (uint)sr[c11]; si[so++] = (uint)sr[c10]; }
            }

        // how far this level is off the heights: each sample against the level's triangle over it (level 0: none)
        float error = 0;
        for (int z = c.Z0; z <= c.Z0 + c.CellsZ; z++)
            for (int x = c.X0; x <= c.X0 + c.CellsX; x++)
            {
                float y = h[z * res + x];
                low = Math.Min(low, y); high = Math.Max(high, y);
                if (level == 0) continue;
                int qx = Math.Min((x - c.X0) / step, nx - 1), qz = Math.Min((z - c.Z0) / step, nz - 1);
                int ax = c.X0 + qx * step, az = c.Z0 + qz * step;
                float u = (x - ax) / (float)step, v = (z - az) / (float)step;
                float h00 = h[az * res + ax], h11 = h[(az + step) * res + ax + step];
                float at = v >= u ? h00 + (h[(az + step) * res + ax] - h00) * v + (h11 - h[(az + step) * res + ax]) * u   // triangle A
                    : h00 + (h[az * res + ax + step] - h00) * u + (h11 - h[az * res + ax + step]) * v;                    // triangle B
                error = Math.Max(error, MathF.Abs(at - y));
            }
        c.Error[level] = error;
        if (level == 0) { c.Low = low; c.High = high; }

        // skirts: each edge segment's two vertices again, hung below by the error (and a little), both sides faced
        if (edge > 0)
        {
            float drop = error + 0.25f * Math.Max(sx, sz) * step;
            int v0 = ns;
            for (int lx = 0; lx < nx; lx++)
            {
                Skirt(ss, si, ref v0, ref so, At(lx, 0), At(lx + 1, 0), drop);
                Skirt(ss, si, ref v0, ref so, At(lx, nz), At(lx + 1, nz), drop);
            }
            for (int lz = 0; lz < nz; lz++)
            {
                Skirt(ss, si, ref v0, ref so, At(0, lz), At(0, lz + 1), drop);
                Skirt(ss, si, ref v0, ref so, At(nx, lz), At(nx, lz + 1), drop);
            }
        }
        c.Flat[level].Version++; c.Steep[level].Version++;
    }

    /// <summary>A skirt under edge segment a-b: the two again, <paramref name="drop"/> lower, faced both ways.</summary>
    static void Skirt(Span<Vertex> v, Span<uint> idx, ref int at, ref int i, Vertex a, Vertex b, float drop)
    {
        uint ia = (uint)at, ib = ia + 1, iA = ia + 2, iB = ia + 3;
        v[at] = a; v[at + 1] = b;
        a.Position.Y -= drop; b.Position.Y -= drop;
        v[at + 2] = a; v[at + 3] = b;
        at += 4;
        idx[i++] = ia; idx[i++] = ib; idx[i++] = iB;
        idx[i++] = ia; idx[i++] = iB; idx[i++] = iA;
        idx[i++] = ia; idx[i++] = iB; idx[i++] = ib;
        idx[i++] = ia; idx[i++] = iA; idx[i++] = iB;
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
                // it and the chunks round it draw at every sample until the stroke settles (no crack against its new edge)
                for (int nz = Math.Max(0, cz - 1); nz <= Math.Min(chunksX - 1, cz + 1); nz++)
                    for (int nx = Math.Max(0, cx - 1); nx <= Math.Min(chunksX - 1, cx + 1); nx++) { var n = chunks[nz * chunksX + nx]; n.Stale = true; n.TouchedAt = patched; }
                int lx0 = Math.Max(x0, c.X0) - c.X0, lx1 = Math.Min(x1, c.X0 + c.CellsX) - c.X0;
                int lz0 = Math.Max(z0, c.Z0) - c.Z0, lz1 = Math.Min(z1, c.Z0 + c.CellsZ) - c.Z0;
                if (lx1 < lx0 || lz1 < lz0) continue;
                int w = c.CellsX + 1;
                var fv = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(c.Flat[0].Vertices);
                var sv = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(c.Steep[0].Vertices);
                int fLo = int.MaxValue, fHi = -1, sLo = int.MaxValue, sHi = -1;
                for (int lz = lz0; lz <= lz1; lz++)
                    for (int lx = lx0; lx <= lx1; lx++)
                    {
                        int li = lz * w + lx;
                        int a = c.FlatRemap[0][li], b = c.SteepRemap[0][li];
                        if (a < 0 && b < 0) continue;
                        int x = c.X0 + lx, z = c.Z0 + lz;
                        var p = new Vector3(x * sx, h[z * res + x], z * sz);
                        var n = _data.SampleNormal(x, z);
                        if (a >= 0) { fv[a].Position = p; fv[a].Normal = n; fLo = Math.Min(fLo, a); fHi = Math.Max(fHi, a); }
                        if (b >= 0) { sv[b].Position = p; sv[b].Normal = n; sLo = Math.Min(sLo, b); sHi = Math.Max(sHi, b); }
                    }
                // only the span the dab moved goes to the GPU again (the renderer's ChangedVertices)
                c.Flat[0].MarkVertices(fLo, fHi - fLo + 1);
                c.Steep[0].MarkVertices(sLo, sHi - sLo + 1);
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
        if (!Whole) return static () => null;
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
    internal void Forget(ReadOnlySpan<Terrain.Chunk> chunks)
    {
        foreach (var c in chunks)
            for (int l = 0; l < c.LevelCount; l++) { MeshGone?.Invoke(c.Flat[l]); MeshGone?.Invoke(c.Steep[l]); }
    }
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
