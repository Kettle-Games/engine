using System.Runtime.CompilerServices;
using SDL;
using static SDL.SDL3;

namespace Kettle.Platform;

/// <summary>One frame's command buffer: uploads, then render passes. One object reused every frame (no allocation).</summary>
public sealed unsafe class GpuFrame : IDisposable
{
    readonly GpuDevice device;
    internal SDL_GPUCommandBuffer* Cmd;
    SDL_GPURenderPass* pass;

    internal GpuFrame(GpuDevice device) { this.device = device; }

    internal void Begin()
    {
        Cmd = SDL_AcquireGPUCommandBuffer(device.Handle);
        if (Cmd == null) throw new InvalidOperationException("SDL_AcquireGPUCommandBuffer: " + SDL_GetError());
    }

    internal void End() { Cmd = null; pass = null; }

    /// <summary>For measuring only: submits what's recorded so far, waits for the GPU to finish it and goes on in a
    /// new command buffer. Returns the milliseconds from submitting to done: the GPU's time for that work plus the
    /// submit's overhead (SDL's GPU API has no timestamp queries). Stalls the CPU each call.</summary>
    public double SubmitAndWait()
    {
        if (pass != null) throw new InvalidOperationException("SubmitAndWait inside a render pass");
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        var fence = SDL_SubmitGPUCommandBufferAndAcquireFence(Cmd);
        if (fence != null)
        {
            SDL_WaitForGPUFences(device.Handle, true, &fence, 1);
            SDL_ReleaseGPUFence(device.Handle, fence);
        }
        double ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Begin();
        return ms;
    }

    /// <summary>Streams data into a buffer (before any pass that reads it this frame).</summary>
    public void Upload<T>(GpuBuffer buffer, ReadOnlySpan<T> data) where T : unmanaged
    {
        if (pass != null) throw new InvalidOperationException("upload outside render passes");
        Copy(device, Cmd, buffer, data);
    }

    /// <summary>Streams <paramref name="data"/> into elements <paramref name="first"/>.. of a buffer, keeping the rest
    /// (a mesh's changed span). Never cycles the buffer, which would lose the elements not sent.</summary>
    public void UploadPart<T>(GpuBuffer buffer, ReadOnlySpan<T> data, int first) where T : unmanaged
    {
        if (pass != null) throw new InvalidOperationException("upload outside render passes");
        uint size = (uint)(data.Length * sizeof(T)), offset = (uint)(first * sizeof(T));
        if (size == 0) return;
        if (first < 0 || offset + size > buffer.Size) throw new ArgumentException($"{size} bytes at {offset} don't fit a {buffer.Size}-byte buffer");
        void* p = GpuDevice.Map(device.Handle, buffer.Transfer, true);
        fixed (T* src = data) System.Buffer.MemoryCopy(src, p, size, size);
        SDL_UnmapGPUTransferBuffer(device.Handle, buffer.Transfer);
        var copy = SDL_BeginGPUCopyPass(Cmd);
        var s = new SDL_GPUTransferBufferLocation { transfer_buffer = buffer.Transfer };
        var d = new SDL_GPUBufferRegion { buffer = buffer.Handle, offset = offset, size = size };
        SDL_UploadToGPUBuffer(copy, &s, &d, false);
        SDL_EndGPUCopyPass(copy);
    }

    internal static void Copy<T>(GpuDevice device, SDL_GPUCommandBuffer* cmd, GpuBuffer buffer, ReadOnlySpan<T> data) where T : unmanaged
    {
        uint size = (uint)(data.Length * sizeof(T));
        if (size == 0) return;
        if (size > buffer.Size) throw new ArgumentException($"{size} bytes don't fit a {buffer.Size}-byte buffer");
        void* p = GpuDevice.Map(device.Handle, buffer.Transfer, true);
        fixed (T* src = data) System.Buffer.MemoryCopy(src, p, size, size);
        SDL_UnmapGPUTransferBuffer(device.Handle, buffer.Transfer);
        var copy = SDL_BeginGPUCopyPass(cmd);
        var s = new SDL_GPUTransferBufferLocation { transfer_buffer = buffer.Transfer };
        var d = new SDL_GPUBufferRegion { buffer = buffer.Handle, offset = 0, size = size };
        SDL_UploadToGPUBuffer(copy, &s, &d, true);
        SDL_EndGPUCopyPass(copy);
    }

    /// <summary>Streams rows [<paramref name="y"/>, y + rows) of a sampled texture (made by
    /// <see cref="GpuDevice.CreateTexture"/>) from <paramref name="pixels"/>, which holds those rows tightly packed.
    /// Before any pass that reads it this frame; the texture's own transfer buffer is cycled, so nothing is allocated.
    /// The rows not uploaded keep what they held, whether or not the GPU is still drawing with the texture.</summary>
    public void UploadRows(GpuTexture texture, ReadOnlySpan<byte> pixels, int y, int rows)
    {
        if (pass != null) throw new InvalidOperationException("upload outside render passes");
        if (rows <= 0) return;
        if (y < 0 || y + rows > texture.Height) throw new ArgumentOutOfRangeException(nameof(rows), $"rows {y}..{y + rows} of {texture.Height}");
        uint size = (uint)(rows * texture.Width * GpuTexture.BytesPerPixel(texture.Format));
        if (pixels.Length < size) throw new ArgumentException($"texture {texture.Name}: {pixels.Length} bytes for {size}");
        var transfer = texture.RowTransfer();
        void* p = GpuDevice.Map(device.Handle, transfer, true);
        fixed (byte* src = pixels) System.Buffer.MemoryCopy(src, p, size, size);
        SDL_UnmapGPUTransferBuffer(device.Handle, transfer);
        var copy = SDL_BeginGPUCopyPass(Cmd);
        var from = new SDL_GPUTextureTransferInfo { transfer_buffer = transfer, offset = 0, pixels_per_row = (uint)texture.Width, rows_per_layer = (uint)rows };
        var to = new SDL_GPUTextureRegion { texture = texture.Handle, x = 0, y = (uint)y, w = (uint)texture.Width, h = (uint)rows, d = 1 };
        // cycling hands back a fresh texture when this one is still in use, holding only what is uploaded now: only
        // a whole upload may cycle, or a partial one would lose every other row (a glyph atlas's earlier letters)
        SDL_UploadToGPUTexture(copy, &from, &to, y == 0 && rows == texture.Height);
        SDL_EndGPUCopyPass(copy);
    }

    public GpuPass BeginPass(in ColorTarget color, in DepthTarget depth)
    {
        if (pass != null) throw new InvalidOperationException("a pass is already open");
        var c = new SDL_GPUColorTargetInfo
        {
            texture = color.Texture != null ? color.Texture.Handle : null,
            load_op = color.Load ? SDL_GPULoadOp.SDL_GPU_LOADOP_LOAD : SDL_GPULoadOp.SDL_GPU_LOADOP_CLEAR,
            store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE,
            clear_color = new SDL_FColor { r = color.Clear.X, g = color.Clear.Y, b = color.Clear.Z, a = color.Clear.W },
        };
        int colors = color.Texture != null ? 1 : 0;   // none: depth only
        if (depth.Texture != null)
        {
            var d = new SDL_GPUDepthStencilTargetInfo
            {
                texture = depth.Texture.Handle,
                load_op = depth.Load ? SDL_GPULoadOp.SDL_GPU_LOADOP_LOAD : SDL_GPULoadOp.SDL_GPU_LOADOP_CLEAR,
                store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE,
                clear_depth = depth.Clear,
                stencil_load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_DONT_CARE, stencil_store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_DONT_CARE,
            };
            pass = SDL_BeginGPURenderPass(Cmd, colors > 0 ? &c : null, (uint)colors, &d);
        }
        else pass = SDL_BeginGPURenderPass(Cmd, &c, 1, null);
        if (pass == null) throw new InvalidOperationException("SDL_BeginGPURenderPass: " + SDL_GetError());
        return new GpuPass(this);
    }

    public void EndPass()
    {
        if (pass == null) return;
        SDL_EndGPURenderPass(pass);
        pass = null;
    }

    internal SDL_GPURenderPass* Pass => pass;

    public void Dispose() { }
}

/// <summary>Commands inside a render pass. A struct over the frame: nothing allocated.</summary>
public readonly unsafe struct GpuPass
{
    readonly GpuFrame frame;
    internal GpuPass(GpuFrame f) { frame = f; }

    public void Bind(GpuPipeline p) => SDL_BindGPUGraphicsPipeline(frame.Pass, p.Handle);

    public void BindVertices(GpuBuffer b)
    {
        var binding = new SDL_GPUBufferBinding { buffer = b.Handle, offset = 0 };
        SDL_BindGPUVertexBuffers(frame.Pass, 0, &binding, 1);
    }

    public void BindIndices(GpuBuffer b)
    {
        var binding = new SDL_GPUBufferBinding { buffer = b.Handle, offset = 0 };
        SDL_BindGPUIndexBuffer(frame.Pass, &binding, SDL_GPUIndexElementSize.SDL_GPU_INDEXELEMENTSIZE_32BIT);
    }

    public void BindFragmentTexture(int slot, GpuTexture t, GpuSampler s)
    {
        var binding = new SDL_GPUTextureSamplerBinding { texture = t.Handle, sampler = s.Handle };
        SDL_BindGPUFragmentSamplers(frame.Pass, (uint)slot, &binding, 1);
    }

    public void BindVertexStorage(int slot, GpuBuffer b)
    {
        var h = b.Handle;
        SDL_BindGPUVertexStorageBuffers(frame.Pass, (uint)slot, &h, 1);
    }

    public void BindFragmentStorage(int slot, GpuBuffer b)
    {
        var h = b.Handle;
        SDL_BindGPUFragmentStorageBuffers(frame.Pass, (uint)slot, &h, 1);
    }

    public void VertexUniforms<T>(int slot, in T data) where T : unmanaged
    {
        fixed (T* p = &data) SDL_PushGPUVertexUniformData(frame.Cmd, (uint)slot, (nint)p, (uint)sizeof(T));
    }

    public void FragmentUniforms<T>(int slot, in T data) where T : unmanaged
    {
        fixed (T* p = &data) SDL_PushGPUFragmentUniformData(frame.Cmd, (uint)slot, (nint)p, (uint)sizeof(T));
    }

    /// <summary>Only pixels inside the rectangle are drawn (until set again; the full target by default).</summary>
    public void Scissor(int x, int y, int width, int height)
    {
        var r = new SDL_Rect { x = x, y = y, w = Math.Max(0, width), h = Math.Max(0, height) };
        SDL_SetGPUScissor(frame.Pass, &r);
    }

    /// <summary>Draws into this rectangle of the target (a tile of a shadow atlas); depth 0..1.</summary>
    public void Viewport(int x, int y, int width, int height)
    {
        var v = new SDL_GPUViewport { x = x, y = y, w = width, h = height, min_depth = 0, max_depth = 1 };
        SDL_SetGPUViewport(frame.Pass, &v);
    }

    public void DrawIndexed(int indices, int firstIndex = 0) => SDL_DrawGPUIndexedPrimitives(frame.Pass, (uint)indices, 1, (uint)firstIndex, 0, 0);
    /// <summary><paramref name="instances"/> copies of the indexed range; SV_InstanceID starts at 0 (pass where a draw's
    /// instances start in a uniform: a first-instance offset isn't seen the same way by every back end).</summary>
    public void DrawIndexedInstanced(int indices, int instances, int firstIndex = 0) => SDL_DrawGPUIndexedPrimitives(frame.Pass, (uint)indices, (uint)instances, (uint)firstIndex, 0, 0);
    public void Draw(int vertices, int firstVertex = 0) => SDL_DrawGPUPrimitives(frame.Pass, (uint)vertices, 1, (uint)firstVertex, 0);
    /// <summary>Draws <paramref name="instances"/> copies of the first <paramref name="vertices"/> vertices (no vertex
    /// buffer needed: the shader reads SV_VertexID and SV_InstanceID, which starts at 0).</summary>
    public void DrawInstanced(int vertices, int instances) => SDL_DrawGPUPrimitives(frame.Pass, (uint)vertices, (uint)instances, 0, 0);
}
