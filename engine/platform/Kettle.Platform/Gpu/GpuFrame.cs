using System.Runtime.InteropServices;

namespace Kettle.Platform;

/// <summary>One frame's command buffer: uploads, then render passes. One object reused every frame (no allocation).</summary>
public sealed unsafe class GpuFrame : IDisposable
{
    readonly GpuBackEnd back;
    bool inPass;

    internal GpuFrame(GpuBackEnd back) { this.back = back; }

    internal void Begin() => back.BeginFrame();

    internal void End() { inPass = false; }

    /// <summary>A frame that threw part-way: its open pass ended and what it recorded submitted, never shown (its
    /// uploads must still happen: their senders have noted them as sent).</summary>
    internal void Abandon()
    {
        bool open = inPass;
        inPass = false;
        back.Abandon(open);
    }

    /// <summary>For measuring only: submits what's recorded so far, waits for the GPU to finish it and goes on in a
    /// new command buffer. Returns the milliseconds from submitting to done: the GPU's time for that work plus the
    /// submit's overhead (SDL's GPU API has no timestamp queries). Stalls the CPU each call.</summary>
    public double SubmitAndWait()
    {
        if (inPass) throw new InvalidOperationException("SubmitAndWait inside a render pass");
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        back.SubmitAndWait();
        return System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    /// <summary>Streams data into a buffer (before any pass that reads it this frame).</summary>
    public void Upload<T>(GpuBuffer buffer, ReadOnlySpan<T> data) where T : unmanaged
    {
        if (inPass) throw new InvalidOperationException("upload outside render passes");
        var bytes = MemoryMarshal.AsBytes(data);
        if (bytes.Length == 0) return;
        Live(buffer.Native, "buffer");
        if (bytes.Length > buffer.Size) throw new ArgumentException($"{bytes.Length} bytes don't fit a {buffer.Size}-byte buffer");
        back.Upload(buffer, bytes, 0, true);
        GpuDevice.Sent(bytes.Length);
    }

    /// <summary>Streams <paramref name="data"/> into elements <paramref name="first"/>.. of a buffer, keeping the rest
    /// (a mesh's changed span). Never cycles the buffer, which would lose the elements not sent.</summary>
    public void UploadPart<T>(GpuBuffer buffer, ReadOnlySpan<T> data, int first) where T : unmanaged
    {
        if (inPass) throw new InvalidOperationException("upload outside render passes");
        uint size = (uint)(data.Length * sizeof(T)), offset = (uint)(first * sizeof(T));
        if (size == 0) return;
        Live(buffer.Native, "buffer");
        if (first < 0 || offset + size > buffer.Size) throw new ArgumentException($"{size} bytes at {offset} don't fit a {buffer.Size}-byte buffer");
        back.Upload(buffer, MemoryMarshal.AsBytes(data), (int)offset, false);
        GpuDevice.Sent((int)size);
    }

    /// <summary>Streams rows [<paramref name="y"/>, y + rows) of a sampled texture (made by
    /// <see cref="GpuDevice.CreateTexture"/>) from <paramref name="pixels"/>, which holds those rows tightly packed.
    /// Before any pass that reads it this frame; the texture's own transfer buffer is cycled, so nothing is allocated.
    /// The rows not uploaded keep what they held, whether or not the GPU is still drawing with the texture.</summary>
    public void UploadRows(GpuTexture texture, ReadOnlySpan<byte> pixels, int y, int rows)
    {
        if (inPass) throw new InvalidOperationException("upload outside render passes");
        if (rows <= 0) return;
        Live(texture.Native, texture.Name);
        if (y < 0 || y + rows > texture.Height) throw new ArgumentOutOfRangeException(nameof(rows), $"rows {y}..{y + rows} of {texture.Height}");
        int size = rows * texture.Width * GpuTexture.BytesPerPixel(texture.Format);
        if (pixels.Length < size) throw new ArgumentException($"texture {texture.Name}: {pixels.Length} bytes for {size}");
        back.UploadRegion(texture, pixels, 0, y, texture.Width, rows);
        GpuDevice.Sent(size);
    }

    /// <summary>As <see cref="UploadRows"/>, for pixels [<paramref name="x"/>, x + <paramref name="w"/>) of those rows
    /// only (a brush's dab), tightly packed in <paramref name="pixels"/>.</summary>
    public void UploadRegion(GpuTexture texture, ReadOnlySpan<byte> pixels, int x, int y, int w, int rows)
    {
        if (inPass) throw new InvalidOperationException("upload outside render passes");
        if (rows <= 0 || w <= 0) return;
        Live(texture.Native, texture.Name);
        if (x < 0 || y < 0 || x + w > texture.Width || y + rows > texture.Height)
            throw new ArgumentOutOfRangeException(nameof(rows), $"pixels {x}..{x + w} of rows {y}..{y + rows} of {texture.Width}x{texture.Height}");
        int size = rows * w * GpuTexture.BytesPerPixel(texture.Format);
        if (pixels.Length < size) throw new ArgumentException($"texture {texture.Name}: {pixels.Length} bytes for {size}");
        back.UploadRegion(texture, pixels, x, y, w, rows);
        GpuDevice.Sent(size);
    }

    public GpuPass BeginPass(in ColorTarget color, in DepthTarget depth)
    {
        if (inPass) throw new InvalidOperationException("a pass is already open");
        if (color.Texture != null) Live(color.Texture.Native, color.Texture.Name);
        if (depth.Texture != null) Live(depth.Texture.Native, depth.Texture.Name);
        back.BeginPass(color, depth);
        inPass = true;
        return new GpuPass(back);
    }

    public void EndPass()
    {
        if (!inPass) return;
        back.EndPass();
        inPass = false;
    }

    /// <summary>A disposed resource given to the driver is a null pointer it reads: an access violation, which ends the
    /// process and nothing can catch. Refused here instead, by name.</summary>
    internal static void Live(nint native, string name) { if (native == 0) throw Gone(name); }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static ObjectDisposedException Gone(string name) => new(name ?? "GPU resource", $"GPU resource {name ?? "(unnamed)"} is used after it was disposed");

    public void Dispose() { }
}

/// <summary>Commands inside a render pass. A struct over the device's back end: nothing allocated.</summary>
public readonly unsafe struct GpuPass
{
    readonly GpuBackEnd back;
    internal GpuPass(GpuBackEnd back) { this.back = back; }

    public void Bind(GpuPipeline p) { GpuFrame.Live(p.Native, p.Name); back.Bind(p); }
    public void BindVertices(GpuBuffer b) { GpuFrame.Live(b.Native, "vertex buffer"); back.BindVertices(b); }
    public void BindIndices(GpuBuffer b) { GpuFrame.Live(b.Native, "index buffer"); back.BindIndices(b); }
    public void BindFragmentTexture(int slot, GpuTexture t, GpuSampler s)
    {
        GpuFrame.Live(t.Native, t.Name); GpuFrame.Live(s.Native, "sampler");
        back.BindFragmentTexture(slot, t, s);
    }
    public void BindVertexStorage(int slot, GpuBuffer b) { GpuFrame.Live(b.Native, "storage buffer"); back.BindVertexStorage(slot, b); }
    public void BindFragmentStorage(int slot, GpuBuffer b) { GpuFrame.Live(b.Native, "storage buffer"); back.BindFragmentStorage(slot, b); }

    public void VertexUniforms<T>(int slot, in T data) where T : unmanaged
    {
        fixed (T* p = &data) back.Uniforms(true, slot, p, sizeof(T));
    }

    public void FragmentUniforms<T>(int slot, in T data) where T : unmanaged
    {
        fixed (T* p = &data) back.Uniforms(false, slot, p, sizeof(T));
    }

    /// <summary>Only pixels inside the rectangle are drawn (until set again; the full target by default).</summary>
    public void Scissor(int x, int y, int width, int height) => back.Scissor(x, y, Math.Max(0, width), Math.Max(0, height));

    /// <summary>Draws into this rectangle of the target (a tile of a shadow atlas); depth 0..1.</summary>
    public void Viewport(int x, int y, int width, int height) => back.Viewport(x, y, width, height);

    public void DrawIndexed(int indices, int firstIndex = 0) => back.DrawIndexed(indices, 1, firstIndex);
    /// <summary><paramref name="instances"/> copies of the indexed range; SV_InstanceID starts at 0 (pass where a draw's
    /// instances start in a uniform: a first-instance offset isn't seen the same way by every back end).</summary>
    public void DrawIndexedInstanced(int indices, int instances, int firstIndex = 0) => back.DrawIndexed(indices, instances, firstIndex);
    public void Draw(int vertices, int firstVertex = 0) => back.Draw(vertices, 1, firstVertex);
    /// <summary>Draws <paramref name="instances"/> copies of the first <paramref name="vertices"/> vertices (no vertex
    /// buffer needed: the shader reads SV_VertexID and SV_InstanceID, which starts at 0).</summary>
    public void DrawInstanced(int vertices, int instances) => back.Draw(vertices, instances, 0);
}
