namespace Kettle.Platform;

/// <summary>
/// Reads frames back from the GPU without waiting for them: each frame's picture is copied into the next of a few
/// download buffers, and taken out a frame or two later once its fence has signalled. Made once (buffers sized for
/// one picture); nothing is allocated per frame. When every buffer is still in flight the frame is skipped and
/// counted in <see cref="Dropped"/>.
/// </summary>
public sealed class GpuReadback : IDisposable
{
    readonly GpuBackEnd back;
    readonly nint[] buffers, fences;
    readonly long[] frames;
    int head, count;
    public readonly int Width, Height, Slots;
    public int Bytes => Width * Height * 4;
    public int Pending => count;
    public long Dropped { get; private set; }
    public long Taken { get; private set; }

    public GpuReadback(GpuDevice device, int width, int height, int slots = 3)
    {
        back = device.Back; Width = width; Height = height; Slots = slots;
        buffers = new nint[slots]; fences = new nint[slots]; frames = new long[slots];
        for (int i = 0; i < slots; i++) buffers[i] = back.CreateDownload(Bytes);
        Alive.Made();
    }

    static readonly Leaks.Kind Alive = Leaks.Of("GPU readback");   // the leak report
    bool freed;

    /// <summary>Records the copy of <paramref name="target"/> into a free buffer; false if none is free or the size
    /// differs (the frame is dropped).</summary>
    internal bool Enqueue(GpuTexture target, long frame)
    {
        if (count == Slots || target.Width != Width || target.Height != Height) { Dropped++; return false; }
        int slot = (head + count) % Slots;
        back.CopyToDownload(target, buffers[slot]);
        frames[slot] = frame;
        fences[slot] = 0;
        count++;
        return true;
    }

    /// <summary>The fence of the frame just enqueued; 0 if it couldn't be submitted (that frame is dropped: waiting for
    /// a fence that isn't there would hold its buffer, and every frame after it, for ever).</summary>
    internal void Submitted(nint fence)
    {
        if (fence == 0) { count--; Dropped++; return; }
        fences[(head + count - 1) % Slots] = fence;
    }

    /// <summary>Copies the oldest finished frame into <paramref name="into"/> (RGBA8, rows top to bottom). False if
    /// none has finished yet (or, with <paramref name="wait"/>, if none is in flight).</summary>
    public bool TryTake(Span<byte> into, out long frame, bool wait = false)
    {
        frame = -1;
        if (count == 0) return false;
        nint fence = fences[head];
        if (fence == 0 || !back.FenceDone(fence, wait)) return false;
        back.ReleaseFence(fence);
        fences[head] = 0;
        back.ReadDownload(buffers[head], into[..Bytes]);
        frame = frames[head];
        head = (head + 1) % Slots;
        count--;
        Taken++;
        return true;
    }

    public void Dispose()
    {
        if (!freed) { freed = true; Alive.Freed(); }
        if (!back.Alive) return;
        for (int i = 0; i < Slots; i++)
        {
            int slot = (head + i) % Slots;
            if (i < count && fences[slot] != 0) { back.FenceDone(fences[slot], true); back.ReleaseFence(fences[slot]); }
            if (buffers[slot] != 0) back.ReleaseDownload(buffers[slot]);
            buffers[slot] = 0;
        }
        count = 0;
    }
}
