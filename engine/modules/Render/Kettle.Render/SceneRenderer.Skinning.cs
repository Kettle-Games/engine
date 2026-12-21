using System.Numerics;
using System.Runtime.InteropServices;
using Kettle.Platform;

namespace Kettle.Render;

/// <summary>
/// GPU skinning. A skinned mesh keeps its ordinary vertex buffer plus a storage buffer of bone indices and weights
/// (one entry per vertex). Each frame every skinned draw's bones go into one palette (inverse bind × the bone's
/// world, gathered into an array made once and grown when needed) that is streamed to the GPU with the frame's
/// other uploads; the skinned pipelines (lit and shadow) bend each vertex by its four bones in the vertex shader.
/// </summary>
public sealed partial class SceneRenderer
{
    readonly GpuPipeline[] litSkinned = new GpuPipeline[6];   // as lit
    GpuPipeline shadowSkinned;
    GpuBuffer paletteBuffer;
    Matrix4x4[] palette = new Matrix4x4[256];
    int paletteCount;

    /// <summary>Bones gathered for skinned draws last frame.</summary>
    public int SkinnedBones => paletteCount;
    /// <summary>Skinned draws last frame.</summary>
    public int SkinnedDraws { get; private set; }

    [StructLayout(LayoutKind.Sequential)] struct SkinUniforms { public uint First, Pad0, Pad1, Pad2; }

    void CreateSkinning(VertexAttribute[] attributes)
    {
        using (var vs = Device.CreateShader(Shaders("lit-skinned", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain", uniformBuffers: 2, storageBuffers: 2))
        using (var ps = Device.CreateShader(Shaders("lit", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 6, uniformBuffers: 2, storageBuffers: 3))
            for (int i = 0; i < 6; i++)
            {
                bool blend = i >= 2, twoSided = (i & 1) != 0;
                litSkinned[i] = Pipeline(new PipelineDesc
                {
                    Name = "lit-skinned" + (i >= 4 ? "-add" : blend ? "-blend" : "") + (twoSided ? "-2s" : ""), Vertex = vs, Fragment = ps,
                    Attributes = attributes, Stride = Vertex.Stride, Color = GpuFormat.Rgba16F,
                    HasDepth = true, DepthTest = blend ? DepthTest.LessEqual : DepthTest.Less, DepthWrite = !blend,
                    Cull = twoSided ? CullMode.None : CullMode.Back,
                    Blend = i >= 4 ? Platform.BlendMode.Additive : blend ? Platform.BlendMode.Alpha : Platform.BlendMode.Opaque,
                });
            }
        using (var vs = Device.CreateShader(Shaders("shadow-skinned", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain", uniformBuffers: 2, storageBuffers: 2))
        using (var ps = Device.CreateShader(Shaders("shadow-skinned", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain"))
            shadowSkinned = Pipeline(new PipelineDesc
            {
                Name = "shadow-skinned", Vertex = vs, Fragment = ps, DepthOnly = true,
                Attributes = new[] { new VertexAttribute(0, VertexFormat.Float3, 0) },
                Stride = Vertex.Stride, HasDepth = true, DepthTest = DepthTest.LessEqual, DepthWrite = true,
                Cull = CullMode.None, DepthBias = 1, SlopeBias = 1.5f,
            });
        paletteBuffer = Device.CreateBuffer(BufferUsage.Storage, palette.Length * 64, "bones");
    }

    /// <summary>Makes or refreshes a mesh's bone weights on the GPU (a new buffer when there is none or it is too
    /// small; otherwise a changed mesh streams them with its vertices).</summary>
    void UploadSkin(MeshData d, Mesh m)
    {
        if (!d.IsSkinned) { m.Skin?.Dispose(); m.Skin = null; return; }
        int need = d.Skin.Count * SkinVertex.Stride;
        if (m.Skin != null && m.Skin.Size >= need) return;
        int size = m.Skin != null ? need * 3 / 2 : need;   // grown: room to grow again
        m.Skin?.Dispose();
        m.Skin = Device.CreateBuffer(BufferUsage.Storage, size, d.Name + " skin");
    }

    /// <summary>Room for <paramref name="count"/> bones in this frame's palette; returns where they start.</summary>
    int ReserveBones(int count)
    {
        if (paletteCount + count > palette.Length) Array.Resize(ref palette, Math.Max(palette.Length * 2, paletteCount + count));
        int first = paletteCount;
        paletteCount += count;
        return first;
    }

    void UploadBones(GpuFrame frame)
    {
        if (paletteCount == 0) return;
        if (paletteBuffer.Size < paletteCount * 64)
        {
            paletteBuffer.Dispose();   // released once the frames using it are done
            paletteBuffer = Device.CreateBuffer(BufferUsage.Storage, palette.Length * 64, "bones");
        }
        frame.Upload<Matrix4x4>(paletteBuffer, palette.AsSpan(0, paletteCount));
    }

    /// <summary>Bounds round a skinned mesh posed by bones [first, first + count): every vertex is a weighted mix of
    /// its bind-pose position carried by each of its bones, so it lies inside the box round the mesh's bind-pose
    /// sphere carried by every bone.</summary>
    Vector4 SkinnedSphere(Vector4 bind, int first, int count)
    {
        var c = new Vector3(bind.X, bind.Y, bind.Z);
        var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
        for (int j = first; j < first + count; j++)
        {
            ref var m = ref palette[j];
            float s = MathF.Sqrt(MathF.Max(new Vector3(m.M11, m.M12, m.M13).LengthSquared(),
                MathF.Max(new Vector3(m.M21, m.M22, m.M23).LengthSquared(), new Vector3(m.M31, m.M32, m.M33).LengthSquared())));
            var p = Vector3.Transform(c, m);
            var r = new Vector3(bind.W * s);
            min = Vector3.Min(min, p - r); max = Vector3.Max(max, p + r);
        }
        if (count == 0) return bind;
        return new Vector4((min + max) * 0.5f, (max - min).Length() * 0.5f);
    }

    /// <summary>A sphere carried by a matrix (its radius by the matrix's largest scale).</summary>
    static Vector4 Sphere(Vector4 s, in Matrix4x4 m)
    {
        float scale = MathF.Sqrt(MathF.Max(new Vector3(m.M11, m.M12, m.M13).LengthSquared(),
            MathF.Max(new Vector3(m.M21, m.M22, m.M23).LengthSquared(), new Vector3(m.M31, m.M32, m.M33).LengthSquared())));
        return new Vector4(Vector3.Transform(new Vector3(s.X, s.Y, s.Z), m), s.W * scale);
    }

    void AddSkinned(SkinnedMeshRenderer r, in Matrix4x4 world)
    {
        if (r.sharedMesh != null) { AddSkinnedMesh(r, world); return; }
        if (!ReferenceEquals(r.resolvedModel, r.model) || !ReferenceEquals(r.resolvedBy, this) || r.resolvedMesh != r.mesh || r.resolvedAt != modelsForgotten)
        {
            r.resolvedBy = this; r.resolvedAt = modelsForgotten;
            r.loaded = r.model == null ? null : Load(r.model);
            r.resolvedModel = r.model; r.resolvedMesh = r.mesh;
            r.part = -1; r.resolvedBonesChanged = -1;
            if (r.loaded is LoadedModel found)
                for (int p = 0; p < found.PartMesh.Length && r.part < 0; p++)
                    if (found.PartSkin[p] >= 0 && (string.IsNullOrEmpty(r.mesh) || found.PartName[p] == r.mesh)) r.part = p;
            if (r.loaded != null && r.part < 0) Log.Warn($"{r.entity.name}: {r.model} has no skinned mesh{(string.IsNullOrEmpty(r.mesh) ? "" : $" named {r.mesh}")}");
        }
        if (r.loaded is not LoadedModel lm || r.part < 0) return;
        var skin = lm.Skins[lm.PartSkin[r.part]];
        int count = skin.InverseBind.Length;
        // the bones: set in code (in the skin's order), else found by name once (again when a root or bone changes)
        var given = r.BoneList;
        bool stale = r.resolvedBonesChanged != r.bonesChanged || !ReferenceEquals(r.resolvedRoot, r.rootBone);
        for (int j = 0; j < r.modelBones.Length && !stale; j++) stale = r.modelBones[j] is { isDestroyed: true };
        if (stale)
        {
            r.resolvedBonesChanged = r.bonesChanged; r.resolvedRoot = r.rootBone;
            if (r.modelBones.Length != count) r.modelBones = new Transform[count];
            var root = r.rootBone ?? r.transform.root;
            for (int j = 0; j < count; j++)
                r.modelBones[j] = j < given.Length && given[j] != null ? given[j] : SkinnedMeshRenderer.FindBone(root, skin.JointNames[j]);
        }
        int first = ReserveBones(count);
        for (int j = 0; j < count; j++)
        {
            var bone = r.modelBones[j];
            // a bone that isn't in the scene stays where the model has it, carried by this object
            palette[first + j] = bone != null && !bone.isDestroyed ? skin.InverseBind[j] * bone.localToWorldMatrix : lm.RestPalette[lm.PartSkin[r.part]][j] * world;
        }
        int mesh = lm.Meshes[lm.PartMesh[r.part]];
        var sphere = SkinnedSphere(meshes[mesh].Sphere, first, count);
        var color = r.color;
        if (r.HasInputs && !IsGlow(r.MaterialAt(0))) { Color emissive = default; float metallic = 0, roughness = 0; r.Inputs(0, ref color, ref emissive, ref metallic, ref roughness); }
        var tint = new Vector4(Linear(color), color.a);
        var subs = meshes[mesh].SubMeshes;
        var glow = GlowOf(r);
        int from = drawCount;
        for (int s = 0; s < subs.Length; s++)
        {
            var mat = subs[s].Material >= 0 && subs[s].Material < lm.Materials.Length ? lm.Materials[subs[s].Material] : defaultMaterial;
            ref var d = ref AddDraw(mesh, subs[s].FirstIndex, subs[s].IndexCount, Matrix4x4.Identity, mat, r.castShadows);
            d.Material.BaseColor *= tint;
            Skinned(ref d, first, sphere);
        }
        if (glow != null) for (int i = from, end = drawCount; i < end; i++) GlowCopy(i, glow);
    }

    /// <summary>A mesh made in code with bone weights and bind poses, bent by the renderer's bones.</summary>
    void AddSkinnedMesh(SkinnedMeshRenderer r, in Matrix4x4 world)
    {
        var data = r.sharedMesh.Data;
        if (data.Indices.Count == 0) return;
        if (!meshByData.TryGetValue(data, out int index))
        {
            using var _ = meshZone.Begin();
            index = meshes.Count;
            meshes.Add(Upload(data, new Mesh()));
            meshByData[data] = index;
        }
        else if (meshes[index].Version != data.Version) { using var _ = meshZone.Begin(); Upload(data, meshes[index]); }
        var bones = r.BoneList;
        int count = data.BindPoses.Count;
        bool skinned = data.IsSkinned && count > 0;
        int first = 0;
        Vector4 sphere = default;
        if (skinned)
        {
            first = ReserveBones(count);
            var poses = CollectionsMarshal.AsSpan(data.BindPoses);
            for (int j = 0; j < count; j++)
                palette[first + j] = poses[j] * (j < bones.Length && bones[j] != null && !bones[j].isDestroyed ? bones[j].localToWorldMatrix : world);
            sphere = SkinnedSphere(meshes[index].Sphere, first, count);
        }
        var subs = meshes[index].SubMeshes;
        var glow = GlowOf(r);
        int from = drawCount;
        for (int s = 0; s < subs.Length; s++)
        {
            if (subs[s].IndexCount == 0) continue;
            Color color = Color.white, emissive = Color.black;
            float metallic = 0, roughness = 0.5f;
            Inputs(r, s, ref color, ref emissive, ref metallic, ref roughness);
            var flat = r.HasInputs && r.MaterialAt(s) is { } m && IsFlatLit(m) ? m : null;
            // the sub-mesh's colour (its vertex colours' average): Flat Lit takes them only with _VertexColor on
            var tint = flat != null && !(flat.values.TryGetValue(VertexColorId, out var vc) && vc.X > 0.5f) ? Color.white : r.sharedMesh.SubMeshColor(s);
            color = new Color(color.r * tint.r * r.color.r, color.g * tint.g * r.color.g, color.b * tint.b * r.color.b, color.a * tint.a * r.color.a);
            ref var d = ref AddDraw(index, subs[s].FirstIndex, subs[s].IndexCount, skinned ? Matrix4x4.Identity : world, defaultMaterial, r.castShadows);
            SetInputs(ref d, color, emissive, metallic, roughness);
            if (flat != null) FlatLitInputs(ref d, flat);
            if (skinned) Skinned(ref d, first, sphere);
        }
        if (glow != null) for (int i = from, end = drawCount; i < end; i++) GlowCopy(i, glow);
    }

    static void Inputs(Renderer r, int s, ref Color color, ref Color emissive, ref float metallic, ref float roughness)
    {
        if (r.HasInputs && !IsGlow(r.MaterialAt(s))) r.Inputs(s, ref color, ref emissive, ref metallic, ref roughness);
    }

    void Skinned(ref Draw d, int firstBone, Vector4 sphere)
    {
        if (meshes[d.Mesh].Skin == null) return;   // weights didn't upload: drawn in its bind pose
        d.Skin = firstBone + 1;
        d.Sphere = sphere;
        SkinnedDraws++;
    }

    void BindSkin(GpuPass pass, in Draw d)
    {
        pass.BindVertexStorage(0, meshes[d.Mesh].Skin);
        pass.BindVertexStorage(1, paletteBuffer);
        pass.VertexUniforms(1, new SkinUniforms { First = (uint)(d.Skin - 1) });
    }

    void DisposeSkinning()
    {
        foreach (var p in litSkinned) Release(p);
        Release(shadowSkinned);
        paletteBuffer?.Dispose();
    }
}
