using System.Numerics;
using System.Runtime.InteropServices;
using Kettle.Platform;

namespace Kettle.Render;

/// <summary>
/// Bards' water: a model or shape whose material is on "Bards/Water" (Generate Open World's lakes, ponds, the moat, the
/// swamp and the rivers). It draws in its own pass after the opaque scene (Unity's Transparent-10, before the ground
/// fog and the see-through draws), reading a copy of the opaque picture and its depth: Shaders/water.hlsl, ported from
/// Bards' own shader. Rivers' meshes carry their downstream direction in uv1 (their extras).
/// </summary>
public sealed partial class SceneRenderer
{
    internal const string WaterShader = "Bards/Water";

    [StructLayout(LayoutKind.Sequential)]
    struct WaterData
    {
        public Vector4 Depth;
        public Vector4 Deep, Shallow, Colour, FoamColor, Foam, RimColor, Rim, Edge, Waves, Glint, Sparkle, SparkleMore, Caustics, Flow, Shade;
    }

    [StructLayout(LayoutKind.Sequential)] struct WaterVertexData { public uint HasExtras, Pad0, Pad1, Pad2; }

    static readonly int BodyColorId = Shader.PropertyToID("_BodyColor"), BodyTintId = Shader.PropertyToID("_BodyTint"),
        ShallowColorId = Shader.PropertyToID("_ShallowColor"), DeepColorId = Shader.PropertyToID("_DeepColor"),
        TintDepthId = Shader.PropertyToID("_TintDepth"), MurkId = Shader.PropertyToID("_Murk"), WaterColourId = Shader.PropertyToID("_Colour"),
        FoamColorId = Shader.PropertyToID("_FoamColor"), WaterFoamId = Shader.PropertyToID("_Foam"), RimColorId = Shader.PropertyToID("_RimColor"),
        WaterRimId = Shader.PropertyToID("_Rim"), WaterEdgeId = Shader.PropertyToID("_Edge"), WaterWavesId = Shader.PropertyToID("_Waves"),
        WaveFarId = Shader.PropertyToID("_WaveFar"), GlintId = Shader.PropertyToID("_Glint"), GlintFarId = Shader.PropertyToID("_GlintFar"),
        SparkleId = Shader.PropertyToID("_Sparkle"), SparkleMoreId = Shader.PropertyToID("_SparkleMore"), CausticsId = Shader.PropertyToID("_Caustics"),
        ReflectionId = Shader.PropertyToID("_Reflection"), WaterFlowId = Shader.PropertyToID("_Flow");

    GpuPipeline waterPipeline;
    WaterData[] waterData = new WaterData[8];
    int waterCount;
    bool builtWater;                  // the graph has the water's passes (and its forward pass leaves the see-through draws)
    RenderGraph.Handle waterScene;    // the opaque picture the water looks through

    /// <summary>Water surfaces drawn last frame.</summary>
    public int WaterDraws { get; private set; }

    internal static bool IsWater(Material m) => m?.shader?.name == WaterShader;

    /// <summary>A sub-mesh of a script's or a scene's mesh on "Bards/Water" (a MeshRenderer's).</summary>
    internal void DrawWater(MeshData mesh, int subMesh, in Matrix4x4 world, Material material)
    {
        if (mesh == null || mesh.Indices.Count == 0) return;
        int index = MeshIndex(mesh);
        var subs = meshes[index].SubMeshes;
        if ((uint)subMesh >= (uint)subs.Length || subs[subMesh].IndexCount == 0) return;
        AddWater(index, subs[subMesh].FirstIndex, subs[subMesh].IndexCount, world, material);
    }

    void CreateWater(VertexAttribute[] attributes)
    {
        using var vs = Device.CreateShader(Shaders("water", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain", uniformBuffers: 2, storageBuffers: 1);
        using var ps = Device.CreateShader(Shaders("water", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 6, uniformBuffers: 2, storageBuffers: 3);
        waterPipeline = Device.CreatePipeline(new PipelineDesc
        {
            Name = "water", Vertex = vs, Fragment = ps, Attributes = attributes, Stride = Vertex.Stride,
            Color = GpuFormat.Rgba16F, Cull = CullMode.Back, Blend = Platform.BlendMode.Opaque,
        });
    }

    void DisposeWater() => waterPipeline?.Dispose();

    /// <summary>A sub-mesh on "Bards/Water": drawn in the water pass, with the material's look.</summary>
    void AddWater(int mesh, int firstIndex, int indexCount, in Matrix4x4 world, Material m)
    {
        ref var d = ref AddDraw(mesh, firstIndex, indexCount, world, defaultMaterial, false);
        if (waterCount == waterData.Length) Array.Resize(ref waterData, waterCount * 2);
        WaterUniforms(m, ref waterData[waterCount]);
        d.Water = ++waterCount;
    }

    /// <summary>The water's values from its material (the defaults are Bards' shader's own). Colours are sRGB in the
    /// material, as Unity's are; the vectors are plain numbers.</summary>
    static void WaterUniforms(Material m, ref WaterData w)
    {
        float F(int id, float fallback) => m.values.TryGetValue(id, out var x) ? x.X : fallback;
        Vector4 V(int id, Vector4 fallback) => m.values.TryGetValue(id, out var x) ? x : fallback;
        Vector3 C(int id, Vector4 fallback) { var c = V(id, fallback); return Linear(new Color(c.X, c.Y, c.Z, c.W)); }
        var body = C(BodyColorId, new(0.3f, 0.55f, 0.65f, 1));
        float tint = F(BodyTintId, 0.35f);
        w.Deep = new Vector4(Vector3.Lerp(C(DeepColorId, new(0.02f, 0.24f, 0.33f, 1)), body, tint), F(MurkId, 0.3f));
        w.Shallow = new Vector4(Vector3.Lerp(C(ShallowColorId, new(0.25f, 0.85f, 0.88f, 1)), body, tint * 0.5f), F(TintDepthId, 1));
        w.Colour = new Vector4(V(WaterColourId, new(0.4f, 0, 0, 0)).X, 0, 0, 0);
        w.FoamColor = new Vector4(C(FoamColorId, Vector4.One), 1);
        w.Foam = V(WaterFoamId, new(1.2f, 0.8f, 0.12f, 0.3f));
        w.RimColor = new Vector4(C(RimColorId, new(0.86f, 1, 0.97f, 1)), 1);
        w.Rim = V(WaterRimId, new(0.35f, 1.1f, 0.35f, 0.6f));
        w.Edge = new Vector4(V(WaterEdgeId, new(0.08f, 0, 0, 0)).X, F(WaveFarId, 180), F(GlintFarId, 120), F(ReflectionId, 0.4f));
        w.Waves = V(WaterWavesId, new(5, 0.6f, 0.3f, 0.035f));
        w.Glint = V(GlintId, new(3, 600, 0.55f, 0.25f));
        w.Sparkle = V(SparkleId, new(4, 1.6f, 0.16f, 3));
        w.SparkleMore = V(SparkleMoreId, new(1.3f, 0.18f, 0.85f, 90));
        w.Caustics = V(CausticsId, new(0.45f, 2.2f, 0.35f, 2.5f));
        w.Flow = V(WaterFlowId, new(1.2f, 1.6f, 0, 0));
    }

    /// <summary>This frame's view and lighting for every water surface, once the view is known.</summary>
    void PrepareWater(in Matrix4x4 projection)
    {
        if (waterCount == 0) return;
        // raw depth = M33 + M43 / eye (a perspective projection); its smallest step just under 1
        var depthTerms = new Vector4(projection.M33, projection.M43, MathF.Pow(2, -24), 0);
        var shade = Shader.GetGlobalVector(ShadowTintId);
        var tint = Vector3.Lerp(Vector3.One, Linear(new Color(shade.X, shade.Y, shade.Z)), Math.Clamp(shade.W, 0, 1));
        var shadeData = new Vector4(tint, Shader.GetGlobalVector(SunParamsId).X);
        float time = (float)Time.time;
        for (int i = 0; i < waterCount; i++)
        {
            waterData[i].Depth = depthTerms;
            waterData[i].Shade = shadeData;
            waterData[i].Colour.W = time;
        }
    }

    /// <summary>The opaque picture, copied for the water to look through.</summary>
    void DrawWaterCopy(GpuPass pass)
    {
        pass.Bind(copyPipeline);
        pass.BindFragmentTexture(0, graph.Get(hdr), pointSampler);
        pass.Draw(3);
    }

    void DrawWater(GpuPass pass)
    {
        int drawn = 0, boundMesh = -1;
        pass.Bind(waterPipeline);
        pass.BindFragmentTexture(0, graph.Get(shadowMap), shadowSampler);
        pass.BindFragmentTexture(1, graph.Get(waterScene), linear);
        pass.BindFragmentTexture(2, graph.Get(depth), pointSampler);
        pass.BindFragmentTexture(3, whiteLinear, linear);
        pass.BindFragmentTexture(4, whiteLinear, linear);
        pass.BindFragmentTexture(5, whiteLinear, linear);
        pass.BindFragmentStorage(0, lightBuffer);
        pass.BindFragmentStorage(1, clusterBuffer);
        pass.BindFragmentStorage(2, clusterIndexBuffer);
        pass.FragmentUniforms(0, frameData);
        for (int i = 0; i < drawCount; i++)
        {
            ref var d = ref draws[i];
            if (d.Water == 0 || d.OutOfView) continue;
            var m = meshes[d.Mesh];
            if (d.Mesh != boundMesh) { pass.BindVertices(m.Vertices); pass.BindIndices(m.Indices); boundMesh = d.Mesh; }
            pass.BindVertexStorage(0, m.Extras ?? noExtras);
            pass.VertexUniforms(0, d.Object);
            pass.VertexUniforms(1, new WaterVertexData { HasExtras = m.Extras != null ? 1u : 0u });
            pass.FragmentUniforms(1, waterData[d.Water - 1]);
            pass.DrawIndexed(d.IndexCount, d.FirstIndex);
            drawn++;
        }
        WaterDraws = drawn;
    }
}
