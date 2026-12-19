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
    GpuTexture atlas;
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
        atlas = MakeAtlas(font);
        sampler = device.CreateSampler(linear: true, clamp: true);
        buffer = device.CreateBuffer(BufferUsage.Vertex, 6 * 4096 * UiVertex.Stride, "ui vertices");
    }

    GpuTexture MakeAtlas(UiFont font)
    {
        if (font != null) return device.CreateTexture(font.AtlasSize, font.AtlasSize, GpuFormat.R8, font.Atlas, "ui atlas");
        var a = new byte[512 * 512];
        for (int y = 0; y < 4; y++) for (int x = 0; x < 4; x++) a[y * 512 + x] = 255;
        return device.CreateTexture(512, 512, GpuFormat.R8, a, "ui atlas");
    }

    /// <summary>Swaps in a font baked for a new scale or theme (load time, never per frame).</summary>
    public void SetFont(UiFont font, float scale)
    {
        device.WaitIdle();
        atlas.Dispose();
        atlas = MakeAtlas(font);
        Canvas.SetFont(font, scale);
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
        // the canvas is in points: the shader maps them over the whole target, and clips are scaled to pixels
        float s = Canvas.Scale;
        pass.VertexUniforms(0, new Vector4(width / s, height / s, 0, 0));
        foreach (ref readonly var b in Canvas.Batches)
        {
            if (b.Count == 0) continue;
            int x = (int)MathF.Max(0, MathF.Floor(b.Clip.X * s)), y = (int)MathF.Max(0, MathF.Floor(b.Clip.Y * s));
            int r = (int)MathF.Min(width, MathF.Ceiling(b.Clip.Right * s)), btm = (int)MathF.Min(height, MathF.Ceiling(b.Clip.Bottom * s));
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
