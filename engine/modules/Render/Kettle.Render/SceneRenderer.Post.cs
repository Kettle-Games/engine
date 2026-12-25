using System.Numerics;
using System.Runtime.InteropServices;
using Kettle.Platform;

namespace Kettle.Render;

// Post-processing: volumes blended at the camera, then bloom and depth of field (their passes are in the graph only
// while something uses them and the quality allows), and the composite that grades, tonemaps and dithers.
public sealed partial class SceneRenderer
{
    /// <summary>Most bloom levels (each half the size of the one before, from half the screen). 0: never bloom.</summary>
    public int BloomLevels = 6;
    /// <summary>Whether depth of field may run.</summary>
    public bool AllowDepthOfField = true;

    /// <summary>The post-processing settings this frame, after blending the scene's volumes at the camera.</summary>
    public PostSettings Post => post;

    PostSettings post = PostSettings.Default;
    Volume[] volumes = new Volume[8];
    Matrix4x4[] volumeWorlds = new Matrix4x4[8];
    int volumeCount;
    int builtBloom = -1; bool builtDof;
    float clipNear = 0.1f, clipFar = 1000;

    GpuPipeline postPipeline, bloomPipeline, dofPipeline;
    GpuSampler pointSampler;
    RenderGraph.Handle[] bloomDown = Array.Empty<RenderGraph.Handle>(), bloomUp = Array.Empty<RenderGraph.Handle>();
    RenderGraph.Handle dofCoc = RenderGraph.Handle.None, dofH = RenderGraph.Handle.None, dofV = RenderGraph.Handle.None;

    [StructLayout(LayoutKind.Sequential)] struct PostData { public Vector4 Grade, Filter, SplitShadows, SplitHighlights, BloomTint, VignetteColor, VignetteShape, Dof, DofRange; }
    [StructLayout(LayoutKind.Sequential)] struct BloomData { public Vector4 Params, Texel; }
    [StructLayout(LayoutKind.Sequential)] struct DofData { public Vector4 Params, Clip, Texel; }

    PostData postData;

    void CreatePostPipelines()
    {
        var d = Device;
        using (var vs = d.CreateShader(Shaders("post", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain"))
        using (var ps = d.CreateShader(Shaders("post", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 4, uniformBuffers: 1))
            postPipeline = Pipeline(new PipelineDesc { Name = "post", Vertex = vs, Fragment = ps, Color = GpuFormat.Rgba8Srgb });
        using (var vs = d.CreateShader(Shaders("bloom", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain"))
        using (var ps = d.CreateShader(Shaders("bloom", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 2, uniformBuffers: 1))
            bloomPipeline = Pipeline(new PipelineDesc { Name = "bloom", Vertex = vs, Fragment = ps, Color = GpuFormat.Rgba16F });
        using (var vs = d.CreateShader(Shaders("dof", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain"))
        using (var ps = d.CreateShader(Shaders("dof", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 2, uniformBuffers: 1))
            dofPipeline = Pipeline(new PipelineDesc { Name = "dof", Vertex = vs, Fragment = ps, Color = GpuFormat.Rgba16F });
        pointSampler = d.CreateSampler(linear: false);
    }

    void DisposePost()
    {
        Release(postPipeline); Release(bloomPipeline); Release(dofPipeline); pointSampler.Dispose();
    }

    /// <summary>The frame's passes for these effects: shadows, forward, then bloom and depth of field when on, the
    /// composite and the overlay. Made again only when which effects run changes (a volume or the quality).</summary>
    void BuildGraph(int bloomLevels, bool dof, bool taa)
    {
        if (graph != null) { Device.WaitIdle(); graph.Dispose(); }
        bloomLevels = Math.Max(0, bloomLevels);
        builtBloom = -1;   // until it's whole: a texture that can't be made leaves a graph to make again, not to draw with
        builtDof = dof; builtOutput = ActiveOutput;
        graph = new RenderGraph(Device);
        builtScale = ClampedScale;
        hdr = graph.Scaled("hdr", GpuFormat.Rgba16F);
        depth = graph.Scaled("depth", GpuFormat.Depth32F);
        output = graph.Import("output", Output);
        bool hdrScreen = builtOutput != DisplayOutput.Sdr;
        shadowMap = graph.Texture("shadows", GpuFormat.Depth32F, ShadowAtlasSize, ShadowAtlasSize);
        graph.AddPass("shadows").WritesDepth(shadowMap).Execute(DrawShadows);
        forward = graph.AddPass("forward").Reads(shadowMap).Writes(hdr).WritesDepth(depth).Execute(DrawForward);
        // Bards' ground fog over the opaque scene: it reads the depth
        builtFog = groundFog != null;
        // Bards' water after the opaque scene, looking through a copy of it; the see-through draws then follow it
        builtWater = waterCount > 0;
        if (builtWater)
        {
            waterScene = graph.Scaled("water-scene", GpuFormat.Rgba16F);
            graph.AddPass("water-copy").Reads(hdr).Writes(waterScene).Execute(DrawWaterCopy);
            graph.AddPass("water").Reads(waterScene).Reads(depth).Reads(shadowMap).Writes(hdr, load: true).Execute(DrawWater);
            graph.AddPass("see-through").Writes(hdr, load: true).WritesDepth(depth, load: true).Execute(DrawSeeThrough);
        }
        else waterScene = RenderGraph.Handle.None;
        if (builtFog) graph.AddPass("ground-fog").Reads(depth).Reads(shadowMap).Writes(hdr, load: true).Execute(DrawGroundFog);
        var scene = sceneColor = AddTaaPasses(taa);

        if (dof)
        {
            dofCoc = graph.Scaled("dof-coc", GpuFormat.Rgba16F, 2);
            dofH = graph.Scaled("dof-across", GpuFormat.Rgba16F, 2);
            dofV = graph.Scaled("dof-down", GpuFormat.Rgba16F, 2);
            graph.AddPass("dof-coc").Reads(scene).Reads(depth).Writes(dofCoc).Execute(p => DrawDof(p, scene, depth, 0));
            graph.AddPass("dof-across").Reads(dofCoc).Writes(dofH).Execute(p => DrawDof(p, dofCoc, depth, 1));
            graph.AddPass("dof-down").Reads(dofH).Writes(dofV).Execute(p => DrawDof(p, dofH, depth, 2));
        }
        else dofCoc = dofH = dofV = RenderGraph.Handle.None;
        if (bloomLevels > 0)
        {
            bloomDown = new RenderGraph.Handle[bloomLevels];
            bloomUp = new RenderGraph.Handle[Math.Max(0, bloomLevels - 1)];
            for (int i = 0; i < bloomLevels; i++) bloomDown[i] = graph.Scaled($"bloom-{i}", GpuFormat.Rgba16F, 2 << i);
            for (int i = 0; i < bloomUp.Length; i++) bloomUp[i] = graph.Scaled($"bloom-up-{i}", GpuFormat.Rgba16F, 2 << i);
            graph.AddPass("bloom-0").Reads(scene).Writes(bloomDown[0]).Execute(p => DrawBloom(p, scene, scene, 0));
            for (int i = 1; i < bloomLevels; i++)
            {
                var from = bloomDown[i - 1];
                graph.AddPass($"bloom-{i}").Reads(from).Writes(bloomDown[i]).Execute(p => DrawBloom(p, from, from, 1));
            }
            for (int i = bloomUp.Length - 1; i >= 0; i--)
            {
                var below = i + 1 < bloomUp.Length ? bloomUp[i + 1] : bloomDown[i + 1];
                var here = bloomDown[i];
                graph.AddPass($"bloom-up-{i}").Reads(below).Reads(here).Writes(bloomUp[i]).Execute(p => DrawBloom(p, below, here, 2));
            }
        }
        else bloomDown = bloomUp = Array.Empty<RenderGraph.Handle>();

        var bloomTop = bloomUp.Length > 0 ? bloomUp[0] : bloomDown.Length > 0 ? bloomDown[0] : RenderGraph.Handle.None;
        var composite = graph.AddPass("post").Reads(scene);
        if (bloomTop.Valid) composite.Reads(bloomTop);
        if (dofV.Valid) composite.Reads(dofV).Reads(depth);
        else if (forTexture) composite.Reads(depth);   // where the scene drew, for a see-through background's alpha
        if (hdrScreen)
        {
            ldr = upscaled = RenderGraph.Handle.None;
            composite.Writes(AddHdrPasses()).Execute(p => DrawPost(p, bloomTop, dofV));
            result = hdrOutput;
        }
        else
        {
            picture = uiLayer = hdrOutput = RenderGraph.Handle.None;
            composite.Writes(AddUpscalePasses(builtScale < 1)).Execute(p => DrawPost(p, bloomTop, dofV));
            var blurred = AddBackdropPasses(output);
            overlayFormat = Output?.Format ?? GpuFormat.Rgba8Srgb;
            var overlay = graph.AddPass("overlay").Writes(output, load: true).Execute(DrawOverlay);
            if (blurred.Valid) overlay.Reads(blurred);
            result = output;
        }
        CompileGraph();
        builtBloom = bloomLevels;
    }

    /// <summary>Gathered while walking the scene.</summary>
    void AddVolume(Volume v, in Matrix4x4 world)
    {
        if (volumeCount == volumes.Length)
        {
            Array.Resize(ref volumes, volumes.Length * 2);
            Array.Resize(ref volumeWorlds, volumeWorlds.Length * 2);
        }
        volumes[volumeCount] = v; volumeWorlds[volumeCount] = world; volumeCount++;
    }

    /// <summary>Blends the volumes at the eye, sets the frame's fog and the composite's settings, and changes the
    /// graph if an effect started or stopped.</summary>
    void PreparePost(Vector3 eye)
    {
        post = VolumeStack.Blend(volumes, volumeWorlds, volumeCount, eye);
        Array.Clear(volumes, 0, volumeCount);
        volumeCount = 0;

        int wantBloom = post.BloomOn ? Math.Clamp(BloomLevels, 0, 8) : 0;
        // levels no smaller than a few pixels
        while (wantBloom > 1 && Math.Min(RenderWidth, RenderHeight) >> wantBloom < 4) wantBloom--;
        bool wantDof = post.DofOn && AllowDepthOfField;
        if (wantBloom != builtBloom || wantDof != builtDof || TemporalAntialiasing != builtTaa || ClampedScale != builtScale || ActiveOutput != builtOutput || WantBackdrop != builtBackdrop
            || (groundFog != null) != builtFog || (waterCount > 0) != builtWater)
            BuildGraph(wantBloom, wantDof, TemporalAntialiasing);

        if (post.Fog != 0 && post.FogAmount > 0)
        {
            frameData.FogColor = new Vector4(post.FogColor, Math.Clamp(post.FogAmount, 0, 1));
            frameData.FogParams = new Vector4((float)post.Fog, post.FogStart, post.FogEnd, post.FogDensity);
        }

        var wb = WhiteBalance(post.Temperature, post.Tint);
        postData.Grade = new Vector4(Exposure * MathF.Pow(2, post.PostExposure), 1 + post.Contrast / 100, Math.Max(0, 1 + post.Saturation / 100), post.HueShift / 360);
        postData.Filter = new Vector4(post.ColorFilter * wb, (float)post.Tonemapping);
        postData.SplitShadows = new Vector4(post.SplitShadows, Math.Clamp(post.SplitBalance / 100, -1, 1));
        postData.SplitHighlights = new Vector4(post.SplitHighlights, post.SplitOn ? 1 : 0);
        postData.BloomTint = new Vector4(post.BloomTint * post.BloomIntensity, builtBloom > 0 ? 1 : 0);
        postData.VignetteColor = new Vector4(post.VignetteColor, Math.Max(0, post.VignetteIntensity) * 3);
        postData.VignetteShape = new Vector4(post.VignetteCenter, Math.Clamp(post.VignetteSmoothness, 0.01f, 1), HdrTop);
        // a still dither (a moving one shimmers without temporal filtering)
        postData.Dof = new Vector4(builtDof ? 1 : 0, 0, builtScale < 1 && builtOutput == DisplayOutput.Sdr ? 1 : 0, clearAlpha);
        postData.DofRange = new Vector4(clipNear, clipFar, post.DofStart, post.DofEnd);
    }

    /// <summary>Per-channel gains for a colour temperature and tint (each -100 to 100; warmer and more magenta
    /// upwards): the white of a lamp that much warmer than daylight, kept at the same brightness.</summary>
    internal static Vector3 WhiteBalance(float temperature, float tint)
    {
        if (temperature == 0 && tint == 0) return Vector3.One;
        var g = Kelvin(6500 - Math.Clamp(temperature, -100, 100) * 35) / Kelvin(6500);
        g.Y *= 1 - Math.Clamp(tint, -100, 100) / 100 * 0.3f;
        float l = 0.2126f * g.X + 0.7152f * g.Y + 0.0722f * g.Z;
        return g / MathF.Max(l, 1e-4f);
    }

    /// <summary>A black body's colour (Tanner Helland's fit), linear.</summary>
    static Vector3 Kelvin(float k)
    {
        float t = k / 100;
        float r = t <= 66 ? 255 : 329.698727446f * MathF.Pow(t - 60, -0.1332047592f);
        float g = t <= 66 ? 99.4708025861f * MathF.Log(t) - 161.1195681661f : 288.1221695283f * MathF.Pow(t - 60, -0.0755148492f);
        float b = t >= 66 ? 255 : t <= 19 ? 0 : 138.5177312231f * MathF.Log(t - 10) - 305.0447927307f;
        return new Vector3(ToLinear(Math.Clamp(r, 1, 255) / 255), ToLinear(Math.Clamp(g, 1, 255) / 255), ToLinear(Math.Clamp(b, 1, 255) / 255));
    }

    void DrawBloom(GpuPass pass, RenderGraph.Handle source, RenderGraph.Handle above, int mode)
    {
        pass.Bind(bloomPipeline);
        pass.BindFragmentTexture(0, graph.Get(source), linear);
        pass.BindFragmentTexture(1, graph.Get(above), linear);
        var (w, h) = graph.SizeOf(source);
        // URP's threshold is authored in gamma space
        float threshold = MathF.Pow(Math.Max(0, post.BloomThreshold), 2.2f);
        float scatter = 0.05f + 0.9f * Math.Clamp(post.BloomScatter, 0, 1);
        pass.FragmentUniforms(0, new BloomData { Params = new Vector4(threshold, MathF.Max(threshold * 0.5f, 1e-3f), scatter, mode), Texel = new Vector4(1f / w, 1f / h, 0, 0) });
        pass.Draw(3);
    }

    void DrawDof(GpuPass pass, RenderGraph.Handle source, RenderGraph.Handle depthTex, int mode)
    {
        pass.Bind(dofPipeline);
        pass.BindFragmentTexture(0, graph.Get(source), linear);
        pass.BindFragmentTexture(1, graph.Get(depthTex), pointSampler);
        var (w, h) = graph.SizeOf(source);
        pass.FragmentUniforms(0, new DofData
        {
            Params = new Vector4(post.DofStart, post.DofEnd, Math.Clamp(post.DofRadius, 0, 1.5f), mode),
            Clip = new Vector4(clipNear, clipFar, 0, 0),
            Texel = new Vector4(1f / w, 1f / h, 0, 0),
        });
        pass.Draw(3);
    }

    void DrawPost(GpuPass pass, RenderGraph.Handle bloomTop, RenderGraph.Handle dofResult)
    {
        pass.Bind(builtOutput != DisplayOutput.Sdr ? postHdrPipeline : builtScale < 1 ? postLdrPipeline : postPipeline);
        var h = graph.Get(sceneColor);
        pass.BindFragmentTexture(0, h, linear);
        pass.BindFragmentTexture(1, bloomTop.Valid ? graph.Get(bloomTop) : h, linear);
        pass.BindFragmentTexture(2, dofResult.Valid ? graph.Get(dofResult) : h, linear);
        // the depth matters with depth of field, and to a camera's texture (what's background); otherwise any texture
        pass.BindFragmentTexture(3, dofResult.Valid || forTexture ? graph.Get(depth) : h, pointSampler);
        pass.FragmentUniforms(0, postData);
        pass.Draw(3);
    }
}
