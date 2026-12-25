using System.Runtime.InteropServices;

namespace Kettle.Platform;

public sealed unsafe class GpuTexture : IDisposable
{
    internal nint Native;     // the back end's texture
    internal nint Transfer;   // its staging for in-frame uploads, made on the first (GpuFrame.UploadRows)
    /// <summary>SDL's texture (OpenXR blits from it).</summary>
    internal SDL.SDL_GPUTexture* Handle => (SDL.SDL_GPUTexture*)Native;
    readonly GpuBackEnd back;
    public readonly int Width, Height;
    public readonly GpuFormat Format;
    public readonly string Name;
    public readonly int Levels;

    /// <summary>The most a texture can be each way (what Direct3D 12 and Metal take). Asked for more, Metal ends the
    /// whole program where the others only refuse, so it's refused here, before any of them is asked.</summary>
    public const int MaxSize = 16384;

    internal GpuTexture(GpuDevice device, int width, int height, GpuFormat format, bool sampled, string name, bool target = true, int levels = 1)
    {
        if (width > MaxSize || height > MaxSize) throw new InvalidOperationException($"texture {name}: {width}x{height} is more than a GPU takes ({MaxSize} each way)");
        back = device.Back; Width = Math.Max(1, width); Height = Math.Max(1, height); Format = format; Name = name; Levels = Math.Max(1, levels);
        back.Create(this, sampled, target);
        if (Native != 0) Alive.Made();
    }

    public static int BytesPerPixel(GpuFormat f) => f switch { GpuFormat.R8 => 1, GpuFormat.Rgba16F => 8, _ => 4 };

    /// <summary>Block-compressed formats store 4×4 texels in 16 bytes.</summary>
    public static bool IsCompressed(GpuFormat f) => f >= GpuFormat.Bc7Srgb;

    /// <summary>Bytes in one w×h level of <paramref name="f"/> (whole blocks for compressed formats).</summary>
    public static int LevelSize(GpuFormat f, int w, int h) => IsCompressed(f) ? (w + 3) / 4 * ((h + 3) / 4) * 16 : w * h * BytesPerPixel(f);

    /// <summary>Fills the whole texture now and waits (load time).</summary>
    internal void UploadNow(ReadOnlySpan<byte> pixels, int level = 0)
    {
        int size = LevelSize(Format, Math.Max(1, Width >> level), Math.Max(1, Height >> level));
        if (pixels.Length < size) throw new ArgumentException($"texture {Name}: {pixels.Length} bytes for {size}");
        back.UploadNow(this, pixels, level);
        GpuDevice.Sent(size);
    }

    /// <summary>Handed back to the device (disposed): checks that a cache frees what it made.</summary>
    public bool Released => Native == 0;

    public void Dispose()
    {
        if (Native != 0) Alive.Freed();
        back.Release(this);
        Native = 0; Transfer = 0;
    }

    static readonly Leaks.Kind Alive = Leaks.Of("GPU texture");   // the leak report
}

/// <summary>A GPU buffer. <see cref="GpuFrame.Upload{T}"/> streams into it each frame through its own transfer buffer
/// (cycled, so the GPU can still read last frame's copy).</summary>
public sealed unsafe class GpuBuffer : IDisposable
{
    internal nint Native, Transfer;
    readonly GpuBackEnd back;
    public readonly int Size;

    internal GpuBuffer(GpuDevice device, BufferUsage usage, int size, string name)
    {
        back = device.Back; Size = Math.Max(16, size);
        back.Create(this, usage, name);
        if (Native != 0) Alive.Made();
    }

    /// <summary>Uploads now and waits (load time: meshes).</summary>
    public void UploadNow<T>(ReadOnlySpan<T> data) where T : unmanaged
    {
        var bytes = MemoryMarshal.AsBytes(data);
        if (bytes.Length == 0) return;
        if (bytes.Length > Size) throw new ArgumentException($"{bytes.Length} bytes don't fit a {Size}-byte buffer");
        back.UploadNow(this, bytes);
        GpuDevice.Sent(bytes.Length);
    }

    public void Dispose()
    {
        if (Native != 0) Alive.Freed();
        back.Release(this);
        Native = 0; Transfer = 0;
    }

    static readonly Leaks.Kind Alive = Leaks.Of("GPU buffer");   // the leak report
}

public sealed class GpuShader : IDisposable
{
    internal nint Native;
    readonly GpuBackEnd back;

    internal GpuShader(GpuDevice device, byte[] code, ShaderStage stage, string entry, int samplers, int uniformBuffers, int storageBuffers)
    {
        back = device.Back;
        Native = back.CreateShader(code, stage, entry, samplers, uniformBuffers, storageBuffers);
        if (Native != 0) Alive.Made();
    }

    public void Dispose()
    {
        if (Native != 0) { Alive.Freed(); back.ReleaseShader(Native); }
        Native = 0;
    }

    static readonly Leaks.Kind Alive = Leaks.Of("GPU shader");   // the leak report
}

public sealed class GpuSampler : IDisposable
{
    internal nint Native;
    readonly GpuBackEnd back;

    internal GpuSampler(GpuDevice device, bool linear, bool clamp, bool mirror, bool compare = false, int anisotropy = 0)
    {
        back = device.Back;
        Native = back.CreateSampler(linear, clamp, mirror, compare, anisotropy);
        if (Native != 0) Alive.Made();
    }

    public void Dispose()
    {
        if (Native != 0) { Alive.Freed(); back.ReleaseSampler(Native); }
        Native = 0;
    }

    static readonly Leaks.Kind Alive = Leaks.Of("GPU sampler");   // the leak report
}

public sealed class GpuPipeline : IDisposable
{
    internal nint Native;
    readonly GpuBackEnd back;
    public readonly string Name;

    internal GpuPipeline(GpuDevice device, in PipelineDesc d)
    {
        back = device.Back; Name = d.Name;
        Native = back.CreatePipeline(d);
        if (Native != 0) Alive.Made();
    }

    public void Dispose()
    {
        if (Native != 0) { Alive.Freed(); back.ReleasePipeline(Native); }
        Native = 0;
    }

    static readonly Leaks.Kind Alive = Leaks.Of("GPU pipeline");   // the leak report
}
