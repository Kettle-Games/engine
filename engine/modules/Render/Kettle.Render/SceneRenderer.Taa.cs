using System.Numerics;
using System.Runtime.InteropServices;
using Kettle.Platform;

namespace Kettle.Render;

// Temporal antialiasing: a jittered projection each frame, and a pass that blends the frame into a history kept
// between frames (an imported texture the graph never frees), reprojected by depth.
public sealed partial class SceneRenderer
{
    /// <summary>Temporal antialiasing (the tiers above low turn it on). A change takes effect on the next frame.</summary>
    public bool TemporalAntialiasing;
    /// <summary>How much of each new frame goes into the picture (lower: smoother, slower to react).</summary>
    public float TemporalBlend = 0.1f;
    /// <summary>How far the history may stray from the colours round each pixel now, in standard deviations (and
    /// never past their range). Wider: smoother edges, more risk of trails behind moving things.</summary>
    public float TemporalClamp = 1.25f;

    GpuPipeline taaPipeline, copyPipeline;
    GpuTexture taaHistory;
    RenderGraph.Handle taaOut = RenderGraph.Handle.None, historyHandle = RenderGraph.Handle.None, sceneColor;
    bool builtTaa, historyValid;
    int taaFrame;
    Vector2 jitter;                       // this frame's offset, in pixels
    Matrix4x4 unjittered, previousUnjittered;

    /// <summary>The TAA pass's settings this frame.</summary>
    [StructLayout(LayoutKind.Sequential)] struct TaaData { public Matrix4x4 Reproject; public Vector4 Params, Size; }
    TaaData taaData;

    /// <summary>The offsets cycled through, Halton (2, 3): even cover of the pixel in 8 frames.</summary>
    static readonly Vector2[] JitterPattern = MakeJitter(8);

    static Vector2[] MakeJitter(int n)
    {
        static float Halton(int i, int b) { float f = 1, r = 0; while (i > 0) { f /= b; r += f * (i % b); i /= b; } return r; }
        var a = new Vector2[n];
        for (int i = 0; i < n; i++) a[i] = new Vector2(Halton(i + 1, 2) - 0.5f, Halton(i + 1, 3) - 0.5f);
        return a;
    }

    void CreateTaaPipelines()
    {
        var d = Device;
        using (var vs = d.CreateShader(Shaders("taa", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain"))
        using (var ps = d.CreateShader(Shaders("taa", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 3, uniformBuffers: 1))
            taaPipeline = Pipeline(new PipelineDesc { Name = "taa", Vertex = vs, Fragment = ps, Color = GpuFormat.Rgba16F });
        using (var vs = d.CreateShader(Shaders("copy", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain"))
        using (var ps = d.CreateShader(Shaders("copy", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 1))
            copyPipeline = Pipeline(new PipelineDesc { Name = "copy", Vertex = vs, Fragment = ps, Color = GpuFormat.Rgba16F });
    }

    void DisposeTaa()
    {
        Release(taaPipeline); Release(copyPipeline); taaHistory?.Dispose();
    }

    /// <summary>Forgets the history (a camera cut): the next frame starts fresh.</summary>
    public void ResetHistory() => historyValid = false;

    /// <summary>Adds the TAA passes after the forward pass; returns what later passes should read as the scene.</summary>
    RenderGraph.Handle AddTaaPasses(bool taa)
    {
        builtTaa = taa;
        historyValid = false;
        if (!taa)
        {
            taaHistory?.Dispose(); taaHistory = null;
            taaOut = historyHandle = RenderGraph.Handle.None;
            return hdr;
        }
        if (taaHistory == null || taaHistory.Width != RenderWidth || taaHistory.Height != RenderHeight)
        {
            taaHistory?.Dispose(); taaHistory = null;
            taaHistory = Device.CreateTarget(RenderWidth, RenderHeight, GpuFormat.Rgba16F, sampled: true, name: "taa-history");
        }
        historyHandle = graph.Import("taa-history", taaHistory);
        taaOut = graph.Scaled("taa", GpuFormat.Rgba16F);
        graph.AddPass("taa").Reads(hdr).Reads(depth).Reads(historyHandle).Writes(taaOut).Execute(DrawTaa);
        graph.AddPass("taa-keep").Reads(taaOut).Writes(historyHandle).Keep().Execute(DrawKeepHistory);
        return taaOut;
    }

    /// <summary>Moves the projection by this frame's jitter (when TAA runs) and sets up reprojection.</summary>
    Matrix4x4 Jitter(Matrix4x4 projection)
    {
        if (!builtTaa) { jitter = default; return projection; }
        jitter = JitterPattern[taaFrame++ % JitterPattern.Length];
        // clip x and y move by w × offset: the whole picture shifts by that many pixels
        projection.M31 += jitter.X * 2 / RenderWidth;
        projection.M32 -= jitter.Y * 2 / RenderHeight;
        return projection;
    }

    void PrepareTaa()
    {
        if (!builtTaa) return;
        Matrix4x4.Invert(unjittered, out var inv);
        taaData.Reproject = inv * (historyValid ? previousUnjittered : unjittered);
        taaData.Params = new Vector4(Math.Clamp(TemporalBlend, 0.01f, 1), historyValid ? 1 : 0, TemporalClamp, 0);
        taaData.Size = new Vector4(RenderWidth, RenderHeight, 1f / RenderWidth, 1f / RenderHeight);
        previousUnjittered = unjittered;
    }

    void DrawTaa(GpuPass pass)
    {
        pass.Bind(taaPipeline);
        pass.BindFragmentTexture(0, graph.Get(hdr), linear);
        pass.BindFragmentTexture(1, graph.Get(depth), pointSampler);
        pass.BindFragmentTexture(2, taaHistory, linear);
        pass.FragmentUniforms(0, taaData);
        pass.Draw(3);
    }

    void DrawKeepHistory(GpuPass pass)
    {
        pass.Bind(copyPipeline);
        pass.BindFragmentTexture(0, graph.Get(taaOut), pointSampler);
        pass.Draw(3);
        historyValid = true;
    }
}
