using System.Numerics;
using System.Runtime.InteropServices;
using Kettle.Platform;

namespace Kettle.Render;

// Bards' terrain look ("Kettle/Flat Terrain", which Bards' Atmosphere sets as every terrain's materialTemplate),
// reimplemented from what that shader does: the terrain's layer (Bards has one, a colour map painted over the whole
// world) times _Brightness, lit by Bards' flat lighting (the sun wrapped by _Wrap plus Atmosphere's, its shadows, the
// sky and ground ambient tinted on the sunless side by _ShadowTint, point lights, fog), with the smooth normal
// of the heightmap (Atmosphere's terrainSmoothness, _TerrainShape.x; without it, faceted by _Faceted). It draws
// through the lit shader's flat mode, or, while a game's surface detail on Flat Terrain is on (SurfaceDetails.cs),
// through the terrain shader with that detail cooked in. Not yet: more than one layer (the control map), holes.
public sealed partial class SceneRenderer
{
    internal const string FlatTerrainShader = "Kettle/Flat Terrain";
    static readonly int TerrainShapeId = Shader.PropertyToID("_TerrainShape");
    readonly Dictionary<(Texture2D layer, GpuTexture normals), GpuMaterial> terrainMaterials = new();

    /// <summary>Draws a terrain mesh (its uv 0 to 1 across the terrain, v down as on the GPU) with Bards' look when
    /// <paramref name="template"/> is on "Kettle/Flat Terrain"; false when it isn't (the terrain draws itself as before).
    /// <paramref name="layer"/> is its first layer's picture, repeated <paramref name="tiling"/> times across it
    /// (null: the terrain's <paramref name="color"/>).</summary>
    public bool DrawFlatTerrain(MeshData mesh, in Matrix4x4 world, Material template, Color color, Texture2D layer, float tiling)
        => DrawFlatTerrain(mesh, world, template, color, layer, tiling, null);

    /// <summary>As above, for a chunk drawn coarser than its terrain's heights: with <paramref name="ground"/>, its
    /// pixels take the full-resolution ground's normals (smooth, or the finest triangles' faces when faceted), so
    /// only its outline shows the coarser mesh.</summary>
    public bool DrawFlatTerrain(MeshData mesh, in Matrix4x4 world, Material template, Color color, Texture2D layer, float tiling, TerrainShading ground)
    {
        if (template?.shader?.name != FlatTerrainShader) return false;
        if (mesh == null || mesh.Indices.Count == 0) return true;
        int before = drawCount;
        DrawMesh(mesh, 0, world, layer != null ? Color.white : color, Color.black, 0, 1);
        if (drawCount == before) return true;
        ref var d = ref draws[drawCount - 1];
        FlatLitInputs(ref d, template);
        var values = template.values;
        float wrap = values.TryGetValue(WrapId, out var w) ? w.X : 0.1f;
        bool faceted = !values.TryGetValue(FacetedId, out var f) || f.X > 0.5f;
        if (Shader.GetGlobalVector(TerrainShapeId).X >= 0.5f) faceted = false;   // Atmosphere's smooth ground
        d.Material.Params2 = new Vector4(0, 0, faceted ? 2 : 1, wrap + Shader.GetGlobalVector(SunParamsId).X);
        var normals = ground != null ? GroundTexture(ground, world.M42) : null;
        if (normals != null)
        {
            // the shader's sign that it's coarser: the steps in metres (z in the alpha cut-off's slot, negative so it
            // never cuts; a terrain is opaque)
            d.Material.Params2.X = ground.StepX;
            d.Material.Params.Z = -ground.StepZ;
        }
        if (layer != null || normals != null)
        {
            d.Textures = TerrainMaterial(layer, normals);
            if (layer != null) d.Material.Params.W = Math.Max(tiling, 1e-3f);   // the flat mode's uv scale
        }
        if (layer != null) UseDetail(ref d, FlatTerrainShader, template);
        return true;
    }

    /// <summary>A material whose base colour is the layer's picture (white without one) and, for coarser chunks, whose
    /// emissive slot holds the ground's normals (the flat look reads no emission map). Made once a pair; kept up with
    /// the picture's Apply.</summary>
    GpuMaterial TerrainMaterial(Texture2D layer, GpuTexture normals)
    {
        var texture = layer != null ? ResolveTexture(layer) : whiteTexture;
        if (!terrainMaterials.TryGetValue((layer, normals), out var m))
        {
            m = new GpuMaterial
            {
                Normal = defaultMaterial.Normal, MetalRough = defaultMaterial.MetalRough, Occlusion = defaultMaterial.Occlusion,
                Emissive = normals ?? defaultMaterial.Emissive, Uniforms = defaultMaterial.Uniforms, Pipeline = 0,
            };
            terrainMaterials[(layer, normals)] = m;
        }
        m.BaseColor = texture;
        return m;
    }

    /// <summary>The ground's texture for coarser chunks: a texel a sample, x across and z down the rows, holding the
    /// smooth normal's x and z (as TerrainData.SampleNormal) and its world height in two halves (hi, rest), so the
    /// faces and the shadow lookups come out as exact as the finest mesh's (a terrain isn't rotated or scaled). When the heights' version changes (a stroke's end), only the rows that changed are made again and sent.</summary>
    GpuTexture GroundTexture(TerrainShading g, float originY)
    {
        if (g.Heights == null || g.Resolution < 2 || g.Heights.Length < g.Resolution * g.Resolution) return null;
        groundTextures.TryGetValue(g, out var had);
        if (had != null && had.Version == g.Version && had.OriginY == originY && had.Tex.Width == g.Resolution) return had.Tex;
        using var _ = textureZone.Begin();
        int res = g.Resolution, n = res * res;
        var h = g.Heights;
        if (had != null && had.Tex.Width == res && had.OriginY == originY && had.StepX == g.StepX && had.StepZ == g.StepZ)
        {
            // a stroke's end: only the rows whose heights changed (and their neighbours, whose normals read them) go up
            had.Version = g.Version;
            int z0 = -1, z1 = -1, x0 = res, x1 = -1;
            for (int z = 0; z < res; z++)
            {
                var now = h.AsSpan(z * res, res); var was = had.Built.AsSpan(z * res, res);
                int first = now.CommonPrefixLength(was);
                if (first == res) continue;
                int last = res - 1;
                while (last > first && now[last] == was[last]) last--;
                if (z0 < 0) z0 = z;
                z1 = z; x0 = Math.Min(x0, first); x1 = Math.Max(x1, last);
                now.CopyTo(was);
            }
            if (z0 < 0) return had.Tex;
            z0 = Math.Max(0, z0 - 1); z1 = Math.Min(res - 1, z1 + 1); x0 = Math.Max(0, x0 - 1); x1 = Math.Min(res - 1, x1 + 1);
            GroundTexels(g, originY, had.Pixels, x0, z0, x1, z1);
            if (had.RowsFrom < 0) { had.RowsFrom = z0; had.RowsTo = z1; }
            else { had.RowsFrom = Math.Min(had.RowsFrom, z0); had.RowsTo = Math.Max(had.RowsTo, z1); }
            groundUploads.Add(had);
            return had.Tex;
        }
        var ground = new Ground { Version = g.Version, OriginY = originY, StepX = g.StepX, StepZ = g.StepZ, Built = h[..n], Pixels = new byte[n * 8] };
        GroundTexels(g, originY, ground.Pixels, 0, 0, res - 1, res - 1);
        ground.Tex = Device.CreateTexture(res, res, GpuFormat.Rgba16F, ground.Pixels, "terrain ground");
        if (had != null)
        {
            had.Tex.Dispose();
            groundUploads.Remove(had);
            ForgetTerrainMaterials(had.Tex);
        }
        groundTextures[g] = ground;
        return ground.Tex;
    }

    // materials made with a ground texture that's gone go with it (a method of its own: a lambda in GroundTexture would
    // capture its locals, and allocate their closure on every call, a frame's early return too)
    void ForgetTerrainMaterials(GpuTexture normals)
    {
        foreach (var key in terrainMaterials.Keys.Where(k => k.normals == normals).ToList()) terrainMaterials.Remove(key);
    }

    // the texels of samples [x0, x1] x [z0, z1] (inclusive) into the ground's pixels
    static void GroundTexels(TerrainShading g, float originY, byte[] pixels, int x0, int z0, int x1, int z1)
    {
        int res = g.Resolution;
        var halves = MemoryMarshal.Cast<byte, Half>(pixels.AsSpan());
        var h = g.Heights;
        float sx = g.StepX, sz = g.StepZ;
        for (int z = z0; z <= z1; z++)
            for (int x = x0; x <= x1; x++)
            {
                int xa = Math.Max(0, x - 1), xb = Math.Min(res - 1, x + 1), za = Math.Max(0, z - 1), zb = Math.Min(res - 1, z + 1);
                float dx = (h[z * res + xb] - h[z * res + xa]) / ((xb - xa) * sx);
                float dz = (h[zb * res + x] - h[za * res + x]) / ((zb - za) * sz);
                var nn = Vector3.Normalize(new Vector3(-dx, 1, -dz));
                float y = h[z * res + x] + originY;
                var hi = (Half)y;
                int i = (z * res + x) * 4;
                halves[i] = (Half)nn.X; halves[i + 1] = (Half)nn.Z; halves[i + 2] = hi; halves[i + 3] = (Half)(y - (float)hi);
            }
    }

    // a ground's texture with the heights and texels it was made from (kept so a stroke's end sends only its rows)
    sealed class Ground
    {
        public GpuTexture Tex;
        public int Version, RowsFrom = -1, RowsTo = -1;
        public float OriginY, StepX, StepZ;
        public float[] Built;
        public byte[] Pixels;
    }

    readonly Dictionary<TerrainShading, Ground> groundTextures = new();
    readonly List<Ground> groundUploads = new();

    // with the frame's other uploads: the grounds' changed rows
    void UploadGroundRows(GpuFrame frame)
    {
        foreach (var g in groundUploads)
        {
            if (g.RowsFrom < 0) continue;
            int row = g.Tex.Width * 8;
            frame.UploadRows(g.Tex, g.Pixels.AsSpan(g.RowsFrom * row, (g.RowsTo - g.RowsFrom + 1) * row), g.RowsFrom, g.RowsTo - g.RowsFrom + 1);
            g.RowsFrom = g.RowsTo = -1;
        }
        groundUploads.Clear();
    }

    void DisposeGround()
    {
        foreach (var g in groundTextures.Values) g.Tex.Dispose();
        groundTextures.Clear();
        groundUploads.Clear();
    }
}

/// <summary>A terrain's heights as its coarser chunks need them to light their pixels as the full-resolution ground
/// (SceneRenderer.DrawFlatTerrain): one per terrain, its fields kept up by the terrain; <see cref="Version"/> bumped
/// when the heights change.</summary>
public sealed class TerrainShading
{
    public float[] Heights;
    public int Resolution, Version;
    public float StepX = 1, StepZ = 1;
}
