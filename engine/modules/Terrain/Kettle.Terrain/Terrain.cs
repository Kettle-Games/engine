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

    readonly MeshData flat = new("terrain"), steep = new("terrain-steep");
    int meshed = -1, collided = -1, patched;
    float meshedAngle;
    Collider collider;
    int[] flatRemap, steepRemap;   // each sample's vertex in either mesh (-1: none)
    bool[] triFlat;                // each triangle flat (two a cell, row by row)
    int[] rowFlatTris, rowFlatVerts, rowSteepVerts;   // per row: flat triangles, then where each row's vertices start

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

    protected override void OnDestroy() { Built(); TerrainSystem.Of(this)?.Forget(flat, steep); }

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
        if (renderer.DrawFlatTerrain(flat, world, materialTemplate, color, ground, tiling))
        {
            renderer.DrawFlatTerrain(steep, world, materialTemplate, steepColor, ground, tiling);
            return;
        }
        renderer.DrawMesh(flat, world, color, 0, roughness);
        renderer.DrawMesh(steep, world, steepColor, 0, roughness);
    }

    /// <summary>Two meshes from the heights: triangles flatter than <see cref="steepAngle"/>, and the rest. Each keeps
    /// smooth normals. Built in four passes, each split by rows over the cores: which triangles are flat, which samples
    /// each mesh uses (numbered row by row, so both lists get their exact sizes), the vertices, then the triangles.
    /// Allocates only when the heights change, and then only what the meshes hold.</summary>
    void Mesh()
    {
        using var zone = meshZone.Begin();
        var d = _data;   // one terrain throughout (this can run on a worker: see Awake)
        meshed = d.Version; meshedAngle = steepAngle; patched = d.EditCount;
        int res = d.Resolution, cells = res - 1;
        float sx = d.StepX, sz = d.StepZ, minY = MathF.Cos(steepAngle * MathF.PI / 180);
        if (flatRemap == null || flatRemap.Length != res * res)
        {
            flatRemap = new int[res * res]; steepRemap = new int[res * res];
            triFlat = new bool[2 * cells * cells];
            rowFlatTris = new int[res]; rowFlatVerts = new int[res + 1]; rowSteepVerts = new int[res + 1];
        }
        var h = d.Heights;
        var flags = triFlat; int[] fr = flatRemap, sr = steepRemap, rowTris = rowFlatTris, rowF = rowFlatVerts, rowS = rowSteepVerts;

        // 1. each cell's two triangles, split from (x, z) to (x+1, z+1): A (x,z)(x,z+1)(x+1,z+1), B (x,z)(x+1,z+1)(x+1,z)
        Parallel.For(0, cells, z =>
        {
            int n = 0;
            for (int x = 0, k = 2 * z * cells; x < cells; x++, k += 2)
            {
                bool a = Flat(h, res, sx, sz, minY, x, z, x, z + 1, x + 1, z + 1), b = Flat(h, res, sx, sz, minY, x, z, x + 1, z + 1, x + 1, z);
                flags[k] = a; flags[k + 1] = b;
                n += (a ? 1 : 0) + (b ? 1 : 0);
            }
            rowTris[z] = n;
        });
        // 2. a sample is in a mesh when one of its (up to six) triangles is; numbered within its row for now
        Parallel.For(0, res, z =>
        {
            int nf = 0, ns = 0;
            for (int x = 0; x < res; x++)
            {
                bool f = false, s = false;
                void Tri(int cx, int cz, int which)
                {
                    if ((uint)cx >= (uint)cells || (uint)cz >= (uint)cells) return;
                    if (flags[2 * (cz * cells + cx) + which]) f = true; else s = true;
                }
                Tri(x, z, 0); Tri(x, z, 1); Tri(x - 1, z, 1); Tri(x, z - 1, 0); Tri(x - 1, z - 1, 0); Tri(x - 1, z - 1, 1);
                int i = z * res + x;
                fr[i] = f ? nf++ : -1;
                sr[i] = s ? ns++ : -1;
            }
            rowF[z + 1] = nf; rowS[z + 1] = ns;
        });
        rowF[0] = rowS[0] = 0;
        for (int z = 0; z < res; z++) { rowF[z + 1] += rowF[z]; rowS[z + 1] += rowS[z]; }
        int flatTris = 0;
        for (int z = 0; z < cells; z++) flatTris += rowTris[z];
        Size(flat, rowF[res], flatTris * 3);
        Size(steep, rowS[res], (2 * cells * cells - flatTris) * 3);

        // 3. the vertices, each sample's normal worked out once for whichever meshes have it
        var fv = flat.Vertices; var svl = steep.Vertices;
        Parallel.For(0, res, z =>
        {
            var fs = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(fv);
            var ss = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(svl);
            int fo = rowF[z], so = rowS[z];
            float v = 1 - z / (float)cells;   // uv across it, v down (GPU)
            for (int x = 0; x < res; x++)
            {
                int i = z * res + x;
                if (fr[i] < 0 && sr[i] < 0) continue;
                var vertex = new Vertex(new Vector3(x * sx, h[i], z * sz), d.SampleNormal(x, z), new Vector2(x / (float)cells, v));
                if (fr[i] >= 0) fs[fr[i] += fo] = vertex;
                if (sr[i] >= 0) ss[sr[i] += so] = vertex;
            }
        });
        // 4. the triangles, each row's starting at the count of the rows before it (wound like the plane mesh, +y up)
        int[] firstFlat = rowTris;   // turned into each row's first flat triangle, in place
        for (int z = 0, sum = 0; z < cells; z++) { int n = firstFlat[z]; firstFlat[z] = sum; sum += n; }
        var fi = flat.Indices; var si = steep.Indices;
        Parallel.For(0, cells, z =>
        {
            var fs = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(fi);
            var ss = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(si);
            int f = firstFlat[z] * 3, s = (2 * z * cells - firstFlat[z]) * 3;
            for (int x = 0, k = 2 * z * cells; x < cells; x++, k += 2)
            {
                int c00 = z * res + x, c01 = c00 + res, c11 = c01 + 1, c10 = c00 + 1;
                if (flags[k]) { fs[f++] = (uint)fr[c00]; fs[f++] = (uint)fr[c01]; fs[f++] = (uint)fr[c11]; }
                else { ss[s++] = (uint)sr[c00]; ss[s++] = (uint)sr[c01]; ss[s++] = (uint)sr[c11]; }
                if (flags[k + 1]) { fs[f++] = (uint)fr[c00]; fs[f++] = (uint)fr[c11]; fs[f++] = (uint)fr[c10]; }
                else { ss[s++] = (uint)sr[c00]; ss[s++] = (uint)sr[c11]; ss[s++] = (uint)sr[c10]; }
            }
        });
        flat.Version++; steep.Version++;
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
    /// whichever mesh has them. Which triangles count as steep waits for the stroke to settle. Allocates nothing.</summary>
    void Patch()
    {
        if (!_data.EditsSince(patched, out var r)) { Mesh(); return; }
        patched = _data.EditCount;
        if (r.IsEmpty) return;
        int res = _data.Resolution;
        float sx = _data.StepX, sz = _data.StepZ;
        int x0 = Math.Max(0, r.X - 1), z0 = Math.Max(0, r.Z - 1), x1 = Math.Min(res - 1, r.XMax), z1 = Math.Min(res - 1, r.ZMax);
        var h = _data.Heights;
        var fv = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(flat.Vertices);
        var sv = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(steep.Vertices);
        int fLo = int.MaxValue, fHi = -1, sLo = int.MaxValue, sHi = -1;
        for (int z = z0; z <= z1; z++)
            for (int x = x0; x <= x1; x++)
            {
                int i = z * res + x;
                int a = flatRemap[i], b = steepRemap[i];
                if (a < 0 && b < 0) continue;
                var p = new Vector3(x * sx, h[i], z * sz);
                var n = _data.SampleNormal(x, z);
                if (a >= 0) { fv[a].Position = p; fv[a].Normal = n; fLo = Math.Min(fLo, a); fHi = Math.Max(fHi, a); }
                if (b >= 0) { sv[b].Position = p; sv[b].Normal = n; sLo = Math.Min(sLo, b); sHi = Math.Max(sHi, b); }
            }
        // only the span the dab moved goes to the GPU again (the renderer's ChangedVertices)
        flat.MarkVertices(fLo, fHi - fLo + 1);
        steep.MarkVertices(sLo, sHi - sLo + 1);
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
    internal void Forget(MeshData a, MeshData b) { MeshGone?.Invoke(a); MeshGone?.Invoke(b); }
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
