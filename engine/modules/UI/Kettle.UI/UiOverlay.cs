using System.Numerics;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.UI;

/// <summary>Draws a <see cref="UiCanvas"/> over the renderer's picture (the renderer's overlay pass).</summary>
public sealed class UiOverlay : IBackdropOverlay, IDisposable, IPictureAtlas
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
        using (var ps = device.CreateShader(shaders("ui", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 3))
            pipeline = device.CreatePipeline(new PipelineDesc
            {
                Name = "ui", Vertex = vs, Fragment = ps,
                Attributes = new[] { new VertexAttribute(0, VertexFormat.Float2, 0), new VertexAttribute(1, VertexFormat.Float2, 8), new VertexAttribute(2, VertexFormat.Float4, 16) },
                Stride = UiVertex.Stride, Color = GpuFormat.Rgba8Srgb, Blend = Kettle.Platform.BlendMode.Alpha, Cull = CullMode.None,
            });
        atlas = MakeAtlas(font);
        sampler = device.CreateSampler(linear: true, clamp: true);
        buffer = device.CreateBuffer(BufferUsage.Vertex, 6 * 4096 * UiVertex.Stride, "ui vertices");
        pictures = device.CreateTexture(1, 1, GpuFormat.Rgba8Srgb, stackalloc byte[] { 255, 255, 255, 255 }, "ui pictures (none yet)");
        Canvas.PictureAtlas = this;
    }

    // ---- the blurred scene behind glass panels (Frost) ----

    GpuTexture backdrop;
    GpuSampler backdropSampler;

    /// <summary>While the canvas has glass on it, the renderer blurs the picture for it (a theme without glass costs
    /// nothing).</summary>
    public bool WantsBackdrop => Canvas.BackdropQuads > 0;

    /// <summary>The renderer's blur for this frame, handed over just before <see cref="Draw"/>.</summary>
    public void SetBackdrop(GpuTexture blurred, GpuSampler sampler) { backdrop = blurred; backdropSampler = sampler; }

    // ---- pictures: colour tiles (the editor's thumbnails) in one atlas, drawn by quads whose u is 2 or more ----

    /// <summary>A picture tile's side in pixels, and how many tiles the atlas holds.</summary>
    public const int PictureSize = 128, PictureColumns = 8, PictureRows = 8;
    /// <summary>The grey behind an asset's picture (the thumbnail stage's backdrop, and a tile still waiting for one).</summary>
    public static readonly Color PictureBackdrop = new(0.23f, 0.25f, 0.28f);
    public int PictureSlots => PictureColumns * PictureRows;
    /// <summary>Under the square tiles, wide pictures two to a row (<see cref="IPictureAtlas.WideWidth"/> ×
    /// <see cref="IPictureAtlas.WideHeight"/>): the atlas is 1024 × 1600.</summary>
    public const int WideColumns = 2, WideRows = 2;
    public int WideSlots => WideColumns * WideRows;
    const int AtlasW = PictureColumns * PictureSize, AtlasH = PictureRows * PictureSize + WideRows * IPictureAtlas.WideHeight;
    GpuTexture pictures;
    byte[] pictureMirror;          // the whole atlas on the CPU, streamed whole when a tile changes
    bool picturesDirty;

    /// <summary>Puts a picture (RGBA8, sRGB, <see cref="PictureSize"/> square, rows top to bottom) in tile
    /// <paramref name="slot"/>; it reaches the GPU with the next frame's upload. Not per frame: when a picture is made.</summary>
    public void SetPicture(int slot, ReadOnlySpan<byte> rgba)
    {
        if ((uint)slot >= (uint)PictureSlots) throw new ArgumentOutOfRangeException(nameof(slot));
        int row = PictureSize * 4;
        if (rgba.Length < PictureSize * row) throw new ArgumentException($"a picture is {PictureSize}x{PictureSize} RGBA8");
        Put(rgba, slot % PictureColumns * PictureSize, slot / PictureColumns * PictureSize, PictureSize, PictureSize);
    }

    /// <summary>Puts a wide picture (RGBA8, sRGB, <see cref="IPictureAtlas.WideWidth"/> × <see cref="IPictureAtlas.WideHeight"/>)
    /// in wide slot <paramref name="slot"/>; like <see cref="SetPicture"/>, when a picture is made, not per frame.</summary>
    public void SetWidePicture(int slot, ReadOnlySpan<byte> rgba)
    {
        if ((uint)slot >= (uint)WideSlots) throw new ArgumentOutOfRangeException(nameof(slot));
        const int w = IPictureAtlas.WideWidth, h = IPictureAtlas.WideHeight;
        if (rgba.Length < w * h * 4) throw new ArgumentException($"a wide picture is {w}x{h} RGBA8");
        Put(rgba, slot % WideColumns * w, PictureRows * PictureSize + slot / WideColumns * h, w, h);
    }

    void Put(ReadOnlySpan<byte> rgba, int x, int y, int w, int h)
    {
        int stride = AtlasW * 4, row = w * 4;
        bool first = pictureMirror == null;
        pictureMirror ??= new byte[stride * AtlasH];
        for (int j = 0; j < h; j++) rgba.Slice(j * row, row).CopyTo(pictureMirror.AsSpan((y + j) * stride + x * 4, row));
        if (first)
        {
            device.WaitIdle();
            pictures.Dispose();
            pictures = device.CreateTexture(AtlasW, AtlasH, GpuFormat.Rgba8Srgb, pictureMirror, "ui pictures");
        }
        else picturesDirty = true;
    }

    public Rect WidePictureUv(int slot)
    {
        const int w = IPictureAtlas.WideWidth, h = IPictureAtlas.WideHeight;
        float tx = 0.5f / AtlasW, ty = 0.5f / AtlasH;
        float x = slot % WideColumns * w / (float)AtlasW, y = (PictureRows * PictureSize + slot / WideColumns * h) / (float)AtlasH;
        return new Rect(x + tx, y + ty, (float)w / AtlasW - 2 * tx, (float)h / AtlasH - 2 * ty);
    }

    /// <summary>Tile <paramref name="slot"/>'s texture coordinates (0..1 over the atlas, before the shader's +2).</summary>
    public Rect PictureUv(int slot)
    {
        float w = (float)PictureSize / AtlasW, h = (float)PictureSize / AtlasH;
        // half a texel in from the edges, so linear filtering never bleeds a neighbour in
        float tx = 0.5f / AtlasW, ty = 0.5f / AtlasH;
        return new Rect(slot % PictureColumns * w + tx, slot / PictureColumns * h + ty, w - 2 * tx, h - 2 * ty);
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
        // the whole atlas, not the changed tile's rows: UploadRows cycles the texture, and a cycled texture keeps
        // only what was uploaded into it (only while pictures are being made, one a frame at most)
        if (picturesDirty)
        {
            picturesDirty = false;
            frame.UploadRows(pictures, pictureMirror, 0, pictures.Height);
        }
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
        pass.BindFragmentTexture(1, pictures, sampler);
        bool blur = backdrop != null;
        pass.BindFragmentTexture(2, blur ? backdrop : pictures, blur ? backdropSampler : sampler);
        backdrop = null;   // taken afresh each frame (the renderer's graph may have been rebuilt)
        // the canvas is in points: the shader maps them over the whole target, and clips are scaled to pixels
        float s = Canvas.Scale;
        pass.VertexUniforms(0, new Vector4(width / s, height / s, blur ? 1 : 0, 0));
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
        pictures.Dispose();
        sampler.Dispose();
        pipeline.Dispose();
    }
}
