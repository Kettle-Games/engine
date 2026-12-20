using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Kettle.Platform;

namespace Kettle.Render;

/// <summary>
/// Bards' foliage: a material on "Bards/Foliage" (the trees, plants, logs and rocks ScatterField draws with
/// <see cref="Graphics.RenderMeshInstanced{T}(in RenderParams, Mesh, int, T[], int, int)"/>, or a MeshRenderer) draws
/// with foliage.hlsl, Kettle's take on Bards' foliage shader, instead of the lit one; its shadows with
/// foliage-shadow.hlsl, which places and cuts them out the same way. Leaves (<c>_Leaves</c> or the <c>_LEAVES</c>
/// keyword): cards cut out of <c>_BaseMap</c>'s alpha, turned toward the view, fluttering, each tree coloured by
/// <c>_LeafColor0..3</c>, lit through from behind; bark: <c>_BaseColor</c> marked by the texture. Both sway with
/// <c>_BardsWind</c>; leaves are pushed by the GrassBenders' wakes (<c>_GrassBenders</c>, <c>_GrassBenderMotion</c>,
/// <c>_BardsBenderWake</c>, <c>_BardsFoliagePush</c>). The cards and shades come from the mesh's vertex colours and UV
/// channels 1 and 2 (<see cref="MeshData.Extras"/>). Not yet: alpha to coverage (no MSAA: an alpha test, smoothed by TAA).
/// </summary>
public sealed partial class SceneRenderer
{
    internal const string FoliageShader = "Bards/Foliage", FlatLitShader = "Bards/Flat Lit";

    [StructLayout(LayoutKind.Sequential)]
    struct FoliageVertexUniforms
    {
        public Vector4 Sway, Wind, Push, Wake, Motion, ViewRight, ViewUp;
        public Vector4 Leaf0, Leaf1, Leaf2, Leaf3, Leaf;
        public Vector4x16 Benders, BenderMotion;
    }

    [StructLayout(LayoutKind.Sequential)] struct FoliagePixelUniforms { public Vector4 Bark, Mark, Look, DrawFade, ShadowTint, Block, MortarColor, BlockTint, BlockShape, BlockFace, BlockShade; }

    readonly GpuPipeline[] foliagePipelines = new GpuPipeline[2];   // culled, two-sided
    GpuPipeline foliageShadow;
    GpuBuffer noExtras;
    FoliageVertexUniforms[] foliageVertex = new FoliageVertexUniforms[8];
    FoliagePixelUniforms[] foliagePixel = new FoliagePixelUniforms[8];
    Material[] foliageMaterials = new Material[8];
    Vector4[] foliageTints = new Vector4[8];   // a Flat Lit draw's colour (material, then property block)
    int foliageCount;
    Vector3 foliageRight = Vector3.UnitX, foliageUp = Vector3.UnitY;

    /// <summary>Copies drawn last frame on "Bards/Foliage" (instances and single draws).</summary>
    public int FoliageCopies { get; private set; }

    static readonly int MarkColorId = Shader.PropertyToID("_MarkColor"), MarkAmountId = Shader.PropertyToID("_MarkAmount"),
        LeavesId = Shader.PropertyToID("_Leaves"), LeafColorCountId = Shader.PropertyToID("_LeafColorCount"),
        TreeVarietyId = Shader.PropertyToID("_TreeVariety"), CutoffId = Shader.PropertyToID("_Cutoff"),
        BillboardId = Shader.PropertyToID("_Billboard"), WindSwayId = Shader.PropertyToID("_WindSway"),
        WindHeightId = Shader.PropertyToID("_WindHeight"), CullId = Shader.PropertyToID("_Cull"),
        FoliagePushId = Shader.PropertyToID("_BardsFoliagePush"), BenderMotionId = Shader.PropertyToID("_GrassBenderMotion"),
        BenderWakeId = Shader.PropertyToID("_BardsBenderWake"), BaseMapId = Shader.PropertyToID("_BaseMap"),
        FoliageBaseColorId = Shader.PropertyToID("_BaseColor"), FacetedId = Shader.PropertyToID("_Faceted"),
        VertexColorId = Shader.PropertyToID("_VertexColor"), BrightnessId = Shader.PropertyToID("_Brightness"),
        EmissionColorId = Shader.PropertyToID("_EmissionColor"), ShadowTintId = Shader.PropertyToID("_BardsShadowTint"),
        SunParamsId = Shader.PropertyToID("_BardsSunParams"), MasonryId = Shader.PropertyToID("_Masonry"),
        BlockSizeId = Shader.PropertyToID("_BlockSize"), MortarWidthId = Shader.PropertyToID("_MortarWidth"),
        MortarColorId = Shader.PropertyToID("_MortarColor"), BlockVariationId = Shader.PropertyToID("_BlockVariation"),
        BlockTintId = Shader.PropertyToID("_BlockTint"), BlockTintAmountId = Shader.PropertyToID("_BlockTintAmount"),
        BlockBevelId = Shader.PropertyToID("_BlockBevel"), BlockDepthId = Shader.PropertyToID("_BlockDepth"),
        JointDepthId = Shader.PropertyToID("_JointDepth"), BlockTiltId = Shader.PropertyToID("_BlockTilt"),
        BlockChipId = Shader.PropertyToID("_BlockChip"), BlockGrainId = Shader.PropertyToID("_BlockGrain"),
        BlockNormalId = Shader.PropertyToID("_BlockNormal"), BlockParallaxId = Shader.PropertyToID("_BlockParallax"),
        JointShadowId = Shader.PropertyToID("_JointShadow"), BlockEdgeShadeId = Shader.PropertyToID("_BlockEdgeShade");
    static readonly int[] LeafColorIds = [Shader.PropertyToID("_LeafColor0"), Shader.PropertyToID("_LeafColor1"), Shader.PropertyToID("_LeafColor2"), Shader.PropertyToID("_LeafColor3")];

    void CreateFoliage(VertexAttribute[] attributes)
    {
        using (var vs = Device.CreateShader(Shaders("foliage", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain", uniformBuffers: 3, storageBuffers: 2))
        using (var ps = Device.CreateShader(Shaders("foliage", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 6, uniformBuffers: 2, storageBuffers: 3))
            for (int i = 0; i < 2; i++)
                foliagePipelines[i] = Device.CreatePipeline(new PipelineDesc
                {
                    Name = i == 0 ? "foliage" : "foliage-2s", Vertex = vs, Fragment = ps, Attributes = attributes, Stride = Vertex.Stride,
                    Color = GpuFormat.Rgba16F, HasDepth = true, DepthTest = DepthTest.Less, DepthWrite = true,
                    Cull = i == 0 ? CullMode.Back : CullMode.None, Blend = Platform.BlendMode.Opaque,
                });
        using (var vs = Device.CreateShader(Shaders("foliage-shadow", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain", uniformBuffers: 3, storageBuffers: 2))
        using (var ps = Device.CreateShader(Shaders("foliage-shadow", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 1, uniformBuffers: 1))
            foliageShadow = Device.CreatePipeline(new PipelineDesc
            {
                Name = "foliage-shadow", Vertex = vs, Fragment = ps, DepthOnly = true,
                Attributes = new[] { new VertexAttribute(0, VertexFormat.Float3, 0), new VertexAttribute(2, VertexFormat.Float2, 24) },
                Stride = Vertex.Stride, HasDepth = true, DepthTest = DepthTest.LessEqual, DepthWrite = true,
                Cull = CullMode.None, DepthBias = 1, SlopeBias = 1.5f,
            });
        noExtras = Device.CreateBuffer(BufferUsage.Storage, VertexExtra.Stride, "no extras");
        noExtras.UploadNow<VertexExtra>([new VertexExtra { Color = Vector4.One }]);
    }

    /// <summary>Drawn by foliage.hlsl: Bards' foliage, and Bards' flat look ("Bards/Flat Lit": matte, faceted, the
    /// baked vertex shades, wind sway, Bards' fog), which shares its wind, extras and fog.</summary>
    static bool IsFoliage(Material m) => m?.shader is { } s && (s.name == FoliageShader || s.name == FlatLitShader);
    static bool IsFlatLit(Material m) => m.shader?.name == FlatLitShader;
    internal bool IsFoliageMaterial(Material m) => IsFoliage(m);

    /// <summary>Makes or refreshes a mesh's vertex colours and UV channels 1, 2 on the GPU (as its bone weights are).</summary>
    void UploadExtras(MeshData d, Mesh m)
    {
        if (!d.HasExtras) { m.Extras?.Dispose(); m.Extras = null; return; }
        int need = d.Extras.Count * VertexExtra.Stride;
        if (m.Extras != null && m.Extras.Size >= need) return;
        int size = m.Extras != null ? need * 3 / 2 : need;
        m.Extras?.Dispose();
        m.Extras = Device.CreateBuffer(BufferUsage.Storage, size, d.Name + " extras");
        m.Extras.UploadNow<VertexExtra>(CollectionsMarshal.AsSpan(d.Extras));
    }

    /// <summary>Draws copies of a sub-mesh on a foliage material: instanced (one copy is a group of one), with the
    /// foliage's uniforms. <paramref name="drawFade"/> is ScatterField's <c>_DrawFade</c> (fog to full from x to y m).</summary>
    /// <param name="tint">A Flat Lit draw's colour: the material's, then its property block's (sRGB).</param>
    /// <param name="shade">The sub-mesh's colour (the converter's average of its vertex colours), for a Flat Lit draw
    /// that wants vertex shades from a mesh without them per vertex.</param>
    internal void DrawFoliage(MeshData mesh, int subMesh, Material material, ReadOnlySpan<Matrix4x4> worlds, bool castShadows, Vector4 drawFade, Color tint = default, Color shade = default)
    {
        if (mesh == null || mesh.Indices.Count == 0 || worlds.Length == 0) return;
        DrawFoliageAt(MeshIndex(mesh), mesh.HasExtras, subMesh, material, worlds, castShadows, drawFade, tint, shade);
    }

    /// <summary><see cref="DrawFoliage"/> for a mesh already on the GPU (a model's).</summary>
    void DrawFoliageAt(int index, bool hasExtras, int subMesh, Material material, ReadOnlySpan<Matrix4x4> worlds, bool castShadows, Vector4 drawFade, Color tint, Color shade)
    {
        if (worlds.Length == 0) return;
        var key = new Vector4(tint.r, tint.g, tint.b, tint.a);
        if (key.W > 0 && shade.a > 0 && !hasExtras && IsFlatLit(material) && material.values.TryGetValue(VertexColorId, out var vc) && vc.X > 0.5f)
            key = new Vector4(key.X * shade.r, key.Y * shade.g, key.Z * shade.b, key.W);
        int entry = FoliageEntry(material, drawFade, key);
        bool twoSided = material.values.TryGetValue(CullId, out var cull) ? cull.X < 0.5f : false;
        var textures = Textured(material.GetTexture(BaseMapId) as Texture2D);
        float reach = MathF.Max(foliageVertex[entry].Sway.X, 0) * MathF.Max(MathF.Abs(Shader.GetGlobalVector(BardsWindId).X), MathF.Abs(Shader.GetGlobalVector(BardsWindId).Y));
        int first = drawCount;
        DrawMeshInstancedAt(index, subMesh, worlds, default, Color.white, Color.black, 0, 1, castShadows, twoSided);
        for (int i = first; i < drawCount; i++)
        {
            ref var d = ref draws[i];
            d.Foliage = entry + 1;
            d.Textures = textures;
            d.Sphere.W += 0.5f + reach;   // cards turn, leaves flutter and lean past the mesh's own bounds
        }
        FoliageCopies += worlds.Length;
    }

    int FoliageEntry(Material m, Vector4 drawFade, Vector4 tint)
    {
        for (int i = 0; i < foliageCount; i++)
            if (ReferenceEquals(foliageMaterials[i], m) && foliagePixel[i].DrawFade == drawFade && foliageTints[i] == tint) return i;
        if (foliageCount == foliageVertex.Length)
        {
            Array.Resize(ref foliageVertex, foliageCount * 2); Array.Resize(ref foliagePixel, foliageCount * 2);
            Array.Resize(ref foliageMaterials, foliageCount * 2); Array.Resize(ref foliageTints, foliageCount * 2);
        }
        int e = foliageCount++;
        foliageMaterials[e] = m;
        foliageTints[e] = tint;
        FoliageUniforms(m, drawFade, out foliageVertex[e], out foliagePixel[e]);
        if (IsFlatLit(m)) FlatLitUniforms(m, tint, ref foliageVertex[e], ref foliagePixel[e]);
        return e;
    }

    /// <summary>Bards' flat look in the foliage shader's terms (mode 2): its colour × brightness, its emission, faceted
    /// or smooth, the vertex shades or not, its wrap (plus Atmosphere's), the sunless side's tint; rigid unless it
    /// sways, never pushed or turned.</summary>
    void FlatLitUniforms(Material m, Vector4 tint, ref FoliageVertexUniforms v, ref FoliagePixelUniforms p)
    {
        float F(int id, float fallback) => m.values.TryGetValue(id, out var x) ? x.X : fallback;
        var baseColour = tint.W > 0 ? tint : m.values.TryGetValue(FoliageBaseColorId, out var b) ? b : Vector4.One;
        float brightness = F(BrightnessId, 1);
        p.Bark = new Vector4(Linear(new Color(baseColour.X, baseColour.Y, baseColour.Z)) * brightness, 1);
        var emission = m.values.TryGetValue(EmissionColorId, out var em) ? em : Vector4.Zero;
        p.Mark = new Vector4(Linear(new Color(emission.X, emission.Y, emission.Z)), F(FacetedId, 1));
        p.Look = new Vector4(0, F(VertexColorId, 0), F(WrapId, 0.15f) + Shader.GetGlobalVector(SunParamsId).X, 2);
        var shade = Shader.GetGlobalVector(ShadowTintId);
        p.ShadowTint = new Vector4(Linear(new Color(shade.X, shade.Y, shade.Z)), shade.W);
        if (F(MasonryId, 0) > 0.5f || m.IsKeywordEnabled("_MASONRY_ON"))
        {
            // Bards' masonry: the defaults are its shader's own
            var size = m.values.TryGetValue(BlockSizeId, out var bs) ? bs : new Vector4(0.9f, 0.45f, 0, 0);
            var mortar = m.values.TryGetValue(MortarColorId, out var mc) ? mc : new Vector4(0.5f, 0.48f, 0.45f, 1);
            var lean = m.values.TryGetValue(BlockTintId, out var bt) ? bt : Vector4.One;
            p.Block = new Vector4(size.X, size.Y, F(MortarWidthId, 0.04f), F(BlockVariationId, 0.1f));
            p.MortarColor = new Vector4(Linear(new Color(mortar.X, mortar.Y, mortar.Z)), 1);
            p.BlockTint = new Vector4(Linear(new Color(lean.X, lean.Y, lean.Z)), F(BlockTintAmountId, 0.5f));
            p.BlockShape = new Vector4(F(BlockBevelId, 0.06f), F(BlockDepthId, 0.03f), F(JointDepthId, 0.03f), F(BlockTiltId, 0.06f));
            p.BlockFace = new Vector4(F(BlockChipId, 0.05f), F(BlockGrainId, 0.005f), F(BlockNormalId, 1), F(BlockParallaxId, 1));
            p.BlockShade = new Vector4(F(JointShadowId, 0.65f), F(BlockEdgeShadeId, 0.1f), 0, 0);
        }
        v.Sway = new Vector4(F(WindSwayId, 0), F(WindHeightId, 5), 0, 0);
        v.Push = Vector4.Zero;
        v.Motion.Z = 0;
    }

    /// <summary>Bards' flat look on the lit shader (a skinned mesh, which the foliage shader can't move): × brightness,
    /// its emission, faceted or smooth, its wrap (plus Atmosphere's), the sunless side's tint.</summary>
    void FlatLitInputs(ref Draw d, Material m)
    {
        float F(int id, float fallback) => m.values.TryGetValue(id, out var x) ? x.X : fallback;
        float brightness = F(BrightnessId, 1);
        d.Material.BaseColor = new Vector4(d.Material.BaseColor.X * brightness, d.Material.BaseColor.Y * brightness, d.Material.BaseColor.Z * brightness, d.Material.BaseColor.W);
        var emission = m.values.TryGetValue(EmissionColorId, out var em) ? em : Vector4.Zero;
        var shade = Shader.GetGlobalVector(ShadowTintId);
        var tint = Vector3.Lerp(Vector3.One, Linear(new Color(shade.X, shade.Y, shade.Z)), Math.Clamp(shade.W, 0, 1));
        d.Material.Emissive = new Vector4(Linear(new Color(emission.X, emission.Y, emission.Z)), tint.Z);
        d.Material.Params = new Vector4(tint.X, tint.Y, 0, 0);
        d.Material.Params2 = new Vector4(0, 0, F(FacetedId, 1) > 0.5f ? 2 : 1, F(WrapId, 0.15f) + Shader.GetGlobalVector(SunParamsId).X);
    }

    void FoliageUniforms(Material m, Vector4 drawFade, out FoliageVertexUniforms v, out FoliagePixelUniforms p)
    {
        float F(int id, float fallback) => m.values.TryGetValue(id, out var x) ? x.X : fallback;
        Vector4 C(int id, Vector4 fallback) { var c = m.values.TryGetValue(id, out var x) ? x : fallback; return new Vector4(Linear(new Color(c.X, c.Y, c.Z, c.W)), c.W); }
        // the defaults are Bards' shader's own
        bool leaves = F(LeavesId, 0) > 0.5f || m.IsKeywordEnabled("_LEAVES");
        var leaf = new Vector4(0.31f, 0.56f, 0.18f, 1);
        v = default;
        v.Sway = new Vector4(F(WindSwayId, 0), F(WindHeightId, 5), F(FlutterId, 0.04f), F(BillboardId, 0.6f));
        v.Wind = Shader.GetGlobalVector(BardsWindId);
        v.Push = Shader.GetGlobalVector(FoliagePushId);
        v.Wake = Shader.GetGlobalVector(BenderWakeId);
        var benders = Shader.GlobalArray(BendersId);
        var motion = Shader.GlobalArray(BenderMotionId);
        int count = benders == null ? 0 : Math.Min(Math.Min((int)Shader.GetGlobalFloat(BenderCountId), benders.Length), 16);
        for (int i = 0; i < count; i++)
        {
            v.Benders[i] = benders[i];
            v.BenderMotion[i] = motion != null && i < motion.Length ? motion[i] : default;
        }
        v.Motion = new Vector4((float)Time.time, count, leaves ? 1 : 0, 0);
        v.ViewRight = new Vector4(foliageRight, 0);
        v.ViewUp = new Vector4(foliageUp, 0);
        v.Leaf0 = C(LeafColorIds[0], leaf); v.Leaf1 = C(LeafColorIds[1], leaf); v.Leaf2 = C(LeafColorIds[2], leaf); v.Leaf3 = C(LeafColorIds[3], leaf);
        v.Leaf = new Vector4(F(LeafColorCountId, 1), F(TreeVarietyId, 0.12f), 0, 0);
        p = new FoliagePixelUniforms
        {
            Bark = C(FoliageBaseColorId, new Vector4(0.37f, 0.27f, 0.21f, 1)),
            Mark = C(MarkColorId, new Vector4(0.24f, 0.18f, 0.14f, 1)) with { W = F(MarkAmountId, 0.5f) },
            Look = new Vector4(F(CutoffId, 0.5f), F(TranslucencyId, 0.6f), F(WrapId, 0.45f), leaves ? 1 : 0),
            DrawFade = drawFade,
        };
    }

    /// <summary>The camera's right and up this frame (cards turn to them); the view is known once the draws are in.</summary>
    void FoliageView(in Matrix4x4 view)
    {
        foliageRight = Vector3.Normalize(new Vector3(view.M11, view.M21, view.M31));
        foliageUp = Vector3.Normalize(new Vector3(view.M12, view.M22, view.M32));
        for (int i = 0; i < foliageCount; i++)
        {
            foliageVertex[i].ViewRight = new Vector4(foliageRight, 0);
            foliageVertex[i].ViewUp = new Vector4(foliageUp, 0);
        }
    }

    void BindFoliage(GpuPass pass, in Draw d)
    {
        var m = meshes[d.Mesh];
        pass.BindVertexStorage(0, instanceBuffer);
        pass.BindVertexStorage(1, m.Extras ?? noExtras);
        pass.VertexUniforms(1, new SkinUniforms { First = (uint)d.InstanceFirst, Pad0 = m.Extras != null ? 1u : 0u });
        pass.VertexUniforms(2, foliageVertex[d.Foliage - 1]);
    }

    /// <summary>A foliage draw into a cascade: its cards turned to the sun (the light view's right and up).</summary>
    void DrawFoliageShadow(GpuPass pass, in Draw d, in Matrix4x4 lightView)
    {
        BindFoliage(pass, d);
        var v = foliageVertex[d.Foliage - 1];
        v.ViewRight = new Vector4(Vector3.Normalize(new Vector3(lightView.M11, lightView.M21, lightView.M31)), 0);
        v.ViewUp = new Vector4(Vector3.Normalize(new Vector3(lightView.M12, lightView.M22, lightView.M32)), 0);
        pass.VertexUniforms(2, v);
        pass.BindFragmentTexture(0, d.Textures.BaseColor, surfaceSampler);
        pass.FragmentUniforms(0, foliagePixel[d.Foliage - 1]);
        pass.DrawIndexedInstanced(d.IndexCount, d.InstanceCount, d.FirstIndex);
    }

    void BeginFoliage() { foliageCount = 0; FoliageCopies = 0; Array.Clear(foliageMaterials); }

    void DisposeFoliage()
    {
        foreach (var p in foliagePipelines) p?.Dispose();
        foliageShadow?.Dispose();
        noExtras?.Dispose();
    }
}
