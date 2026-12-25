using System.Numerics;
using System.Runtime.InteropServices;
using Kettle.Platform;

namespace Kettle.Render;

/// <summary>
/// Draws live scenes. One renderer for every platform and tier: a render graph of sun shadows, a lit forward pass
/// into an HDR target, the post-processing the scene's volumes ask for, and a composite into the output (sRGB). Pipelines and meshes are made when it starts (no shader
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
    void Draw(SceneRenderer renderer, in Matrix4x4 world);
}

public sealed partial class SceneRenderer : IDisposable
{
    /// <summary>Drawn over the picture each frame (null: nothing).</summary>
    public IOverlay Overlay;

    public const int MaxPointLights = 256;

    public readonly GpuDevice Device;
    /// <summary>Where the renderer's shaders came from (overlays make their pipelines from it too).</summary>
    public readonly Func<string, ShaderStage, byte[]> Shaders;
    readonly GpuPipeline[] lit = new GpuPipeline[6];   // [opaque, blend, additive][double-sided]
    readonly GpuPipeline shadowCaster;
    readonly GpuSampler linear, shadowSampler;
    readonly GpuBuffer lightBuffer;
    RenderGraph graph;
    RenderGraph.Handle hdr, depth, output, shadowMap;
    RenderGraph.Pass forward;
    readonly List<Mesh> meshes = new();
    readonly Dictionary<string, int> meshByName = new();
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<MeshData, MeshSlot> meshByData = new();
    public GpuTexture Output { get; private set; }
    float clearAlpha = 1;   // this frame's background alpha (below 1: the picture keeps the scene's alpha)
    public int Width { get; private set; }
    public int Height { get; private set; }
    public float Exposure = 1;

    /// <summary>Sun shadow cascades, 0 to 4 (0: no shadows). Quality tiers set these; a change takes effect on the next frame.</summary>
    public int ShadowCascades = 4;
    /// <summary>Each cascade's tile, in texels.</summary>
    public int ShadowResolution = 1024;
    /// <summary>How far from the camera shadows reach, in metres.</summary>
    public float ShadowDistance = 60;
    /// <summary>Filter radius in texels (0: one hardware 2×2 tap; 1: 3×3 taps).</summary>
    public int ShadowFilter = 1;
    /// <summary>How dark shadows are, 0 to 1 (a light's own strength multiplies it).</summary>
    public float ShadowStrength = 1;
    int appliedCascades = -1, appliedResolution = -1;

    // per-frame working sets, grown when needed, reused every frame
    Draw[] draws = new Draw[256];
    int drawCount;
    readonly PointLightData[] pointLights = new PointLightData[MaxPointLights];
    readonly Vector4[] lightBounds = new Vector4[MaxPointLights];   // the sphere each light can reach
    int pointCount;
    FrameData frameData;
    readonly List<Camera> cameras = new();
    readonly List<Camera> drawnCameras = new();   // what this frame draws to the screen, for the pipeline callbacks

    public int Draws => drawCount;
    /// <summary>Draws left out last frame for being wholly outside the camera's view (its sides and far plane):
    /// instanced groups past the far plane or behind the camera, renderers off to the side.</summary>
    public int CulledDraws { get; private set; }
    /// <summary>Whether draws outside the camera's view are left out (on; off draws everything, for comparison).</summary>
    public bool FrustumCulling { get; set; } = true;
    public int PointLights => pointCount;
    public string Graph => graph.Describe();

    /// <summary>Times every pass on the GPU each frame (each pass submitted and waited for on its own: slower, for
    /// profiling; the times go to the profiler as "gpu ms" plots). On with KETTLE_GPU_TIMINGS=1.</summary>
    public bool GpuTimings { get; set; } = Environment.GetEnvironmentVariable("KETTLE_GPU_TIMINGS") == "1";

    /// <summary>The last measured frame's GPU time per pass, in milliseconds (culled passes left out); uploads first.</summary>
    public void GpuPassTimes(List<(string pass, double ms)> into)
    {
        into.Clear();
        into.Add(("uploads", graph.UploadGpuMs));
        var passes = graph.Passes;
        for (int i = 0; i < passes.Count; i++) if (!passes[i].Culled) into.Add((passes[i].Name, passes[i].GpuMs));
    }

    sealed class Mesh
    {
        public string Name;
        public GpuBuffer Vertices, Indices;
        public GpuBuffer Skin;   // a skinned mesh's bone weights (storage, one SkinVertex a vertex)
        public GpuBuffer Extras; // its vertex colours and UV channels 1, 2 when it has them (storage, one VertexExtra a vertex)
        public int IndexCount;
        public int Version;
        public Vector4 Sphere;   // bounds in the mesh's own space
        public SubMesh[] SubMeshes;
    }

    struct Draw
    {
        public int Mesh;
        public int FirstIndex, IndexCount;
        public ObjectUniforms Object;
        public MaterialUniforms Material;
        public GpuMaterial Textures;
        public int Pipeline;     // index into lit
        public Vector4 Sphere;   // world bounds: centre, radius
        public bool CastsShadows;
        public int Skin;         // skinned: its first bone in this frame's palette + 1 (0: rigid)
        public int Order;        // its renderer's sorting order (see-through draws sort by it first)
        public int InstanceFirst, InstanceCount;   // instanced: its copies in this frame's instance list (count 0: one)
        public bool OutOfView;   // wholly outside the main camera's view (and past its far plane): not drawn
        public int Grass;        // grass (Kettle/Grass): its uniforms in this frame's grass list + 1 (0: not grass)
        public int Foliage;      // foliage (Kettle/Foliage): its uniforms in this frame's foliage list + 1 (0: not foliage)
        public int Detail;       // a game's surface detail: its index in the project's details + 1 (0: none)
        public int DetailSlot;   // its values in this frame's detail list
        public int Water;        // Bards' water: its values in this frame's water list + 1 (0: not water; drawn in its own pass)
    }

    [StructLayout(LayoutKind.Sequential)] struct ObjectUniforms { public Matrix4x4 Model, ViewProjection, Normal; }
    [StructLayout(LayoutKind.Sequential)] struct MaterialUniforms { public Vector4 BaseColor, Emissive, Params, Params2; }   // Params2: x occlusion strength, y LOD fade
    [StructLayout(LayoutKind.Sequential)] struct PointLightData { public Vector4 PositionRange, Color, Spot; }   // Color.w, Spot.w: cone offset and scale
    [StructLayout(LayoutKind.Sequential)] struct FrameData
    {
        public Vector4 CameraPosition, SunDirection, SunColor, Sky, Ground;
        public uint LightCount, AllLights, Pad1, Pad2;   // AllLights: shade every light (no clusters)
        public Matrix4x4 Shadow0, Shadow1, Shadow2, Shadow3;
        public Vector4 CascadeEnds, CascadeTexel, ShadowParams, CameraForward;
        public Vector4 ClusterGrid, ClusterDepth, Screen;
        public Vector4 FogColor, FogParams;
        public Vector4 AtmosphereSun, AtmosphereSunColor, AtmosphereHalo, HeightFog, AtmosphereSky, AtmosphereZenith, FogLimit;
        public Vector4 Equator;   // Trilight's side ambient, w 1 when set
    }

    /// <param name="shaders">Compiled shader bytecode by name and stage: cooked files in a build, the pipeline's
    /// compiler (through the content cache) in the editor.</param>
    public SceneRenderer(GpuDevice device, Func<string, ShaderStage, byte[]> shaders, int width, int height)
    {
        Device = device; Shaders = shaders;
        Width = width; Height = height;
        using (var vs = device.CreateShader(shaders("lit", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain", uniformBuffers: 1))
        using (var ps = device.CreateShader(shaders("lit", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 6, uniformBuffers: 2, storageBuffers: 3))
        {
            var attributes = new[]
            {
                new VertexAttribute(0, VertexFormat.Float3, 0), new VertexAttribute(1, VertexFormat.Float3, 12),
                new VertexAttribute(2, VertexFormat.Float2, 24), new VertexAttribute(3, VertexFormat.Float4, 32),
            };
            for (int i = 0; i < 6; i++)
            {
                bool blend = i >= 2, twoSided = (i & 1) != 0;
                lit[i] = Pipeline(new PipelineDesc
                {
                    Name = (i >= 4 ? "lit-add" : blend ? "lit-blend" : "lit") + (twoSided ? "-2s" : ""), Vertex = vs, Fragment = ps,
                    Attributes = attributes, Stride = Vertex.Stride, Color = GpuFormat.Rgba16F,
                    HasDepth = true, DepthTest = blend ? DepthTest.LessEqual : DepthTest.Less, DepthWrite = !blend,
                    Cull = twoSided ? CullMode.None : CullMode.Back,
                    Blend = i >= 4 ? Platform.BlendMode.Additive : blend ? Platform.BlendMode.Alpha : Platform.BlendMode.Opaque,
                });
            }
            CreateSkinning(attributes);
            CreateInstancing(attributes);
            CreateGrass(attributes);
            CreateFoliage(attributes);
            surfaceAttributes = attributes;
            CreateWater(attributes);
        }
        CreatePostPipelines();
        CreateTaaPipelines();
        CreateUpscalePipelines();
        CreateHdrPipelines();
        CreateBackdropPipeline();
        CreateSky();
        CreateGroundFog();
        CreateParticles();
        using (var vs = device.CreateShader(shaders("shadow", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain", uniformBuffers: 1))
        using (var ps = device.CreateShader(shaders("shadow", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain"))
            shadowCaster = Pipeline(new PipelineDesc
            {
                Name = "shadow", Vertex = vs, Fragment = ps, DepthOnly = true,
                Attributes = new[] { new VertexAttribute(0, VertexFormat.Float3, 0) },
                Stride = Vertex.Stride, HasDepth = true, DepthTest = DepthTest.LessEqual, DepthWrite = true,
                Cull = CullMode.None,   // planes and open meshes cast from both sides
                DepthBias = 1, SlopeBias = 1.5f,
            });
        linear = device.CreateSampler();
        shadowSampler = device.CreateShadowSampler();
        CreateDefaultMaterial();
        CreateClusters();
        lightBuffer = device.CreateBuffer(BufferUsage.Storage, MaxPointLights * Marshal.SizeOf<PointLightData>(), "lights");

        foreach (var d in MeshData.Builtins())
        {
            meshByName[d.Name] = meshes.Count;
            meshes.Add(Upload(d, new Mesh()));
        }

        Output = device.CreateTarget(width, height, GpuFormat.Rgba8Srgb, sampled: true, name: "output");
        ShadowCascades = Math.Clamp(ShadowCascades, 0, 4);
        ShadowResolution = Math.Clamp(ShadowResolution, 64, 4096);
        appliedCascades = ShadowCascades; appliedResolution = ShadowResolution;
        ChooseOutput();
        BuildGraph(0, false, false);
        made = true;
    }

    int ShadowAtlasSize => ShadowCascades <= 0 ? 16 : ShadowCascades == 1 ? ShadowResolution : ShadowResolution * 2;

    /// <summary>Makes the shadow atlas the size the settings ask for (only when they changed).</summary>
    void ApplyShadowSize()
    {
        ShadowCascades = Math.Clamp(ShadowCascades, 0, 4);
        ShadowResolution = Math.Clamp(ShadowResolution, 64, 4096);
        if (builtBloom < 0) return;   // no whole graph (one couldn't be made): this frame makes it, at these settings
        if (appliedCascades == ShadowCascades && appliedResolution == ShadowResolution && graph.Compiled) return;
        if (appliedCascades >= 0) Device.WaitIdle();
        appliedCascades = ShadowCascades; appliedResolution = ShadowResolution;
        graph.Resize(shadowMap, ShadowAtlasSize, ShadowAtlasSize);
        CompileGraph();
    }

    /// <summary>A new output size (a window resize): textures remade, pipelines kept.</summary>
    public void Resize(int width, int height)
    {
        if (width == Width && height == Height || width <= 0 || height <= 0) return;   // no size: a minimised window
        Device.WaitIdle();
        var made = Device.CreateTarget(width, height, GpuFormat.Rgba8Srgb, sampled: true, name: "output");
        Width = width; Height = height;
        Output.Dispose();
        Output = made;
        BuildGraph(builtBloom, builtDof, builtTaa);   // every texture at the new size, the history forgotten
    }

    /// <summary>Draws the scene from its main camera and presents (to the window, if any). With a
    /// <paramref name="readback"/>, the picture is also copied out for reading a frame or two later (live capture).</summary>
    public void Render(LiveScene scene, GpuReadback readback = null)
    {
        framesOpen++;
        try
        {
            DrawFrame(scene);
            using (presentZone.Begin()) Device.EndFrame(Presented, CaptureIn(readback));
            Drawn();
        }
        catch { FrameFailed(); throw; }
        finally { framesOpen--; }
    }

    /// <summary>Draws the scene and reads the picture into <paramref name="into"/> (RGBA8, rows top to bottom,
    /// Width×Height×4 bytes; in HDR the encoded 16-bit picture, ×8): offline rendering, no allocation.</summary>
    public void RenderAndRead(LiveScene scene, Span<byte> into)
    {
        framesOpen++;
        try
        {
            DrawFrame(scene);
            using (presentZone.Begin())
                try { Device.EndFrameAndRead(Presented, into); }
                catch (InvalidOperationException e) { throw Lost(e); }
            Drawn();
        }
        catch { FrameFailed(); throw; }
        finally { framesOpen--; }
    }

    /// <summary>A lost device, with the frame's passes named (the breadcrumbs D3D12's DRED prints count draws and
    /// clears; this says which pass each belongs to).</summary>
    InvalidOperationException Lost(InvalidOperationException e)
        => new($"{e.Message}\n      the frame's passes:\n{graph.Describe()}", e);

    /// <summary>True while a picture is drawn to be read (<see cref="RenderAndRead"/>): what spreads work over frames
    /// (a terrain settling a stroke's end) finishes it first, so the picture is the settled one.</summary>
    public bool Still { get; private set; }

    /// <summary>Draws the scene and reads the picture back (RGBA8, rows top to bottom).</summary>
    public byte[] RenderAndRead(LiveScene scene)
    {
        framesOpen++;
        Still = true;
        try
        {
            DrawFrame(scene);
            byte[] picture;
            try { picture = Device.EndFrameAndRead(Presented); }
            catch (InvalidOperationException e) { throw Lost(e); }
            Drawn();
            return picture;
        }
        catch { FrameFailed(); throw; }
        finally { framesOpen--; Still = false; }
    }

    /// <summary>After an exception part-way through a frame (a drawer's, the overlay's): the frame let go and what was
    /// gathered for it forgotten, so the next one starts as if this had never been. Uploads not sent yet stay queued:
    /// their meshes and textures are marked as sent.</summary>
    void FrameFailed()
    {
        Device.AbandonFrame();
        drawsOnly = false; gatherMask = -1; gatherOrder = 0; forcedCamera = null;
        Array.Clear(volumes, 0, volumeCount);
        volumeCount = 0;
        drawCount = 0; glassLineCount = 0;
        gathered.Clear(); facing.Clear();
        historyValid = false;
        drawing = false;
        FreeRetired();
    }

    // GPU things let go of while a frame is being put together may be in its draws already (a texture changed between
    // two draws, a mesh forgotten by a callback): they are freed once the frame has been submitted
    bool drawing;
    readonly List<IDisposable> retired = new();

    void Retire(IDisposable d)
    {
        if (d == null) return;
        if (drawing) retired.Add(d); else d.Dispose();
    }

    void FreeRetired()
    {
        for (int i = 0; i < retired.Count; i++) retired[i].Dispose();
        retired.Clear();
        freeMeshes.AddRange(freedThisFrame);
        freedThisFrame.Clear();
    }

    GpuFrame DrawFrame(LiveScene scene)
    {
        drawing = true;
        SweepDestroyedTextures();
        WatchFiles(scene?.runtime);
        if (!forTexture)
        {
            lastScene = scene; drawThread = Environment.CurrentManagedThreadId;
            Camera.drawNow = drawNowHook ??= DrawNow;   // Camera.Render draws through the renderer drawing the screen
            DrawTextures(scene);
        }
        Prepare(scene);
        var frame = Device.BeginFrame();
        UploadLights(frame);
        UploadBones(frame);
        UploadInstances(frame);
        UploadMeshes(frame);
        UploadTextureRows(frame);
        UploadGroundRows(frame);
        UploadParticles(frame);
        Overlay?.Upload(frame);
        if (!forTexture) RunBlits(frame);
        using (executeZone.Begin()) graph.Execute(frame, GpuTimings);
        return frame;
    }

    // the frame is done: the pipeline's end callbacks
    void Drawn()
    {
        drawing = false;
        FreeRetired();
        FreeUnusedMeshes();
        var called = customView && !forTexture ? sceneViewList : drawnCameras;
        for (int i = 0; i < called.Count; i++) RenderPipelineManager.EndCamera(called[i]);
        if (!forTexture) RenderPipelineManager.EndContext(called);
    }

    // textures where a rectangle changed (Texture2D.ApplyRegion, ApplyRows): just it, uploaded with the frame (flip:
    // Unity's row 0 is the bottom and the texture was made upside down, as ResolveTexture makes them)
    readonly List<(GpuTexture tex, Texture2D from, int x0, int y0, int x1, int y1, bool flip)> rowUploads = new();
    byte[] flippedRows = [];

    void UploadTextureRows(GpuFrame frame)
    {
        foreach (var (tex, from, x0, y0, x1, y1, flip) in rowUploads)
        {
            if (tex.Released || tex.Width != from.width || tex.Height != from.height) continue;   // made again whole since
            int row = from.width * 4, rows = y1 - y0 + 1, h = from.height, span = (x1 - x0 + 1) * 4;
            var pixels = from.Pixels;
            if (!flip && span == row) { frame.UploadRows(tex, pixels.Slice(y0 * row, rows * row), y0, rows); continue; }
            if (flippedRows.Length < rows * span) flippedRows = new byte[rows * span];   // grows to the biggest brush, then stays
            for (int k = 0; k < rows; k++) pixels.Slice((flip ? y1 - k : y0 + k) * row + x0 * 4, span).CopyTo(flippedRows.AsSpan(k * span, span));
            frame.UploadRegion(tex, flippedRows.AsSpan(0, rows * span), x0, flip ? h - 1 - y1 : y0, x1 - x0 + 1, rows);
        }
        rowUploads.Clear();
    }

    // meshes made in code that changed this frame, streamed in with the frame's other uploads
    // (count -1: the whole mesh; else only vertices first..first+count-1 changed, MeshData.MarkVertices)
    readonly List<(Mesh mesh, MeshData data, int first, int count)> streamed = new();

    void UploadMeshes(GpuFrame frame)
    {
        foreach (var (m, d, first, count) in streamed)
        {
            if (m.Vertices == null) continue;   // forgotten since
            // changed again since it was queued (a callback this frame, or the frame that queued it threw): make room
            bool fits = FitBuffers(d, m);
            if (count >= 0 && fits && first + count <= d.Vertices.Count)
            {
                // a brush moved some vertices: just those, and the same span of their extras and bone weights
                frame.UploadPart<Vertex>(m.Vertices, CollectionsMarshal.AsSpan(d.Vertices).Slice(first, count), first);
                if (m.Skin != null && d.IsSkinned && d.Skin.Count >= first + count) frame.UploadPart<SkinVertex>(m.Skin, CollectionsMarshal.AsSpan(d.Skin).Slice(first, count), first);
                if (m.Extras != null && d.HasExtras && d.Extras.Count >= first + count) frame.UploadPart<VertexExtra>(m.Extras, CollectionsMarshal.AsSpan(d.Extras).Slice(first, count), first);
                continue;
            }
            frame.Upload<Vertex>(m.Vertices, CollectionsMarshal.AsSpan(d.Vertices));
            frame.Upload<uint>(m.Indices, CollectionsMarshal.AsSpan(d.Indices));
            if (m.Skin != null && d.IsSkinned && d.Skin.Count * SkinVertex.Stride <= m.Skin.Size) frame.Upload<SkinVertex>(m.Skin, CollectionsMarshal.AsSpan(d.Skin));
            if (m.Extras != null && d.HasExtras && d.Extras.Count * VertexExtra.Stride <= m.Extras.Size) frame.Upload<VertexExtra>(m.Extras, CollectionsMarshal.AsSpan(d.Extras));
        }
        streamed.Clear();
    }

    /// <summary>Buffers that hold the mesh as it is now, with room to grow; false if new ones were made (empty).</summary>
    bool FitBuffers(MeshData d, Mesh m)
    {
        if (d.Vertices.Count * Vertex.Stride <= m.Vertices.Size && d.Indices.Count * 4 <= m.Indices.Size) return true;
        Replace(ref m.Vertices, BufferUsage.Vertex, Math.Max(1, d.Vertices.Count * 3 / 2) * Vertex.Stride, d.Name);
        Replace(ref m.Indices, BufferUsage.Index, Math.Max(1, d.Indices.Count * 3 / 2) * 4, d.Name);
        return false;
    }

    /// <summary>A bigger buffer in place of <paramref name="b"/>: the old one goes only once the new one is made, so a
    /// failure leaves nothing disposed in use.</summary>
    void Replace(ref GpuBuffer b, BufferUsage usage, int size, string name)
    {
        var made = Device.CreateBuffer(usage, size, name);
        Retire(b);
        b = made;
    }

    Mesh Upload(MeshData d, Mesh m)
    {
        // only a span of vertices moved since this copy (same counts, same indices): stream that span
        if (m.Vertices != null && m.Version != d.Version && m.IndexCount == d.Indices.Count && d.Vertices.Count * Vertex.Stride <= m.Vertices.Size
            && d.ChangedVertices(m.Version, out int first, out int count) && first >= 0 && first + count <= d.Vertices.Count)
        {
            m.Version = d.Version;
            m.Sphere = Bounds(d);
            QueuePart(m, d, first, count);
            return m;
        }
        m.Name = d.Name; m.IndexCount = d.Indices.Count;
        m.Sphere = Bounds(d);
        if (m.Vertices != null) { UploadSkin(d, m); UploadExtras(d, m); }
        if (d.SubMeshes.Count == 0) { if (m.SubMeshes is not { Length: 1 }) m.SubMeshes = new SubMesh[1]; m.SubMeshes[0] = new SubMesh { FirstIndex = 0, IndexCount = d.Indices.Count }; }
        else
        {
            if (m.SubMeshes == null || m.SubMeshes.Length != d.SubMeshes.Count) m.SubMeshes = new SubMesh[d.SubMeshes.Count];
            d.SubMeshes.CopyTo(m.SubMeshes);
        }
        // changed again (a line, a cape): stream it into the buffers it has when it fits, with room to grow
        if (m.Vertices != null && d.Vertices.Count * Vertex.Stride <= m.Vertices.Size && d.Indices.Count * 4 <= m.Indices.Size)
        {
            int at = -1;
            for (int i = 0; i < streamed.Count && at < 0; i++) if (ReferenceEquals(streamed[i].mesh, m)) at = i;
            if (at < 0) streamed.Add((m, d, 0, -1));
            else streamed[at] = (m, d, 0, -1);   // the whole mesh now, whatever span was queued
            m.Version = d.Version;
            return m;
        }
        if (m.Vertices != null)
        {
            FitBuffers(d, m);
            streamed.Add((m, d, 0, -1));
            m.Version = d.Version;
            return m;
        }
        // new: streamed with the frame's uploads too, not uploaded now (waiting on the GPU for each new mesh stalled the
        // first frames of a scene by half a second on a software GPU)
        try
        {
            UploadSkin(d, m); UploadExtras(d, m);
            m.Vertices = Device.CreateBuffer(BufferUsage.Vertex, Math.Max(1, d.Vertices.Count) * Vertex.Stride, d.Name);
            m.Indices = Device.CreateBuffer(BufferUsage.Index, Math.Max(1, d.Indices.Count) * 4, d.Name);
        }
        catch   // the GPU is out of memory: nothing half made is kept
        {
            m.Skin?.Dispose(); m.Extras?.Dispose(); m.Vertices?.Dispose();
            m.Skin = m.Extras = m.Vertices = null;
            throw;
        }
        streamed.Add((m, d, 0, -1));
        m.Version = d.Version;
        return m;
    }

    // a span queued for the frame, joined to one queued already (the whole mesh stays whole)
    void QueuePart(Mesh m, MeshData d, int first, int count)
    {
        for (int i = 0; i < streamed.Count; i++)
        {
            if (!ReferenceEquals(streamed[i].mesh, m)) continue;
            var q = streamed[i];
            if (q.count < 0) return;
            int lo = Math.Min(q.first, first), hi = Math.Max(q.first + q.count, first + count);
            streamed[i] = (m, d, lo, hi - lo);
            return;
        }
        streamed.Add((m, d, first, count));
    }

    static Vector4 Bounds(MeshData d)
    {
        if (d.Vertices.Count == 0) return default;
        var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
        foreach (var v in d.Vertices) { min = Vector3.Min(min, v.Position); max = Vector3.Max(max, v.Position); }
        var c = (min + max) * 0.5f;
        float r = 0;
        foreach (var v in d.Vertices) r = MathF.Max(r, Vector3.DistanceSquared(v.Position, c));
        return new Vector4(c, MathF.Sqrt(r));
    }

    /// <summary>Draws a mesh made in code this frame (call from <see cref="IDrawsMeshes.Draw"/>). It is uploaded the
    /// first time and again when its <see cref="MeshData.Version"/> changes; otherwise this allocates nothing.</summary>
    public void DrawMesh(MeshData mesh, in Matrix4x4 world, Color color, float metallic = 0, float roughness = 0.8f)
    {
        if (mesh == null || mesh.Indices.Count == 0) return;
        int index = MeshIndex(mesh);
        AddDraw(index, world, color, Color.black, metallic, roughness);
    }

    /// <summary>Draws one sub-mesh of a mesh made in code this frame, with its own material values (as
    /// <see cref="DrawMesh(MeshData, in Matrix4x4, Color, float, float)"/>, which draws every index).</summary>
    public void DrawMesh(MeshData mesh, int subMesh, in Matrix4x4 world, Color color, Color emissive, float metallic, float roughness, bool castShadows = true, bool transparent = false)
    {
        if (mesh == null || mesh.Indices.Count == 0) return;
        int index = MeshIndex(mesh);
        var subs = meshes[index].SubMeshes;
        if ((uint)subMesh >= (uint)subs.Length || subs[subMesh].IndexCount == 0) return;
        ref var d = ref AddDraw(index, subs[subMesh].FirstIndex, subs[subMesh].IndexCount, world, defaultMaterial, castShadows);
        SetInputs(ref d, color, emissive, metallic, roughness);
        if (transparent) { d.Pipeline = 2 + (d.Pipeline & 1); d.CastsShadows = false; }   // blended, sorted, no shadow
    }

    /// <summary>A mesh made in code on the GPU: uploaded the first time and again when it changes.</summary>
    int MeshIndex(MeshData mesh)
    {
        int index;
        if (meshByData.TryGetValue(mesh, out var slot)) index = slot.Index;
        else
        {
            using var _ = meshZone.Begin();
            index = AddMesh(Upload(mesh, new Mesh()));
            meshByData.Add(mesh, new MeshSlot(index));
            codeMeshes.Add((new WeakReference<MeshData>(mesh), index));
        }
        if (meshes[index].Version != mesh.Version) { using var _ = meshZone.Begin(); Upload(mesh, meshes[index]); }
        return index;
    }

    // meshes made in code are held weakly: a script that makes one after another (a new Mesh a frame, a rebuilt
    // prop) lets the old ones go without telling the renderer, and their buffers go once they are collected
    sealed class MeshSlot(int index) { public readonly int Index = index; }
    readonly List<(WeakReference<MeshData> data, int index)> codeMeshes = new();
    readonly List<int> freeMeshes = new();   // slots of meshes let go, used again
    int unusedAt;

    int AddMesh(Mesh m)
    {
        if (freeMeshes.Count == 0) { meshes.Add(m); return meshes.Count - 1; }
        int index = freeMeshes[^1];
        freeMeshes.RemoveAt(freeMeshes.Count - 1);
        meshes[index] = m;
        return index;
    }

    /// <summary>Looks at a few of the meshes made in code each frame, freeing those nothing holds any more.</summary>
    void FreeUnusedMeshes()
    {
        for (int k = 0; k < 64 && codeMeshes.Count > 0; k++)
        {
            if (unusedAt >= codeMeshes.Count) { unusedAt = 0; if (k > 0) return; }
            var (data, index) = codeMeshes[unusedAt];
            if (data.TryGetTarget(out _)) { unusedAt++; continue; }
            FreeMesh(index);
            codeMeshes[unusedAt] = codeMeshes[^1];
            codeMeshes.RemoveAt(codeMeshes.Count - 1);
        }
    }

    void FreeMesh(int index)
    {
        var m = meshes[index];
        Retire(m.Vertices); Retire(m.Indices); Retire(m.Skin); Retire(m.Extras);
        m.Vertices = m.Indices = m.Skin = m.Extras = null; m.IndexCount = 0;
        // this frame's draws may name the slot still: only a later frame's mesh may take it
        if (drawing) freedThisFrame.Add(index); else freeMeshes.Add(index);
    }
    readonly List<int> freedThisFrame = new();

    /// <summary>Lets go of a mesh made in code (its object is gone).</summary>
    public void Forget(MeshData mesh)
    {
        if (mesh == null || !meshByData.TryGetValue(mesh, out var slot)) return;
        meshByData.Remove(mesh);
        for (int i = 0; i < codeMeshes.Count; i++)
            if (codeMeshes[i].index == slot.Index) { codeMeshes[i] = codeMeshes[^1]; codeMeshes.RemoveAt(codeMeshes.Count - 1); break; }
        FreeMesh(slot.Index);
    }

    // ---- gathering the scene (no allocation) ----

    Matrix4x4 viewProjection;
    // drawn once the view is known (lines facing the camera)
    readonly List<(IFacesView what, Matrix4x4 world)> facing = new();

    static readonly Zone prepareZone = Profiler.Zone("render prepare"), executeZone = Profiler.Zone("render passes"), presentZone = Profiler.Zone("render present"),
        callbacksZone = Profiler.Zone("render callbacks"), gatherZone = Profiler.Zone("render gather"), facingZone = Profiler.Zone("render facing"),
        meshZone = Profiler.Zone("render mesh upload"), modelZone = Profiler.Zone("render model load"),
        textureZone = Profiler.Zone("render texture upload"),
        drawsMeshesZone = Profiler.Zone("render mesh renderers"), otherDrawsZone = Profiler.Zone("render other drawers (terrain)");
    static readonly Plot drawsPlot = Profiler.Plot("draws"), lightsPlot = Profiler.Plot("point lights"), shadowPlot = Profiler.Plot("shadow draws");

    void Prepare(LiveScene scene)
    {
        using var zone = prepareZone.Begin();
        ApplyShadowSize();
        drawCount = 0; pointCount = 0; sunShadows = 0;
        gathered.Clear();
        paletteCount = 0; SkinnedDraws = 0;
        instanceCount = 0; InstancedDraws = 0;
        BeginGrass();
        BeginFoliage();
        frameData = default;
        cameras.Clear();
        facing.Clear();
        volumeCount = 0;
        glassLineCount = 0;
        groundFog = null;
        waterCount = 0;
        FindCamerasIn(scene);
        var cam = PickCameras();
        // the pipeline's begin callbacks, before the scene is looked at: what they change shows this frame (the editor's
        // view is its own SceneView camera, as Unity's scene view is; the game's cameras don't draw it)
        var called = CallbackCameras(scene);
        using (callbacksZone.Begin())   // Bards' scripts (scatter fields, grass) run here
        {
            if (!forTexture) RenderPipelineManager.BeginContext(called);
            for (int i = 0; i < called.Count; i++) RenderPipelineManager.BeginCamera(called[i]);
        }
        if (cam is { isDestroyed: true })   // by one of those callbacks
        {
            cameras.Clear();
            FindCamerasIn(scene);
            cam = PickCameras();
        }
        gatherMask = customView && !forTexture ? -1 : cam?.cullingMask ?? -1;
        LodView(cam);
        using (gatherZone.Begin())
        {
            GatherIn(scene);
            DrawQueued(customView && !forTexture ? sceneView : cam);
        }
        Matrix4x4 camWorld = cam != null ? cam.transform.localToWorldMatrix : Matrix4x4.CreateTranslation(0, 1, -10);
        var camPos = camWorld.Translation;
        var rot = Quaternion.CreateFromRotationMatrix(Normalized(camWorld));
        Matrix4x4 proj = cam != null ? cam.Projection((float)Width / Height, FramedAspect) : Matrix4x4.CreatePerspectiveFieldOfViewLeftHanded(MathF.PI / 3, (float)Width / Height, 0.1f, 1000);
        if (shotCamera)
        {
            camPos = shotEye; rot = shotRotation;
            proj = Camera.Perspective(shotFov * MathF.PI / 180, (float)Width / Height, cam?.near ?? 0.1f, cam?.far ?? 1000);
        }
        Matrix4x4.Invert(Matrix4x4.CreateFromQuaternion(rot) * Matrix4x4.CreateTranslation(camPos), out var view);
        if (customView) camPos = eyeOverride;
        var finalProj = customView ? projectionOverride : proj;
        var finalView = customView ? viewOverride : view;
        clipNear = -finalProj.M43 / finalProj.M33;
        clipFar = MathF.Abs(finalProj.M33 - 1) > 1e-6f ? clipNear + clipNear / (finalProj.M33 - 1) : 1e6f;
        var bg = cam?.background ?? new Color(0.56f, 0.72f, 0.91f);
        var bgLinear = Linear(bg);
        // a camera drawing into a texture cleared to a see-through colour (SlotPreviews' studio: the slot's own
        // backdrop shows round the instrument) keeps that alpha where nothing drew; the screen is always opaque.
        // Known before the post uniforms are filled.
        clearAlpha = forTexture && cam is { clearFlags: CameraClearFlags.SolidColor } ? Math.Clamp(bg.a, 0, 1) : 1;
        PreparePost(camPos);   // may change the frame's passes
        // culling, shadows and clusters use the true view; draws are nudged by TAA's jitter
        viewProjection = unjittered = finalView * finalProj;
        var drawViewProjection = finalView * Jitter(finalProj);
        // what faces the camera is built now that the view is known (lines, particles)
        BeginBillboards(finalView, drawViewProjection, camPos);
        FoliageView(finalView);
        using (facingZone.Begin())
            for (int i = 0; i < facing.Count; i++) facing[i].what.Draw(this, facing[i].world, camPos);
        for (int i = 0; i < glassLineCount; i++) glassLines[i].ViewProjection = unjittered;
        PrepareTaa();
        forward.SetClear(new Vector4(bgLinear, clearAlpha));

        frameData.CameraPosition = new Vector4(camPos, 1);
        frameData.Sky = new Vector4(bgLinear * 0.35f, 0);
        frameData.Ground = new Vector4(new Vector3(0.20f, 0.18f, 0.15f) * 0.35f, 0);
        var lighting = SceneLighting.Find(scene);
        if (lighting != null) ApplyLighting(lighting);
        AtmosphereFog();
        PrepareSky(cam, lighting, viewProjection, camPos);
        PrepareGroundFog(drawViewProjection, finalProj);
        PrepareWater(finalProj);
        frameData.LightCount = (uint)pointCount;
        for (int i = 0; i < drawCount; i++) draws[i].Object.ViewProjection = drawViewProjection;
        MarkVisible(viewProjection);
        if (!customView || forTexture) for (int i = 1; i < drawnCameras.Count; i++) AddOverlay(scene, drawnCameras[i]);   // the editor's view has no overlays
        SortBlended(camPos);

        // the camera as the shadows see it: where it is and which way it looks, whatever made the view
        Matrix4x4.Invert(customView ? viewOverride : view, out var eyeWorld);
        var eyeForward = Vector3.Normalize(new Vector3(eyeWorld.M31, eyeWorld.M32, eyeWorld.M33));
        frameData.CameraForward = new Vector4(eyeForward, 0);
        ViewCorners(camPos, eyeForward);
        FitCascades(camPos, eyeForward);
        AssignClusters(camPos, eyeForward);
        drawsPlot.Set(drawCount);
        lightsPlot.Set(pointCount);
        shadowPlot.Set(ShadowDraws);
    }

    // ---- sun shadows: cascades fitted to slices of the view, each a tile of one depth atlas ----

    float sunShadows;   // the sun's shadow strength this frame (0: none)
    int cascadeCount;
    readonly Matrix4x4[] cascadeViewProj = new Matrix4x4[4];
    readonly Matrix4x4[] cascadeLightView = new Matrix4x4[4];
    readonly Vector4[] cascadeBox = new Vector4[4];   // light space: centre x, y, half size, near z
    readonly float[] cascadeFar = new float[4];
    readonly Vector3[] corners = new Vector3[8];
    /// <summary>Shadow casters drawn into the atlas last frame (all cascades).</summary>
    public int ShadowDraws { get; private set; }

    float viewNear, viewFar;

    /// <summary>The view's corners at its near and far planes, and how far those planes are along the view.</summary>
    void ViewCorners(Vector3 eye, Vector3 forward)
    {
        Matrix4x4.Invert(viewProjection, out var inv);
        for (int i = 0; i < 8; i++)
        {
            var ndc = new Vector4((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, i < 4 ? 0 : 1, 1);
            var w = Vector4.Transform(ndc, inv);
            corners[i] = new Vector3(w.X, w.Y, w.Z) / w.W;
        }
        viewNear = MathF.Max(1e-3f, Vector3.Dot(corners[0] - eye, forward));
        viewFar = MathF.Max(viewNear * 2, Vector3.Dot(corners[4] - eye, forward));
    }

    void FitCascades(Vector3 eye, Vector3 forward)
    {
        cascadeCount = sunShadows > 0 ? ShadowCascades : 0;
        frameData.ShadowParams = default;
        if (cascadeCount == 0) return;
        float near = viewNear, far = viewFar;
        float reach = MathF.Min(ShadowDistance, far);
        if (reach <= near) { cascadeCount = 0; return; }

        var toSun = new Vector3(frameData.SunDirection.X, frameData.SunDirection.Y, frameData.SunDirection.Z);
        var up = MathF.Abs(toSun.Y) > 0.99f ? Vector3.UnitZ : Vector3.UnitY;
        var lightView = Matrix4x4.CreateLookAtLeftHanded(Vector3.Zero, -toSun, up);
        int tileSize = ShadowResolution;
        float tileScale = cascadeCount > 1 ? 0.5f : 1;
        float start = near;
        for (int c = 0; c < cascadeCount; c++)
        {
            // practical split: mostly logarithmic, partly even
            float t = (c + 1f) / cascadeCount;
            float end = 0.75f * near * MathF.Pow(reach / near, t) + 0.25f * (near + (reach - near) * t);
            // a sphere round the slice: its size doesn't change as the camera turns, so edges don't shimmer
            var centre = Vector3.Zero;
            for (int i = 0; i < 4; i++)
            {
                centre += Slice(i, start, near, far, eye, forward);
                centre += Slice(i, end, near, far, eye, forward);
            }
            centre /= 8;
            float radius = 0;
            for (int i = 0; i < 4; i++)
            {
                radius = MathF.Max(radius, Vector3.Distance(centre, Slice(i, start, near, far, eye, forward)));
                radius = MathF.Max(radius, Vector3.Distance(centre, Slice(i, end, near, far, eye, forward)));
            }
            radius = MathF.Ceiling(radius * 16) / 16;
            float texel = 2 * radius / tileSize;
            // snap to whole texels in light space, so moving the camera doesn't crawl the edges
            var lc = Vector3.Transform(centre, lightView);
            lc.X = MathF.Floor(lc.X / texel) * texel;
            lc.Y = MathF.Floor(lc.Y / texel) * texel;
            float zNear = lc.Z - radius - CasterReach, zFar = lc.Z + radius;
            var proj = Matrix4x4.CreateOrthographicOffCenterLeftHanded(lc.X - radius, lc.X + radius, lc.Y - radius, lc.Y + radius, zNear, zFar);
            cascadeLightView[c] = lightView;
            cascadeViewProj[c] = lightView * proj;
            cascadeBox[c] = new Vector4(lc.X, lc.Y, radius, zNear);
            cascadeFar[c] = zFar;
            // NDC → this cascade's tile of the atlas (u right, v down)
            float ox = (c % 2) * tileScale * (cascadeCount > 1 ? 1 : 0), oy = (c / 2) * tileScale;
            var toTile = new Matrix4x4(
                0.5f * tileScale, 0, 0, 0,
                0, -0.5f * tileScale, 0, 0,
                0, 0, 1, 0,
                0.5f * tileScale + ox, 0.5f * tileScale + oy, 0, 1);
            var m = cascadeViewProj[c] * toTile;
            switch (c) { case 0: frameData.Shadow0 = m; break; case 1: frameData.Shadow1 = m; break; case 2: frameData.Shadow2 = m; break; default: frameData.Shadow3 = m; break; }
            Set(ref frameData.CascadeEnds, c, end);
            Set(ref frameData.CascadeTexel, c, texel);
            start = end;
        }
        frameData.ShadowParams = new Vector4(cascadeCount, 1f / ShadowAtlasSize, ShadowFilter, Math.Clamp(ShadowStrength * sunShadows, 0, 1));
    }

    /// <summary>How far behind a cascade (towards the sun) casters still count, in metres.</summary>
    public float CasterReach = 100;

    Vector3 Slice(int corner, float distance, float near, float far, Vector3 eye, Vector3 forward)
    {
        var a = corners[corner]; var b = corners[corner + 4];
        return Vector3.Lerp(a, b, (distance - near) / (far - near));
    }

    static void Set(ref Vector4 v, int i, float value)
    {
        switch (i) { case 0: v.X = value; break; case 1: v.Y = value; break; case 2: v.Z = value; break; default: v.W = value; break; }
    }

    static Matrix4x4 Normalized(Matrix4x4 m)
    {
        var x = Vector3.Normalize(new Vector3(m.M11, m.M12, m.M13));
        var y = Vector3.Normalize(new Vector3(m.M21, m.M22, m.M23));
        var z = Vector3.Normalize(new Vector3(m.M31, m.M32, m.M33));
        return new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
    }

    void FindCameras(Entity e)
    {
        if (!e.activeSelf) return;
        var cs = e.components;
        for (int i = 0; i < cs.Count; i++) if (cs[i] is Camera { isDestroyed: false, enabled: true } c) cameras.Add(c);
        for (int i = 0; i < e.children.Count; i++) FindCameras(e.children[i]);
    }

    void Gather(Entity e, Matrix4x4 parent)
    {
        if (!e.activeSelf) return;   // switched off, with its children
        var world = e.transform.localMatrix * parent;
        var cs = e.components;
        bool seen = (gatherMask & (1 << e.layer)) != 0;
        // levels of detail first: they decide which renderers here and below are drawn
        if (!drawsOnly)
            for (int i = 0; i < cs.Count; i++)
                if (cs[i] is LODGroup g)
                {
                    if (g.isDestroyed || !g.enabled) g.Show();
                    else g.Choose(world, lodEye, lodFocal, lodOrthographic);
                }
        for (int i = 0; i < cs.Count; i++)
        {
            var b = cs[i];
            if (b.isDestroyed || !b.enabled || b is Renderer { forceRenderingOff: true } or Renderer { lodHidden: true }) continue;
            if (b is Renderer or IFacesView ? !seen : drawsOnly) continue;   // a layer the camera doesn't see; an overlay takes only what draws
            if (drawsOnly && b is IFacesView && (baseMask & (1 << e.layer)) != 0) continue;   // lines the base camera drew already
            var renderer = b as Renderer;
            gatherOrder = renderer?.sortingOrder ?? 0;
            int first = drawCount;
            switch (b)
            {
                case Shape s: AddDraw(s, world); break;
                case Model m: AddModel(m, world); break;
                case SkinnedMeshRenderer r: AddSkinned(r, world); break;
                case Light l: AddLight(l, world); break;
                case Volume v: AddVolume(v, world); break;
                case IDrawsMeshes m: using ((m is MeshRenderer ? drawsMeshesZone : otherDrawsZone).Begin()) m.Draw(this, world); break;
                case IFacesView f: facing.Add((f, world)); break;
            }
            if (renderer != null && renderer.lodFade != 0)
                for (int k = first; k < drawCount; k++)
                {
                    draws[k].Material.Params2.Y = renderer.lodFade;
                    if (renderer.lodFade < 0) draws[k].CastsShadows = false;   // the level fading out casts them
                }
            if (renderer != null && (drawCount > first || b is IFacesView)) gathered.Add((renderer, first, drawCount));
        }
        gatherOrder = 0;
        for (int i = 0; i < e.children.Count; i++) Gather(e.children[i], world);
    }

    // what LODGroups measure against: the eye, and the projection's focal scale
    Vector3 lodEye;
    float lodFocal;
    bool lodOrthographic;

    /// <summary>For drawers choosing a level of detail (a terrain's chunks): the eye this frame is drawn from, known
    /// before the scene is gathered.</summary>
    /// <summary>The picture shape the game's cameras were framed for (16/9, say), or 0. Set, scene cameras drawing a
    /// differently shaped picture are reframed to it, keeping the area they see rather than cropping (Camera.Projection).</summary>
    public float FramedAspect;

    public Vector3 LodEye => lodEye;
    /// <summary>The pixels a metre spans, seen square-on from a metre away (divide by the distance); 0 for an
    /// orthographic view, where distance doesn't shrink things.</summary>
    public float LodPixelsPerMetre => lodOrthographic ? 0 : lodFocal * Height;

    void LodView(Camera cam)
    {
        Matrix4x4 proj = customView ? projectionOverride
            : shotCamera ? Camera.Perspective(shotFov * MathF.PI / 180, (float)Width / Height, 0.1f, 1000)
            : cam != null ? cam.Projection((float)Width / Height, FramedAspect)
            : Matrix4x4.CreatePerspectiveFieldOfViewLeftHanded(MathF.PI / 3, (float)Width / Height, 0.1f, 1000);
        lodEye = customView ? eyeOverride : shotCamera ? shotEye : cam != null ? cam.transform.localToWorldMatrix.Translation : new Vector3(0, 1, -10);
        lodFocal = proj.M22 / 2;
        lodOrthographic = MathF.Abs(proj.M44 - 1) < 1e-6f;
    }

    void AddDraw(Shape s, in Matrix4x4 world)
    {
        if (!ReferenceEquals(s.resolved, s.mesh) || !ReferenceEquals(s.resolvedBy, this))
        {
            s.resolvedBy = this;
            s.meshIndex = s.mesh != null && meshByName.TryGetValue(s.mesh, out int mi) ? mi : -1;
            s.resolved = s.mesh;
        }
        if (s.meshIndex < 0) return;
        if (s.m_Materials.Length > 0 && IsWater(s.m_Materials[0])) { AddWater(s.meshIndex, 0, meshes[s.meshIndex].IndexCount, world, s.m_Materials[0]); return; }
        Color color = s.color, emissive = s.emissive;
        float metallic = s.metallic, roughness = s.roughness;
        if (s.HasInputs) s.Inputs(0, ref color, ref emissive, ref metallic, ref roughness);
        AddDraw(s.meshIndex, world, color, emissive, metallic, roughness, s.castShadows);
    }

    void AddDraw(int mesh, in Matrix4x4 world, Color color, Color emissive, float metallic, float roughness, bool castShadows = true)
    {
        ref var d = ref AddDraw(mesh, 0, meshes[mesh].IndexCount, world, defaultMaterial, castShadows);
        SetInputs(ref d, color, emissive, metallic, roughness);
    }

    static void SetInputs(ref Draw d, Color color, Color emissive, float metallic, float roughness)
    {
        d.Material.BaseColor = new Vector4(Linear(color), color.a);
        d.Material.Emissive = new Vector4(Linear(emissive), 0);
        d.Material.Params = new Vector4(metallic, roughness, 0, 0);   // w 0: no normal map
        d.Material.Params2 = default;
    }

    ref Draw AddDraw(int mesh, int firstIndex, int indexCount, in Matrix4x4 world, GpuMaterial material, bool castShadows)
    {
        if (drawCount == draws.Length) Array.Resize(ref draws, draws.Length * 2);
        ref var d = ref draws[drawCount++];
        d.Mesh = mesh;
        d.FirstIndex = firstIndex; d.IndexCount = indexCount;
        d.Object.Model = world;
        Matrix4x4.Invert(world, out var inv);
        d.Object.Normal = Matrix4x4.Transpose(inv);
        d.Textures = material;
        d.Material = material.Uniforms;
        d.Pipeline = material.Pipeline;
        d.CastsShadows = castShadows && material.Pipeline < 2;   // see-through surfaces cast none
        d.Skin = 0;
        d.InstanceFirst = d.InstanceCount = 0;
        d.Grass = 0;
        d.Foliage = 0;
        d.Detail = 0;
        d.Water = 0;
        d.OutOfView = false;
        d.Order = gatherOrder;
        var b = meshes[mesh].Sphere;
        float scale = MathF.Sqrt(MathF.Max(new Vector3(world.M11, world.M12, world.M13).LengthSquared(),
            MathF.Max(new Vector3(world.M21, world.M22, world.M23).LengthSquared(), new Vector3(world.M31, world.M32, world.M33).LengthSquared())));
        d.Sphere = new Vector4(Vector3.Transform(new Vector3(b.X, b.Y, b.Z), world), b.W * scale);
        return ref d;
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
            sunShadows = l.castShadows ? l.shadowStrength : 0;
            return;
        }
        if (pointCount == MaxPointLights) return;
        var at = world.Translation;
        if (l.kind == LightKind.Spot)
        {
            // glTF's cone falloff: saturate(cos·scale + offset)², zero at the outer angle, one inside the inner
            var dir = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, world));
            float half = Math.Clamp(l.spotAngle, 1, 179) * (MathF.PI / 360);
            float cosOuter = MathF.Cos(half), cosInner = MathF.Cos(Math.Clamp(l.innerSpotAngle * (MathF.PI / 360), 0, half));
            float scale = 1 / MathF.Max(cosInner - cosOuter, 1e-4f), offset = -cosOuter * scale;
            pointLights[pointCount] = new PointLightData { PositionRange = new Vector4(at, l.range), Color = new Vector4(color, offset), Spot = new Vector4(dir, scale) };
            // the cone's bounding sphere, for the clusters (wide cones: the cap's circle; narrow: the sphere through tip and rim)
            lightBounds[pointCount++] = half > MathF.PI / 4
                ? new Vector4(at + dir * (l.range * cosOuter), l.range * MathF.Sin(half))
                : new Vector4(at + dir * (l.range / (2 * cosOuter)), l.range / (2 * cosOuter));
            return;
        }
        pointLights[pointCount] = new PointLightData { PositionRange = new Vector4(at, l.range), Color = new Vector4(color, 1) };
        lightBounds[pointCount++] = new Vector4(at, l.range);
    }

    /// <summary>A script's RenderSettings: ambient colours, and its fog once it has set one.</summary>
    void ApplyLighting(SceneLighting l)
    {
        float k = Math.Max(0, l.ambientIntensity);
        if (l.ambientMode == AmbientMode.Trilight)
        {
            frameData.Sky = new Vector4(Linear(l.ambientSkyColor) * k, 0);
            frameData.Ground = new Vector4(Linear(l.ambientGroundColor) * k, 0);
            frameData.Equator = new Vector4(Linear(l.ambientEquatorColor) * k, 1);
        }
        else if (l.ambientMode is AmbientMode.Flat or AmbientMode.Custom)
            frameData.Sky = frameData.Ground = new Vector4(Linear(l.ambientSkyColor) * k, 0);
        if (l.fog == true)
        {
            frameData.FogColor = new Vector4(Linear(l.fogColor), 1);
            frameData.FogParams = new Vector4((float)l.fogMode, l.fogStartDistance, l.fogEndDistance, l.fogDensity);
        }
        else if (l.fog == false) frameData.FogColor = frameData.FogParams = default;
    }

    static Vector3 Linear(Color c) => new(ToLinear(c.r), ToLinear(c.g), ToLinear(c.b));
    static float ToLinear(float s) => s <= 0.04045f ? s / 12.92f : MathF.Pow((s + 0.055f) / 1.055f, 2.4f);

    // ---- the passes ----

    void DrawShadows(GpuPass pass)
    {
        int drawn = 0;
        if (cascadeCount > 0)
        {
            int tile = ShadowResolution;
            for (int c = 0; c < cascadeCount; c++)
            {
                pass.Viewport(cascadeCount > 1 ? (c % 2) * tile : 0, (c / 2) * tile, tile, tile);
                var box = cascadeBox[c];
                var lightView = cascadeLightView[c];
                int bound = -1, boundSkinned = -1;
                for (int i = 0; i < drawCount; i++)
                {
                    ref var d = ref draws[i];
                    if (!d.CastsShadows) continue;
                    // outside the cascade's box (seen from the sun): skip
                    var p = Vector3.Transform(new Vector3(d.Sphere.X, d.Sphere.Y, d.Sphere.Z), lightView);
                    float r = d.Sphere.W;
                    if (MathF.Abs(p.X - box.X) > box.Z + r || MathF.Abs(p.Y - box.Y) > box.Z + r || p.Z + r < box.W || p.Z - r > cascadeFar[c]) continue;
                    var m = meshes[d.Mesh];
                    if (m.Vertices == null) continue;   // let go of since it was gathered
                    int skinned = d.Foliage != 0 ? 3 : d.Skin != 0 ? 1 : d.InstanceCount > 0 ? 2 : 0;
                    if (skinned != boundSkinned) { pass.Bind(skinned == 3 ? foliageShadow : skinned == 1 ? shadowSkinned : skinned == 2 ? shadowInstanced : shadowCaster); boundSkinned = skinned; }
                    if (d.Mesh != bound) { pass.BindVertices(m.Vertices); pass.BindIndices(m.Indices); bound = d.Mesh; }
                    var o = d.Object;
                    o.ViewProjection = cascadeViewProj[c];
                    pass.VertexUniforms(0, o);
                    if (skinned == 1) BindSkin(pass, d);
                    if (skinned == 3) DrawFoliageShadow(pass, d, lightView);
                    else if (skinned == 2) { BindInstances(pass, d); pass.DrawIndexedInstanced(d.IndexCount, d.InstanceCount, d.FirstIndex); }
                    else pass.DrawIndexed(d.IndexCount, d.FirstIndex);
                    drawn++;
                }
            }
        }
        ShadowDraws = drawn;
    }

    void DrawForward(GpuPass pass)
    {
        int boundMesh = -1, boundPipeline = -1;
        GpuMaterial boundMaterial = null;
        DrawSky(pass);
        // opaque and cut-out surfaces in gathered order, then see-through ones from far to near
        int culled = 0;
        for (int i = 0; i < drawCount; i++)
            if (draws[i].Pipeline < 2 && draws[i].Water == 0)
            {
                if (draws[i].OutOfView) { culled++; continue; }
                DrawOne(pass, ref draws[i], ref boundMesh, ref boundPipeline, ref boundMaterial);
            }
        CulledDraws = culled;
        if (!builtWater) DrawSeeThrough(pass);
    }

    /// <summary>See-through surfaces from far to near, then particles: in the forward pass, or after the water.</summary>
    void DrawSeeThrough(GpuPass pass)
    {
        int boundMesh = -1, boundPipeline = -1, culled = 0;
        GpuMaterial boundMaterial = null;
        for (int k = 0; k < blendCount; k++)
        {
            if (draws[blendOrder[k]].OutOfView) { culled++; continue; }
            DrawOne(pass, ref draws[blendOrder[k]], ref boundMesh, ref boundPipeline, ref boundMaterial);
        }
        CulledDraws += culled;
        DrawParticles(pass);
    }

    void DrawOne(GpuPass pass, ref Draw d, ref int boundMesh, ref int boundPipeline, ref GpuMaterial boundMaterial)
    {
        var m = meshes[d.Mesh];
        if (m.Vertices == null) return;   // let go of since it was gathered
        int pipeline = d.Grass != 0 ? 20 : d.Detail != 0 ? 24 + 2 * (d.Detail - 1) + (d.Pipeline & 1) : d.Foliage != 0 ? 21 + (d.Pipeline & 1) : d.Pipeline + (d.Skin != 0 ? 6 : d.InstanceCount > 0 ? 12 : 0);
        if (pipeline != boundPipeline)
        {
            // binding a pipeline forgets nothing in SDL, but bind the frame's resources with the first one
            pass.Bind(d.Grass != 0 ? grassPipeline : d.Detail != 0 ? DetailPipeline(d) : d.Foliage != 0 ? foliagePipelines[d.Pipeline & 1] : d.Skin != 0 ? litSkinned[d.Pipeline] : d.InstanceCount > 0 ? litInstanced[d.Pipeline & 1] : lit[d.Pipeline]);
            if (boundPipeline < 0)
            {
                pass.BindFragmentTexture(0, graph.Get(shadowMap), shadowSampler);
                pass.BindFragmentStorage(0, lightBuffer);
                pass.BindFragmentStorage(1, clusterBuffer);
                pass.BindFragmentStorage(2, clusterIndexBuffer);
                pass.FragmentUniforms(0, frameData);
            }
            boundPipeline = pipeline;
        }
        if (!ReferenceEquals(d.Textures, boundMaterial)) { BindMaterial(pass, d.Textures); boundMaterial = d.Textures; }
        if (d.Mesh != boundMesh) { pass.BindVertices(m.Vertices); pass.BindIndices(m.Indices); boundMesh = d.Mesh; }
        pass.VertexUniforms(0, d.Object);
        if (d.Skin != 0) BindSkin(pass, d);
        if (d.Grass != 0) { BindGrass(pass, d); pass.DrawIndexedInstanced(d.IndexCount, d.InstanceCount, d.FirstIndex); return; }
        if (d.Foliage != 0)
        {
            BindFoliage(pass, d);
            pass.FragmentUniforms(1, foliagePixel[d.Foliage - 1]);
            if (d.Detail != 0) BindDetail(pass, d, ref boundMaterial);
            pass.DrawIndexedInstanced(d.IndexCount, d.InstanceCount, d.FirstIndex);
            return;
        }
        pass.FragmentUniforms(1, d.Material);
        if (d.Detail != 0)
        {
            BindDetail(pass, d, ref boundMaterial);
            pass.DrawIndexed(d.IndexCount, d.FirstIndex);
            return;
        }
        if (d.InstanceCount > 0) { BindInstances(pass, d); pass.DrawIndexedInstanced(d.IndexCount, d.InstanceCount, d.FirstIndex); }
        else pass.DrawIndexed(d.IndexCount, d.FirstIndex);
    }

    void DrawOverlay(GpuPass pass)
    {
        DrawGlassLines(pass);
        if (Overlay is IBackdropOverlay b && backdrop.Valid) b.SetBackdrop(graph.Get(backdrop), linear);
        Overlay?.Draw(pass, Width, Height);
    }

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

    // Pipelines are the same for every renderer on a device drawing with the same shaders: made once and counted, so a
    // camera's texture renderer (Camera.Render's slot pictures, mirrors) or the editor's thumbnail stage costs no
    // pipelines of its own. A driver compiles each one; on lavapipe a renderer's set was ~120 MB that a disposed
    // renderer never gave back (the caravan screen's slot pictures: 4.8 GB).
    readonly record struct PipelineKey(object Shaders, string Name, GpuFormat Color, bool HasDepth, DepthTest DepthTest, bool DepthWrite,
        CullMode Cull, Platform.BlendMode Blend, bool DepthOnly, float DepthBias, float SlopeBias, int Stride, int Attributes);
    static readonly Dictionary<(GpuDevice, PipelineKey), (GpuPipeline pipeline, int users)> sharedPipelines = new();
    static readonly Dictionary<GpuPipeline, (GpuDevice, PipelineKey)> sharedKeys = new();

    /// <summary>How many distinct pipelines all renderers hold (checks).</summary>
    public static int PipelinesMade { get { lock (sharedPipelines) return sharedPipelines.Count; } }

    /// <summary>Pipelines the driver compiled after a renderer was made, while it drew (all renderers, ever). Each is a
    /// hitch on the frame that made it, so after a scene's first frames this should stay where it is (checks).</summary>
    public static int PipelinesBuiltWhileDrawing => pipelinesBuiltWhileDrawing;
    static int pipelinesBuiltWhileDrawing;
    bool made;   // the constructor finished: a pipeline made from here on is made while drawing

    GpuPipeline Pipeline(in PipelineDesc d)
    {
        var key = (Device, new PipelineKey(Shaders, d.Name, d.Color, d.HasDepth, d.DepthTest, d.DepthWrite, d.Cull, d.Blend, d.DepthOnly,
            d.DepthBias, d.SlopeBias, d.Stride, d.Attributes?.Length ?? 0));
        lock (sharedPipelines)
        {
            if (sharedPipelines.TryGetValue(key, out var had))
            {
                sharedPipelines[key] = (had.pipeline, had.users + 1);
                return had.pipeline;
            }
            var p = Device.CreatePipeline(d);
            if (made) pipelinesBuiltWhileDrawing++;
            sharedPipelines[key] = (p, 1);
            sharedKeys[p] = key;
            return p;
        }
    }

    static void Release(GpuPipeline p)
    {
        if (p == null) return;
        lock (sharedPipelines)
        {
            if (!sharedKeys.TryGetValue(p, out var key)) { p.Dispose(); return; }
            var had = sharedPipelines[key];
            if (had.users > 1) { sharedPipelines[key] = (p, had.users - 1); return; }
            sharedPipelines.Remove(key);
            sharedKeys.Remove(p);
        }
        p.Dispose();
    }

    public void Dispose()
    {
        WatchFiles(null);
        Device.WaitIdle();
        FreeRetired();
        graph.Dispose();
        Output.Dispose();
        foreach (var m in meshes) { m.Vertices?.Dispose(); m.Indices?.Dispose(); m.Skin?.Dispose(); m.Extras?.Dispose(); }
        lightBuffer.Dispose();
        clusterBuffer.Dispose();
        clusterIndexBuffer.Dispose();
        linear.Dispose();
        shadowSampler.Dispose();
        Release(shadowCaster);
        foreach (var p in lit) Release(p);
        DisposeMaterials();
        DisposePost();
        DisposeTaa();
        DisposeUpscale();
        DisposeParticles();
        DisposeSkinning();
        DisposeFoliage();
        DisposeDetails();
        DisposeGround();
        DisposeSky();
        DisposeGroundFog();
        DisposeWater();
        DisposeInstancing();
        DisposeGrass();
        DisposeHdr();
        DisposeTextures();
        DisposeBackdrop();
        DisposeGlassLines();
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
