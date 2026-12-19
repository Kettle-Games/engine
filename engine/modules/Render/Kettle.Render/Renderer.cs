using System.Numerics;
using System.Runtime.InteropServices;
using Kettle.Platform;

namespace Kettle.Render;

/// <summary>
/// Draws live scenes. One renderer for every platform and tier: a render graph of a lit forward pass into an HDR
/// target and a tonemap pass into the output (sRGB). Pipelines and meshes are made when it starts (no shader
/// stutter); drawing a frame allocates nothing.
/// </summary>
/// <summary>Something drawn on top of the finished picture (the UI): uploads before the passes, draws in the overlay
/// pass into the output.</summary>
public interface IOverlay
{
    void Upload(GpuFrame frame);
    void Draw(GpuPass pass, int width, int height);
}

/// <summary>A component that draws meshes made in code (a terrain): the renderer asks it each frame, and it calls
/// <see cref="Renderer.DrawMesh"/> for each mesh.</summary>
public interface IDrawsMeshes
{
    void Draw(Renderer renderer, in Matrix4x4 world);
}

public sealed class Renderer : IDisposable
{
    /// <summary>Drawn over the picture each frame (null: nothing).</summary>
    public IOverlay Overlay;

    public const int MaxPointLights = 256;

    public readonly GpuDevice Device;
    /// <summary>Where the renderer's shaders came from (overlays make their pipelines from it too).</summary>
    public readonly Func<string, ShaderStage, byte[]> Shaders;
    readonly GpuPipeline lit, tonemap;
    readonly GpuSampler linear;
    readonly GpuBuffer lightBuffer;
    readonly RenderGraph graph;
    readonly RenderGraph.Handle hdr, depth, output;
    readonly RenderGraph.Pass forward;
    readonly List<Mesh> meshes = new();
    readonly Dictionary<string, int> meshByName = new();
    readonly Dictionary<MeshData, int> meshByData = new();
    public GpuTexture Output { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public float Exposure = 1;

    // per-frame working sets, grown when needed, reused every frame
    Draw[] draws = new Draw[256];
    int drawCount;
    readonly PointLightData[] pointLights = new PointLightData[MaxPointLights];
    int pointCount;
    FrameData frameData;
    readonly List<Camera> cameras = new();

    public int Draws => drawCount;
    public int PointLights => pointCount;
    public string Graph => graph.Describe();

    sealed class Mesh
    {
        public string Name;
        public GpuBuffer Vertices, Indices;
        public int IndexCount;
        public int Version;
    }

    struct Draw
    {
        public int Mesh;
        public ObjectUniforms Object;
        public MaterialUniforms Material;
    }

    [StructLayout(LayoutKind.Sequential)] struct ObjectUniforms { public Matrix4x4 Model, ViewProjection, Normal; }
    [StructLayout(LayoutKind.Sequential)] struct MaterialUniforms { public Vector4 BaseColor, Emissive, Params; }
    [StructLayout(LayoutKind.Sequential)] struct PointLightData { public Vector4 PositionRange, Color; }
    [StructLayout(LayoutKind.Sequential)] struct FrameData { public Vector4 CameraPosition, SunDirection, SunColor, Sky, Ground; public uint LightCount, Pad0, Pad1, Pad2; }
    [StructLayout(LayoutKind.Sequential)] struct TonemapData { public Vector4 Settings; }

    /// <param name="shaders">Compiled shader bytecode by name and stage: cooked files in a build, the pipeline's
    /// compiler (through the content cache) in the editor.</param>
    public Renderer(GpuDevice device, Func<string, ShaderStage, byte[]> shaders, int width, int height)
    {
        Device = device; Shaders = shaders;
        Width = width; Height = height;
        using (var vs = device.CreateShader(shaders("lit", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain", uniformBuffers: 1))
        using (var ps = device.CreateShader(shaders("lit", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", uniformBuffers: 2, storageBuffers: 1))
            lit = device.CreatePipeline(new PipelineDesc
            {
                Name = "lit", Vertex = vs, Fragment = ps,
                Attributes = new[] { new VertexAttribute(0, VertexFormat.Float3, 0), new VertexAttribute(1, VertexFormat.Float3, 12) },
                Stride = Vertex.Stride, Color = GpuFormat.Rgba16F, HasDepth = true, DepthTest = DepthTest.Less, DepthWrite = true, Cull = CullMode.Back,
            });
        using (var vs = device.CreateShader(shaders("tonemap", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain"))
        using (var ps = device.CreateShader(shaders("tonemap", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 1, uniformBuffers: 1))
            tonemap = device.CreatePipeline(new PipelineDesc { Name = "tonemap", Vertex = vs, Fragment = ps, Color = GpuFormat.Rgba8Srgb });
        linear = device.CreateSampler();
        lightBuffer = device.CreateBuffer(BufferUsage.Storage, MaxPointLights * Marshal.SizeOf<PointLightData>(), "lights");

        foreach (var d in MeshData.Builtins())
        {
            meshByName[d.Name] = meshes.Count;
            meshes.Add(Upload(d, new Mesh()));
        }

        Output = device.CreateTarget(width, height, GpuFormat.Rgba8Srgb, sampled: true, name: "output");
        graph = new RenderGraph(device);
        hdr = graph.Texture("hdr", GpuFormat.Rgba16F);
        depth = graph.Texture("depth", GpuFormat.Depth32F);
        output = graph.Import("output", Output);
        forward = graph.AddPass("forward").Writes(hdr).WritesDepth(depth).Execute(DrawForward);
        graph.AddPass("tonemap").Reads(hdr).Writes(output).Execute(DrawTonemap);
        graph.AddPass("overlay").Writes(output, load: true).Execute(DrawOverlay);
        graph.Compile(output, width, height);
    }

    /// <summary>A new output size (a window resize): textures remade, pipelines kept.</summary>
    public void Resize(int width, int height)
    {
        if (width == Width && height == Height) return;
        Device.WaitIdle();
        Width = width; Height = height;
        Output.Dispose();
        Output = Device.CreateTarget(width, height, GpuFormat.Rgba8Srgb, sampled: true, name: "output");
        graph.Reimport(output, Output);
        graph.Compile(output, width, height);
    }

    /// <summary>Draws the scene from its main camera and presents (to the window, if any). With a
    /// <paramref name="readback"/>, the picture is also copied out for reading a frame or two later (live capture).</summary>
    public void Render(LiveScene scene, GpuReadback readback = null)
    {
        Prepare(scene);
        var frame = Device.BeginFrame();
        frame.Upload<PointLightData>(lightBuffer, pointLights.AsSpan(0, Math.Max(1, pointCount)));
        Overlay?.Upload(frame);
        graph.Execute(frame);
        Device.EndFrame(Output, readback);
    }

    /// <summary>Draws the scene and reads the picture into <paramref name="into"/> (RGBA8, rows top to bottom,
    /// Width×Height×4 bytes): offline rendering, no allocation.</summary>
    public void RenderAndRead(LiveScene scene, Span<byte> into)
    {
        Prepare(scene);
        var frame = Device.BeginFrame();
        frame.Upload<PointLightData>(lightBuffer, pointLights.AsSpan(0, Math.Max(1, pointCount)));
        Overlay?.Upload(frame);
        graph.Execute(frame);
        Device.EndFrameAndRead(Output, into);
    }

    /// <summary>Draws the scene and reads the picture back (RGBA8, rows top to bottom).</summary>
    public byte[] RenderAndRead(LiveScene scene)
    {
        Prepare(scene);
        var frame = Device.BeginFrame();
        frame.Upload<PointLightData>(lightBuffer, pointLights.AsSpan(0, Math.Max(1, pointCount)));
        Overlay?.Upload(frame);
        graph.Execute(frame);
        return Device.EndFrameAndRead(Output);
    }

    Mesh Upload(MeshData d, Mesh m)
    {
        m.Vertices?.Dispose(); m.Indices?.Dispose();
        m.Name = d.Name; m.IndexCount = d.Indices.Count; m.Version = d.Version;
        m.Vertices = Device.CreateBuffer(BufferUsage.Vertex, Math.Max(1, d.Vertices.Count) * Vertex.Stride, d.Name);
        m.Vertices.UploadNow<Vertex>(CollectionsMarshal.AsSpan(d.Vertices));
        m.Indices = Device.CreateBuffer(BufferUsage.Index, Math.Max(1, d.Indices.Count) * 4, d.Name);
        m.Indices.UploadNow<uint>(CollectionsMarshal.AsSpan(d.Indices));
        return m;
    }

    /// <summary>Draws a mesh made in code this frame (call from <see cref="IDrawsMeshes.Draw"/>). It is uploaded the
    /// first time and again when its <see cref="MeshData.Version"/> changes; otherwise this allocates nothing.</summary>
    public void DrawMesh(MeshData mesh, in Matrix4x4 world, Color color, float metallic = 0, float roughness = 0.8f)
    {
        if (mesh == null || mesh.Indices.Count == 0) return;
        if (!meshByData.TryGetValue(mesh, out int index))
        {
            index = meshes.Count;
            meshes.Add(Upload(mesh, new Mesh()));
            meshByData[mesh] = index;
        }
        else if (meshes[index].Version != mesh.Version) Upload(mesh, meshes[index]);
        AddDraw(index, world, color, Color.black, metallic, roughness);
    }

    /// <summary>Lets go of a mesh made in code (its object is gone).</summary>
    public void Forget(MeshData mesh)
    {
        if (mesh == null || !meshByData.Remove(mesh, out int index)) return;
        var m = meshes[index];
        m.Vertices?.Dispose(); m.Indices?.Dispose();
        m.Vertices = m.Indices = null; m.IndexCount = 0;
    }

    // ---- gathering the scene (no allocation) ----

    Matrix4x4 viewProjection;

    void Prepare(LiveScene scene)
    {
        drawCount = 0; pointCount = 0;
        frameData = default;
        cameras.Clear();
        for (int i = 0; i < scene.roots.Count; i++) Gather(scene.roots[i], Matrix4x4.Identity);

        Camera cam = null;
        for (int i = 0; i < cameras.Count; i++) if (cam == null || cameras[i].depth >= cam.depth) cam = cameras[i];
        Matrix4x4 camWorld = cam != null ? cam.transform.localToWorldMatrix : Matrix4x4.CreateTranslation(0, 1, -10);
        var camPos = camWorld.Translation;
        var rot = Quaternion.CreateFromRotationMatrix(Normalized(camWorld));
        float fov = (cam?.fov ?? 60) * MathF.PI / 180;
        if (shotCamera) { camPos = shotEye; rot = shotRotation; fov = shotFov * MathF.PI / 180; }
        Matrix4x4.Invert(Matrix4x4.CreateFromQuaternion(rot) * Matrix4x4.CreateTranslation(camPos), out var view);
        var proj = Matrix4x4.CreatePerspectiveFieldOfViewLeftHanded(fov, (float)Width / Height, cam?.near ?? 0.1f, cam?.far ?? 1000);
        viewProjection = customView ? viewOverride * projectionOverride : view * proj;
        if (customView) camPos = eyeOverride;
        var bg = cam?.background ?? new Color(0.56f, 0.72f, 0.91f);
        var bgLinear = Linear(bg);
        forward.SetClear(new Vector4(bgLinear, 1));

        frameData.CameraPosition = new Vector4(camPos, 1);
        frameData.Sky = new Vector4(bgLinear * 0.35f, 0);
        frameData.Ground = new Vector4(new Vector3(0.20f, 0.18f, 0.15f) * 0.35f, 0);
        frameData.LightCount = (uint)pointCount;
        for (int i = 0; i < drawCount; i++) draws[i].Object.ViewProjection = viewProjection;
    }

    static Matrix4x4 Normalized(Matrix4x4 m)
    {
        var x = Vector3.Normalize(new Vector3(m.M11, m.M12, m.M13));
        var y = Vector3.Normalize(new Vector3(m.M21, m.M22, m.M23));
        var z = Vector3.Normalize(new Vector3(m.M31, m.M32, m.M33));
        return new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
    }

    void Gather(Entity e, Matrix4x4 parent)
    {
        var world = e.transform.localMatrix * parent;
        var cs = e.components;
        for (int i = 0; i < cs.Count; i++)
        {
            var b = cs[i];
            if (b.isDestroyed || !b.enabled) continue;
            switch (b)
            {
                case Shape s: AddDraw(s, world); break;
                case Light l: AddLight(l, world); break;
                case Camera c: cameras.Add(c); break;
                case IDrawsMeshes m: m.Draw(this, world); break;
            }
        }
        for (int i = 0; i < e.children.Count; i++) Gather(e.children[i], world);
    }

    void AddDraw(Shape s, in Matrix4x4 world)
    {
        if (!ReferenceEquals(s.resolved, s.mesh))
        {
            s.meshIndex = s.mesh != null && meshByName.TryGetValue(s.mesh, out int mi) ? mi : -1;
            s.resolved = s.mesh;
        }
        if (s.meshIndex < 0) return;
        AddDraw(s.meshIndex, world, s.color, s.emissive, s.metallic, s.roughness);
    }

    void AddDraw(int mesh, in Matrix4x4 world, Color color, Color emissive, float metallic, float roughness)
    {
        if (drawCount == draws.Length) Array.Resize(ref draws, draws.Length * 2);
        ref var d = ref draws[drawCount++];
        d.Mesh = mesh;
        d.Object.Model = world;
        Matrix4x4.Invert(world, out var inv);
        d.Object.Normal = Matrix4x4.Transpose(inv);
        d.Material.BaseColor = new Vector4(Linear(color), color.a);
        d.Material.Emissive = new Vector4(Linear(emissive), 0);
        d.Material.Params = new Vector4(metallic, roughness, 0, 0);
    }

    void AddLight(Light l, in Matrix4x4 world)
    {
        var color = Linear(l.color) * l.intensity;
        if (l.kind == LightKind.Directional)
        {
            if (frameData.SunDirection.W > 0) return;   // one sun
            var forwardDir = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, world));
            frameData.SunDirection = new Vector4(-forwardDir, 1);
            frameData.SunColor = new Vector4(color, 0);
            return;
        }
        if (pointCount == MaxPointLights) return;
        pointLights[pointCount++] = new PointLightData { PositionRange = new Vector4(world.Translation, l.range), Color = new Vector4(color, 0) };
    }

    static Vector3 Linear(Color c) => new(ToLinear(c.r), ToLinear(c.g), ToLinear(c.b));
    static float ToLinear(float s) => s <= 0.04045f ? s / 12.92f : MathF.Pow((s + 0.055f) / 1.055f, 2.4f);

    // ---- the passes ----

    void DrawForward(GpuPass pass)
    {
        pass.Bind(lit);
        pass.BindFragmentStorage(0, lightBuffer);
        pass.FragmentUniforms(0, frameData);
        int bound = -1;
        for (int i = 0; i < drawCount; i++)
        {
            ref var d = ref draws[i];
            var m = meshes[d.Mesh];
            if (d.Mesh != bound) { pass.BindVertices(m.Vertices); pass.BindIndices(m.Indices); bound = d.Mesh; }
            pass.VertexUniforms(0, d.Object);
            pass.FragmentUniforms(1, d.Material);
            pass.DrawIndexed(m.IndexCount);
        }
    }

    void DrawTonemap(GpuPass pass)
    {
        pass.Bind(tonemap);
        pass.BindFragmentTexture(0, graph.Get(hdr), linear);
        pass.FragmentUniforms(0, new TonemapData { Settings = new Vector4(Exposure, 0, 0, 0) });
        pass.Draw(3);
    }

    void DrawOverlay(GpuPass pass) => Overlay?.Draw(pass, Width, Height);

    // ---- a view other than the scene's camera (editor shells) ----

    bool customView;
    Matrix4x4 viewOverride, projectionOverride;
    Vector3 eyeOverride;

    /// <summary>Draws from this view instead of the scene's camera until <see cref="UseSceneCamera"/>.</summary>
    public void SetView(in Matrix4x4 view, in Matrix4x4 projection, Vector3 eye)
    {
        customView = true; viewOverride = view; projectionOverride = projection; eyeOverride = eye;
    }

    bool shotCamera;
    Vector3 shotEye;
    Quaternion shotRotation;
    float shotFov;

    /// <summary>Draws from this camera (a cinematic camera's position, rotation and vertical field of view in
    /// degrees), with the scene camera's clear colour and clip planes, until <see cref="UseSceneCamera"/>.</summary>
    public void SetCamera(Vector3 eye, Quaternion rotation, float fovDegrees)
    {
        shotCamera = true; shotEye = eye; shotRotation = rotation; shotFov = fovDegrees;
    }

    public void UseSceneCamera() { customView = false; shotCamera = false; }

    public void Dispose()
    {
        Device.WaitIdle();
        graph.Dispose();
        Output.Dispose();
        foreach (var m in meshes) { m.Vertices?.Dispose(); m.Indices?.Dispose(); }
        lightBuffer.Dispose();
        linear.Dispose();
        lit.Dispose();
        tonemap.Dispose();
    }
}

/// <summary>Shaders a build cooked into <c>content/shaders</c> (name.vs.spv, name.ps.spv, …).</summary>
public static class CookedShaders
{
    public static Func<string, ShaderStage, byte[]> From(string folder, ShaderBytecode bytecode)
    {
        string ext = bytecode switch { ShaderBytecode.Spirv => "spv", ShaderBytecode.Dxil => "dxil", _ => "msl" };
        return (name, stage) =>
        {
            string path = Path.Combine(folder, $"{name}.{(stage == ShaderStage.Vertex ? "vs" : "ps")}.{ext}");
            if (!File.Exists(path)) throw new FileNotFoundException($"shader {name} wasn't cooked for {bytecode} ({path})");
            return File.ReadAllBytes(path);
        };
    }
}
