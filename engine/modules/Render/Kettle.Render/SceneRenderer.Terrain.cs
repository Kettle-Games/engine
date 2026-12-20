using System.Numerics;
using System.Runtime.InteropServices;
using Kettle.Platform;

namespace Kettle.Render;

// Bards' terrain look ("Bards/Flat Terrain", which Bards' Atmosphere sets as every terrain's materialTemplate),
// reimplemented from what that shader does: the terrain's layer (Bards has one, a colour map painted over the whole
// world) times _Brightness, lit by Bards' flat lighting (the sun wrapped by _Wrap plus Atmosphere's, its shadows, the
// sky and ground ambient tinted on the sunless side by _BardsShadowTint, point lights, fog), with the smooth normal
// of the heightmap (Atmosphere's terrainSmoothness, _BardsTerrainShape.x; without it, faceted by _Faceted). It draws
// through the lit shader's flat mode, or, while Bards' GroundDetail is on (_BardsGroundDetail.x), through the terrain
// shader, which paints the roads, stones, moss, tone patches and specks near the camera from the road mask (its
// globals as GroundDetail sets them). Not yet: more than one layer (the control map), holes.
public sealed partial class SceneRenderer
{
    internal const string FlatTerrainShader = "Bards/Flat Terrain";
    static readonly int TerrainShapeId = Shader.PropertyToID("_BardsTerrainShape");
    readonly Dictionary<Texture2D, GpuMaterial> terrainMaterials = new();

    /// <summary>Draws a terrain mesh (its uv 0 to 1 across the terrain, v down as on the GPU) with Bards' look when
    /// <paramref name="template"/> is on "Bards/Flat Terrain"; false when it isn't (the terrain draws itself as before).
    /// <paramref name="layer"/> is its first layer's picture, repeated <paramref name="tiling"/> times across it
    /// (null: the terrain's <paramref name="color"/>).</summary>
    public bool DrawFlatTerrain(MeshData mesh, in Matrix4x4 world, Material template, Color color, Texture2D layer, float tiling)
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
        if (layer != null)
        {
            d.Textures = TerrainMaterial(layer);
            d.Material.Params.W = Math.Max(tiling, 1e-3f);   // the flat mode's uv scale
            if (GroundDetailOn()) d.Ground = 1;
        }
        return true;
    }

    // ---- Bards' ground detail ----

    [StructLayout(LayoutKind.Sequential)]
    struct GroundDetailData
    {
        public Vector4 MaskInfo, Rect, Detail, Tone, Speck, Edge, Ruts, Stone0, Stone1, Wear, Moss,
            DirtColor, StoneColor, MossColor, StoneTint, JointColor, Gap;
    }

    static readonly int RoadMaskId = Shader.PropertyToID("_BardsRoadMask"), MaskInfoId = Shader.PropertyToID("_BardsRoadMaskInfo"),
        TerrainRectId = Shader.PropertyToID("_BardsTerrainRect"), GroundDetailId = Shader.PropertyToID("_BardsGroundDetail"),
        GroundToneId = Shader.PropertyToID("_BardsGroundTone"), GroundSpeckId = Shader.PropertyToID("_BardsGroundSpeck"),
        RoadEdgeId = Shader.PropertyToID("_BardsRoadEdge"), RoadRutsId = Shader.PropertyToID("_BardsRoadRuts"),
        Stone0Id = Shader.PropertyToID("_BardsStone0"), Stone1Id = Shader.PropertyToID("_BardsStone1"),
        StoneWearId = Shader.PropertyToID("_BardsStoneWear"), MossId = Shader.PropertyToID("_BardsMoss"),
        RoadDirtColorId = Shader.PropertyToID("_BardsRoadDirtColor"), RoadStoneColorId = Shader.PropertyToID("_BardsRoadStoneColor"),
        MossColorId = Shader.PropertyToID("_BardsMossColor"), StoneTintId = Shader.PropertyToID("_BardsStoneTint"),
        JointColorId = Shader.PropertyToID("_BardsJointColor"), StoneGapId = Shader.PropertyToID("_BardsStoneGap");

    GpuPipeline groundPipeline;
    GroundDetailData groundDetail;
    GpuTexture roadMask;

    void CreateTerrain(VertexAttribute[] attributes)
    {
        using var vs = Device.CreateShader(Shaders("terrain", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain", uniformBuffers: 1);
        using var ps = Device.CreateShader(Shaders("terrain", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 6, uniformBuffers: 3, storageBuffers: 3);
        groundPipeline = Device.CreatePipeline(new PipelineDesc
        {
            Name = "terrain", Vertex = vs, Fragment = ps, Attributes = attributes, Stride = Vertex.Stride, Color = GpuFormat.Rgba16F,
            HasDepth = true, DepthTest = DepthTest.Less, DepthWrite = true, Cull = CullMode.Back, Blend = Platform.BlendMode.Opaque,
        });
    }

    void DisposeTerrain() => groundPipeline?.Dispose();

    /// <summary>GroundDetail's globals into this frame's uniforms, and its road mask (as data); false while it's off.
    /// Read once a terrain draw (a handful of dictionary reads, no allocation once the mask is on the GPU).</summary>
    bool GroundDetailOn()
    {
        var detail = Shader.GetGlobalVector(GroundDetailId);
        if (detail.X <= 0 || Shader.GetGlobalTexture(RoadMaskId) is not Texture2D mask) return false;
        roadMask = LinearTexture(mask);
        ref var g = ref groundDetail;
        g.Detail = detail;
        g.MaskInfo = Shader.GetGlobalVector(MaskInfoId); g.Rect = Shader.GetGlobalVector(TerrainRectId);
        g.Tone = Shader.GetGlobalVector(GroundToneId); g.Speck = Shader.GetGlobalVector(GroundSpeckId);
        g.Edge = Shader.GetGlobalVector(RoadEdgeId); g.Ruts = Shader.GetGlobalVector(RoadRutsId);
        g.Stone0 = Shader.GetGlobalVector(Stone0Id); g.Stone1 = Shader.GetGlobalVector(Stone1Id);
        g.Wear = Shader.GetGlobalVector(StoneWearId); g.Moss = Shader.GetGlobalVector(MossId);
        g.DirtColor = Shader.GetGlobalVector(RoadDirtColorId); g.StoneColor = Shader.GetGlobalVector(RoadStoneColorId);
        g.MossColor = Shader.GetGlobalVector(MossColorId); g.StoneTint = Shader.GetGlobalVector(StoneTintId);
        g.JointColor = Shader.GetGlobalVector(JointColorId); g.Gap = Shader.GetGlobalVector(StoneGapId);
        if (g.MaskInfo.X < 2) g.MaskInfo.X = mask.width;
        return true;
    }

    void BindGround(GpuPass pass)
    {
        pass.BindFragmentTexture(2, roadMask, linear);   // the road mask, clamped, in the normal map's slot
        pass.FragmentUniforms(2, groundDetail);
    }

    /// <summary>A material whose base colour is the layer's picture (made once a texture; kept up with its Apply).</summary>
    GpuMaterial TerrainMaterial(Texture2D layer)
    {
        var texture = ResolveTexture(layer);
        if (!terrainMaterials.TryGetValue(layer, out var m))
        {
            m = new GpuMaterial
            {
                Normal = defaultMaterial.Normal, MetalRough = defaultMaterial.MetalRough, Occlusion = defaultMaterial.Occlusion,
                Emissive = defaultMaterial.Emissive, Uniforms = defaultMaterial.Uniforms, Pipeline = 0,
            };
            terrainMaterials[layer] = m;
        }
        m.BaseColor = texture;
        return m;
    }
}
