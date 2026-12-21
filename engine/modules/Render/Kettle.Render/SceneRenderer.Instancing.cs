using System.Numerics;
using System.Runtime.InteropServices;
using Kettle.Platform;

namespace Kettle.Render;

/// <summary>
/// GPU instancing for many copies of one mesh (<see cref="Graphics.RenderMeshInstanced{T}(in RenderParams, Mesh, int, T[], int, int)"/>:
/// grass, flowers, props). Each frame the copies go into one list (three matrix columns and a tint each, gathered
/// into an array made once and grown when needed) that is streamed to the GPU with the frame's other uploads. The
/// copies are drawn in groups of <see cref="InstanceGroup"/>: each group is one draw with bounds round its copies, so
/// shadow cascades skip the groups outside them. Opaque surfaces only: see-through copies are drawn one by one to sort.
/// </summary>
public sealed partial class SceneRenderer
{
    /// <summary>Copies per instanced draw: big enough that draw calls stop mattering, small enough to cull.</summary>
    public const int InstanceGroup = 256;

    [StructLayout(LayoutKind.Sequential)] struct InstanceData { public Vector4 C0, C1, C2, Tint; }

    readonly GpuPipeline[] litInstanced = new GpuPipeline[2];   // opaque, two-sided
    GpuPipeline shadowInstanced;
    GpuBuffer instanceBuffer;
    InstanceData[] instances = new InstanceData[1024];
    int instanceCount;

    /// <summary>Whether several opaque copies of a mesh (<see cref="Graphics.RenderMeshInstanced{T}(in RenderParams, Mesh, int, T[], int, int)"/>)
    /// draw by GPU instancing (on) or one draw each (off: the same picture, many more draws).</summary>
    public bool Instancing { get; set; } = true;

    /// <summary>Copies drawn by instancing last frame, and the draws they took.</summary>
    public int Instances => instanceCount;
    public int InstancedDraws { get; private set; }

    void CreateInstancing(VertexAttribute[] attributes)
    {
        using (var vs = Device.CreateShader(Shaders("lit-instanced", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain", uniformBuffers: 2, storageBuffers: 1))
        using (var ps = Device.CreateShader(Shaders("lit-instanced", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 6, uniformBuffers: 2, storageBuffers: 3))
            for (int i = 0; i < 2; i++)
            {
                bool twoSided = i == 1;
                litInstanced[i] = Pipeline(new PipelineDesc
                {
                    Name = "lit-instanced" + (twoSided ? "-2s" : ""), Vertex = vs, Fragment = ps,
                    Attributes = attributes, Stride = Vertex.Stride, Color = GpuFormat.Rgba16F,
                    HasDepth = true, DepthTest = DepthTest.Less, DepthWrite = true,
                    Cull = twoSided ? CullMode.None : CullMode.Back, Blend = Platform.BlendMode.Opaque,
                });
            }
        using (var vs = Device.CreateShader(Shaders("shadow-instanced", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain", uniformBuffers: 2, storageBuffers: 1))
        using (var ps = Device.CreateShader(Shaders("shadow-instanced", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain"))
            shadowInstanced = Pipeline(new PipelineDesc
            {
                Name = "shadow-instanced", Vertex = vs, Fragment = ps, DepthOnly = true,
                Attributes = new[] { new VertexAttribute(0, VertexFormat.Float3, 0) },
                Stride = Vertex.Stride, HasDepth = true, DepthTest = DepthTest.LessEqual, DepthWrite = true,
                Cull = CullMode.None, DepthBias = 1, SlopeBias = 1.5f,
            });
        instanceBuffer = Device.CreateBuffer(BufferUsage.Storage, instances.Length * 64, "instances");
    }

    /// <summary>Draws copies of one sub-mesh of a mesh made in code, one per matrix, with the same material values;
    /// <paramref name="tints"/> (linear, one per copy, or empty) multiply the base colour. Allocates nothing once the
    /// mesh is uploaded and the instance list has grown to fit.</summary>
    public void DrawMeshInstanced(MeshData mesh, int subMesh, ReadOnlySpan<Matrix4x4> worlds, ReadOnlySpan<Vector4> tints,
        Color color, Color emissive, float metallic, float roughness, bool castShadows = true, bool twoSided = false)
    {
        if (mesh == null || mesh.Indices.Count == 0 || worlds.Length == 0) return;
        DrawMeshInstancedAt(MeshIndex(mesh), subMesh, worlds, tints, color, emissive, metallic, roughness, castShadows, twoSided);
    }

    /// <summary>A built-in or model mesh's index by its name (cube, cone, …); -1 if there's none.</summary>
    internal int MeshNamed(string name) => name != null && meshByName.TryGetValue(name, out int i) ? i : -1;

    /// <summary>Copies of a mesh already on the GPU (<see cref="MeshNamed"/>), its first sub-mesh (<see cref="Props"/>).</summary>
    internal void DrawInstancedAt(int index, ReadOnlySpan<Matrix4x4> worlds, Color color, Color emissive, float metallic, float roughness, bool castShadows)
        => DrawMeshInstancedAt(index, 0, worlds, default, color, emissive, metallic, roughness, castShadows, false);

    /// <summary><see cref="DrawMeshInstanced"/> for a mesh already on the GPU (a model's).</summary>
    void DrawMeshInstancedAt(int index, int subMesh, ReadOnlySpan<Matrix4x4> worlds, ReadOnlySpan<Vector4> tints,
        Color color, Color emissive, float metallic, float roughness, bool castShadows, bool twoSided)
    {
        var subs = meshes[index].SubMeshes;
        if ((uint)subMesh >= (uint)subs.Length || subs[subMesh].IndexCount == 0) return;
        var bind = meshes[index].Sphere;
        var centre = new Vector3(bind.X, bind.Y, bind.Z);
        for (int start = 0; start < worlds.Length; start += InstanceGroup)
        {
            int n = Math.Min(InstanceGroup, worlds.Length - start);
            int first = ReserveInstances(n);
            // the group's bounds: round the copies' own spheres
            var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
            float radius = 0;
            for (int k = 0; k < n; k++)
            {
                ref readonly var m = ref worlds[start + k];
                instances[first + k] = new InstanceData
                {
                    C0 = new Vector4(m.M11, m.M21, m.M31, m.M41), C1 = new Vector4(m.M12, m.M22, m.M32, m.M42),
                    C2 = new Vector4(m.M13, m.M23, m.M33, m.M43),
                    Tint = start + k < tints.Length ? tints[start + k] : Vector4.One,
                };
                var c = Vector3.Transform(centre, m);
                min = Vector3.Min(min, c); max = Vector3.Max(max, c);
                radius = MathF.Max(radius, bind.W * Scale(m));
            }
            var mid = (min + max) * 0.5f;
            ref var d = ref AddDraw(index, subs[subMesh].FirstIndex, subs[subMesh].IndexCount, Matrix4x4.Identity, defaultMaterial, castShadows);
            SetInputs(ref d, color, emissive, metallic, roughness);
            d.Sphere = new Vector4(mid, Vector3.Distance(mid, max) + radius);
            d.Pipeline = twoSided ? 1 : 0;
            d.InstanceFirst = first;
            d.InstanceCount = n;
            InstancedDraws++;
        }
    }

    static float Scale(in Matrix4x4 m) => MathF.Sqrt(MathF.Max(new Vector3(m.M11, m.M12, m.M13).LengthSquared(),
        MathF.Max(new Vector3(m.M21, m.M22, m.M23).LengthSquared(), new Vector3(m.M31, m.M32, m.M33).LengthSquared())));

    int ReserveInstances(int count)
    {
        if (instanceCount + count > instances.Length) Array.Resize(ref instances, Math.Max(instances.Length * 2, instanceCount + count));
        int first = instanceCount;
        instanceCount += count;
        return first;
    }

    void UploadInstances(GpuFrame frame)
    {
        if (instanceCount == 0) return;
        if (instanceBuffer.Size < instanceCount * 64)
        {
            instanceBuffer.Dispose();   // released once the frames using it are done
            instanceBuffer = Device.CreateBuffer(BufferUsage.Storage, instances.Length * 64, "instances");
        }
        frame.Upload<InstanceData>(instanceBuffer, instances.AsSpan(0, instanceCount));
    }

    void BindInstances(GpuPass pass, in Draw d)
    {
        pass.BindVertexStorage(0, instanceBuffer);
        pass.VertexUniforms(1, new SkinUniforms { First = (uint)d.InstanceFirst });
    }

    void DisposeInstancing()
    {
        foreach (var p in litInstanced) Release(p);
        Release(shadowInstanced);
        instanceBuffer?.Dispose();
    }
}
