using System;
using System.Numerics;
using System.Runtime.InteropServices;
using SDL;
using static SDL.SDL3;

namespace Kettle.Render.Xr
{
    /// <summary>
    /// An OpenXR session through SDL3 GPU (M10). SDL creates the instance and system with the device (D3D12 +
    /// XR_KHR_D3D12_enable), the session and the swapchains; this class runs the session's state machine and the frame
    /// loop: <see cref="BeginFrame"/> paces the frame with xrWaitFrame, begins it and locates the two eye views;
    /// the renderer draws each eye into <see cref="EyeTargets"/>; <see cref="RecordCopies"/> acquires the swapchain
    /// images and copies the eyes into them on the frame's command buffer; after the command buffer is submitted
    /// <see cref="EndFrame"/> releases the images and submits a projection layer. Nothing here allocates per frame.
    /// </summary>
    public unsafe sealed class XrSystem : IDisposable
    {
        public readonly XrApi Api;
        readonly GpuDevice dev;
        readonly ulong systemId;
        ulong session, space, viewSpace;
        public XrSessionState State { get; private set; }
        public bool Running { get; private set; }
        /// <summary>The runtime ended the session (the user quit from the headset's menu): the app should quit.</summary>
        public bool ExitRequested { get; private set; }
        public string RuntimeName { get; private set; }
        public string SystemName { get; private set; }
        public int EyeWidth { get; private set; }
        public int EyeHeight { get; private set; }
        public SDL_GPUTextureFormat SwapchainFormat { get; private set; }

        struct Chain { public ulong Handle; public IntPtr* Textures; public uint Index; public bool Held; }
        readonly Chain[] chains = new Chain[2];
        public readonly GpuTexture[] EyeTargets = new GpuTexture[2];

        // this frame
        public bool FrameBegun { get; private set; }
        public bool ShouldRender { get; private set; }
        /// <summary>Set by the renderer once both eyes are drawn into <see cref="EyeTargets"/> this frame.</summary>
        public bool Rendered;
        public long DisplayTime { get; private set; }
        public long DisplayPeriod { get; private set; }
        public readonly XrView[] Views = new XrView[2];
        /// <summary>The head (the view space) in the reference space, this frame.</summary>
        public XrPosef Head;
        /// <summary>Controllers (null if the runtime refused the action set).</summary>
        public XrInput Input { get; private set; }
        public long FramesSubmitted { get; private set; }
        /// <summary>XR_EXT_hand_tracking is enabled and the system tracks hands (<see cref="XrInput.Joints"/>).</summary>
        public bool HandTracking { get; private set; }
        /// <summary>Called after the views are located, before the game renders (controllers, input).</summary>
        public event Action<XrSystem> AfterBeginFrame;

        XrCompositionLayerProjectionView* layerViews;
        XrCompositionLayerProjection* layer;
        XrBaseHeader** layers;

        XrSystem(GpuDevice dev, ulong instance, ulong systemId)
        {
            this.dev = dev; this.systemId = systemId;
            var gipa = SdlXr.SDL_OpenXR_GetXrGetInstanceProcAddr();
            if (gipa == IntPtr.Zero) throw new Exception("OpenXR: the loader isn't loaded");
            Api = XrApi.Load(instance, gipa, HandTrackingRequested, PassthroughRequested);
            layerViews = (XrCompositionLayerProjectionView*)NativeMemory.AllocZeroed((nuint)(2 * sizeof(XrCompositionLayerProjectionView)));
            layer = (XrCompositionLayerProjection*)NativeMemory.AllocZeroed((nuint)sizeof(XrCompositionLayerProjection));
            layers = (XrBaseHeader**)NativeMemory.AllocZeroed((nuint)(2 * sizeof(IntPtr)));
            for (int e = 0; e < 2; e++) Views[e] = new XrView { Type = XrType.View, Pose = XrPosef.Identity };
            Head = XrPosef.Identity;
        }

        /// <summary>The GPU device properties that make SDL create the OpenXR instance with the device.
        /// <paramref name="outs"/> must stay valid until the device is created (two ulongs: instance, system id).</summary>
        public static void SetDeviceProperties(SDL_PropertiesID props, ulong* outs, string appName)
        {
            SDL_SetBooleanProperty(props, SDL_PROP_GPU_DEVICE_CREATE_XR_ENABLE_BOOLEAN, true);
            SDL_SetPointerProperty(props, SDL_PROP_GPU_DEVICE_CREATE_XR_INSTANCE_POINTER, (IntPtr)(&outs[0]));
            SDL_SetPointerProperty(props, SDL_PROP_GPU_DEVICE_CREATE_XR_SYSTEM_ID_POINTER, (IntPtr)(&outs[1]));
            SDL_SetNumberProperty(props, SDL_PROP_GPU_DEVICE_CREATE_XR_FORM_FACTOR_NUMBER, XrConst.FormFactorHmd);
            SDL_SetStringProperty(props, SDL_PROP_GPU_DEVICE_CREATE_XR_APPLICATION_NAME_STRING, appName);
            SDL_SetStringProperty(props, SDL_PROP_GPU_DEVICE_CREATE_XR_ENGINE_NAME_STRING, "Kettle");
            // optional instance extensions SDL adds to its own (XR_KHR_D3D12_enable), only those the runtime offers:
            // asking for one it lacks would fail xrCreateInstance
            HandTrackingRequested = RuntimeOffers(XrConst.HandTrackingExtension);
            PassthroughRequested = RuntimeOffers(XrConst.PassthroughExtension);
            int count = (HandTrackingRequested ? 1 : 0) + (PassthroughRequested ? 1 : 0);
            if (count > 0)
            {
                if (extensionNames == null)
                {
                    extensionNames = (byte**)NativeMemory.AllocZeroed((nuint)(2 * sizeof(IntPtr)));   // kept for the process's life
                    int k = 0;
                    if (HandTrackingRequested) extensionNames[k++] = (byte*)Marshal.StringToCoTaskMemUTF8(XrConst.HandTrackingExtension);
                    if (PassthroughRequested) extensionNames[k++] = (byte*)Marshal.StringToCoTaskMemUTF8(XrConst.PassthroughExtension);
                }
                SDL_SetNumberProperty(props, SDL_PROP_GPU_DEVICE_CREATE_XR_EXTENSION_COUNT_NUMBER, count);
                SDL_SetPointerProperty(props, SDL_PROP_GPU_DEVICE_CREATE_XR_EXTENSION_NAMES_POINTER, (IntPtr)extensionNames);
            }
            Log.Info($"XR: {XrConst.HandTrackingExtension} {(HandTrackingRequested ? "offered by the runtime: enabled" : "not offered by the runtime")}; "
                + $"{XrConst.PassthroughExtension} {(PassthroughRequested ? "offered: enabled" : "not offered")}");
        }

        static byte** extensionNames;
        /// <summary>The instance was asked for XR_EXT_hand_tracking (the runtime offers it).</summary>
        public static bool HandTrackingRequested { get; private set; }
        /// <summary>The instance was asked for XR_FB_passthrough (the runtime offers it).</summary>
        public static bool PassthroughRequested { get; private set; }

        // ------------------------------------------------------------------ mixed reality
        /// <summary>How the real world can show behind the game: "alpha blend" (the runtime's ALPHA_BLEND environment
        /// blend mode), "passthrough" (XR_FB_passthrough, a camera layer under the game's), or null (opaque only).</summary>
        public string MixedRealityMethod { get; private set; }
        /// <summary>Mixed reality on: the game's layer is blended over the real world by its alpha (the renderer writes
        /// alpha 0 where nothing was drawn). Ignored when <see cref="MixedRealityMethod"/> is null.</summary>
        public bool MixedReality
        {
            get => mixedReality && MixedRealityMethod != null;
            set
            {
                if (value == mixedReality) return;
                mixedReality = value;
                if (MixedRealityMethod == "passthrough") SetPassthrough(value);
                Log.Info($"XR: mixed reality {(MixedReality ? "on (" + MixedRealityMethod + ")" : value ? "unavailable on this runtime" : "off")}");
            }
        }
        bool mixedReality;
        ulong passthrough, passthroughLayer;
        XrCompositionLayerPassthroughFB* ptLayer;

        void FindMixedReality()
        {
            if (Api.EnumerateEnvironmentBlendModes != null)
            {
                uint n = 0;
                if (Api.EnumerateEnvironmentBlendModes(Api.Instance, systemId, XrConst.ViewConfigPrimaryStereo, 0, &n, null) >= 0 && n > 0)
                {
                    var modes = stackalloc int[(int)n];
                    if (Api.EnumerateEnvironmentBlendModes(Api.Instance, systemId, XrConst.ViewConfigPrimaryStereo, n, &n, modes) >= 0)
                        for (int i = 0; i < n; i++) if (modes[i] == XrConst.BlendAlpha) MixedRealityMethod = "alpha blend";
                }
            }
            if (MixedRealityMethod == null && PassthroughRequested && Api.HasPassthrough) MixedRealityMethod = "passthrough";
            Log.Info($"XR: mixed reality {(MixedRealityMethod != null ? "available (" + MixedRealityMethod + ")" : "not available (the runtime offers neither ALPHA_BLEND nor XR_FB_passthrough)")}");
        }

        void SetPassthrough(bool on)
        {
            if (on && passthrough == 0)
            {
                var ci = new XrPassthroughCreateInfoFB { Type = XrType.PassthroughCreateInfoFB, Flags = XrConst.PassthroughIsRunningAtCreation };
                ulong h;
                var r = Api.CreatePassthrough(session, &ci, &h);
                if (r < 0) { Log.Warn("XR: xrCreatePassthroughFB " + Api.Describe(r)); MixedRealityMethod = null; return; }
                passthrough = h;
                var li = new XrPassthroughLayerCreateInfoFB { Type = XrType.PassthroughLayerCreateInfoFB, Passthrough = h, Flags = XrConst.PassthroughIsRunningAtCreation, Purpose = XrConst.PassthroughPurposeReconstruction };
                r = Api.CreatePassthroughLayer(session, &li, &h);
                if (r < 0) { Log.Warn("XR: xrCreatePassthroughLayerFB " + Api.Describe(r)); MixedRealityMethod = null; return; }
                passthroughLayer = h;
                ptLayer = (XrCompositionLayerPassthroughFB*)NativeMemory.AllocZeroed((nuint)sizeof(XrCompositionLayerPassthroughFB));
                *ptLayer = new XrCompositionLayerPassthroughFB { Type = XrType.CompositionLayerPassthroughFB, LayerHandle = passthroughLayer };
                return;
            }
            if (passthrough == 0) return;
            if (on) { Api.PassthroughStart(passthrough); Api.PassthroughLayerResume(passthroughLayer); }
            else { Api.PassthroughLayerPause(passthroughLayer); Api.PassthroughPause(passthrough); }
        }

        /// <summary>Whether the OpenXR runtime offers an instance extension: xrEnumerateInstanceExtensionProperties through
        /// the loader SDL loads (SDL_OpenXR_LoadLibrary honours SDL_HINT_OPENXR_LIBRARY, so the mock answers too).</summary>
        static bool RuntimeOffers(string extension)
        {
            if (!SdlXr.SDL_OpenXR_LoadLibrary()) { Log.Warn("XR: SDL_OpenXR_LoadLibrary: " + SDL_GetError()); return false; }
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

        /// <summary>Creates the session, the reference spaces and one swapchain per eye on an XR-enabled device.</summary>
        public static XrSystem Create(GpuDevice dev, ulong instance, ulong systemId)
        {
            var x = new XrSystem(dev, instance, systemId);
            try { x.Init(); return x; }
            catch { x.Dispose(); throw; }
        }

        void Init()
        {
            var ip = new XrInstanceProperties { Type = XrType.InstanceProperties };
            if (Api.GetInstanceProperties(Api.Instance, &ip) >= 0) RuntimeName = Marshal.PtrToStringUTF8((IntPtr)ip.RuntimeName);
            var hp = new XrSystemHandTrackingPropertiesEXT { Type = XrType.SystemHandTrackingPropertiesEXT };
            var sp = new XrSystemProperties { Type = XrType.SystemProperties, Next = Api.HasHandTracking ? &hp : null };
            if (Api.GetSystemProperties(Api.Instance, systemId, &sp) >= 0) SystemName = Marshal.PtrToStringUTF8((IntPtr)sp.SystemName);
            HandTracking = Api.HasHandTracking && hp.SupportsHandTracking != 0;
            FindMixedReality();
            if (HandTrackingRequested) Log.Info($"XR: hand tracking {(HandTracking ? "supported by the system" : Api.HasHandTracking ? "not supported by the system" : "functions missing")}");

            var ci = new XrSessionCreateInfo { Type = XrType.SessionCreateInfo };
            ulong s;
            Api.Check(SdlXr.SDL_CreateGPUXRSession((IntPtr)dev.Handle, &ci, &s), "SDL_CreateGPUXRSession");
            session = s;

            var rs = new XrReferenceSpaceCreateInfo { Type = XrType.ReferenceSpaceCreateInfo, ReferenceSpaceType = XrConst.SpaceLocal, PoseInReferenceSpace = XrPosef.Identity };
            ulong sp1, sp2;
            Api.Check(Api.CreateReferenceSpace(session, &rs, &sp1), "xrCreateReferenceSpace LOCAL");
            space = sp1;
            rs.ReferenceSpaceType = XrConst.SpaceView;
            Api.Check(Api.CreateReferenceSpace(session, &rs, &sp2), "xrCreateReferenceSpace VIEW");
            viewSpace = sp2;
            try { Input = new XrInput(Api, Api.Instance, session, HandTracking); }
            catch (Exception e) { Log.Warn("XR: no controller input: " + e.Message); }

            uint n = 0;
            Api.Check(Api.EnumerateViewConfigurationViews(Api.Instance, systemId, XrConst.ViewConfigPrimaryStereo, 0, &n, null), "xrEnumerateViewConfigurationViews");
            if (n < 2) throw new Exception("OpenXR: the system has " + n + " stereo views");
            var vcv = stackalloc XrViewConfigurationView[(int)n];
            for (int i = 0; i < n; i++) vcv[i] = new XrViewConfigurationView { Type = XrType.ViewConfigurationView };
            Api.Check(Api.EnumerateViewConfigurationViews(Api.Instance, systemId, XrConst.ViewConfigPrimaryStereo, n, &n, vcv), "xrEnumerateViewConfigurationViews");
            EyeWidth = (int)vcv[0].RecommendedImageRectWidth; EyeHeight = (int)vcv[0].RecommendedImageRectHeight;

            int count;
            int* formats = SdlXr.SDL_GetGPUXRSwapchainFormats((IntPtr)dev.Handle, session, &count);
            if (formats == null) throw new Exception("SDL_GetGPUXRSwapchainFormats: " + SDL_GetError());
            var want = new[] { SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM_SRGB, SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_B8G8R8A8_UNORM_SRGB };
            SwapchainFormat = (SDL_GPUTextureFormat)formats[0];
            foreach (var w in want)
            {
                bool found = false;
                for (int i = 0; i < count; i++) if (formats[i] == (int)w) { found = true; break; }
                if (found) { SwapchainFormat = w; break; }
            }
            SdlXr.SDL_free(formats);

            for (int e = 0; e < 2; e++)
            {
                var sci = new XrSwapchainCreateInfo
                {
                    Type = XrType.SwapchainCreateInfo, UsageFlags = XrConst.SwapchainUsageColorAttachment,
                    SampleCount = 1, Width = (uint)EyeWidth, Height = (uint)EyeHeight, FaceCount = 1, ArraySize = 1, MipCount = 1,
                };
                ulong sc; IntPtr* tex;
                Api.Check(SdlXr.SDL_CreateGPUXRSwapchain((IntPtr)dev.Handle, session, &sci, (int)SwapchainFormat, &sc, &tex), "SDL_CreateGPUXRSwapchain");
                chains[e] = new Chain { Handle = sc, Textures = tex };
                EyeTargets[e] = GpuTexture.CreateTarget(dev, EyeWidth, EyeHeight, GpuDevice.BackbufferFormat, sampled: true, name: e == 0 ? "XrLeftEye" : "XrRightEye");
            }

            *layer = new XrCompositionLayerProjection { Type = XrType.CompositionLayerProjection, Space = space, ViewCount = 2, Views = layerViews };
            layers[0] = (XrBaseHeader*)layer;
            for (int e = 0; e < 2; e++)
                layerViews[e] = new XrCompositionLayerProjectionView
                {
                    Type = XrType.CompositionLayerProjectionView,
                    SubImage = new XrSwapchainSubImage { Swapchain = chains[e].Handle, ImageRect = new XrRect2Di { Width = EyeWidth, Height = EyeHeight } },
                };
            Log.Info($"XR: {RuntimeName} / {SystemName}: session created, eyes {EyeWidth}x{EyeHeight} {SwapchainFormat}");
        }

        /// <summary>Handles the runtime's events (session state changes). Call once a frame before <see cref="BeginFrame"/>.</summary>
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
                    Log.Info($"XR: session {old} → {State}");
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

        /// <summary>xrWaitFrame (blocks until the runtime wants the next frame), xrBeginFrame and xrLocateViews.</summary>
        public void BeginFrame()
        {
            FrameBegun = false; ShouldRender = false; Rendered = false;
            if (!Running) return;
            var fs = new XrFrameState { Type = XrType.FrameState };
            var r = Api.WaitFrame(session, null, &fs);
            if (r < 0) { Log.Warn("XR: xrWaitFrame " + Api.Describe(r)); return; }
            DisplayTime = fs.PredictedDisplayTime; DisplayPeriod = fs.PredictedDisplayPeriod;
            r = Api.BeginFrame(session, null);
            if (r < 0) { Log.Warn("XR: xrBeginFrame " + Api.Describe(r)); return; }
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
            AfterBeginFrame?.Invoke(this);
        }

        /// <summary>Acquires each eye's swapchain image and records the copy of <see cref="EyeTargets"/> into it.
        /// Call on the frame's command buffer before it is submitted.</summary>
        public void RecordCopies(SDL_GPUCommandBuffer* cmd)
        {
            if (!FrameBegun || !ShouldRender || !Rendered) return;
            for (int e = 0; e < 2; e++)
            {
                uint idx;
                var r = Api.AcquireSwapchainImage(chains[e].Handle, null, &idx);
                if (r < 0) { Log.Warn("XR: xrAcquireSwapchainImage " + Api.Describe(r)); Rendered = false; return; }
                var wi = new XrSwapchainImageWaitInfo { Type = XrType.SwapchainImageWaitInfo, Timeout = XrConst.InfiniteDuration };
                r = Api.WaitSwapchainImage(chains[e].Handle, &wi);
                chains[e].Index = idx; chains[e].Held = true;
                if (r < 0) { Log.Warn("XR: xrWaitSwapchainImage " + Api.Describe(r)); Rendered = false; return; }
                var blit = new SDL_GPUBlitInfo
                {
                    source = new SDL_GPUBlitRegion { texture = EyeTargets[e].Handle, w = (uint)EyeWidth, h = (uint)EyeHeight },
                    destination = new SDL_GPUBlitRegion { texture = (SDL_GPUTexture*)chains[e].Textures[idx], w = (uint)EyeWidth, h = (uint)EyeHeight },
                    load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_DONT_CARE,
                    filter = SDL_GPUFilter.SDL_GPU_FILTER_NEAREST,
                };
                SDL_BlitGPUTexture(cmd, &blit);
            }
        }

        /// <summary>Releases the swapchain images (the copies are submitted by now) and ends the frame with the eyes'
        /// projection layer, or with no layers when nothing was drawn.</summary>
        public void EndFrame()
        {
            if (!FrameBegun) return;
            bool any = false;
            for (int e = 0; e < 2; e++)
                if (chains[e].Held) { Api.ReleaseSwapchainImage(chains[e].Handle, null); chains[e].Held = false; any = true; }
            bool submit = any && Rendered;
            if (submit)
                for (int e = 0; e < 2; e++) { layerViews[e].Pose = Views[e].Pose; layerViews[e].Fov = Views[e].Fov; }
            // mixed reality: the game's layer goes over the world by its alpha (unpremultiplied: the renderer writes only
            // alpha), either through the runtime's ALPHA_BLEND mode or over a passthrough layer
            bool mr = MixedReality;
            layer->LayerFlags = mr ? XrConst.LayerBlendTextureSourceAlpha | XrConst.LayerUnpremultipliedAlpha : 0;
            uint count = 0;
            if (mr && MixedRealityMethod == "passthrough" && ptLayer != null) layers[count++] = (XrBaseHeader*)ptLayer;
            if (submit) layers[count++] = (XrBaseHeader*)layer;
            var fe = new XrFrameEndInfo
            {
                Type = XrType.FrameEndInfo, DisplayTime = DisplayTime,
                EnvironmentBlendMode = mr && MixedRealityMethod == "alpha blend" ? XrConst.BlendAlpha : XrConst.BlendOpaque,
                LayerCount = count, Layers = count > 0 ? layers : null,
            };
            var r = Api.EndFrame(session, &fe);
            if (r < 0) Log.Warn("XR: xrEndFrame " + Api.Describe(r));
            else if (submit) FramesSubmitted++;
            FrameBegun = false;
        }

        /// <summary>Asks the runtime to end the session (it answers with STOPPING, then EXITING).</summary>
        public void RequestExit() { if (Running) Api.RequestExitSession(session); }

        /// <summary>An eye's view in the reference space as engine (Unity-handed) position, rotation and the four
        /// field-of-view angles in radians (left and down negative).</summary>
        public void EyePose(int e, out Vector3 position, out Quaternion rotation, out XrFovf fov)
        {
            position = XrMath.ToUnity(Views[e].Pose.Position);
            rotation = XrMath.ToUnity(Views[e].Pose.Orientation);
            fov = Views[e].Fov;
        }

        public ulong Session => session;
        public ulong Space => space;

        public void Dispose()
        {
            for (int e = 0; e < 2; e++)
            {
                // Not SDL_DestroyGPUXRSwapchain: SDL (Dec 2026) frees its texture containers as if they were textures
                // and crashes. Destroying the session destroys its swapchains; SDL's small wrappers leak at shutdown.
                chains[e] = default;
                EyeTargets[e]?.Dispose(); EyeTargets[e] = null;
            }
            Input?.DestroyHandTrackers();   // hand trackers are children of the session
            if (passthroughLayer != 0) { Api.DestroyPassthroughLayer(passthroughLayer); passthroughLayer = 0; }
            if (passthrough != 0) { Api.DestroyPassthrough(passthrough); passthrough = 0; }
            if (ptLayer != null) { NativeMemory.Free(ptLayer); ptLayer = null; }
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
                        Rendered = false;
                        EndFrame();
                    }
                }
                Api.DestroySession(session); session = 0;
            }
            if (layerViews != null) { NativeMemory.Free(layerViews); NativeMemory.Free(layer); NativeMemory.Free(layers); layerViews = null; }
        }
    }
}
