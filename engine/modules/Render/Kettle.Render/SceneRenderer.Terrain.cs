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
    /// faces and the shadow lookups come out as exact as the finest mesh's (a terrain isn't rotated or scaled). Made again when the heights' version changes (a stroke's end).</summary>
    GpuTexture GroundTexture(TerrainShading g, float originY)
    {
        if (g.Heights == null || g.Resolution < 2 || g.Heights.Length < g.Resolution * g.Resolution) return null;
        if (groundTextures.TryGetValue(g, out var had) && had.version == g.Version && had.originY == originY && had.tex.Width == g.Resolution) return had.tex;
        using var _ = textureZone.Begin();
        int res = g.Resolution, n = res * res;
        var bytes = System.Buffers.ArrayPool<byte>.Shared.Rent(n * 8);
        var halves = MemoryMarshal.Cast<byte, Half>(bytes.AsSpan(0, n * 8));
        var h = g.Heights;
        float sx = g.StepX, sz = g.StepZ;
        for (int z = 0; z < res; z++)
            for (int x = 0; x < res; x++)
            {
                int x0 = Math.Max(0, x - 1), x1 = Math.Min(res - 1, x + 1), z0 = Math.Max(0, z - 1), z1 = Math.Min(res - 1, z + 1);
                float dx = (h[z * res + x1] - h[z * res + x0]) / ((x1 - x0) * sx);
                float dz = (h[z1 * res + x] - h[z0 * res + x]) / ((z1 - z0) * sz);
                var nn = Vector3.Normalize(new Vector3(-dx, 1, -dz));
                float y = h[z * res + x] + originY;
                var hi = (Half)y;
                int i = (z * res + x) * 4;
                halves[i] = (Half)nn.X; halves[i + 1] = (Half)nn.Z; halves[i + 2] = hi; halves[i + 3] = (Half)(y - (float)hi);
            }
        had.tex?.Dispose();
        GpuTexture tex;
        try { tex = Device.CreateTexture(res, res, GpuFormat.Rgba16F, bytes.AsSpan(0, n * 8), "terrain ground"); }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(bytes); }
        // materials made with the old texture go with it
        if (had.tex != null) foreach (var key in terrainMaterials.Keys.Where(k => k.normals == had.tex).ToList()) terrainMaterials.Remove(key);
        groundTextures[g] = (tex, g.Version, originY);
        return tex;
    }

    readonly Dictionary<TerrainShading, (GpuTexture tex, int version, float originY)> groundTextures = new();

    void DisposeGround()
    {
        foreach (var (t, _, _) in groundTextures.Values) t.Dispose();
        groundTextures.Clear();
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
