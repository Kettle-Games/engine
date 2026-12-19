using System.Numerics;
using System.Runtime.InteropServices;
using Kettle.Platform;

namespace Kettle.Render;

// Render scale: the scene is drawn smaller than the output and AMD FSR 1 brings it up (EASU, then RCAS sharpening),
// after post-processing so the composite, bloom and blur run at the small size too. The UI overlay is drawn at the
// output's size, sharp.
public sealed partial class SceneRenderer
{
    /// <summary>The scene's size against the output's, 0.5 to 1 (1: no upscaling). FSR's presets: 0.77 ultra quality,
    /// 0.67 quality, 0.59 balanced, 0.5 performance. A change takes effect on the next frame.</summary>
    public float RenderScale = 1;
    /// <summary>RCAS sharpening after upscaling, in stops below the most (0: sharpest). AMD suggests 0.2; at 1, EASU
    /// and RCAS together come out as sharp as the full-size picture in render-fsr, without the overshoot.</summary>
    public float Sharpness = 1;

    float builtScale = 1;
    float ClampedScale => RenderScale >= 0.999f ? 1 : Math.Clamp(RenderScale, 0.5f, 1);
    /// <summary>The size the scene is drawn at.</summary>
    public int RenderWidth => Math.Max(1, (int)MathF.Round(Width * builtScale));
    public int RenderHeight => Math.Max(1, (int)MathF.Round(Height * builtScale));

    GpuPipeline postLdrPipeline, easuPipeline, rcasPipeline;
    RenderGraph.Handle ldr = RenderGraph.Handle.None, upscaled = RenderGraph.Handle.None;

    [StructLayout(LayoutKind.Sequential)] struct EasuData { public Vector4 Con0, Con1, Con2, Con3; }
    [StructLayout(LayoutKind.Sequential)] struct RcasData { public Vector4 Con; }

    void CreateUpscalePipelines()
    {
        var d = Device;
        using (var vs = d.CreateShader(Shaders("post", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain"))
        using (var ps = d.CreateShader(Shaders("post", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 4, uniformBuffers: 1))
            postLdrPipeline = d.CreatePipeline(new PipelineDesc { Name = "post-ldr", Vertex = vs, Fragment = ps, Color = GpuFormat.Rgba8 });
        using (var vs = d.CreateShader(Shaders("easu", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain"))
        using (var ps = d.CreateShader(Shaders("easu", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 1, uniformBuffers: 1))
            easuPipeline = d.CreatePipeline(new PipelineDesc { Name = "easu", Vertex = vs, Fragment = ps, Color = GpuFormat.Rgba8 });
        using (var vs = d.CreateShader(Shaders("rcas", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain"))
        using (var ps = d.CreateShader(Shaders("rcas", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 1, uniformBuffers: 1))
            rcasPipeline = d.CreatePipeline(new PipelineDesc { Name = "rcas", Vertex = vs, Fragment = ps, Color = GpuFormat.Rgba8Srgb });
    }

    void DisposeUpscale()
    {
        postLdrPipeline.Dispose(); easuPipeline.Dispose(); rcasPipeline.Dispose();
    }

    void CompileGraph() => graph.Compile(output, Width, Height, RenderWidth, RenderHeight);

    /// <summary>With upscaling, the composite writes a small 8-bit picture that EASU and RCAS bring to the output;
    /// returns what the composite should write.</summary>
    RenderGraph.Handle AddUpscalePasses(bool upscale)
    {
        if (!upscale) { ldr = upscaled = RenderGraph.Handle.None; return output; }
        ldr = graph.Scaled("ldr", GpuFormat.Rgba8);
        upscaled = graph.Texture("upscaled", GpuFormat.Rgba8);
        graph.AddPass("easu").Reads(ldr).Writes(upscaled).Execute(DrawEasu);
        graph.AddPass("rcas").Reads(upscaled).Writes(output).Execute(DrawRcas);
        return ldr;
    }

    void DrawEasu(GpuPass pass)
    {
        float inW = RenderWidth, inH = RenderHeight, outW = Width, outH = Height;
        pass.Bind(easuPipeline);
        pass.BindFragmentTexture(0, graph.Get(ldr), linear);
        pass.FragmentUniforms(0, new EasuData
        {
            Con0 = new Vector4(inW / outW, inH / outH, 0.5f * inW / outW - 0.5f, 0.5f * inH / outH - 0.5f),
            Con1 = new Vector4(1 / inW, 1 / inH, 1 / inW, -1 / inH),
            Con2 = new Vector4(-1 / inW, 2 / inH, 1 / inW, 2 / inH),
            Con3 = new Vector4(0, 4 / inH, 0, 0),
        });
        pass.Draw(3);
    }

    void DrawRcas(GpuPass pass)
    {
        pass.Bind(rcasPipeline);
        pass.BindFragmentTexture(0, graph.Get(upscaled), pointSampler);
        pass.FragmentUniforms(0, new RcasData { Con = new Vector4(MathF.Pow(2, -Math.Max(0, Sharpness)), 0, Width - 1, Height - 1) });
        pass.Draw(3);
    }
}
