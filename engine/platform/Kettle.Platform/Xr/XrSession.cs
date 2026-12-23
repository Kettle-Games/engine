using System.Numerics;
using System.Runtime.InteropServices;
using SDL;
using static SDL.SDL3;

namespace Kettle.Platform.Xr
{
    /// <summary>What a GPU device made for OpenXR asks for, and what it gets back (the instance and system).</summary>
    public sealed class XrDeviceRequest
    {
        public string AppName = "Kettle";
        /// <summary>Filled when the device is made (0: no runtime, or SDL couldn't make the instance).</summary>
        public ulong Instance, SystemId;
        /// <summary>The runtime offered these optional extensions and the instance was made with them.</summary>
        public bool HandTracking, Passthrough;
        /// <summary>Where the session's rare messages go (state changes, refusals). Null: nowhere.</summary>
        public Action<string> Log;
    }

    /// <summary>Stands in for SDL's half of a session (checks): makes the session handle and each eye's swapchain
    /// images, which are ordinary textures here. Everything else goes through the <see cref="XrApi"/> as usual.</summary>
    public sealed class XrSessionHooks
    {
        public Func<ulong> CreateSession;
        /// <summary>(eye, width, height) → the swapchain's handle and its images (colour targets, Rgba8Srgb).</summary>
        public Func<int, int, int, (ulong Handle, GpuTexture[] Images)> CreateSwapchain;
    }

    /// <summary>
    /// An OpenXR session through SDL3 GPU, carried over from main's XrSystem. SDL creates the instance and system with
    /// the device (<see cref="XrDeviceRequest"/>), the session and the swapchains; this class runs the session's state
    /// machine and the frame loop. Per frame: <see cref="PollEvents"/>; <see cref="BeginFrame"/> paces the frame with
    /// xrWaitFrame, begins it and locates the eyes, the head and the controllers; the game draws each eye and hands
    /// the pictures to <see cref="SubmitEye"/>, which copies them into the swapchain images; <see cref="EndFrame"/>
    /// releases the images and submits a projection layer. Nothing here allocates per frame.
    /// </summary>
    public sealed unsafe class XrSession : IDisposable
    {
        public readonly XrApi Api;
        readonly GpuDevice dev;
        readonly ulong systemId;
        readonly Action<string> log;
        ulong session, space, viewSpace;
        public XrSessionState State { get; private set; }
        public bool Running { get; private set; }
        /// <summary>The runtime ended the session (the user quit from the headset's menu): the app should quit.</summary>
        public bool ExitRequested { get; private set; }
        public string RuntimeName { get; private set; }
        public string SystemName { get; private set; }
        public int EyeWidth { get; private set; }
        public int EyeHeight { get; private set; }

        struct Chain { public ulong Handle; public SDL_GPUTexture** Textures; public uint Index; public bool Held; }
        readonly Chain[] chains = new Chain[2];
        GpuTexture[][] hookImages;

        public bool FrameBegun { get; private set; }
        public bool ShouldRender { get; private set; }
        public long DisplayTime { get; private set; }
        public long DisplayPeriod { get; private set; }
        public readonly XrView[] Views = new XrView[2];
        /// <summary>The head (the view space) in the reference space, this frame.</summary>
        public XrPosef Head;
        /// <summary>Controllers and hands (null if the runtime refused the action set).</summary>
        public XrInput Input { get; private set; }
        public long FramesSubmitted { get; private set; }
        public bool HandTracking { get; private set; }

        XrCompositionLayerProjectionView* layerViews;
        XrCompositionLayerProjection* layer;
        XrBaseHeader** layers;
        bool submittedEye0, submittedEye1;

        XrSession(GpuDevice dev, XrApi api, ulong systemId, Action<string> log)
        {
            this.dev = dev; Api = api; this.systemId = systemId; this.log = log ?? (_ => { });
            layerViews = (XrCompositionLayerProjectionView*)NativeMemory.AllocZeroed((nuint)(2 * sizeof(XrCompositionLayerProjectionView)));
            layer = (XrCompositionLayerProjection*)NativeMemory.AllocZeroed((nuint)sizeof(XrCompositionLayerProjection));
            layers = (XrBaseHeader**)NativeMemory.AllocZeroed((nuint)(2 * sizeof(IntPtr)));
            for (int e = 0; e < 2; e++) Views[e] = new XrView { Type = XrType.View, Pose = XrPosef.Identity };
            Head = XrPosef.Identity;
        }

        // ------------------------------------------------------------------ device creation (through SDL)

        static byte** extensionNames;

        internal static void SetDeviceProperties(SDL_PropertiesID props, ulong* outs, XrDeviceRequest xr)
        {
            SDL_SetBooleanProperty(props, SDL_PROP_GPU_DEVICE_CREATE_XR_ENABLE_BOOLEAN, true);
            SDL_SetPointerProperty(props, SDL_PROP_GPU_DEVICE_CREATE_XR_INSTANCE_POINTER, (IntPtr)(&outs[0]));
            SDL_SetPointerProperty(props, SDL_PROP_GPU_DEVICE_CREATE_XR_SYSTEM_ID_POINTER, (IntPtr)(&outs[1]));
            SDL_SetNumberProperty(props, SDL_PROP_GPU_DEVICE_CREATE_XR_FORM_FACTOR_NUMBER, XrConst.FormFactorHmd);
            SDL_SetStringProperty(props, SDL_PROP_GPU_DEVICE_CREATE_XR_APPLICATION_NAME_STRING, xr.AppName);
            SDL_SetStringProperty(props, SDL_PROP_GPU_DEVICE_CREATE_XR_ENGINE_NAME_STRING, "Kettle");
            // optional extensions SDL adds to its own, only those the runtime offers: asking for one it lacks fails
            xr.HandTracking = RuntimeOffers(XrConst.HandTrackingExtension, xr.Log);
            xr.Passthrough = RuntimeOffers(XrConst.PassthroughExtension, xr.Log);
            int count = (xr.HandTracking ? 1 : 0) + (xr.Passthrough ? 1 : 0);
            if (count == 0) return;
            if (extensionNames != null) { NativeMemory.Free(extensionNames[0]); NativeMemory.Free(extensionNames[1]); NativeMemory.Free(extensionNames); }
            extensionNames = (byte**)NativeMemory.AllocZeroed((nuint)(2 * sizeof(IntPtr)));   // kept for the process's life
            int k = 0;
            if (xr.HandTracking) extensionNames[k++] = Utf8(XrConst.HandTrackingExtension);
            if (xr.Passthrough) extensionNames[k++] = Utf8(XrConst.PassthroughExtension);
            SDL_SetNumberProperty(props, SDL_PROP_GPU_DEVICE_CREATE_XR_EXTENSION_COUNT_NUMBER, count);
            SDL_SetPointerProperty(props, SDL_PROP_GPU_DEVICE_CREATE_XR_EXTENSION_NAMES_POINTER, (IntPtr)extensionNames);
        }

        static byte* Utf8(string s)
        {
            var b = System.Text.Encoding.UTF8.GetBytes(s);
            var p = (byte*)NativeMemory.AllocZeroed((nuint)b.Length + 1);
            b.CopyTo(new Span<byte>(p, b.Length));
            return p;
        }

        /// <summary>Whether the runtime offers an instance extension, through the loader SDL loads.</summary>
        static bool RuntimeOffers(string extension, Action<string> log)
        {
            if (!SdlXr.SDL_OpenXR_LoadLibrary()) { log?.Invoke("XR: SDL_OpenXR_LoadLibrary: " + SDL_GetError()); return false; }
            try
            {
                var gipa = (delegate* unmanaged<ulong, byte*, IntPtr*, XrResult>)SdlXr.SDL_OpenXR_GetXrGetInstanceProcAddr();
                if (gipa == null) return false;
                IntPtr fn = IntPtr.Zero;
                fixed (byte* name = "xrEnumerateInstanceExtensionProperties\0"u8)
                    if (gipa(0, name, &fn) < 0 || fn == IntPtr.Zero) return false;
                var enumerate = (delegate* unmanaged<byte*, uint, uint*, XrExtensionProperties*, XrResult>)fn;
                uint n = 0;
                if (enumerate(null, 0, &n, null) < 0 || n == 0) return false;
                var props = new XrExtensionProperties[n];   // once, at start-up
                for (int i = 0; i < n; i++) props[i].Type = XrType.ExtensionProperties;
                fixed (XrExtensionProperties* p = props)
                {
                    if (enumerate(null, n, &n, p) < 0) return false;
                    for (int i = 0; i < n; i++)
                        if (Marshal.PtrToStringUTF8((IntPtr)p[i].ExtensionName) == extension) return true;
                }
                return false;
            }
            finally { SdlXr.SDL_OpenXR_UnloadLibrary(); }
        }

        // ------------------------------------------------------------------ the session

        /// <summary>Creates the session on a device made with an <see cref="XrDeviceRequest"/> (the real path: SDL
        /// makes the session and swapchains).</summary>
        public static XrSession Create(GpuDevice dev, XrDeviceRequest xr)
        {
            if (xr.Instance == 0) throw new InvalidOperationException("OpenXR: no instance (no runtime, or the device wasn't made for XR)");
            var gipa = SdlXr.SDL_OpenXR_GetXrGetInstanceProcAddr();
            if (gipa == IntPtr.Zero) throw new InvalidOperationException("OpenXR: the loader isn't loaded");
            var api = XrApi.Load(xr.Instance, gipa, xr.HandTracking, xr.Passthrough);
            return Create(dev, api, xr.SystemId, null, xr.Log);
        }

        /// <summary>Creates the session from an API table (any runtime) with <paramref name="hooks"/> standing in for
        /// SDL's session and swapchains (null: SDL's).</summary>
        public static XrSession Create(GpuDevice dev, XrApi api, ulong systemId, XrSessionHooks hooks, Action<string> log = null)
        {
            var x = new XrSession(dev, api, systemId, log);
            try { x.Init(hooks); return x; }
            catch { x.Dispose(); throw; }
        }

        void Init(XrSessionHooks hooks)
        {
            var ip = new XrInstanceProperties { Type = XrType.InstanceProperties };
            if (Api.GetInstanceProperties(Api.Instance, &ip) >= 0) RuntimeName = Marshal.PtrToStringUTF8((IntPtr)ip.RuntimeName);
            var hp = new XrSystemHandTrackingPropertiesEXT { Type = XrType.SystemHandTrackingPropertiesEXT };
            var sp = new XrSystemProperties { Type = XrType.SystemProperties, Next = Api.HasHandTracking ? &hp : null };
            if (Api.GetSystemProperties(Api.Instance, systemId, &sp) >= 0) SystemName = Marshal.PtrToStringUTF8((IntPtr)sp.SystemName);
            HandTracking = Api.HasHandTracking && hp.SupportsHandTracking != 0;

            ulong s;
            if (hooks != null) s = hooks.CreateSession();
            else
            {
                var ci = new XrSessionCreateInfo { Type = XrType.SessionCreateInfo, SystemId = systemId };
                Api.Check(SdlXr.SDL_CreateGPUXRSession((IntPtr)dev.Handle, &ci, &s), "SDL_CreateGPUXRSession");
            }
            session = s;

            var rs = new XrReferenceSpaceCreateInfo { Type = XrType.ReferenceSpaceCreateInfo, ReferenceSpaceType = XrConst.SpaceLocal, PoseInReferenceSpace = XrPosef.Identity };
            ulong sp1, sp2;
            Api.Check(Api.CreateReferenceSpace(session, &rs, &sp1), "xrCreateReferenceSpace LOCAL");
            space = sp1;
            rs.ReferenceSpaceType = XrConst.SpaceView;
            Api.Check(Api.CreateReferenceSpace(session, &rs, &sp2), "xrCreateReferenceSpace VIEW");
            viewSpace = sp2;
            try { Input = new XrInput(Api, Api.Instance, session, HandTracking, log); }
            catch (InvalidOperationException e) { log("XR: no controller input: " + e.Message); }

            uint n = 0;
            Api.Check(Api.EnumerateViewConfigurationViews(Api.Instance, systemId, XrConst.ViewConfigPrimaryStereo, 0, &n, null), "xrEnumerateViewConfigurationViews");
            if (n < 2) throw new InvalidOperationException("OpenXR: the system has " + n + " stereo views");
            var vcv = stackalloc XrViewConfigurationView[(int)n];
            for (int i = 0; i < n; i++) vcv[i] = new XrViewConfigurationView { Type = XrType.ViewConfigurationView };
            Api.Check(Api.EnumerateViewConfigurationViews(Api.Instance, systemId, XrConst.ViewConfigPrimaryStereo, n, &n, vcv), "xrEnumerateViewConfigurationViews");
            EyeWidth = (int)vcv[0].RecommendedImageRectWidth; EyeHeight = (int)vcv[0].RecommendedImageRectHeight;

            if (hooks != null) hookImages = new GpuTexture[2][];
            var format = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM_SRGB;
            if (hooks == null)
            {
                int count;
                int* formats = SdlXr.SDL_GetGPUXRSwapchainFormats((IntPtr)dev.Handle, session, &count);
                if (formats == null) throw new InvalidOperationException("SDL_GetGPUXRSwapchainFormats: " + SDL_GetError());
                bool found = false;
                for (int i = 0; i < count; i++) if (formats[i] == (int)format) found = true;
                SdlXr.SDL_free(formats);
                // the renderer draws Rgba8Srgb; a runtime without it would need a converting pass
                if (!found) throw new InvalidOperationException("OpenXR: the runtime has no RGBA8 sRGB swapchains");
            }
            for (int e = 0; e < 2; e++)
            {
                if (hooks != null)
                {
                    var (h, images) = hooks.CreateSwapchain(e, EyeWidth, EyeHeight);
                    hookImages[e] = images;
                    var t = (SDL_GPUTexture**)NativeMemory.AllocZeroed((nuint)(images.Length * sizeof(IntPtr)));
                    for (int i = 0; i < images.Length; i++) t[i] = images[i].Handle;
                    chains[e] = new Chain { Handle = h, Textures = t };
                    continue;
                }
                var sci = new XrSwapchainCreateInfo
                {
                    Type = XrType.SwapchainCreateInfo, UsageFlags = XrConst.SwapchainUsageColorAttachment | XrConst.SwapchainUsageTransferDst,
                    SampleCount = 1, Width = (uint)EyeWidth, Height = (uint)EyeHeight, FaceCount = 1, ArraySize = 1, MipCount = 1,
                };
                ulong sc; IntPtr* tex;
                Api.Check(SdlXr.SDL_CreateGPUXRSwapchain((IntPtr)dev.Handle, session, &sci, (int)format, &sc, &tex), "SDL_CreateGPUXRSwapchain");
                chains[e] = new Chain { Handle = sc, Textures = (SDL_GPUTexture**)tex };
            }

            *layer = new XrCompositionLayerProjection { Type = XrType.CompositionLayerProjection, Space = space, ViewCount = 2, Views = layerViews };
            layers[0] = (XrBaseHeader*)layer;
            for (int e = 0; e < 2; e++)
                layerViews[e] = new XrCompositionLayerProjectionView
                {
                    Type = XrType.CompositionLayerProjectionView,
                    SubImage = new XrSwapchainSubImage { Swapchain = chains[e].Handle, ImageRect = new XrRect2Di { Width = EyeWidth, Height = EyeHeight } },
                };
            log($"XR: {RuntimeName} / {SystemName}: session created, eyes {EyeWidth}x{EyeHeight}");
        }

        /// <summary>Handles the runtime's events (session state changes). Once a frame, before <see cref="BeginFrame"/>.</summary>
        public void PollEvents()
        {
            XrEventDataBuffer ev;
            while (true)
            {
                ev.Type = XrType.EventDataBuffer; ev.Next = null;
                var r = Api.PollEvent(Api.Instance, &ev);
                if (r != XrResult.Success) break;
                if (ev.Type == XrType.EventDataSessionStateChanged)
                {
                    var sc = (XrEventDataSessionStateChanged*)&ev;
                    var old = State;
                    State = sc->State;
                    log("XR: session " + Name(old) + " → " + Name(State));
                    switch (State)
                    {
                        case XrSessionState.Ready:
                            var bi = new XrSessionBeginInfo { Type = XrType.SessionBeginInfo, PrimaryViewConfigurationType = XrConst.ViewConfigPrimaryStereo };
                            Api.Check(Api.BeginSession(session, &bi), "xrBeginSession");
                            Running = true;
                            break;
                        case XrSessionState.Stopping:
                            Api.EndSession(session);
                            Running = false;
                            break;
                        case XrSessionState.Exiting:
                        case XrSessionState.LossPending:
                            Running = false; ExitRequested = true;
                            break;
                    }
                }
                else if (ev.Type == XrType.EventDataInstanceLossPending) { Running = false; ExitRequested = true; }
            }
        }

        static readonly string[] stateNames = { "unknown", "idle", "ready", "synchronized", "visible", "focused", "stopping", "loss pending", "exiting" };
        static string Name(XrSessionState s) => (uint)s < stateNames.Length ? stateNames[(int)s] : "?";

        /// <summary>xrWaitFrame (blocks until the runtime wants the next frame), xrBeginFrame, xrLocateViews, the head
        /// and the controllers.</summary>
        public void BeginFrame()
        {
            if (FrameBegun) EndFrame();   // the last one threw before its end: its images are given back, or no eye is drawn again
            FrameBegun = false; ShouldRender = false; submittedEye0 = submittedEye1 = false;
            if (!Running) return;
            var fs = new XrFrameState { Type = XrType.FrameState };
            var r = Api.WaitFrame(session, null, &fs);
            if (r < 0) { log("XR: xrWaitFrame " + Api.Describe(r)); return; }
            DisplayTime = fs.PredictedDisplayTime; DisplayPeriod = fs.PredictedDisplayPeriod;
            r = Api.BeginFrame(session, null);
            if (r < 0) { log("XR: xrBeginFrame " + Api.Describe(r)); return; }
            FrameBegun = true;
            ShouldRender = fs.ShouldRender != 0;
            if (!ShouldRender) return;

            var li = new XrViewLocateInfo { Type = XrType.ViewLocateInfo, ViewConfigurationType = XrConst.ViewConfigPrimaryStereo, DisplayTime = DisplayTime, Space = space };
            var vs = new XrViewState { Type = XrType.ViewState };
            uint n = 0;
            fixed (XrView* views = Views)
            {
                views[0].Type = views[1].Type = XrType.View;
                r = Api.LocateViews(session, &li, &vs, 2, &n, views);
            }
            if (r < 0 || n < 2 || (vs.ViewStateFlags & XrConst.ViewStateOrientationValid) == 0) { ShouldRender = false; return; }
            var loc = new XrSpaceLocation { Type = XrType.SpaceLocation };
            if (Api.LocateSpace(viewSpace, space, DisplayTime, &loc) >= 0 && (loc.LocationFlags & XrConst.SpaceLocationOrientationValid) != 0) Head = loc.Pose;
            Input?.Update(space, DisplayTime, Head);
        }

        /// <summary>An eye's pose in the tracking space (engine handedness) and its field of view (radians; left and
        /// down negative).</summary>
        public void EyePose(int e, out Vector3 position, out Quaternion rotation, out XrFovf fov)
        {
            position = XrMath.ToUnity(Views[e].Pose.Position);
            rotation = XrMath.ToUnity(Views[e].Pose.Orientation);
            fov = Views[e].Fov;
        }

        /// <summary>The head's pose in the tracking space (engine handedness).</summary>
        public void HeadPose(out Vector3 position, out Quaternion rotation)
        {
            position = XrMath.ToUnity(Head.Position);
            rotation = XrMath.ToUnity(Head.Orientation);
        }

        /// <summary>A left-handed, 0..1-depth projection for an eye's (asymmetric) field of view.</summary>
        public static Matrix4x4 Projection(in XrFovf fov, float near, float far)
            => Matrix4x4.CreatePerspectiveOffCenterLeftHanded(
                near * MathF.Tan(fov.AngleLeft), near * MathF.Tan(fov.AngleRight),
                near * MathF.Tan(fov.AngleDown), near * MathF.Tan(fov.AngleUp), near, far);

        /// <summary>Copies an eye's picture (EyeWidth × EyeHeight, Rgba8Srgb) into its swapchain image: acquires and
        /// waits for the image, blits on a command buffer of its own and submits it.</summary>
        public void SubmitEye(int e, GpuTexture picture)
        {
            if (!FrameBegun || !ShouldRender) return;
            ref var c = ref chains[e];
            if (c.Held) return;
            uint idx;
            var r = Api.AcquireSwapchainImage(c.Handle, null, &idx);
            if (r < 0) { log("XR: xrAcquireSwapchainImage " + Api.Describe(r)); return; }
            c.Index = idx; c.Held = true;
            var wi = new XrSwapchainImageWaitInfo { Type = XrType.SwapchainImageWaitInfo, Timeout = XrConst.InfiniteDuration };
            r = Api.WaitSwapchainImage(c.Handle, &wi);
            if (r < 0) { log("XR: xrWaitSwapchainImage " + Api.Describe(r)); return; }
            var cmd = SDL_AcquireGPUCommandBuffer(dev.Handle);
            if (cmd == null) { log("XR: no command buffer: " + SDL_GetError()); return; }   // a lost device
            var blit = new SDL_GPUBlitInfo
            {
                source = new SDL_GPUBlitRegion { texture = picture.Handle, w = (uint)picture.Width, h = (uint)picture.Height },
                destination = new SDL_GPUBlitRegion { texture = c.Textures[idx], w = (uint)EyeWidth, h = (uint)EyeHeight },
                load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_DONT_CARE,
                filter = SDL_GPUFilter.SDL_GPU_FILTER_LINEAR,
            };
            SDL_BlitGPUTexture(cmd, &blit);
            SDL_SubmitGPUCommandBuffer(cmd);
            if (e == 0) submittedEye0 = true; else submittedEye1 = true;
        }

        /// <summary>The swapchain image an eye was last copied into (checks read it back; hooks only).</summary>
        public GpuTexture LastImage(int e) => hookImages?[e][chains[e].Index];

        /// <summary>Releases the swapchain images and ends the frame with the eyes' projection layer, or with no layers
        /// when an eye wasn't drawn.</summary>
        public void EndFrame()
        {
            if (!FrameBegun) return;
            for (int e = 0; e < 2; e++)
                if (chains[e].Held) { Api.ReleaseSwapchainImage(chains[e].Handle, null); chains[e].Held = false; }
            bool submit = submittedEye0 && submittedEye1;
            if (submit)
                for (int e = 0; e < 2; e++) { layerViews[e].Pose = Views[e].Pose; layerViews[e].Fov = Views[e].Fov; }
            uint count = 0;
            if (submit) layers[count++] = (XrBaseHeader*)layer;
            var fe = new XrFrameEndInfo
            {
                Type = XrType.FrameEndInfo, DisplayTime = DisplayTime, EnvironmentBlendMode = XrConst.BlendOpaque,
                LayerCount = count, Layers = count > 0 ? layers : null,
            };
            var r = Api.EndFrame(session, &fe);
            if (r < 0) log("XR: xrEndFrame " + Api.Describe(r));
            else if (submit) FramesSubmitted++;
            FrameBegun = false;
        }

        /// <summary>Asks the runtime to end the session (it answers with STOPPING, then EXITING).</summary>
        public void RequestExit() { if (Running) Api.RequestExitSession(session); }

        public ulong Session => session;
        public ulong Space => space;

        public void Dispose()
        {
            for (int e = 0; e < 2; e++)
            {
                // Not SDL_DestroyGPUXRSwapchain: SDL (Dec 2026) frees its texture containers as if they were textures
                // and crashes (main found this). Destroying the session destroys its swapchains.
                if (hookImages != null && chains[e].Textures != null) NativeMemory.Free(chains[e].Textures);
                chains[e] = default;
            }
            Input?.DestroyHandTrackers();
            if (viewSpace != 0) { Api.DestroySpace(viewSpace); viewSpace = 0; }
            if (space != 0) { Api.DestroySpace(space); space = 0; }
            if (session != 0)
            {
                // the spec's way out: request exit, keep the frame loop going (empty frames) until the runtime says
                // STOPPING, end the session there (PollEvents does), then destroy it
                if (Running)
                {
                    Api.RequestExitSession(session);
                    for (int i = 0; i < 300 && Running; i++)
                    {
                        PollEvents();
                        if (!Running) break;
                        BeginFrame();
                        EndFrame();
                    }
                }
                Api.DestroySession(session); session = 0;
            }
            if (layerViews != null) { NativeMemory.Free(layerViews); NativeMemory.Free(layer); NativeMemory.Free(layers); layerViews = null; }
        }
    }
}
