using System.Numerics;
using System.Runtime.InteropServices;
using Kettle.Platform;

namespace Kettle.Render;

/// <summary>A texture of floats (Unity's RFloat, as a terrain's heightmapTexture is): one value a texel, row 0 at the
/// bottom as in Unity, read by shaders as half floats in R. Call <see cref="Apply"/> after changing
/// <see cref="values"/>.</summary>
public sealed class FloatTexture : Texture
{
    readonly int w, h;
    public readonly float[] values;
    internal int version;

    public FloatTexture(int width, int height, float[] values = null)
    {
        if (width <= 0 || height <= 0) throw new ArgumentException($"a texture of {width}×{height}");
        w = width; h = height;
        this.values = values ?? new float[w * h];
        if (this.values.Length < w * h) throw new ArgumentException($"{this.values.Length} values for {w}×{h}");
    }

    public override int width => w;
    public override int height => h;
    public void Apply() => version++;
}

/// <summary>Bards' ground fog: GroundFog draws one full-screen triangle with "Kettle/Ground Fog" each frame, and steps
/// its motion with Graphics.Blit and "Hidden/Kettle/Ground Fog Sim" into two render textures. Kettle runs both with its
/// own shaders (groundfog.hlsl, groundfog-sim.hlsl), reading the materials' values as Bards' shaders do. The fog is a
/// pass of its own after the opaque scene, since it reads the depth buffer.</summary>
public sealed partial class SceneRenderer
{
    internal const string GroundFogShader = "Kettle/Ground Fog", GroundFogSimShader = "Hidden/Kettle/Ground Fog Sim";
    const int FogDisturbers = 48;

    [StructLayout(LayoutKind.Sequential)]
    struct GroundFogUniforms
    {
        public Matrix4x4 InverseViewProjection;
        public Vector4 TerrainPos, TerrainSize, MistRect, SimWindow, Shape, Wisp, Amounts, Colour, Light, Light2, Soft, Extent, Params;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct SimUniforms
    {
        public Vector4 Window, Params, Params2, Params3, Wind;
        public fixed float Dist[FogDisturbers * 4];
        public fixed float DistVel[FogDisturbers * 4];
    }

    GpuPipeline groundFogPipeline, fogSimPipeline;
    GpuSampler repeatSampler;
    GroundFogUniforms groundFogData;
    SimUniforms simData;
    Material groundFog;           // this frame's "Kettle/Ground Fog" draw (null: none)
    bool builtFog;                // the graph has the fog's pass
    GpuTexture fogHeights, fogMist, fogNoise, fogSim;
    readonly Dictionary<RenderTexture, GpuTexture> blitTargets = new();
    readonly Dictionary<Texture2D, (GpuTexture tex, int version)> linearTextures = new();
    readonly Dictionary<FloatTexture, (GpuTexture tex, int version)> floatTextures = new();
    readonly List<RenderTexture> releasedTargets = new();
    readonly List<GpuTexture> freshTargets = new();

    /// <summary>Whether last frame drew Bards' ground fog, and how many blits it ran.</summary>
    public bool GroundFogDrawn { get; private set; }
    public int BlitsRun { get; private set; }

    static readonly int FogHeightmapId = Shader.PropertyToID("_FogHeightmap"), FogTerrainPosId = Shader.PropertyToID("_FogTerrainPos"),
        FogTerrainSizeId = Shader.PropertyToID("_FogTerrainSize"), FogMistMapId = Shader.PropertyToID("_FogMistMap"),
        FogMistRectId = Shader.PropertyToID("_FogMistRect"), FogNoiseId = Shader.PropertyToID("_FogNoise"),
        FogSimId = Shader.PropertyToID("_FogSim"), FogSimWindowId = Shader.PropertyToID("_FogSimWindow"),
        FogShapeId = Shader.PropertyToID("_FogShape"), FogWispId = Shader.PropertyToID("_FogWisp"),
        FogAmountsId = Shader.PropertyToID("_FogAmounts"), FogColourId = Shader.PropertyToID("_FogColor"),
        FogLightId = Shader.PropertyToID("_FogLight"), FogLight2Id = Shader.PropertyToID("_FogLight2"),
        FogSoftId = Shader.PropertyToID("_FogSoft"), FogExtentId = Shader.PropertyToID("_FogExtent"),
        FogNoiseSizeId = Shader.PropertyToID("_FogNoiseSize"),
        SimWindowId = Shader.PropertyToID("_SimWindow"), SimParamsId = Shader.PropertyToID("_SimParams"),
        SimParams2Id = Shader.PropertyToID("_SimParams2"), SimParams3Id = Shader.PropertyToID("_SimParams3"),
        SimWindId = Shader.PropertyToID("_SimWind"), DistId = Shader.PropertyToID("_Dist"), DistVelId = Shader.PropertyToID("_DistVel");

    void CreateGroundFog()
    {
        using (var vs = Device.CreateShader(Shaders("groundfog", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain"))
        using (var ps = Device.CreateShader(Shaders("groundfog", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 6, uniformBuffers: 2, storageBuffers: 3))
            groundFogPipeline = Pipeline(new PipelineDesc
            {
                Name = "ground fog", Vertex = vs, Fragment = ps, Color = GpuFormat.Rgba16F, Blend = Platform.BlendMode.Premultiplied,
            });
        using (var vs = Device.CreateShader(Shaders("groundfog-sim", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain"))
        using (var ps = Device.CreateShader(Shaders("groundfog-sim", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 1, uniformBuffers: 1))
            fogSimPipeline = Pipeline(new PipelineDesc { Name = "ground fog sim", Vertex = vs, Fragment = ps, Color = GpuFormat.Rgba16F });
        repeatSampler = Device.CreateSampler(linear: true, clamp: false);
    }

    void DisposeGroundFog()
    {
        Release(groundFogPipeline); Release(fogSimPipeline); repeatSampler?.Dispose();
        foreach (var t in blitTargets.Values) t.Dispose();
        blitTargets.Clear();
        foreach (var (t, _) in linearTextures.Values) t.Dispose();
        linearTextures.Clear();
        foreach (var (t, _) in floatTextures.Values) t.Dispose();
        floatTextures.Clear();
    }

    /// <summary>A Texture2D as data (not colour): linear, rows as stored (row 0 at v = 0, Unity's uv).</summary>
    GpuTexture LinearTexture(Texture2D t)
    {
        if (t == null || t.destroyed) return whiteTexture;
        if (linearTextures.TryGetValue(t, out var had) && had.version == t.version) return had.tex;
        if (had.tex != null && had.tex.Width == t.width && had.tex.Height == t.height && t.ChangedRows(had.version, out int y0, out int y1))
        {
            rowUploads.Add((had.tex, t, 0, y0, t.width - 1, y1, false));   // only those rows, with the frame's uploads
            linearTextures[t] = (had.tex, t.version);
            return had.tex;
        }
        using var _ = textureZone.Begin();
        var tex = Device.CreateTexture(t.width, t.height, GpuFormat.Rgba8, t.Pixels, string.IsNullOrEmpty(t.name) ? "data" : t.name);
        Retire(had.tex);
        linearTextures[t] = (tex, t.version);
        return tex;
    }

    /// <summary>The renderer's own copy (disposed with it: a GPU texture left on the FloatTexture would outlive the
    /// device, and on D3D12 keep a lost device alive so no new one can be made).</summary>
    GpuTexture FloatTextureOnGpu(FloatTexture t)
    {
        if (floatTextures.TryGetValue(t, out var had) && had.version == t.version) return had.tex;
        using var _ = textureZone.Begin();
        int n = t.width * t.height;
        var bytes = System.Buffers.ArrayPool<byte>.Shared.Rent(n * 8);   // heights again after each sculpt: not a new array
        var halves = MemoryMarshal.Cast<byte, Half>(bytes.AsSpan(0, n * 8));
        halves.Clear();
        for (int i = 0; i < n; i++) { halves[i * 4] = (Half)t.values[i]; halves[i * 4 + 3] = Half.One; }
        GpuTexture tex;
        try { tex = Device.CreateTexture(t.width, t.height, GpuFormat.Rgba16F, bytes.AsSpan(0, n * 8), "heights"); }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(bytes); }
        Retire(had.tex);
        floatTextures[t] = (tex, t.version);
        return tex;
    }

    /// <summary>A render texture a blit writes: one target of the renderer's own, made at its size.</summary>
    GpuTexture BlitTarget(RenderTexture rt)
    {
        if (blitTargets.TryGetValue(rt, out var t) && t.Width == rt.width && t.Height == rt.height) return t;
        var made = Device.CreateTarget(rt.width, rt.height, GpuFormat.Rgba16F, sampled: true, rt.name);
        if (t != null) { freshTargets.Remove(t); Retire(t); }   // this frame's fog may be drawn from it
        blitTargets[rt] = t = made;
        freshTargets.Add(t);   // cleared before it's first read (Unity's new render textures are black)
        return t;
    }

    GpuTexture FogTexture(Material m, int id, out bool found)
    {
        found = false;
        if (!m.textures.TryGetValue(id, out var t) || t == null) return whiteTexture;
        found = true;
        if (t is FloatTexture f) return FloatTextureOnGpu(f);
        if (t is Texture2D t2) return LinearTexture(t2);
        if (t is RenderTexture rt && blitTargets.TryGetValue(rt, out var g)) return g;
        found = false;
        return whiteTexture;
    }

    static Vector4 Value(Material m, int id) => m.values.TryGetValue(id, out var v) ? v : default;

    /// <summary>The fog's values for this frame, once the view is known (the draw's own, jittered).</summary>
    void PrepareGroundFog(in Matrix4x4 drawViewProjection, in Matrix4x4 projection)
    {
        GroundFogDrawn = groundFog != null && builtFog;
        if (!GroundFogDrawn) return;
        var m = groundFog;
        Matrix4x4.Invert(drawViewProjection, out groundFogData.InverseViewProjection);
        fogHeights = FogTexture(m, FogHeightmapId, out bool heights);
        fogMist = FogTexture(m, FogMistMapId, out _);
        fogNoise = FogTexture(m, FogNoiseId, out _);
        fogSim = FogTexture(m, FogSimId, out bool sim);
        groundFogData.TerrainPos = Value(m, FogTerrainPosId);
        if (!heights) groundFogData.TerrainPos.W = 0;   // no heights on the GPU: level with the fog's own height
        groundFogData.TerrainSize = Value(m, FogTerrainSizeId);
        groundFogData.MistRect = Value(m, FogMistRectId);
        groundFogData.SimWindow = Value(m, FogSimWindowId);
        if (!sim) groundFogData.SimWindow.W = 0;
        groundFogData.Shape = Value(m, FogShapeId);
        groundFogData.Wisp = Value(m, FogWispId);
        groundFogData.Amounts = Value(m, FogAmountsId);
        var colour = m.values.TryGetValue(FogColourId, out var c) ? c : new Vector4(0.93f, 0.95f, 0.98f, 1);
        groundFogData.Colour = LinearColour(colour);
        groundFogData.Light = Value(m, FogLightId);
        groundFogData.Light2 = Value(m, FogLight2Id);
        groundFogData.Soft = Value(m, FogSoftId);
        groundFogData.Extent = Value(m, FogExtentId);
        // a pixel's angle: 2 / (the projection's y scale × the height in pixels)
        float pixelAngle = 2f / (MathF.Abs(projection.M22) * Math.Max(1, RenderHeight));
        groundFogData.Params = new Vector4(Value(m, FogNoiseSizeId).X, (float)Time.time, pixelAngle, 0);
    }

    void DrawGroundFog(GpuPass pass)
    {
        if (!GroundFogDrawn) return;
        pass.Bind(groundFogPipeline);
        pass.BindFragmentTexture(0, graph.Get(shadowMap), shadowSampler);
        pass.BindFragmentTexture(1, graph.Get(depth), pointSampler);
        pass.BindFragmentTexture(2, fogHeights, linear);
        pass.BindFragmentTexture(3, fogMist, linear);
        pass.BindFragmentTexture(4, fogNoise, repeatSampler);
        pass.BindFragmentTexture(5, fogSim, repeatSampler);
        pass.BindFragmentStorage(0, lightBuffer);
        pass.BindFragmentStorage(1, clusterBuffer);
        pass.BindFragmentStorage(2, clusterIndexBuffer);
        pass.FragmentUniforms(0, frameData);
        pass.FragmentUniforms(1, groundFogData);
        pass.Draw(3);
    }

    /// <summary>A sim step's values from its material, taken when the script asks for the blit.</summary>
    internal static unsafe void SimValues(Material m, ref SimUniforms u)
    {
        u.Window = Value(m, SimWindowId);
        u.Params = Value(m, SimParamsId);
        u.Params2 = Value(m, SimParams2Id);
        u.Params3 = Value(m, SimParams3Id);
        var wind = Value(m, SimWindId);
        u.Wind = new Vector4(wind.X, wind.Y, 0, 0);
        fixed (float* dist = u.Dist, vel = u.DistVel)
        {
            var d = new Span<Vector4>(dist, FogDisturbers);
            var v = new Span<Vector4>(vel, FogDisturbers);
            d.Clear(); v.Clear();
            if (m.arrays.TryGetValue(DistId, out var da) && da is Vector4[] dv) dv.AsSpan(0, Math.Min(dv.Length, FogDisturbers)).CopyTo(d);
            if (m.arrays.TryGetValue(DistVelId, out var va) && va is Vector4[] vv) vv.AsSpan(0, Math.Min(vv.Length, FogDisturbers)).CopyTo(v);
        }
    }

    /// <summary>Whether a sim step resets its window (Bards' _SimParams3.z), and making one do so.</summary>
    internal static bool SimResets(in SimUniforms u) => u.Params3.Z > 0.5f;
    internal static void SimReset(ref SimUniforms u) => u.Params3.Z = 1;

    /// <summary>This frame's blits (Bards' fog motion), each its own small pass, before the scene's.</summary>
    unsafe void RunBlits(GpuFrame frame)
    {
        // targets of render textures let go
        foreach (var rt in blitTargets.Keys) if (!rt.created) releasedTargets.Add(rt);
        for (int i = 0; i < releasedTargets.Count; i++)
        {
            var gone = blitTargets[releasedTargets[i]];
            freshTargets.Remove(gone); Retire(gone); blitTargets.Remove(releasedTargets[i]);
        }
        releasedTargets.Clear();

        var blits = Graphics.Blits;
        BlitsRun = 0;
        for (int i = 0; i < blits.Length; i++)
        {
            ref readonly var b = ref blits[i];
            if (b.Dest == null || ReferenceEquals(b.Source, b.Dest)) continue;
            var dst = BlitTarget(b.Dest);
            var src = b.Source is RenderTexture rs ? BlitTarget(rs) : b.Source is Texture2D t2 ? LinearTexture(t2) : whiteTexture;
            if (freshTargets.Remove(src)) { frame.BeginPass(new ColorTarget { Texture = src }, default); frame.EndPass(); }
            freshTargets.Remove(dst);
            simData = b.Values;
            simData.Wind.Z = 1f / Math.Max(1, src.Width); simData.Wind.W = 1f / Math.Max(1, src.Height);
            var pass = frame.BeginPass(new ColorTarget { Texture = dst }, default);
            pass.Bind(fogSimPipeline);
            pass.BindFragmentTexture(0, src, repeatSampler);
            pass.FragmentUniforms(0, simData);
            pass.Draw(3);
            frame.EndPass();
            b.Dest.updateCount++;
            BlitsRun++;
        }
        Graphics.BlitsRan();
    }
}
