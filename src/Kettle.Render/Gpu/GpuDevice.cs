using System;
using System.IO;
using System.Runtime.InteropServices;
using SDL;
using static SDL.SDL3;

namespace Kettle.Render
{
    /// <summary>The SDL3 GPU device, the window (or none when headless) and the per-frame command buffer.
    /// Everything renders into <see cref="Backbuffer"/> (an offscreen LDR target); at the end of the frame it
    /// is blitted to the window's swapchain (or to an externally supplied target later, e.g. XR).</summary>
    public unsafe sealed class GpuDevice : IDisposable
    {
        public SDL_GPUDevice* Handle;
        public SDL_Window* Window;
        public readonly bool Headless;
        public int Width { get; private set; }
        public int Height { get; private set; }
        public string Driver { get; private set; }
        /// <summary>The shader bytecode this device takes: DXIL on D3D12, SPIR-V on Vulkan.</summary>
        public SDL_GPUShaderFormat ShaderFormat { get; private set; }

        /// <summary>The SDL GPU driver to ask for: KETTLE_GPU_DRIVER (direct3d12 or vulkan) if set, else D3D12 on
        /// Windows and Vulkan elsewhere (Linux, Steam Deck; a software Vulkan such as lavapipe works headless).</summary>
        public static string ChooseDriver()
        {
            string env = Environment.GetEnvironmentVariable("KETTLE_GPU_DRIVER");
            if (!string.IsNullOrEmpty(env)) return env.ToLowerInvariant();
            return OperatingSystem.IsWindows() ? "direct3d12" : "vulkan";
        }
        public GpuTexture Backbuffer { get; private set; }
        public SDL_GPUCommandBuffer* Cmd { get; private set; }
        // sRGB: post writes linear values and the hardware encodes, so UI drawn after post blends in linear like Unity's.
        public const SDL_GPUTextureFormat BackbufferFormat = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM_SRGB;
        public const SDL_GPUTextureFormat DepthFormat = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_D32_FLOAT;
        public long FrameIndex { get; private set; }
        public event Action<int, int> Resized;

        /// <summary>The OpenXR session when the device was created for XR and a headset (or the mock runtime) answered.</summary>
        public Xr.XrSystem Xr { get; private set; }

        public GpuDevice(bool headless, int width, int height, string title, bool xr = false)
        {
            Headless = headless;
            Width = width; Height = height;
            string driver = ChooseDriver();
            ShaderFormat = driver == "vulkan" ? SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_SPIRV : SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_DXIL;
            Kettle.Shaders.ShaderTarget.Current = driver == "vulkan" ? Kettle.Shaders.ShaderBytecode.Spirv : Kettle.Shaders.ShaderBytecode.Dxil;
            // Headless without a display (a server, a cloud container): SDL's offscreen video driver still offers Vulkan.
            if (headless && !OperatingSystem.IsWindows() && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))
                && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
                SDL_SetHint(SDL_HINT_VIDEO_DRIVER, "offscreen");
            var flags = SDL_InitFlags.SDL_INIT_VIDEO | (headless ? 0 : SDL_InitFlags.SDL_INIT_GAMEPAD);
            if (!SDL_Init(flags | SDL_InitFlags.SDL_INIT_EVENTS)) throw new Exception("SDL_Init: " + SDL_GetError());
            bool debug = Environment.GetEnvironmentVariable("KETTLE_GPU_DEBUG") == "1";
            if (xr && driver == "direct3d12") CreateXrDevice(title, debug);
            else if (xr) Log.Warn("XR: only on Direct3D 12 so far; rendering to the screen only");
            if (Handle == null) Handle = SDL_CreateGPUDevice(ShaderFormat, debug, driver);
            if (Handle == null) throw new Exception("SDL_CreateGPUDevice: " + SDL_GetError());
            Driver = SDL_GetGPUDeviceDriver(Handle);
            if (!headless)
            {
                Window = SDL_CreateWindow(title, width, height, SDL_WindowFlags.SDL_WINDOW_RESIZABLE | SDL_WindowFlags.SDL_WINDOW_HIGH_PIXEL_DENSITY);
                if (Window == null) throw new Exception("SDL_CreateWindow: " + SDL_GetError());
                if (!SDL_ClaimWindowForGPUDevice(Handle, Window)) throw new Exception("SDL_ClaimWindowForGPUDevice: " + SDL_GetError());
                SDL_SetGPUSwapchainParameters(Handle, Window, SDL_GPUSwapchainComposition.SDL_GPU_SWAPCHAINCOMPOSITION_SDR_LINEAR, SDL_GPUPresentMode.SDL_GPU_PRESENTMODE_VSYNC);
                int w, h; SDL_GetWindowSizeInPixels(Window, &w, &h);
                Width = w; Height = h;
            }
            Backbuffer = GpuTexture.CreateTarget(this, Width, Height, BackbufferFormat, sampled: true, name: "Backbuffer");
            Adapter = DescribeAdapter(Handle);
            Report = $"{Driver}: {Adapter}";
            Log.Info($"GPU: {Driver}, {(headless ? "headless" : "window")} {Width}x{Height}");
            Log.Info("GPU adapter: " + Adapter);
        }

        /// <summary>The adapter and its driver as SDL reports them ("NVIDIA GeForce RTX 4070, driver 566.36 (NVIDIA)"),
        /// for every log and for crash reports: most field bugs are one vendor's driver.</summary>
        public string Adapter { get; private set; } = "unknown";
        /// <summary>The last device's driver and adapter, for crash reports written without a device at hand.</summary>
        public static string Report { get; private set; } = "no GPU device";

        static string DescribeAdapter(SDL_GPUDevice* device)
        {
            var props = SDL_GetGPUDeviceProperties(device);
            if (props == 0) return "unknown (" + SDL_GetError() + ")";
            string S(ReadOnlySpan<byte> key) { var v = SDL_GetStringProperty(props, key, null); return string.IsNullOrWhiteSpace(v) ? null : v.Trim(); }
            var name = S(SDL_PROP_GPU_DEVICE_NAME_STRING) ?? "unknown adapter";
            var driverName = S(SDL_PROP_GPU_DEVICE_DRIVER_NAME_STRING);
            var version = S(SDL_PROP_GPU_DEVICE_DRIVER_VERSION_STRING);
            var info = S(SDL_PROP_GPU_DEVICE_DRIVER_INFO_STRING);
            var sb = new System.Text.StringBuilder(name);
            if (version != null) sb.Append(", driver ").Append(version);
            if (driverName != null) sb.Append(" (").Append(driverName).Append(')');
            if (info != null && info != version) sb.Append(" [").Append(info).Append(']');
            return sb.ToString();
        }

        /// <summary>A device with SDL's OpenXR integration: SDL creates the instance on the runtime's adapter. Without a
        /// runtime or a headset this fails and the caller creates a plain device.</summary>
        void CreateXrDevice(string title, bool debug)
        {
            var outs = (ulong*)NativeMemory.AllocZeroed(16);
            var props = SDL_CreateProperties();
            try
            {
                SDL_SetBooleanProperty(props, SDL_PROP_GPU_DEVICE_CREATE_SHADERS_DXIL_BOOLEAN, true);
                SDL_SetBooleanProperty(props, SDL_PROP_GPU_DEVICE_CREATE_DEBUGMODE_BOOLEAN, debug);
                SDL_SetStringProperty(props, SDL_PROP_GPU_DEVICE_CREATE_NAME_STRING, "direct3d12");
                Kettle.Render.Xr.XrSystem.SetDeviceProperties(props, outs, title);
                Handle = SDL_CreateGPUDeviceWithProperties(props);
                if (Handle == null) { Log.Warn("XR: no OpenXR device (" + SDL_GetError() + "); rendering to the screen only"); return; }
                try { Xr = Kettle.Render.Xr.XrSystem.Create(this, outs[0], outs[1]); }
                catch (Exception e)
                {
                    Log.Warn("XR: " + e.Message + "; rendering to the screen only");
                    SDL_DestroyGPUDevice(Handle); Handle = null;
                }
            }
            finally { SDL_DestroyProperties(props); NativeMemory.Free(outs); }
        }

        /// <summary>Starts a frame: polls the window size and acquires the frame's command buffer. With XR, first
        /// handles the runtime's events and paces the frame (xrWaitFrame, xrBeginFrame, the eye views).</summary>
        public SDL_GPUCommandBuffer* BeginFrame()
        {
            if (Xr != null) { Xr.PollEvents(); Xr.BeginFrame(); }
            if (Window != null)
            {
                int w, h; SDL_GetWindowSizeInPixels(Window, &w, &h);
                if (w > 0 && h > 0 && (w != Width || h != Height))
                {
                    SDL_WaitForGPUIdle(Handle);
                    Width = w; Height = h;
                    Backbuffer.Dispose();
                    Backbuffer = GpuTexture.CreateTarget(this, Width, Height, BackbufferFormat, sampled: true, name: "Backbuffer");
                    Resized?.Invoke(w, h);
                }
            }
            Cmd = SDL_AcquireGPUCommandBuffer(Handle);
            if (Cmd == null) throw new Exception("SDL_AcquireGPUCommandBuffer: " + SDL_GetError());
            return Cmd;
        }

        /// <summary>Ends the frame: presents the backbuffer and optionally writes it to a PNG.</summary>
        public void EndFrame(string screenshotPath = null)
        {
            if (Window != null)
            {
                SDL_GPUTexture* swap; uint sw, sh;
                if (SDL_WaitAndAcquireGPUSwapchainTexture(Cmd, Window, &swap, &sw, &sh) && swap != null)
                {
                    var blit = new SDL_GPUBlitInfo();
                    blit.source.texture = Backbuffer.Handle; blit.source.w = (uint)Width; blit.source.h = (uint)Height;
                    blit.destination.texture = swap; blit.destination.w = sw; blit.destination.h = sh;
                    blit.load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_DONT_CARE;
                    blit.filter = SDL_GPUFilter.SDL_GPU_FILTER_LINEAR;
                    SDL_BlitGPUTexture(Cmd, &blit);
                }
            }
            Xr?.RecordCopies(Cmd);
            if (screenshotPath != null) SubmitAndCapture(screenshotPath);
            else if (Window == null && Xr == null) SubmitThrottled();
            else SDL_SubmitGPUCommandBuffer(Cmd);
            Xr?.EndFrame();
            Cmd = null;
            FrameIndex++;
        }

        // Headless there is no swapchain to hold the CPU back, so a slow GPU (a software Vulkan) would fall further and
        // further behind, each frame in flight holding its own descriptor pools and uploads until the driver runs out.
        // At most MaxFramesInFlight frames are queued: the oldest one's fence is waited on first.
        const int MaxFramesInFlight = 3;
        readonly IntPtr[] inFlight = new IntPtr[MaxFramesInFlight];

        void SubmitThrottled()
        {
            int slot = (int)(FrameIndex % MaxFramesInFlight);
            if (inFlight[slot] != IntPtr.Zero)
            {
                var old = (SDL_GPUFence*)inFlight[slot];
                SDL_WaitForGPUFences(Handle, true, &old, 1);
                SDL_ReleaseGPUFence(Handle, old);
                inFlight[slot] = IntPtr.Zero;
            }
            inFlight[slot] = (IntPtr)SDL_SubmitGPUCommandBufferAndAcquireFence(Cmd);
        }

        void SubmitAndCapture(string path)
        {
            uint size = (uint)(Width * Height * 4);
            var tci = new SDL_GPUTransferBufferCreateInfo { usage = SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_DOWNLOAD, size = size };
            var tb = SDL_CreateGPUTransferBuffer(Handle, &tci);
            var copy = SDL_BeginGPUCopyPass(Cmd);
            var src = new SDL_GPUTextureRegion { texture = Backbuffer.Handle, w = (uint)Width, h = (uint)Height, d = 1 };
            var dst = new SDL_GPUTextureTransferInfo { transfer_buffer = tb };
            SDL_DownloadFromGPUTexture(copy, &src, &dst);
            SDL_EndGPUCopyPass(copy);
            var fence = SDL_SubmitGPUCommandBufferAndAcquireFence(Cmd);
            SDL_WaitForGPUFences(Handle, true, &fence, 1);
            SDL_ReleaseGPUFence(Handle, fence);
            byte* p = (byte*)SDL_MapGPUTransferBuffer(Handle, tb, false);
            var pixels = new byte[size];
            Marshal.Copy((IntPtr)p, pixels, 0, (int)size);
            SDL_UnmapGPUTransferBuffer(Handle, tb);
            SDL_ReleaseGPUTransferBuffer(Handle, tb);
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            Directory.CreateDirectory(dir);
            using (var fs = File.Create(path))
                new StbImageWriteSharp.ImageWriter().WritePng(pixels, Width, Height, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha, fs);
            Log.Info("shot: " + path);
        }

        /// <summary>Runs a one-off command buffer (uploads at load time) and waits for it.</summary>
        public void Immediate(Action<IntPtr> recordCopyPass)
        {
            var cmd = SDL_AcquireGPUCommandBuffer(Handle);
            var copy = SDL_BeginGPUCopyPass(cmd);
            recordCopyPass((IntPtr)copy);
            SDL_EndGPUCopyPass(copy);
            var fence = SDL_SubmitGPUCommandBufferAndAcquireFence(cmd);
            SDL_WaitForGPUFences(Handle, true, &fence, 1);
            SDL_ReleaseGPUFence(Handle, fence);
        }

        public void WaitIdle() => SDL_WaitForGPUIdle(Handle);

        public void Dispose()
        {
            if (Handle == null) return;
            SDL_WaitForGPUIdle(Handle);
            for (int i = 0; i < inFlight.Length; i++)
                if (inFlight[i] != IntPtr.Zero) { SDL_ReleaseGPUFence(Handle, (SDL_GPUFence*)inFlight[i]); inFlight[i] = IntPtr.Zero; }
            Xr?.Dispose(); Xr = null;
            Backbuffer?.Dispose();
            if (Window != null) { SDL_ReleaseWindowFromGPUDevice(Handle, Window); SDL_DestroyWindow(Window); }
            SDL_DestroyGPUDevice(Handle);
            Handle = null;
            SDL_Quit();
        }
    }
}
