using SDL;
using static SDL.SDL3;

namespace Kettle.Platform;

/// <summary>
/// Reads frames back from the GPU without waiting for them: each frame's picture is copied into the next of a few
/// download buffers, and taken out a frame or two later once its fence has signalled. Made once (buffers sized for
/// one picture); nothing is allocated per frame. When every buffer is still in flight the frame is skipped and
/// counted in <see cref="Dropped"/>.
/// </summary>
public sealed unsafe class GpuReadback : IDisposable
{
    readonly GpuDevice device;
    readonly IntPtr[] buffers, fences;
    readonly long[] frames;
    int head, count;
    public readonly int Width, Height, Slots;
    public int Bytes => Width * Height * 4;
    public int Pending => count;
    public long Dropped { get; private set; }
    public long Taken { get; private set; }

    public GpuReadback(GpuDevice device, int width, int height, int slots = 3)
    {
        this.device = device; Width = width; Height = height; Slots = slots;
        buffers = new IntPtr[slots]; fences = new IntPtr[slots]; frames = new long[slots];
        var info = new SDL_GPUTransferBufferCreateInfo { usage = SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_DOWNLOAD, size = (uint)Bytes };
        for (int i = 0; i < slots; i++)
        {
            var tb = SDL_CreateGPUTransferBuffer(device.Handle, &info);
            if (tb == null) throw new InvalidOperationException("SDL_CreateGPUTransferBuffer: " + SDL_GetError());
            buffers[i] = (IntPtr)tb;
        }
    }

    /// <summary>Records the copy of <paramref name="target"/> into a free buffer; false if none is free or the size
    /// differs (the frame is dropped).</summary>
    internal bool Enqueue(SDL_GPUCommandBuffer* cmd, GpuTexture target, long frame)
    {
        if (count == Slots || target.Width != Width || target.Height != Height) { Dropped++; return false; }
        int slot = (head + count) % Slots;
        var copy = SDL_BeginGPUCopyPass(cmd);
        var src = new SDL_GPUTextureRegion { texture = target.Handle, w = (uint)Width, h = (uint)Height, d = 1 };
        var dst = new SDL_GPUTextureTransferInfo { transfer_buffer = (SDL_GPUTransferBuffer*)buffers[slot] };
        SDL_DownloadFromGPUTexture(copy, &src, &dst);
        SDL_EndGPUCopyPass(copy);
        frames[slot] = frame;
        fences[slot] = IntPtr.Zero;
        count++;
        return true;
    }

    /// <summary>The fence of the frame just enqueued.</summary>
    internal void Submitted(SDL_GPUFence* fence) => fences[(head + count - 1) % Slots] = (IntPtr)fence;

    /// <summary>Copies the oldest finished frame into <paramref name="into"/> (RGBA8, rows top to bottom). False if
    /// none has finished yet (or, with <paramref name="wait"/>, if none is in flight).</summary>
    public bool TryTake(Span<byte> into, out long frame, bool wait = false)
    {
        frame = -1;
        if (count == 0) return false;
        var fence = (SDL_GPUFence*)fences[head];
        if (fence == null) return false;
        if (wait) SDL_WaitForGPUFences(device.Handle, true, &fence, 1);
        else if (!SDL_QueryGPUFence(device.Handle, fence)) return false;
        SDL_ReleaseGPUFence(device.Handle, fence);
        fences[head] = IntPtr.Zero;
        var tb = (SDL_GPUTransferBuffer*)buffers[head];
        byte* p = (byte*)SDL_MapGPUTransferBuffer(device.Handle, tb, false);
        new ReadOnlySpan<byte>(p, Bytes).CopyTo(into);
        SDL_UnmapGPUTransferBuffer(device.Handle, tb);
        frame = frames[head];
        head = (head + 1) % Slots;
        count--;
        Taken++;
        return true;
    }

    public void Dispose()
    {
        if (device.Handle == null) return;
        for (int i = 0; i < Slots; i++)
        {
            int slot = (head + i) % Slots;
            if (i < count && fences[slot] != IntPtr.Zero) { var f = (SDL_GPUFence*)fences[slot]; SDL_WaitForGPUFences(device.Handle, true, &f, 1); SDL_ReleaseGPUFence(device.Handle, f); }
            if (buffers[slot] != IntPtr.Zero) SDL_ReleaseGPUTransferBuffer(device.Handle, (SDL_GPUTransferBuffer*)buffers[slot]);
            buffers[slot] = IntPtr.Zero;
        }
        count = 0;
    }
}
