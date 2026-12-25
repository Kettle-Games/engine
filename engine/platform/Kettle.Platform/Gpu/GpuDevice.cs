using SDL;
using static SDL.SDL3;

namespace Kettle.Platform;

/// <summary>
/// The GPU device, the window, or none when headless. The drawing goes through a back end (<see cref="GpuBackEnd"/>):
/// SDL3 GPU by default (Vulkan on Linux and Steam Deck, Direct3D 12 on Windows, Metal on Apple; headless Linux without
/// a display uses SDL's offscreen video driver, which still offers Vulkan: lavapipe renders on a CPU-only machine).
/// </summary>
public sealed unsafe partial class GpuDevice : IDisposable
{
    internal readonly GpuBackEnd Back;
    /// <summary>Bytes sent to the GPU since start, by every device: frames' uploads and load-time fills. For measuring
    /// (a brush dab's cost); read it before and after.</summary>
    public static long BytesUploaded => Interlocked.Read(ref bytesUploaded);
    internal static long bytesUploaded;
    internal static void Sent(int bytes) => Interlocked.Add(ref bytesUploaded, bytes);
    /// <summary>SDL's device (OpenXR's swapchains are SDL's); null under another back end.</summary>
    internal SDL_GPUDevice* Handle => Back is SdlGpu s ? s.Device : null;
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
    bool frameOpen;   // begun and not ended yet

    /// <summary>KETTLE_GPU_DRIVER (vulkan, direct3d12, metal) if set; else the platform's own.</summary>
    public static string ChooseDriver()
    {
        string env = Environment.GetEnvironmentVariable("KETTLE_GPU_DRIVER");
        if (!string.IsNullOrEmpty(env)) return env.ToLowerInvariant();
        return OperatingSystem.IsWindows() ? "direct3d12" : OperatingSystem.IsMacOS() || OperatingSystem.IsIOS() ? "metal" : "vulkan";
    }

    /// <summary>Makes the direct back end; set by Kettle.Gpu.Vulkan when the player is built with it.</summary>
    internal static Func<GpuBackEnd> Direct;

    /// <summary>KETTLE_GPU_BACKEND: "vulkan" for the direct back end, else (and by default) "sdl".</summary>
    public static string ChooseBackEnd() => Environment.GetEnvironmentVariable("KETTLE_GPU_BACKEND")?.ToLowerInvariant() ?? "sdl";

    /// <summary>Which back end draws: "sdl" (SDL3 GPU) or "vulkan" (the direct one).</summary>
    public string BackEnd => Back is SdlGpu ? "sdl" : "vulkan";

    /// <param name="xr">Ask SDL to create the device for OpenXR (it creates the instance and picks the adapter the
    /// headset is on); the instance and system come back in it. Null: no XR.</param>
    public GpuDevice(bool headless, int width, int height, string title, bool fullscreen = false, Xr.XrDeviceRequest xr = null)
    {
        Headless = headless;
        Width = width; Height = height;
        Mode = fullscreen ? WindowMode.BorderlessFullscreen : WindowMode.Windowed;
        string driver = ChooseDriver();
        if (headless && OperatingSystem.IsLinux() && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))
            && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
            SDL_SetHint(SDL_HINT_VIDEO_DRIVER, "offscreen");
        if (!SDL_Init(SDL_InitFlags.SDL_INIT_VIDEO | SDL_InitFlags.SDL_INIT_EVENTS)) throw new InvalidOperationException("SDL_Init: " + SDL_GetError());
        if (!headless) Gamepad.Start();
        // the direct back end (Kettle.Gpu.Vulkan, ultra) when asked for, registered, and headless for now; else SDL3 GPU
        Back = Direct != null && xr == null && headless && ChooseBackEnd() == "vulkan" ? Direct() : new SdlGpu(driver, xr);
        Alive.Made();
        Driver = Back.Driver; Adapter = Back.Adapter; Bytecode = Back.Bytecode;
        if (!headless)
        {
            // fullscreen is borderless at the display's own size (SDL3's default), as a Steam Deck or a TV wants
            var flags = SDL_WindowFlags.SDL_WINDOW_RESIZABLE | SDL_WindowFlags.SDL_WINDOW_HIGH_PIXEL_DENSITY;
            if (fullscreen) flags |= SDL_WindowFlags.SDL_WINDOW_FULLSCREEN;
            Window = SDL_CreateWindow(title, width, height, flags);
            if (Window == null) throw new InvalidOperationException("SDL_CreateWindow: " + SDL_GetError());
            Back.Claim(Window);
            int w, h;
            SDL_GetWindowSizeInPixels(Window, &w, &h);
            Width = w; Height = h;
            ReadScale();
        }
        frame = new GpuFrame(Back);
    }

    // ---- resources (made at load time) ----

    public GpuTexture CreateTarget(int width, int height, GpuFormat format, bool sampled, string name = null)
        => new(this, width, height, format, sampled, name);

    /// <summary>A sampled texture filled from <paramref name="pixels"/> now (load time: font atlases, images).
    /// Rows top to bottom, tightly packed (1 byte a pixel for R8, 4 for the RGBA formats).</summary>
    public GpuTexture CreateTexture(int width, int height, GpuFormat format, ReadOnlySpan<byte> pixels, string name = null)
    {
        var t = new GpuTexture(this, width, height, format, sampled: true, name, target: false);
        try { t.UploadNow(pixels); }
        catch { t.Dispose(); throw; }
        return t;
    }

    /// <summary>A sampled texture with a mip chain (level 0 first, each half the size of the last, rows top to
    /// bottom, tightly packed), filled now (load time: model and material textures).</summary>
    public GpuTexture CreateTexture(int width, int height, GpuFormat format, IReadOnlyList<byte[]> levels, string name = null)
    {
        var t = new GpuTexture(this, width, height, format, sampled: true, name, target: false, levels: levels.Count);
        try { for (int i = 0; i < levels.Count; i++) t.UploadNow(levels[i], i); }
        catch { t.Dispose(); throw; }
        return t;
    }

    /// <summary>Whether this GPU can sample textures of <paramref name="format"/> (block-compressed formats vary:
    /// desktop GPUs have BC, phones and Quest have ASTC). Asked once per format.</summary>
    public bool SupportsFormat(GpuFormat format)
    {
        int i = (int)format;
        if (formatSupport[i] == 0)
            formatSupport[i] = (sbyte)(Back.SupportsFormat(format) ? 1 : -1);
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

    /// <summary>Whether the window's swapchain can take this colour space (only SDR without a window).</summary>
    public bool SupportsOutput(DisplayOutput o) => o == DisplayOutput.Sdr || Window != null && Back.SupportsOutput(Window, o);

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
        if (Window != null && !Back.SetOutput(Window, o)) return false;
        Output = o;
        return true;
    }

    // ---- frames ----

    /// <summary>Starts a frame: picks up window resizes and acquires the command buffer. Reuses one frame object, so
    /// nothing is allocated.</summary>
    public GpuFrame BeginFrame()
    {
        AbandonFrame();   // the last one, if it threw before its end
        if (Window != null)
        {
            int w, h;
            SDL_GetWindowSizeInPixels(Window, &w, &h);
            if (w > 0 && h > 0) { Width = w; Height = h; }
        }
        frame.Begin();
        frameOpen = true;
        return frame;
    }

    /// <summary>Lets go of a frame that threw before its end: its pass closed, what it recorded submitted but not
    /// shown, so the next one starts clean. Does nothing between frames.</summary>
    public void AbandonFrame()
    {
        if (!frameOpen) return;
        frameOpen = false;
        frame.Abandon();
    }

    /// <summary>Ends the frame: copies <paramref name="present"/> to the window (if any) and submits. With a
    /// <paramref name="readback"/>, the picture is also copied for reading later (live capture).</summary>
    public void EndFrame(GpuTexture present, GpuReadback readback = null)
    {
        if (present != null) GpuFrame.Live(present.Native, present.Name);
        bool reading = readback != null && present != null && readback.Enqueue(present, FrameIndex);
        nint fence = Back.EndFrame(Window, present, reading);
        if (reading) readback.Submitted(fence);
        frame.End();
        frameOpen = false;
        FrameIndex++;
        if (Headless && FrameIndex % 3 == 0) Back.WaitIdle();   // a software GPU queues without limit
    }

    /// <summary>Ends the frame and reads <paramref name="target"/> back (RGBA8; 8 bytes a pixel for Rgba16F):
    /// screenshots and pixel checks.</summary>
    public byte[] EndFrameAndRead(GpuTexture target)
    {
        var pixels = new byte[target.Width * target.Height * GpuTexture.BytesPerPixel(target.Format)];
        EndFrameAndRead(target, pixels);
        return pixels;
    }

    /// <summary>Ends the frame and reads <paramref name="target"/> into <paramref name="into"/> (RGBA8, rows top to
    /// bottom), waiting for it. Keeps one download buffer between calls: offline rendering allocates nothing a frame.</summary>
    public void EndFrameAndRead(GpuTexture target, Span<byte> into)
    {
        int size = target.Width * target.Height * GpuTexture.BytesPerPixel(target.Format);
        if (into.Length < size) throw new ArgumentException($"{into.Length} bytes can't hold a {target.Width}x{target.Height} picture");
        GpuFrame.Live(target.Native, target.Name);
        Back.EndFrameAndRead(target, into);
        frame.End();
        frameOpen = false;
        FrameIndex++;
    }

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
        RethrowFromCallback();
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

    public void WaitIdle() => Back.WaitIdle();

    /// <summary>Turns typing on for the window (the editor's text fields; see <see cref="TextInput"/>).</summary>
    public void StartTextInput() { if (Window != null) SDL_StartTextInput(Window); textAlways = textOn = true; }
    bool textAlways, textOn;

    static readonly Leaks.Kind Alive = Leaks.Of("GPU device");   // the leak report

    public void Dispose()
    {
        if (!Back.Alive) return;
        Alive.Freed();
        AbandonFrame();
        if (!Headless) Gamepad.Stop();
        Back.Release(Window);
        if (Window != null) { SDL_DestroyWindow(Window); Window = null; }
        Back.Dispose();
        SDL_Quit();
    }
}
