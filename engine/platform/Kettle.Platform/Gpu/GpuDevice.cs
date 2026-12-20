using System.Runtime.InteropServices;
using SDL;
using static SDL.SDL3;

namespace Kettle.Platform;

/// <summary>
/// The GPU device (SDL3 GPU: Vulkan on Linux and Steam Deck, Direct3D 12 on Windows, Metal on Apple), the window, or
/// none when headless (Linux without a display uses SDL's offscreen video driver, which still offers Vulkan: lavapipe
/// renders on a CPU-only machine). Driver choice and the headless path follow main's Vulkan work.
/// </summary>
public sealed unsafe partial class GpuDevice : IDisposable
{
    internal SDL_GPUDevice* Handle;
    internal SDL_Window* Window;
    public readonly bool Headless;
    public int Width { get; private set; }
    public int Height { get; private set; }
    /// <summary>The display's content scale for the window (1 at 100%, 1.5 at 150%, 2 on a Retina display); 1 headless.
    /// Followed through display and DPI changes by <see cref="Pump"/>, which counts them in <see cref="ScaleChanges"/>.</summary>
    public float DisplayScale { get; private set; } = 1;
    /// <summary>Pixels per window coordinate (mouse positions are in window coordinates): 2 on macOS Retina and
    /// scaled Wayland, 1 on Windows, where window coordinates are already pixels.</summary>
    public float PixelDensity { get; private set; } = 1;
    public int ScaleChanges { get; private set; }
    public string Driver { get; }
    public string Adapter { get; }
    public ShaderBytecode Bytecode { get; }
    public long FrameIndex { get; private set; }
    readonly GpuFrame frame;

    /// <summary>KETTLE_GPU_DRIVER (vulkan, direct3d12, metal) if set; else the platform's own.</summary>
    public static string ChooseDriver()
    {
        string env = Environment.GetEnvironmentVariable("KETTLE_GPU_DRIVER");
        if (!string.IsNullOrEmpty(env)) return env.ToLowerInvariant();
        return OperatingSystem.IsWindows() ? "direct3d12" : OperatingSystem.IsMacOS() || OperatingSystem.IsIOS() ? "metal" : "vulkan";
    }

    /// <param name="xr">Ask SDL to create the device for OpenXR (it creates the instance and picks the adapter the
    /// headset is on); the instance and system come back in it. Null: no XR.</param>
    public GpuDevice(bool headless, int width, int height, string title, bool fullscreen = false, Xr.XrDeviceRequest xr = null)
    {
        Headless = headless;
        Width = width; Height = height;
        string driver = ChooseDriver();
        Bytecode = driver switch { "direct3d12" => ShaderBytecode.Dxil, "metal" => ShaderBytecode.Msl, _ => ShaderBytecode.Spirv };
        if (headless && OperatingSystem.IsLinux() && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))
            && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
            SDL_SetHint(SDL_HINT_VIDEO_DRIVER, "offscreen");
        if (!SDL_Init(SDL_InitFlags.SDL_INIT_VIDEO | SDL_InitFlags.SDL_INIT_EVENTS)) throw new InvalidOperationException("SDL_Init: " + SDL_GetError());
        if (!headless) Gamepad.Start();
        bool debug = Environment.GetEnvironmentVariable("KETTLE_GPU_DEBUG") == "1";
        var format = Bytecode switch
        {
            ShaderBytecode.Dxil => SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_DXIL,
            ShaderBytecode.Msl => SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_MSL,
            _ => SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_SPIRV,
        };
        Handle = xr == null ? SDL_CreateGPUDevice(format, debug, driver) : CreateForXr(format, debug, driver, xr);
        if (Handle == null) throw new InvalidOperationException($"no GPU device ({driver}): {SDL_GetError()}");
        Driver = SDL_GetGPUDeviceDriver(Handle);
        Adapter = DescribeAdapter();
        if (!headless)
        {
            // fullscreen is borderless at the display's own size (SDL3's default), as a Steam Deck or a TV wants
            var flags = SDL_WindowFlags.SDL_WINDOW_RESIZABLE | SDL_WindowFlags.SDL_WINDOW_HIGH_PIXEL_DENSITY;
            if (fullscreen) flags |= SDL_WindowFlags.SDL_WINDOW_FULLSCREEN;
            Window = SDL_CreateWindow(title, width, height, flags);
            if (Window == null) throw new InvalidOperationException("SDL_CreateWindow: " + SDL_GetError());
            if (!SDL_ClaimWindowForGPUDevice(Handle, Window)) throw new InvalidOperationException("SDL_ClaimWindowForGPUDevice: " + SDL_GetError());
            SDL_SetGPUSwapchainParameters(Handle, Window, SDL_GPUSwapchainComposition.SDL_GPU_SWAPCHAINCOMPOSITION_SDR, SDL_GPUPresentMode.SDL_GPU_PRESENTMODE_VSYNC);
            int w, h;
            SDL_GetWindowSizeInPixels(Window, &w, &h);
            Width = w; Height = h;
            ReadScale();
        }
        frame = new GpuFrame(this);
    }

    static SDL_GPUDevice* CreateForXr(SDL_GPUShaderFormat format, bool debug, string driver, Xr.XrDeviceRequest xr)
    {
        var props = SDL_CreateProperties();
        var outs = (ulong*)NativeMemory.AllocZeroed(2 * sizeof(ulong));
        try
        {
            SDL_SetBooleanProperty(props, SDL_PROP_GPU_DEVICE_CREATE_DEBUGMODE_BOOLEAN, debug);
            SDL_SetStringProperty(props, SDL_PROP_GPU_DEVICE_CREATE_NAME_STRING, driver);
            SDL_SetBooleanProperty(props, SDL_PROP_GPU_DEVICE_CREATE_SHADERS_SPIRV_BOOLEAN, format == SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_SPIRV);
            SDL_SetBooleanProperty(props, SDL_PROP_GPU_DEVICE_CREATE_SHADERS_DXIL_BOOLEAN, format == SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_DXIL);
            SDL_SetBooleanProperty(props, SDL_PROP_GPU_DEVICE_CREATE_SHADERS_MSL_BOOLEAN, format == SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_MSL);
            Xr.XrSession.SetDeviceProperties(props, outs, xr);
            var device = SDL_CreateGPUDeviceWithProperties(props);
            xr.Instance = outs[0]; xr.SystemId = outs[1];
            return device;
        }
        finally { NativeMemory.Free(outs); SDL_DestroyProperties(props); }
    }

    string DescribeAdapter()
    {
        var props = SDL_GetGPUDeviceProperties(Handle);
        string name = SDL_GetStringProperty(props, SDL_PROP_GPU_DEVICE_NAME_STRING, null);
        string version = SDL_GetStringProperty(props, SDL_PROP_GPU_DEVICE_DRIVER_VERSION_STRING, null);
        return name == null ? "unknown adapter" : version == null ? name : $"{name}, driver {version}";
    }

    // ---- resources (made at load time) ----

    public GpuTexture CreateTarget(int width, int height, GpuFormat format, bool sampled, string name = null)
        => new(this, width, height, format, sampled, name);

    /// <summary>A sampled texture filled from <paramref name="pixels"/> now (load time: font atlases, images).
    /// Rows top to bottom, tightly packed (1 byte a pixel for R8, 4 for the RGBA formats).</summary>
    public GpuTexture CreateTexture(int width, int height, GpuFormat format, ReadOnlySpan<byte> pixels, string name = null)
    {
        var t = new GpuTexture(this, width, height, format, sampled: true, name, target: false);
        t.UploadNow(pixels);
        return t;
    }

    /// <summary>A sampled texture with a mip chain (level 0 first, each half the size of the last, rows top to
    /// bottom, tightly packed), filled now (load time: model and material textures).</summary>
    public GpuTexture CreateTexture(int width, int height, GpuFormat format, IReadOnlyList<byte[]> levels, string name = null)
    {
        var t = new GpuTexture(this, width, height, format, sampled: true, name, target: false, levels: levels.Count);
        for (int i = 0; i < levels.Count; i++) t.UploadNow(levels[i], i);
        return t;
    }

    /// <summary>Whether this GPU can sample textures of <paramref name="format"/> (block-compressed formats vary:
    /// desktop GPUs have BC, phones and Quest have ASTC). Asked once per format.</summary>
    public bool SupportsFormat(GpuFormat format)
    {
        int i = (int)format;
        if (formatSupport[i] == 0)
            formatSupport[i] = (sbyte)(Handle != null && SDL_GPUTextureSupportsFormat(Handle, Native(format), SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D,
                SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER) ? 1 : -1);
        return formatSupport[i] > 0;
    }
    readonly sbyte[] formatSupport = new sbyte[16];

    public GpuBuffer CreateBuffer(BufferUsage usage, int size, string name = null) => new(this, usage, size, name);

    public GpuShader CreateShader(byte[] code, ShaderStage stage, string entry, int samplers = 0, int uniformBuffers = 0, int storageBuffers = 0)
        => new(this, code, stage, entry, samplers, uniformBuffers, storageBuffers);

    public GpuPipeline CreatePipeline(in PipelineDesc desc) => new(this, desc);

    /// <summary>A sampler: linear or nearest; clamped, repeated or (with <paramref name="mirror"/> and not clamped) mirrored.</summary>
    public GpuSampler CreateSampler(bool linear = true, bool clamp = true, bool mirror = false) => new(this, linear, clamp, mirror);

    /// <summary>The sampler surfaces use: linear with mips, repeating, with <paramref name="anisotropy"/> (1: off) for
    /// textures seen at a slant.</summary>
    public GpuSampler CreateSurfaceSampler(int anisotropy) => new(this, linear: true, clamp: false, mirror: false, anisotropy: anisotropy);

    /// <summary>A comparison sampler for shadow maps (HLSL SampleCmp): linear, clamped, 1 where the reference depth
    /// is at or nearer than the stored one, so one tap filters 2×2 texels.</summary>
    public GpuSampler CreateShadowSampler() => new(this, linear: true, clamp: true, mirror: false, compare: true);

    // ---- the screen's colour space (HDR) ----

    /// <summary>How the swapchain is set up now (SDR unless <see cref="SetOutput"/> changed it).</summary>
    public DisplayOutput Output { get; private set; } = DisplayOutput.Sdr;

    static SDL_GPUSwapchainComposition Composition(DisplayOutput o) => o switch
    {
        DisplayOutput.Hdr10 => SDL_GPUSwapchainComposition.SDL_GPU_SWAPCHAINCOMPOSITION_HDR10_ST2084,
        DisplayOutput.ScRgb => SDL_GPUSwapchainComposition.SDL_GPU_SWAPCHAINCOMPOSITION_HDR_EXTENDED_LINEAR,
        _ => SDL_GPUSwapchainComposition.SDL_GPU_SWAPCHAINCOMPOSITION_SDR,
    };

    /// <summary>Whether the window's swapchain can take this colour space (only SDR without a window).</summary>
    public bool SupportsOutput(DisplayOutput o) => o == DisplayOutput.Sdr || Window != null && SDL_WindowSupportsGPUSwapchainComposition(Handle, Window, Composition(o));

    /// <summary>Whether the window is on a screen the system has switched to HDR (false without a window).</summary>
    public bool DisplayHdrEnabled => Window != null && SDL_GetBooleanProperty(SDL_GetWindowProperties(Window), SDL_PROP_WINDOW_HDR_ENABLED_BOOLEAN, false);

    /// <summary>The screen's white for SDR content (paper white), in nits: what the system's SDR brightness is set to
    /// (80 nits × SDL's SDR white level), or 0 when the system doesn't say.</summary>
    public float DisplayPaperWhite => Window == null ? 0 : 80 * SDL_GetFloatProperty(SDL_GetWindowProperties(Window), SDL_PROP_WINDOW_SDR_WHITE_LEVEL_FLOAT, 0);

    /// <summary>How many times brighter than paper white the screen can go (1 on an SDR screen, 0 when unknown).</summary>
    public float DisplayHeadroom => Window == null ? 0 : SDL_GetFloatProperty(SDL_GetWindowProperties(Window), SDL_PROP_WINDOW_HDR_HEADROOM_FLOAT, 0);

    /// <summary>Sets the swapchain's colour space (keeping vsync); false, changing nothing, where it isn't supported.
    /// The picture presented must then be encoded for it (the renderer does that).</summary>
    public bool SetOutput(DisplayOutput o)
    {
        if (o == Output) return true;
        if (!SupportsOutput(o)) return false;
        if (Window != null)
        {
            SDL_WaitForGPUIdle(Handle);
            if (!SDL_SetGPUSwapchainParameters(Handle, Window, Composition(o), SDL_GPUPresentMode.SDL_GPU_PRESENTMODE_VSYNC)) return false;
        }
        Output = o;
        return true;
    }

    // ---- frames ----

    /// <summary>Starts a frame: picks up window resizes and acquires the command buffer. Reuses one frame object, so
    /// nothing is allocated.</summary>
    public GpuFrame BeginFrame()
    {
        if (Window != null)
        {
            int w, h;
            SDL_GetWindowSizeInPixels(Window, &w, &h);
            if (w > 0 && h > 0) { Width = w; Height = h; }
        }
        frame.Begin();
        return frame;
    }

    /// <summary>Ends the frame: copies <paramref name="present"/> to the window (if any) and submits. With a
    /// <paramref name="readback"/>, the picture is also copied for reading later (live capture).</summary>
    public void EndFrame(GpuTexture present, GpuReadback readback = null)
    {
        var cmd = frame.Cmd;
        bool reading = readback != null && present != null && readback.Enqueue(cmd, present, FrameIndex);
        if (Window != null && present != null)
        {
            SDL_GPUTexture* swap;
            uint sw, sh;
            if (SDL_WaitAndAcquireGPUSwapchainTexture(cmd, Window, &swap, &sw, &sh) && swap != null)
            {
                var blit = new SDL_GPUBlitInfo();
                blit.source.texture = present.Handle; blit.source.w = (uint)present.Width; blit.source.h = (uint)present.Height;
                blit.destination.texture = swap; blit.destination.w = sw; blit.destination.h = sh;
                blit.load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_DONT_CARE;
                blit.filter = SDL_GPUFilter.SDL_GPU_FILTER_LINEAR;
                SDL_BlitGPUTexture(cmd, &blit);
            }
        }
        if (reading) readback.Submitted(SDL_SubmitGPUCommandBufferAndAcquireFence(cmd));
        else SDL_SubmitGPUCommandBuffer(cmd);
        frame.End();
        FrameIndex++;
        if (Headless && FrameIndex % 3 == 0) SDL_WaitForGPUIdle(Handle);   // a software GPU queues without limit
    }

    /// <summary>Ends the frame and reads <paramref name="target"/> back (RGBA8; 8 bytes a pixel for Rgba16F):
    /// screenshots and pixel checks.</summary>
    public byte[] EndFrameAndRead(GpuTexture target)
    {
        var pixels = new byte[target.Width * target.Height * GpuTexture.BytesPerPixel(target.Format)];
        EndFrameAndRead(target, pixels);
        return pixels;
    }

    SDL_GPUTransferBuffer* readBuffer;
    uint readSize;

    /// <summary>Ends the frame and reads <paramref name="target"/> into <paramref name="into"/> (RGBA8, rows top to
    /// bottom), waiting for it. Keeps one download buffer between calls: offline rendering allocates nothing a frame.</summary>
    public void EndFrameAndRead(GpuTexture target, Span<byte> into)
    {
        var cmd = frame.Cmd;
        uint size = (uint)(target.Width * target.Height * GpuTexture.BytesPerPixel(target.Format));
        if (into.Length < size) throw new ArgumentException($"{into.Length} bytes can't hold a {target.Width}x{target.Height} picture");
        if (readSize != size)
        {
            if (readBuffer != null) SDL_ReleaseGPUTransferBuffer(Handle, readBuffer);
            var tci = new SDL_GPUTransferBufferCreateInfo { usage = SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_DOWNLOAD, size = size };
            readBuffer = SDL_CreateGPUTransferBuffer(Handle, &tci);
            readSize = readBuffer == null ? 0 : size;
            if (readBuffer == null) throw Removed("no read-back buffer");
        }
        var tb = readBuffer;
        var copy = SDL_BeginGPUCopyPass(cmd);
        var src = new SDL_GPUTextureRegion { texture = target.Handle, w = (uint)target.Width, h = (uint)target.Height, d = 1 };
        var dst = new SDL_GPUTextureTransferInfo { transfer_buffer = tb };
        SDL_DownloadFromGPUTexture(copy, &src, &dst);
        SDL_EndGPUCopyPass(copy);
        var fence = SDL_SubmitGPUCommandBufferAndAcquireFence(cmd);
        SDL_WaitForGPUFences(Handle, true, &fence, 1);
        SDL_ReleaseGPUFence(Handle, fence);
        byte* p = (byte*)Map(Handle, tb, false);
        new ReadOnlySpan<byte>(p, (int)size).CopyTo(into);
        SDL_UnmapGPUTransferBuffer(Handle, tb);
        frame.End();
        FrameIndex++;
    }

    /// <summary>Maps a transfer buffer. A lost device (D3D12's "device removed", a GPU reset) maps nothing: that
    /// throws, naming it, instead of an access violation in the copy that follows.</summary>
    internal static void* Map(SDL_GPUDevice* device, SDL_GPUTransferBuffer* buffer, bool cycle)
    {
        void* p = (void*)SDL_MapGPUTransferBuffer(device, buffer, cycle);
        if (p == null) throw Removed("a transfer buffer couldn't be mapped");
        return p;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    internal static InvalidOperationException Removed(string what) => new($"GPU device removed: {what} ({SDL_GetError()})");

    /// <summary>Writes RGBA8 pixels as a PNG.</summary>
    public static void WritePng(string path, byte[] rgba, int width, int height)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var opaque = (byte[])rgba.Clone();
        for (int i = 3; i < opaque.Length; i += 4) opaque[i] = 255;
        using var fs = File.Create(path);
        new StbImageWriteSharp.ImageWriter().WritePng(opaque, width, height, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha, fs);
    }

    /// <summary>Handles window events; false once the user asked to quit.</summary>
    public bool Pump()
    {
        SDL_Event e;
        bool open = true;
        Mouse.BeginFrame();
        TextInput.BeginFrame();
        while (SDL_PollEvent(&e))
        {
            if (e.Type == SDL_EventType.SDL_EVENT_QUIT || e.Type == SDL_EventType.SDL_EVENT_WINDOW_CLOSE_REQUESTED) open = false;
            else if (e.Type is SDL_EventType.SDL_EVENT_WINDOW_DISPLAY_SCALE_CHANGED or SDL_EventType.SDL_EVENT_WINDOW_DISPLAY_CHANGED
                     or SDL_EventType.SDL_EVENT_WINDOW_PIXEL_SIZE_CHANGED) ReadScale();
            else { Mouse.Event(&e); Gamepad.Event(&e); TextInput.Event(&e); }
        }
        bool wantText = textAlways || TextInput.Wanted;
        if (Window != null && wantText != textOn)
        {
            if (wantText) SDL_StartTextInput(Window); else SDL_StopTextInput(Window);
            textOn = wantText;
        }
        return open;
    }

    void ReadScale()
    {
        if (Window == null) return;
        float scale = SDL_GetWindowDisplayScale(Window), density = SDL_GetWindowPixelDensity(Window);
        if (scale <= 0) scale = 1;
        if (density <= 0) density = 1;
        if (scale == DisplayScale && density == PixelDensity) return;
        DisplayScale = scale; PixelDensity = density;
        ScaleChanges++;
    }

    public void WaitIdle() => SDL_WaitForGPUIdle(Handle);

    /// <summary>Turns typing on for the window (the editor's text fields; see <see cref="TextInput"/>).</summary>
    public void StartTextInput() { if (Window != null) SDL_StartTextInput(Window); textAlways = textOn = true; }
    bool textAlways, textOn;

    public void Dispose()
    {
        if (Handle == null) return;
        SDL_WaitForGPUIdle(Handle);
        if (readBuffer != null) { SDL_ReleaseGPUTransferBuffer(Handle, readBuffer); readBuffer = null; readSize = 0; }
        frame.Dispose();
        if (Window != null) { SDL_ReleaseWindowFromGPUDevice(Handle, Window); SDL_DestroyWindow(Window); Window = null; }
        SDL_DestroyGPUDevice(Handle);
        Handle = null;
        SDL_Quit();
    }

    internal static SDL_GPUTextureFormat Native(GpuFormat f) => f switch
    {
        GpuFormat.Rgba8Srgb => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM_SRGB,
        GpuFormat.Rgba8 => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM,
        GpuFormat.Rgba16F => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R16G16B16A16_FLOAT,
        GpuFormat.Depth32F => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_D32_FLOAT,
        GpuFormat.R8 => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8_UNORM,
        GpuFormat.Bc7Srgb => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_BC7_RGBA_UNORM_SRGB,
        GpuFormat.Bc7 => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_BC7_RGBA_UNORM,
        GpuFormat.Bc5 => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_BC5_RG_UNORM,
        GpuFormat.Astc4x4Srgb => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_ASTC_4x4_UNORM_SRGB,
        GpuFormat.Astc4x4 => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_ASTC_4x4_UNORM,
        _ => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID,
    };
}
