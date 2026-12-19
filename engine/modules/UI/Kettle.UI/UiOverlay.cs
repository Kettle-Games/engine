using System.Numerics;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.UI;

/// <summary>Draws a <see cref="UiCanvas"/> over the renderer's picture (the renderer's overlay pass).</summary>
public sealed class UiOverlay : IOverlay, IDisposable
{
    public readonly UiCanvas Canvas;
    readonly GpuDevice device;
    readonly GpuPipeline pipeline;
    readonly GpuTexture atlas;
    readonly GpuSampler sampler;
    GpuBuffer buffer;

    public UiOverlay(GpuDevice device, Func<string, ShaderStage, byte[]> shaders, UiFont font)
    {
        this.device = device;
        Canvas = new UiCanvas(font);
        using (var vs = device.CreateShader(shaders("ui", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain", uniformBuffers: 1))
        using (var ps = device.CreateShader(shaders("ui", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 1))
            pipeline = device.CreatePipeline(new PipelineDesc
            {
                Name = "ui", Vertex = vs, Fragment = ps,
                Attributes = new[] { new VertexAttribute(0, VertexFormat.Float2, 0), new VertexAttribute(1, VertexFormat.Float2, 8), new VertexAttribute(2, VertexFormat.Float4, 16) },
                Stride = UiVertex.Stride, Color = GpuFormat.Rgba8Srgb, Blend = Kettle.Platform.BlendMode.Alpha, Cull = CullMode.None,
            });
        var pixels = font?.Atlas ?? WhiteAtlas();
        atlas = device.CreateTexture(UiFont.AtlasSize, UiFont.AtlasSize, GpuFormat.R8, pixels, "ui atlas");
        sampler = device.CreateSampler(linear: true, clamp: true);
        buffer = device.CreateBuffer(BufferUsage.Vertex, 6 * 4096 * UiVertex.Stride, "ui vertices");
    }

    static byte[] WhiteAtlas()
    {
        var a = new byte[UiFont.AtlasSize * UiFont.AtlasSize];
        for (int y = 0; y < 4; y++) for (int x = 0; x < 4; x++) a[y * UiFont.AtlasSize + x] = 255;
        return a;
    }

    public void Upload(GpuFrame frame)
    {
        var v = Canvas.Vertices;
        if (v.Length == 0) return;
        if (v.Length * UiVertex.Stride > buffer.Size)
        {
            device.WaitIdle();
            buffer.Dispose();
            buffer = device.CreateBuffer(BufferUsage.Vertex, v.Length * 2 * UiVertex.Stride, "ui vertices");
        }
        frame.Upload(buffer, v);
    }

    public void Draw(GpuPass pass, int width, int height)
    {
        if (Canvas.Vertices.Length == 0) return;
        pass.Bind(pipeline);
        pass.BindVertices(buffer);
        pass.BindFragmentTexture(0, atlas, sampler);
        pass.VertexUniforms(0, new Vector4(width, height, 0, 0));
        foreach (ref readonly var b in Canvas.Batches)
        {
            if (b.Count == 0) continue;
            int x = (int)MathF.Max(0, b.Clip.X), y = (int)MathF.Max(0, b.Clip.Y);
            int r = (int)MathF.Min(width, MathF.Ceiling(b.Clip.Right)), btm = (int)MathF.Min(height, MathF.Ceiling(b.Clip.Bottom));
            if (r <= x || btm <= y) continue;
            pass.Scissor(x, y, r - x, btm - y);
            pass.Draw(b.Count, b.First);
        }
        pass.Scissor(0, 0, width, height);
    }

    public void Dispose()
    {
        buffer.Dispose();
        atlas.Dispose();
        sampler.Dispose();
        pipeline.Dispose();
    }
}
