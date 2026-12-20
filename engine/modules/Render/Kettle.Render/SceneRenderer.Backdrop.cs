using System.Numerics;
using System.Runtime.InteropServices;
using Kettle.Platform;

namespace Kettle.Render;

/// <summary>An overlay that draws frosted glass: while it wants one, the renderer keeps a quarter-size blurred copy
/// of the finished picture (before the overlay) and hands it over each frame before <see cref="IOverlay.Draw"/>.</summary>
public interface IBackdropOverlay : IOverlay
{
    bool WantsBackdrop { get; }
    /// <summary>The blurred picture: linear colour (sampling gives what the screen shows, before the overlay), a
    /// quarter of the output's size, rows top to bottom; with a linear, clamped sampler.</summary>
    void SetBackdrop(GpuTexture blurred, GpuSampler sampler);
}

// The backdrop: shrink the picture to a quarter, blur it across and down (backdrop.hlsl)
public sealed partial class SceneRenderer
{
    GpuPipeline backdropPipeline;
    RenderGraph.Handle backdropSmall = RenderGraph.Handle.None, backdropAcross = RenderGraph.Handle.None, backdrop = RenderGraph.Handle.None;
    bool builtBackdrop;

    [StructLayout(LayoutKind.Sequential)] struct BackdropData { public Vector4 Params; }

    /// <summary>The blurred copy of last frame's picture (null when no overlay wants one).</summary>
    public GpuTexture Backdrop => backdrop.Valid ? graph.Get(backdrop) : null;

    bool WantBackdrop => Overlay is IBackdropOverlay { WantsBackdrop: true } || glassWanted;

    void CreateBackdropPipeline()
    {
        using var vs = Device.CreateShader(Shaders("backdrop", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain");
        using var ps = Device.CreateShader(Shaders("backdrop", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 1, uniformBuffers: 1);
        backdropPipeline = Device.CreatePipeline(new PipelineDesc { Name = "backdrop", Vertex = vs, Fragment = ps, Color = GpuFormat.Rgba16F });
    }

    /// <summary>Adds the blur of <paramref name="source"/> (the picture before the overlay) to the graph, when an
    /// overlay wants it; returns the blurred texture for the overlay pass to read (None otherwise).</summary>
    RenderGraph.Handle AddBackdropPasses(RenderGraph.Handle source)
    {
        builtBackdrop = WantBackdrop;
        if (!builtBackdrop) return backdropSmall = backdropAcross = backdrop = RenderGraph.Handle.None;
        int w = Math.Max(1, (Width + 3) / 4), h = Math.Max(1, (Height + 3) / 4);
        backdropSmall = graph.Texture("backdrop-small", GpuFormat.Rgba16F, w, h);
        backdropAcross = graph.Texture("backdrop-across", GpuFormat.Rgba16F, w, h);
        backdrop = graph.Texture("backdrop", GpuFormat.Rgba16F, w, h);
        var small = backdropSmall; var across = backdropAcross; var blurred = backdrop;
        graph.AddPass("backdrop-small").Reads(source).Writes(small).Execute(p => DrawBackdrop(p, source, 0));
        graph.AddPass("backdrop-across").Reads(small).Writes(across).Execute(p => DrawBackdrop(p, small, 1));
        graph.AddPass("backdrop").Reads(across).Writes(blurred).Execute(p => DrawBackdrop(p, across, 2));
        return blurred;
    }

    void DrawBackdrop(GpuPass pass, RenderGraph.Handle source, int mode)
    {
        pass.Bind(backdropPipeline);
        pass.BindFragmentTexture(0, graph.Get(source), linear);
        var (w, h) = graph.SizeOf(source);
        pass.FragmentUniforms(0, new BackdropData { Params = new Vector4(mode, 0, 1f / w, 1f / h) });
        pass.Draw(3);
    }

    void DisposeBackdrop() => backdropPipeline?.Dispose();
}
