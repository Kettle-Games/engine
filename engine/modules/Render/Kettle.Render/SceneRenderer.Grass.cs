using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Kettle.Platform;

namespace Kettle.Render;

/// <summary>
/// Bards' grass: a material on "Bards/Grass" drawn by <see cref="Graphics.RenderMeshInstanced{T}(in RenderParams, Mesh, int, T[], int, int)"/>
/// (GrassField) draws with grass.hlsl, Kettle's take on Bards' grass shader, instead of the lit one. The material's
/// values (the ground's colour map and rectangle, shades, tints, patches, mounds, comb, thinning, wind) become the
/// draw's uniforms, with Bards' globals: <c>_BardsWind</c> and the GrassBenders (<c>_GrassBenders</c>,
/// <c>_GrassBenderCount</c>). Not yet: the benders' wake and grooving, and the terrain heightmap's normal far off.
/// </summary>
public sealed partial class SceneRenderer
{
    internal const string GrassShader = "Bards/Grass";

    [InlineArray(16)] struct Vector4x16 { Vector4 first; }

    [StructLayout(LayoutKind.Sequential)]
    struct GrassVertexUniforms
    {
        public Vector4 Mound, Comb, Fade, Thin, Motion, Wind, Wave, Sway, Eye, GroundRect, Shade, TipTint, Patch, PatchTint, PatchCool;
        public Vector4x16 Benders;
    }

    [StructLayout(LayoutKind.Sequential)] struct GrassPixelUniforms { public Vector4 Look, Look2; }

    GpuPipeline grassPipeline;
    GrassVertexUniforms[] grassVertex = new GrassVertexUniforms[4];
    GrassPixelUniforms[] grassPixel = new GrassPixelUniforms[4];
    int grassCount;
    Material grassLastMaterial;
    int grassLastVersion = -1;
    readonly Dictionary<GpuTexture, GpuMaterial> grassGrounds = new();

    /// <summary>Grass tufts drawn last frame (instances on "Bards/Grass").</summary>
    public int GrassTufts => grassTufts;
    int grassTufts;

    static readonly int GroundTexId = Shader.PropertyToID("_GroundTex"), GroundRectId = Shader.PropertyToID("_GroundRect"),
        RootShadeId = Shader.PropertyToID("_RootShade"), TipShadeId = Shader.PropertyToID("_TipShade"), TipTintId = Shader.PropertyToID("_TipTint"),
        VariationId = Shader.PropertyToID("_Variation"), WrapId = Shader.PropertyToID("_Wrap"), ShadeCurveId = Shader.PropertyToID("_ShadeCurve"),
        BladeVariationId = Shader.PropertyToID("_BladeVariation"), SaturationId = Shader.PropertyToID("_Saturation"),
        PatchId = Shader.PropertyToID("_Patch"), PatchTintId = Shader.PropertyToID("_PatchTint"), PatchCoolTintId = Shader.PropertyToID("_PatchCoolTint"),
        RoundnessId = Shader.PropertyToID("_Roundness"), MoundId = Shader.PropertyToID("_Mound"), CombId = Shader.PropertyToID("_Comb"),
        TuftRadiusId = Shader.PropertyToID("_TuftRadius"), TranslucencyId = Shader.PropertyToID("_Translucency"),
        WindScaleId = Shader.PropertyToID("_WindScale"), FlutterId = Shader.PropertyToID("_Flutter"), PushAmountId = Shader.PropertyToID("_PushAmount"),
        FadeId = Shader.PropertyToID("_Fade"), EdgeId = Shader.PropertyToID("_Edge"), ThinId = Shader.PropertyToID("_Thin"),
        GroundLookId = Shader.PropertyToID("_GroundLook"), WaveId = Shader.PropertyToID("_Wave"), LeanShadeId = Shader.PropertyToID("_LeanShade"),
        SwayId = Shader.PropertyToID("_Sway"),
        BardsWindId = Shader.PropertyToID("_BardsWind"), BendersId = Shader.PropertyToID("_GrassBenders"), BenderCountId = Shader.PropertyToID("_GrassBenderCount");

    void CreateGrass(VertexAttribute[] attributes)
    {
        using var vs = Device.CreateShader(Shaders("grass", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain", uniformBuffers: 3, storageBuffers: 1);
        using var ps = Device.CreateShader(Shaders("grass", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 6, uniformBuffers: 2, storageBuffers: 3);
        grassPipeline = Device.CreatePipeline(new PipelineDesc
        {
            Name = "grass", Vertex = vs, Fragment = ps, Attributes = attributes, Stride = Vertex.Stride, Color = GpuFormat.Rgba16F,
            HasDepth = true, DepthTest = DepthTest.Less, DepthWrite = true, Cull = CullMode.None, Blend = Platform.BlendMode.Opaque,
        });
    }

    static bool IsGrass(Material m) => m?.shader is { } s && s.name == GrassShader;

    /// <summary>A queued instanced draw on a grass material: its copies in groups, with the grass's uniforms.</summary>
    void DrawGrass(Kettle.Render.Mesh mesh, int subMesh, Material material, ReadOnlySpan<Matrix4x4> worlds)
    {
        if (!ReferenceEquals(material, grassLastMaterial) || material.version != grassLastVersion || grassCount == 0)
        {
            if (grassCount == grassVertex.Length) { Array.Resize(ref grassVertex, grassCount * 2); Array.Resize(ref grassPixel, grassCount * 2); }
            GrassUniforms(material, out grassVertex[grassCount], out grassPixel[grassCount]);
            grassCount++;
            grassLastMaterial = material; grassLastVersion = material.version;
        }
        var ground = Textured(material.GetTexture(GroundTexId) as Texture2D);
        int first = drawCount;
        DrawMeshInstanced(mesh.Data, subMesh, worlds, default, Color.white, Color.black, 0, 1, castShadows: false, twoSided: true);
        for (int i = first; i < drawCount; i++)
        {
            ref var d = ref draws[i];
            d.Grass = grassCount;
            d.Textures = ground;
            d.Sphere.W += 1;   // the blades bend out past the tuft
        }
        grassTufts += worlds.Length;
    }

    /// <summary>A texture as a material's base colour (the rest plain): the grass's ground, the foliage's atlas.</summary>
    GpuMaterial Textured(Texture2D t)
    {
        var tex = t == null ? white : ResolveTexture(t);
        if (grassGrounds.TryGetValue(tex, out var m)) return m;
        m = new GpuMaterial
        {
            BaseColor = tex, Normal = flatNormal, MetalRough = whiteLinear, Occlusion = whiteLinear, Emissive = white,
            Uniforms = defaultMaterial.Uniforms, Pipeline = 1,
        };
        grassGrounds[tex] = m;
        return m;
    }

    void GrassUniforms(Material m, out GrassVertexUniforms v, out GrassPixelUniforms p)
    {
        float F(int id, float fallback) => m.values.TryGetValue(id, out var x) ? x.X : fallback;
        Vector4 V(int id, Vector4 fallback) => m.values.TryGetValue(id, out var x) ? x : fallback;
        Vector4 C(int id, Vector4 fallback) { var c = V(id, fallback); return new Vector4(Linear(new Color(c.X, c.Y, c.Z, c.W)), c.W); }
        // the defaults are Bards' shader's own
        var mound = V(MoundId, new Vector4(0.55f, 0.3f, 0.2f, 0));
        var comb = V(CombId, new Vector4(0.14f, 0.3f, 0, 0));
        var patch = V(PatchId, new Vector4(0.07f, 0.15f, 0.3f, 0));
        var look = V(GroundLookId, new Vector4(0.1f, 1, 0, 0));
        v = default;
        v.Mound = new Vector4(mound.X, mound.Y, mound.Z, F(RoundnessId, 0.9f));
        v.Comb = new Vector4(comb.X, comb.Y, F(TuftRadiusId, 0.5f), F(FlutterId, 0.35f));
        v.Fade = V(FadeId, new Vector4(25, 55, 20, 8));
        v.Thin = V(ThinId, new Vector4(55, 0.35f, 0.75f, 70));
        // as GrassField keeps them: the last tufts start fading before the draw distance (the shader's own defaults don't)
        v.Thin.W = MathF.Min(v.Thin.W, v.Fade.Y - 0.01f);
        v.Motion = new Vector4(V(EdgeId, new Vector4(0.08f, 0, 0, 0)).X, F(WindScaleId, 3), F(PushAmountId, 0.7f), (float)Time.time);
        v.Wind = Shader.GetGlobalVector(BardsWindId);
        v.Wave = V(WaveId, new Vector4(0.11f, 2, 0.25f, 4));
        v.Sway = V(SwayId, new Vector4(0.12f, 0.9f, 2.2f, 0));
        var benders = Shader.GlobalArray(BendersId);
        int count = benders == null ? 0 : Math.Min(Math.Min((int)Shader.GetGlobalFloat(BenderCountId), benders.Length), 16);
        for (int i = 0; i < count; i++) v.Benders[i] = benders[i];
        v.Eye = new Vector4(lodEye, count);   // the eye this frame draws from (known before the draws are gathered)
        v.GroundRect = V(GroundRectId, new Vector4(0, 0, 1, 1));
        v.Shade = new Vector4(F(RootShadeId, 0.75f), F(TipShadeId, 1.3f), F(ShadeCurveId, 0.6f), F(VariationId, 0.12f));
        v.TipTint = C(TipTintId, new Vector4(1, 0.96f, 0.78f, 1)) with { W = F(BladeVariationId, 0.08f) };
        v.Patch = new Vector4(patch.X, patch.Y, patch.Z, F(LeanShadeId, 1));
        v.PatchTint = C(PatchTintId, new Vector4(0.93f, 0.76f, 0.38f, 1));
        v.PatchCool = C(PatchCoolTintId, new Vector4(0.72f, 0.92f, 0.9f, 1));
        p = new GrassPixelUniforms
        {
            Look = new Vector4(F(WrapId, 0.6f), look.X, look.Y, F(SaturationId, 1.2f)),
            Look2 = new Vector4(F(TranslucencyId, 0.7f), 0, 0, 0),
        };
    }

    void BindGrass(GpuPass pass, in Draw d)
    {
        BindInstances(pass, d);
        pass.VertexUniforms(2, grassVertex[d.Grass - 1]);
        pass.FragmentUniforms(1, grassPixel[d.Grass - 1]);
    }

    void BeginGrass() { grassTufts = 0; grassCount = 0; grassLastMaterial = null; }

    void DisposeGrass() => grassPipeline?.Dispose();
}
