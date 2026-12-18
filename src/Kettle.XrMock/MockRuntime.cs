using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Kettle.Render.Xr;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace Kettle.XrMock
{
    /// <summary>
    /// A headset-less OpenXR runtime for checking the engine's XR path without a headset (<c>--xr-mock</c>). It stands
    /// in for the OpenXR loader: <see cref="Install"/> writes a jump-stub DLL (<see cref="TrampolineDll"/>) whose
    /// exports call the C# functions below, and points SDL's OpenXR loader hint at it. It implements what SDL and the
    /// engine call: an instance with XR_KHR_D3D12_enable on the default adapter, a stereo HMD system, a session with the
    /// usual state changes, D3D12 swapchain textures created on the app's device, xrWaitFrame pacing (optional), eye
    /// views from a scripted head pose, and xrEndFrame checks. It can read back what was submitted and save it as a PNG,
    /// so a headless run shows what a headset would display.
    /// Environment: KETTLE_XR_MOCK_SIZE=WxH (per eye, default 960x1000), KETTLE_XR_MOCK_HEAD="yaw,pitch[,x,y,z]"
    /// (degrees, metres; Unity convention, yaw right-positive), KETTLE_XR_MOCK_HZ (pace xrWaitFrame; default off),
    /// KETTLE_XR_MOCK_SHOT=path.png@frame[;path2.png@frame2] (save the submitted eyes of those submitted frames),
    /// KETTLE_XR_MOCK_NO_HAND_TRACKING=1 (don't offer XR_EXT_hand_tracking: a runtime without it).
    /// XR_EXT_hand_tracking: hand trackers answer from the hands script's bare-hand keys (<see cref="MockHands"/>);
    /// creation, location and destruction are checked against the session, the spaces and the frame times.
    /// </summary>
    public static unsafe class MockRuntime
    {
        static readonly string[] Exports =
        {
            "xrGetInstanceProcAddr", "xrEnumerateApiLayerProperties", "xrEnumerateInstanceExtensionProperties", "xrCreateInstance",
            "xrDestroyInstance", "xrGetInstanceProperties", "xrPollEvent", "xrResultToString", "xrStructureTypeToString",
            "xrGetSystem", "xrGetSystemProperties", "xrEnumerateEnvironmentBlendModes", "xrCreateSession", "xrDestroySession",
            "xrEnumerateReferenceSpaces", "xrCreateReferenceSpace", "xrGetReferenceSpaceBoundsRect", "xrCreateActionSpace",
            "xrLocateSpace", "xrDestroySpace", "xrEnumerateViewConfigurations", "xrGetViewConfigurationProperties",
            "xrEnumerateViewConfigurationViews", "xrEnumerateSwapchainFormats", "xrCreateSwapchain", "xrDestroySwapchain",
            "xrEnumerateSwapchainImages", "xrAcquireSwapchainImage", "xrWaitSwapchainImage", "xrReleaseSwapchainImage",
            "xrBeginSession", "xrEndSession", "xrRequestExitSession", "xrWaitFrame", "xrBeginFrame", "xrEndFrame", "xrLocateViews",
            "xrStringToPath", "xrPathToString", "xrCreateActionSet", "xrDestroyActionSet", "xrCreateAction", "xrDestroyAction",
            "xrSuggestInteractionProfileBindings", "xrAttachSessionActionSets", "xrGetCurrentInteractionProfile",
            "xrGetActionStateBoolean", "xrGetActionStateFloat", "xrGetActionStateVector2f", "xrGetActionStatePose", "xrSyncActions",
            "xrEnumerateBoundSourcesForAction", "xrGetInputSourceLocalizedName", "xrApplyHapticFeedback", "xrStopHapticFeedback",
            "xrInitializeLoaderKHR", "xrLocateSpaces",
        };

        static readonly Dictionary<string, IntPtr> fns = new Dictionary<string, IntPtr>();
        static IntPtr module;
        public static string DllPath { get; private set; }
        public static bool Installed => module != IntPtr.Zero;

        // ---- state
        static ulong nextHandle = 0x1000;
        static ulong instance, session;
        static readonly Queue<XrSessionState> events = new Queue<XrSessionState>();
        static XrSessionState state;
        static ulong viewSpace;
        static int eyeW = 960, eyeH = 1000;
        static float headYaw, headPitch; static Vector3 headPos;
        static int hz;
        static readonly List<(string path, long frame)> shots = new List<(string, long)>();
        static readonly Stopwatch clock = Stopwatch.StartNew();
        static long lastWait;
        static long framesEnded, framesWithLayers;
        static int validationErrors;
        static ID3D12Device device; static ID3D12CommandQueue queue;
        sealed class Chain { public ID3D12Resource[] Images; public int W, H; public long Format; public uint Next; public int Acquired = -1, Waited = -1, LastReleased = -1; }
        static readonly Dictionary<ulong, Chain> chains = new Dictionary<ulong, Chain>();
        static readonly Dictionary<string, ulong> pathIds = new Dictionary<string, ulong>();
        static readonly List<string> pathNames = new List<string> { "" };
        // controllers: action names, and which action/hand each action space follows
        static readonly Dictionary<ulong, string> actionNames = new Dictionary<ulong, string>();
        static readonly Dictionary<ulong, (string action, int hand)> actionSpaces = new Dictionary<ulong, (string, int)>();
        static long waitFrames, hapticCalls;
        static bool synced;
        // XR_EXT_hand_tracking
        static bool handTrackingOffered = true, handTrackingEnabled;
        static readonly Dictionary<ulong, int> handTrackers = new Dictionary<ulong, int>();   // tracker → 0 left, 1 right
        static readonly HashSet<ulong> spaces = new HashSet<ulong>();
        static long lastPredicted, jointLocates, jointLocatesTracked;
        static readonly Vector3[] jPos = new Vector3[XrConst.HandJointCount];
        static readonly Quaternion[] jRot = new Quaternion[XrConst.HandJointCount];
        static readonly float[] jRad = new float[XrConst.HandJointCount];
        static readonly string[] handFunctions = { "xrCreateHandTrackerEXT", "xrDestroyHandTrackerEXT", "xrLocateHandJointsEXT" };
        // mixed reality: KETTLE_XR_MOCK_MR = passthrough (default: XR_FB_passthrough, like a Quest over Link), alpha (the
        // ALPHA_BLEND environment blend mode, no extension) or none (opaque only)
        static bool passthroughOffered = true, passthroughEnabled, alphaBlendOffered;
        static ulong ptHandle, ptLayerHandle; static bool ptRunning, ptLayerRunning;
        static long framesMixed;
        static readonly string[] passthroughFunctions = { "xrCreatePassthroughFB", "xrDestroyPassthroughFB", "xrPassthroughStartFB", "xrPassthroughPauseFB",
            "xrCreatePassthroughLayerFB", "xrDestroyPassthroughLayerFB", "xrPassthroughLayerResumeFB", "xrPassthroughLayerPauseFB" };

        // Typical headset angles (radians), as in the engine's --stereo preview: wider outside than inside, more below.
        const float Inner = 0.70f, Outer = 0.87f, Up = 0.80f, Down = 0.87f, Ipd = 0.064f;

        /// <summary>Writes the stub DLL next to the engine, loads it, fills its slots and makes SDL use it as the OpenXR
        /// loader. Call before the GPU device is created.</summary>
        public static void Install()
        {
            if (module != IntPtr.Zero) return;
            ReadSettings();
            Register();
            DllPath = Path.Combine(AppContext.BaseDirectory, "kettle_xr_mock.dll");
            var bytes = TrampolineDll.Build("kettle_xr_mock.dll", Exports);
            try { File.WriteAllBytes(DllPath, bytes); }
            catch (IOException) { DllPath = Path.Combine(Path.GetTempPath(), $"kettle_xr_mock_{Environment.ProcessId}.dll"); File.WriteAllBytes(DllPath, bytes); }
            module = NativeLibrary.Load(DllPath);
            var slots = (IntPtr*)NativeLibrary.GetExport(module, TrampolineDll.SlotsExport);
            for (int i = 0; i < Exports.Length; i++)
                slots[i] = fns.TryGetValue(Exports[i], out var f) ? f : (IntPtr)(delegate* unmanaged<XrResult>)&Unsupported;
            SDL.SDL3.SDL_SetHint(SDL.SDL3.SDL_HINT_OPENXR_LIBRARY, DllPath);
            Log.Info($"XR mock: runtime installed ({DllPath}), eyes {eyeW}x{eyeH}, head yaw {headYaw}° pitch {headPitch}°{(hz > 0 ? $", paced at {hz} Hz" : "")}, {(handTrackingOffered ? "offers" : "without")} XR_EXT_hand_tracking");
        }

        static void ReadSettings()
        {
            var size = Environment.GetEnvironmentVariable("KETTLE_XR_MOCK_SIZE");
            if (!string.IsNullOrEmpty(size))
            {
                var p = size.Split('x');
                if (p.Length == 2 && int.TryParse(p[0], out var w) && int.TryParse(p[1], out var h)) { eyeW = w; eyeH = h; }
            }
            var head = Environment.GetEnvironmentVariable("KETTLE_XR_MOCK_HEAD");
            if (!string.IsNullOrEmpty(head))
            {
                var p = head.Split(',');
                float F(int i) => i < p.Length && float.TryParse(p[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
                headYaw = F(0); headPitch = F(1); headPos = new Vector3(F(2), F(3), F(4));
            }
            int.TryParse(Environment.GetEnvironmentVariable("KETTLE_XR_MOCK_HZ"), out hz);
            handTrackingOffered = Environment.GetEnvironmentVariable("KETTLE_XR_MOCK_NO_HAND_TRACKING") != "1";
            var mr = Environment.GetEnvironmentVariable("KETTLE_XR_MOCK_MR");
            passthroughOffered = mr == null || mr == "passthrough";
            alphaBlendOffered = mr == "alpha";
            var hands = Environment.GetEnvironmentVariable("KETTLE_XR_MOCK_HANDS");
            if (!string.IsNullOrEmpty(hands))
            {
                try { MockHands.Load(hands); Log.Info($"XR mock: scripted controllers from {hands}"); }
                catch (Exception e) { Log.Warn($"XR mock: hands script {hands}: {e.Message}"); }
            }
            var shot = Environment.GetEnvironmentVariable("KETTLE_XR_MOCK_SHOT");
            if (!string.IsNullOrEmpty(shot))
            {
                foreach (var one in shot.Split(';', StringSplitOptions.RemoveEmptyEntries))   // "a.png@300;b.png@560"
                {
                    int at = one.LastIndexOf('@');
                    shots.Add((at > 0 ? one.Substring(0, at) : one, at > 0 && long.TryParse(one.Substring(at + 1), out var f) ? f : 60));
                }
            }
        }

        public static string Summary => $"XR mock: {framesEnded} frames ended, {framesWithLayers} with a projection layer, {hapticCalls} haptic pulses, " +
            (handTrackingEnabled ? $"hand joints located {jointLocates} times ({jointLocatesTracked} tracked), " : "") +
            (framesMixed > 0 ? $"{framesMixed} frames blended over the room ({(alphaBlendOffered ? "ALPHA_BLEND" : "passthrough layer")}), " : "") + $"{validationErrors} validation errors";

        // ------------------------------------------------------------------ registration
        static void Add(string name, IntPtr fn) => fns[name] = fn;
        static void Register()
        {
            Add("xrGetInstanceProcAddr", (IntPtr)(delegate* unmanaged<ulong, byte*, IntPtr*, XrResult>)&GetInstanceProcAddr);
            Add("xrEnumerateApiLayerProperties", (IntPtr)(delegate* unmanaged<uint, uint*, void*, XrResult>)&EnumerateApiLayerProperties);
            Add("xrEnumerateInstanceExtensionProperties", (IntPtr)(delegate* unmanaged<byte*, uint, uint*, XrExtensionProperties*, XrResult>)&EnumerateInstanceExtensionProperties);
            Add("xrCreateInstance", (IntPtr)(delegate* unmanaged<XrInstanceCreateInfo*, ulong*, XrResult>)&CreateInstance);
            Add("xrDestroyInstance", (IntPtr)(delegate* unmanaged<ulong, XrResult>)&Ok1);
            Add("xrGetInstanceProperties", (IntPtr)(delegate* unmanaged<ulong, XrInstanceProperties*, XrResult>)&GetInstanceProperties);
            Add("xrPollEvent", (IntPtr)(delegate* unmanaged<ulong, XrEventDataBuffer*, XrResult>)&PollEvent);
            Add("xrResultToString", (IntPtr)(delegate* unmanaged<ulong, XrResult, byte*, XrResult>)&ResultToString);
            Add("xrStructureTypeToString", (IntPtr)(delegate* unmanaged<ulong, XrType, byte*, XrResult>)&StructureTypeToString);
            Add("xrGetSystem", (IntPtr)(delegate* unmanaged<ulong, XrSystemGetInfo*, ulong*, XrResult>)&GetSystem);
            Add("xrGetSystemProperties", (IntPtr)(delegate* unmanaged<ulong, ulong, XrSystemProperties*, XrResult>)&GetSystemProperties);
            Add("xrEnumerateEnvironmentBlendModes", (IntPtr)(delegate* unmanaged<ulong, ulong, int, uint, uint*, int*, XrResult>)&EnumerateEnvironmentBlendModes);
            Add("xrGetD3D12GraphicsRequirementsKHR", (IntPtr)(delegate* unmanaged<ulong, ulong, XrGraphicsRequirementsD3D12KHR*, XrResult>)&GetD3D12GraphicsRequirements);
            Add("xrCreateSession", (IntPtr)(delegate* unmanaged<ulong, XrSessionCreateInfo*, ulong*, XrResult>)&CreateSession);
            Add("xrDestroySession", (IntPtr)(delegate* unmanaged<ulong, XrResult>)&DestroySession);
            Add("xrEnumerateReferenceSpaces", (IntPtr)(delegate* unmanaged<ulong, uint, uint*, int*, XrResult>)&EnumerateReferenceSpaces);
            Add("xrCreateReferenceSpace", (IntPtr)(delegate* unmanaged<ulong, XrReferenceSpaceCreateInfo*, ulong*, XrResult>)&CreateReferenceSpace);
            Add("xrGetReferenceSpaceBoundsRect", (IntPtr)(delegate* unmanaged<ulong, int, XrVector2f*, XrResult>)&GetReferenceSpaceBoundsRect);
            Add("xrCreateActionSpace", (IntPtr)(delegate* unmanaged<ulong, XrActionSpaceCreateInfo*, ulong*, XrResult>)&CreateActionSpace);
            Add("xrLocateSpace", (IntPtr)(delegate* unmanaged<ulong, ulong, long, XrSpaceLocation*, XrResult>)&LocateSpace);
            Add("xrDestroySpace", (IntPtr)(delegate* unmanaged<ulong, XrResult>)&DestroySpace);
            Add("xrEnumerateViewConfigurations", (IntPtr)(delegate* unmanaged<ulong, ulong, uint, uint*, int*, XrResult>)&EnumerateViewConfigurations);
            Add("xrGetViewConfigurationProperties", (IntPtr)(delegate* unmanaged<ulong, ulong, int, XrBaseHeader*, XrResult>)&GetViewConfigurationProperties);
            Add("xrEnumerateViewConfigurationViews", (IntPtr)(delegate* unmanaged<ulong, ulong, int, uint, uint*, XrViewConfigurationView*, XrResult>)&EnumerateViewConfigurationViews);
            Add("xrEnumerateSwapchainFormats", (IntPtr)(delegate* unmanaged<ulong, uint, uint*, long*, XrResult>)&EnumerateSwapchainFormats);
            Add("xrCreateSwapchain", (IntPtr)(delegate* unmanaged<ulong, XrSwapchainCreateInfo*, ulong*, XrResult>)&CreateSwapchain);
            Add("xrDestroySwapchain", (IntPtr)(delegate* unmanaged<ulong, XrResult>)&DestroySwapchain);
            Add("xrEnumerateSwapchainImages", (IntPtr)(delegate* unmanaged<ulong, uint, uint*, XrSwapchainImageD3D12KHR*, XrResult>)&EnumerateSwapchainImages);
            Add("xrAcquireSwapchainImage", (IntPtr)(delegate* unmanaged<ulong, void*, uint*, XrResult>)&AcquireSwapchainImage);
            Add("xrWaitSwapchainImage", (IntPtr)(delegate* unmanaged<ulong, XrSwapchainImageWaitInfo*, XrResult>)&WaitSwapchainImage);
            Add("xrReleaseSwapchainImage", (IntPtr)(delegate* unmanaged<ulong, void*, XrResult>)&ReleaseSwapchainImage);
            Add("xrBeginSession", (IntPtr)(delegate* unmanaged<ulong, XrSessionBeginInfo*, XrResult>)&BeginSession);
            Add("xrEndSession", (IntPtr)(delegate* unmanaged<ulong, XrResult>)&EndSession);
            Add("xrRequestExitSession", (IntPtr)(delegate* unmanaged<ulong, XrResult>)&RequestExitSession);
            Add("xrWaitFrame", (IntPtr)(delegate* unmanaged<ulong, void*, XrFrameState*, XrResult>)&WaitFrame);
            Add("xrBeginFrame", (IntPtr)(delegate* unmanaged<ulong, void*, XrResult>)&BeginFrame);
            Add("xrEndFrame", (IntPtr)(delegate* unmanaged<ulong, XrFrameEndInfo*, XrResult>)&EndFrame);
            Add("xrLocateViews", (IntPtr)(delegate* unmanaged<ulong, XrViewLocateInfo*, XrViewState*, uint, uint*, XrView*, XrResult>)&LocateViews);
            Add("xrStringToPath", (IntPtr)(delegate* unmanaged<ulong, byte*, ulong*, XrResult>)&StringToPath);
            Add("xrPathToString", (IntPtr)(delegate* unmanaged<ulong, ulong, uint, uint*, byte*, XrResult>)&PathToString);
            Add("xrCreateActionSet", (IntPtr)(delegate* unmanaged<ulong, XrActionSetCreateInfo*, ulong*, XrResult>)&CreateActionSet);
            Add("xrDestroyActionSet", (IntPtr)(delegate* unmanaged<ulong, XrResult>)&Ok1);
            Add("xrCreateAction", (IntPtr)(delegate* unmanaged<ulong, XrActionCreateInfo*, ulong*, XrResult>)&CreateAction);
            Add("xrDestroyAction", (IntPtr)(delegate* unmanaged<ulong, XrResult>)&Ok1);
            Add("xrSuggestInteractionProfileBindings", (IntPtr)(delegate* unmanaged<ulong, XrInteractionProfileSuggestedBinding*, XrResult>)&SuggestBindings);
            Add("xrAttachSessionActionSets", (IntPtr)(delegate* unmanaged<ulong, XrSessionActionSetsAttachInfo*, XrResult>)&AttachActionSets);
            Add("xrGetCurrentInteractionProfile", (IntPtr)(delegate* unmanaged<ulong, ulong, XrBaseHeader*, XrResult>)&GetCurrentInteractionProfile);
            Add("xrSyncActions", (IntPtr)(delegate* unmanaged<ulong, XrActionsSyncInfo*, XrResult>)&SyncActions);
            Add("xrGetActionStateBoolean", (IntPtr)(delegate* unmanaged<ulong, XrActionStateGetInfo*, XrActionStateBoolean*, XrResult>)&GetActionStateBoolean);
            Add("xrGetActionStateFloat", (IntPtr)(delegate* unmanaged<ulong, XrActionStateGetInfo*, XrActionStateFloat*, XrResult>)&GetActionStateFloat);
            Add("xrGetActionStateVector2f", (IntPtr)(delegate* unmanaged<ulong, XrActionStateGetInfo*, XrActionStateVector2f*, XrResult>)&GetActionStateVector2f);
            Add("xrGetActionStatePose", (IntPtr)(delegate* unmanaged<ulong, XrActionStateGetInfo*, XrActionStatePose*, XrResult>)&GetActionStatePose);
            Add("xrApplyHapticFeedback", (IntPtr)(delegate* unmanaged<ulong, XrHapticActionInfo*, XrHapticVibration*, XrResult>)&ApplyHaptic);
            Add("xrStopHapticFeedback", (IntPtr)(delegate* unmanaged<ulong, XrHapticActionInfo*, XrResult>)&StopHaptic);
            Add("xrCreateHandTrackerEXT", (IntPtr)(delegate* unmanaged<ulong, XrHandTrackerCreateInfoEXT*, ulong*, XrResult>)&CreateHandTracker);
            Add("xrDestroyHandTrackerEXT", (IntPtr)(delegate* unmanaged<ulong, XrResult>)&DestroyHandTracker);
            Add("xrLocateHandJointsEXT", (IntPtr)(delegate* unmanaged<ulong, XrHandJointsLocateInfoEXT*, XrHandJointLocationsEXT*, XrResult>)&LocateHandJoints);
            Add("xrCreatePassthroughFB", (IntPtr)(delegate* unmanaged<ulong, XrPassthroughCreateInfoFB*, ulong*, XrResult>)&CreatePassthrough);
            Add("xrDestroyPassthroughFB", (IntPtr)(delegate* unmanaged<ulong, XrResult>)&DestroyPassthrough);
            Add("xrPassthroughStartFB", (IntPtr)(delegate* unmanaged<ulong, XrResult>)&PassthroughStart);
            Add("xrPassthroughPauseFB", (IntPtr)(delegate* unmanaged<ulong, XrResult>)&PassthroughPause);
            Add("xrCreatePassthroughLayerFB", (IntPtr)(delegate* unmanaged<ulong, XrPassthroughLayerCreateInfoFB*, ulong*, XrResult>)&CreatePassthroughLayer);
            Add("xrDestroyPassthroughLayerFB", (IntPtr)(delegate* unmanaged<ulong, XrResult>)&DestroyPassthroughLayer);
            Add("xrPassthroughLayerResumeFB", (IntPtr)(delegate* unmanaged<ulong, XrResult>)&PassthroughLayerResume);
            Add("xrPassthroughLayerPauseFB", (IntPtr)(delegate* unmanaged<ulong, XrResult>)&PassthroughLayerPause);
        }

        // ------------------------------------------------------------------ helpers
        static ulong NewHandle() => ++nextHandle;
        static XrResult Fail(Exception e, [CallerMemberName] string fn = null) { Log.Warn($"XR mock: {fn}: {e.Message}"); return XrResult.ErrorRuntimeFailure; }
        static void Invalid(string what) { validationErrors++; if (validationErrors <= 10) Log.Warn("XR mock: invalid use: " + what); }
        static void WriteString(byte* dst, int size, string s) => XrApi.SetString(dst, size, s);
        static string Str(byte* s) => Marshal.PtrToStringUTF8((IntPtr)s);
        static XrResult Enumerate<T>(uint cap, uint* count, T* dst, ReadOnlySpan<T> items) where T : unmanaged
        {
            *count = (uint)items.Length;
            if (cap == 0) return XrResult.Success;
            if (cap < items.Length) return XrResult.ErrorSizeInsufficient;
            for (int i = 0; i < items.Length; i++) dst[i] = items[i];
            return XrResult.Success;
        }
        static long Now() => (long)(clock.Elapsed.TotalMilliseconds * 1_000_000.0) + 1_000_000_000L;
        static void Push(XrSessionState s) => events.Enqueue(s);

        [UnmanagedCallersOnly] static XrResult Unsupported() => XrResult.ErrorFunctionUnsupported;
        [UnmanagedCallersOnly] static XrResult Ok1(ulong h) => XrResult.Success;

        // ------------------------------------------------------------------ instance
        [UnmanagedCallersOnly]
        static XrResult GetInstanceProcAddr(ulong inst, byte* name, IntPtr* fn)
        {
            string n = Str(name);
            // an extension's functions exist only on an instance created with it
            if (!handTrackingEnabled && Array.IndexOf(handFunctions, n) >= 0) { *fn = IntPtr.Zero; return XrResult.ErrorFunctionUnsupported; }
            if (!passthroughEnabled && Array.IndexOf(passthroughFunctions, n) >= 0) { *fn = IntPtr.Zero; return XrResult.ErrorFunctionUnsupported; }
            if (fns.TryGetValue(n, out var f)) { *fn = f; return XrResult.Success; }
            *fn = IntPtr.Zero;
            return XrResult.ErrorFunctionUnsupported;
        }

        [UnmanagedCallersOnly] static XrResult EnumerateApiLayerProperties(uint cap, uint* count, void* props) { *count = 0; return XrResult.Success; }

        [UnmanagedCallersOnly]
        static XrResult EnumerateInstanceExtensionProperties(byte* layer, uint cap, uint* count, XrExtensionProperties* props)
        {
            uint n = 1u + (handTrackingOffered ? 1u : 0u) + (passthroughOffered ? 1u : 0u);
            *count = n;
            if (cap == 0) return XrResult.Success;
            if (cap < n) return XrResult.ErrorSizeInsufficient;
            for (int i = 0; i < n; i++) if (props[i].Type != XrType.ExtensionProperties) Invalid("extension properties struct type " + props[i].Type);
            WriteString(props[0].ExtensionName, 128, "XR_KHR_D3D12_enable");
            props[0].ExtensionVersion = 9;
            int k = 1;
            if (handTrackingOffered) { WriteString(props[k].ExtensionName, 128, XrConst.HandTrackingExtension); props[k++].ExtensionVersion = 4; }
            if (passthroughOffered) { WriteString(props[k].ExtensionName, 128, XrConst.PassthroughExtension); props[k++].ExtensionVersion = 3; }
            return XrResult.Success;
        }

        [UnmanagedCallersOnly]
        static XrResult CreateInstance(XrInstanceCreateInfo* ci, ulong* inst)
        {
            try
            {
                var sb = new StringBuilder();
                for (int i = 0; i < ci->EnabledExtensionCount; i++) sb.Append(i > 0 ? ", " : "").Append(Str(ci->EnabledExtensionNames[i]));
                bool hands = false, pt = false;
                for (int i = 0; i < ci->EnabledExtensionCount; i++)
                {
                    var ext = Str(ci->EnabledExtensionNames[i]);
                    if (ext == XrConst.HandTrackingExtension && handTrackingOffered) hands = true;
                    else if (ext == XrConst.PassthroughExtension && passthroughOffered) pt = true;
                    else if (ext != "XR_KHR_D3D12_enable") { Log.Warn("XR mock: xrCreateInstance asked for " + ext); return XrResult.ErrorExtensionNotPresent; }
                }
                handTrackingEnabled = hands; passthroughEnabled = pt;
                instance = NewHandle();
                *inst = instance;
                Log.Info($"XR mock: instance for '{Str(ci->ApplicationInfo.ApplicationName)}' / '{Str(ci->ApplicationInfo.EngineName)}', extensions {sb}");
                return XrResult.Success;
            }
            catch (Exception e) { return Fail(e); }
        }

        [UnmanagedCallersOnly]
        static XrResult GetInstanceProperties(ulong inst, XrInstanceProperties* p)
        {
            p->RuntimeVersion = XrConst.Version(1, 0, 0);
            WriteString(p->RuntimeName, 128, "Kettle mock runtime");
            return XrResult.Success;
        }

        [UnmanagedCallersOnly]
        static XrResult PollEvent(ulong inst, XrEventDataBuffer* ev)
        {
            if (events.Count == 0) return XrResult.EventUnavailable;
            var s = events.Dequeue();
            state = s;
            var e = (XrEventDataSessionStateChanged*)ev;
            e->Type = XrType.EventDataSessionStateChanged; e->Next = null; e->Session = session; e->State = s; e->Time = Now();
            return XrResult.Success;
        }

        [UnmanagedCallersOnly] static XrResult ResultToString(ulong inst, XrResult r, byte* buf) { WriteString(buf, 64, "XR_" + r); return XrResult.Success; }
        [UnmanagedCallersOnly] static XrResult StructureTypeToString(ulong inst, XrType t, byte* buf) { WriteString(buf, 64, "XR_TYPE_" + t); return XrResult.Success; }

        // ------------------------------------------------------------------ system
        [UnmanagedCallersOnly]
        static XrResult GetSystem(ulong inst, XrSystemGetInfo* gi, ulong* sys)
        {
            if (gi->FormFactor != XrConst.FormFactorHmd) return XrResult.ErrorFormFactorUnsupported;
            *sys = 1;
            return XrResult.Success;
        }

        [UnmanagedCallersOnly]
        static XrResult GetSystemProperties(ulong inst, ulong sys, XrSystemProperties* p)
        {
            p->SystemId = sys; p->VendorId = 0x4B45;
            WriteString(p->SystemName, 256, "Kettle mock headset");
            p->MaxSwapchainImageWidth = 4096; p->MaxSwapchainImageHeight = 4096; p->MaxLayerCount = 16;
            p->OrientationTracking = 1; p->PositionTracking = 1;
            for (var h = (XrBaseHeader*)p->Next; h != null; h = (XrBaseHeader*)h->Next)
                if (h->Type == XrType.SystemHandTrackingPropertiesEXT)
                {
                    if (!handTrackingEnabled) Invalid("XrSystemHandTrackingPropertiesEXT chained without XR_EXT_hand_tracking");
                    ((XrSystemHandTrackingPropertiesEXT*)h)->SupportsHandTracking = handTrackingEnabled ? 1u : 0u;
                }
            return XrResult.Success;
        }

        [UnmanagedCallersOnly]
        static XrResult EnumerateEnvironmentBlendModes(ulong inst, ulong sys, int vct, uint cap, uint* count, int* modes)
            => alphaBlendOffered ? Enumerate(cap, count, modes, stackalloc int[] { XrConst.BlendOpaque, XrConst.BlendAlpha })
                                 : Enumerate(cap, count, modes, stackalloc int[] { XrConst.BlendOpaque });

        [UnmanagedCallersOnly]
        static XrResult GetD3D12GraphicsRequirements(ulong inst, ulong sys, XrGraphicsRequirementsD3D12KHR* req)
        {
            try
            {
                using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
                factory.EnumAdapters1(0, out var adapter).CheckError();
                var luid = adapter.Description1.Luid;
                req->AdapterLuid = ((long)luid.HighPart << 32) | luid.LowPart;
                req->MinFeatureLevel = 0xb000;   // D3D_FEATURE_LEVEL_11_0
                Log.Info($"XR mock: graphics requirements: adapter '{adapter.Description1.Description}'");
                adapter.Dispose();
                return XrResult.Success;
            }
            catch (Exception e) { return Fail(e); }
        }

        [UnmanagedCallersOnly]
        static XrResult EnumerateViewConfigurations(ulong inst, ulong sys, uint cap, uint* count, int* types)
            => Enumerate(cap, count, types, stackalloc int[] { XrConst.ViewConfigPrimaryStereo });

        [UnmanagedCallersOnly]
        static XrResult GetViewConfigurationProperties(ulong inst, ulong sys, int vct, XrBaseHeader* p)
        {
            if (vct != XrConst.ViewConfigPrimaryStereo) return XrResult.ErrorViewConfigurationTypeUnsupported;
            var q = (int*)((byte*)p + 16);
            q[0] = vct; q[1] = 0;   // viewConfigurationType, fovMutable
            return XrResult.Success;
        }

        [UnmanagedCallersOnly]
        static XrResult EnumerateViewConfigurationViews(ulong inst, ulong sys, int vct, uint cap, uint* count, XrViewConfigurationView* views)
        {
            if (vct != XrConst.ViewConfigPrimaryStereo) return XrResult.ErrorViewConfigurationTypeUnsupported;
            *count = 2;
            if (cap == 0) return XrResult.Success;
            if (cap < 2) return XrResult.ErrorSizeInsufficient;
            for (int i = 0; i < 2; i++)
            {
                views[i].RecommendedImageRectWidth = (uint)eyeW; views[i].MaxImageRectWidth = 4096;
                views[i].RecommendedImageRectHeight = (uint)eyeH; views[i].MaxImageRectHeight = 4096;
                views[i].RecommendedSwapchainSampleCount = 1; views[i].MaxSwapchainSampleCount = 4;
            }
            return XrResult.Success;
        }

        // ------------------------------------------------------------------ session
        [UnmanagedCallersOnly]
        static XrResult CreateSession(ulong inst, XrSessionCreateInfo* ci, ulong* s)
        {
            try
            {
                XrGraphicsBindingD3D12KHR* binding = null;
                for (var h = (XrBaseHeader*)ci->Next; h != null; h = (XrBaseHeader*)h->Next)
                    if (h->Type == XrType.GraphicsBindingD3D12KHR) binding = (XrGraphicsBindingD3D12KHR*)h;
                if (binding == null || binding->Device == IntPtr.Zero || binding->Queue == IntPtr.Zero) return XrResult.ErrorGraphicsDeviceInvalid;
                if (ci->SystemId != 1) return XrResult.ErrorSystemInvalid;
                Marshal.AddRef(binding->Device); Marshal.AddRef(binding->Queue);   // the wrappers below are kept for the process's life
                device = new ID3D12Device(binding->Device);
                queue = new ID3D12CommandQueue(binding->Queue);
                session = NewHandle();
                *s = session;
                Push(XrSessionState.Idle); Push(XrSessionState.Ready);
                Log.Info("XR mock: session created on the app's D3D12 device and queue");
                return XrResult.Success;
            }
            catch (Exception e) { return Fail(e); }
        }

        [UnmanagedCallersOnly]
        static XrResult DestroySession(ulong s)
        {
            if (handTrackers.Count > 0) { Invalid($"{handTrackers.Count} hand tracker(s) outlive the session"); handTrackers.Clear(); }
            session = 0; Log.Info(Summary); return XrResult.Success;
        }

        [UnmanagedCallersOnly]
        static XrResult BeginSession(ulong s, XrSessionBeginInfo* bi)
        {
            if (state != XrSessionState.Ready) { Invalid("xrBeginSession while " + state); return XrResult.ErrorSessionNotReady; }
            if (bi->PrimaryViewConfigurationType != XrConst.ViewConfigPrimaryStereo) return XrResult.ErrorViewConfigurationTypeUnsupported;
            Push(XrSessionState.Synchronized); Push(XrSessionState.Visible); Push(XrSessionState.Focused);
            return XrResult.Success;
        }

        [UnmanagedCallersOnly]
        static XrResult EndSession(ulong s)
        {
            if (state != XrSessionState.Stopping) { Invalid("xrEndSession while " + state); return XrResult.ErrorSessionNotStopping; }
            Push(XrSessionState.Idle); Push(XrSessionState.Exiting);
            return XrResult.Success;
        }

        [UnmanagedCallersOnly] static XrResult RequestExitSession(ulong s) { Push(XrSessionState.Stopping); return XrResult.Success; }

        // ------------------------------------------------------------------ spaces
        [UnmanagedCallersOnly]
        static XrResult EnumerateReferenceSpaces(ulong s, uint cap, uint* count, int* spaces)
            => Enumerate(cap, count, spaces, stackalloc int[] { XrConst.SpaceView, XrConst.SpaceLocal, XrConst.SpaceStage });

        [UnmanagedCallersOnly]
        static XrResult CreateReferenceSpace(ulong s, XrReferenceSpaceCreateInfo* ci, ulong* space)
        {
            *space = NewHandle();
            spaces.Add(*space);
            if (ci->ReferenceSpaceType == XrConst.SpaceView) viewSpace = *space;
            return XrResult.Success;
        }

        [UnmanagedCallersOnly] static XrResult GetReferenceSpaceBoundsRect(ulong s, int type, XrVector2f* b) { *b = default; return XrResult.SpaceBoundsUnavailable; }
        [UnmanagedCallersOnly]
        static XrResult CreateActionSpace(ulong s, XrActionSpaceCreateInfo* ci, ulong* space)
        {
            *space = NewHandle();
            if (!actionNames.TryGetValue(ci->Action, out var name)) { Invalid("xrCreateActionSpace: unknown action"); return XrResult.ErrorHandleInvalid; }
            actionSpaces[*space] = (name, HandOf(ci->SubactionPath));
            spaces.Add(*space);
            return XrResult.Success;
        }

        [UnmanagedCallersOnly]
        static XrResult DestroySpace(ulong space)
        {
            if (!spaces.Remove(space)) { Invalid("xrDestroySpace of an unknown space"); return XrResult.ErrorHandleInvalid; }
            return XrResult.Success;
        }

        static int HandOf(ulong path) => path > 0 && path < (ulong)pathNames.Count ? pathNames[(int)path] == "/user/hand/left" ? 0 : pathNames[(int)path] == "/user/hand/right" ? 1 : -1 : -1;

        static Quaternion HeadRotation() => Quaternion.CreateFromYawPitchRoll(headYaw * MathF.PI / 180f, headPitch * MathF.PI / 180f, 0);   // Unity-handed

        [UnmanagedCallersOnly]
        static XrResult LocateSpace(ulong space, ulong baseSpace, long time, XrSpaceLocation* loc)
        {
            if (space == viewSpace)
            {
                loc->Pose = new XrPosef { Orientation = XrMath.FromUnity(HeadRotation()), Position = XrMath.FromUnity(headPos) };
                loc->LocationFlags = 0xF;
            }
            else if (actionSpaces.TryGetValue(space, out var a) && a.hand >= 0 && MockHands.Has(a.hand) && !MockHands.IsHand(a.hand, waitFrames))
            {
                var k = MockHands.At(a.hand, waitFrames);
                loc->Pose = new XrPosef { Orientation = XrMath.FromUnity(MockHands.Rotation(k)), Position = XrMath.FromUnity(k.Pos) };
                loc->LocationFlags = 0xF;
            }
            else if (space != 0 && baseSpace != 0 && (space <= nextHandle))
            {
                loc->Pose = XrPosef.Identity;
                loc->LocationFlags = space == baseSpace ? 0xFu : 0u;   // controllers: not tracked
            }
            return XrResult.Success;
        }

        // ------------------------------------------------------------------ swapchains
        static readonly long[] formats = { 29, 91, 28, 87 };   // DXGI R8G8B8A8_UNORM_SRGB, B8G8R8A8_UNORM_SRGB, R8G8B8A8_UNORM, B8G8R8A8_UNORM

        [UnmanagedCallersOnly]
        static XrResult EnumerateSwapchainFormats(ulong s, uint cap, uint* count, long* f) => Enumerate(cap, count, f, formats);

        [UnmanagedCallersOnly]
        static XrResult CreateSwapchain(ulong s, XrSwapchainCreateInfo* ci, ulong* sc)
        {
            try
            {
                if (Array.IndexOf(formats, ci->Format) < 0) return XrResult.ErrorSwapchainFormatUnsupported;
                if (ci->Width == 0 || ci->Height == 0 || ci->ArraySize == 0) { Invalid("swapchain size 0"); return XrResult.ErrorValidationFailure; }
                var c = new Chain { W = (int)ci->Width, H = (int)ci->Height, Format = ci->Format, Images = new ID3D12Resource[3] };
                var desc = ResourceDescription.Texture2D((Format)ci->Format, ci->Width, ci->Height, (ushort)ci->ArraySize, 1, 1, 0, ResourceFlags.AllowRenderTarget);
                for (int i = 0; i < c.Images.Length; i++)
                    c.Images[i] = device.CreateCommittedResource(new HeapProperties(HeapType.Default), HeapFlags.None, desc, ResourceStates.RenderTarget, null);
                *sc = NewHandle();
                chains[*sc] = c;
                Log.Info($"XR mock: swapchain {c.W}x{c.H} format {(Format)ci->Format}, {c.Images.Length} images");
                return XrResult.Success;
            }
            catch (Exception e) { return Fail(e); }
        }

        [UnmanagedCallersOnly]
        static XrResult DestroySwapchain(ulong sc)
        {
            if (chains.Remove(sc, out var c)) foreach (var i in c.Images) i.Dispose();
            return XrResult.Success;
        }

        [UnmanagedCallersOnly]
        static XrResult EnumerateSwapchainImages(ulong sc, uint cap, uint* count, XrSwapchainImageD3D12KHR* images)
        {
            if (!chains.TryGetValue(sc, out var c)) return XrResult.ErrorHandleInvalid;
            *count = (uint)c.Images.Length;
            if (cap == 0) return XrResult.Success;
            if (cap < c.Images.Length) return XrResult.ErrorSizeInsufficient;
            for (int i = 0; i < c.Images.Length; i++)
            {
                if (images[i].Type != XrType.SwapchainImageD3D12KHR) Invalid("swapchain image struct type " + images[i].Type);
                images[i].Texture = c.Images[i].NativePointer;
            }
            return XrResult.Success;
        }

        [UnmanagedCallersOnly]
        static XrResult AcquireSwapchainImage(ulong sc, void* info, uint* index)
        {
            if (!chains.TryGetValue(sc, out var c)) return XrResult.ErrorHandleInvalid;
            if (c.Acquired >= 0) { Invalid("acquired twice"); return XrResult.ErrorCallOrderInvalid; }
            c.Acquired = (int)c.Next; c.Next = (c.Next + 1) % (uint)c.Images.Length;
            *index = (uint)c.Acquired;
            return XrResult.Success;
        }

        [UnmanagedCallersOnly]
        static XrResult WaitSwapchainImage(ulong sc, XrSwapchainImageWaitInfo* wi)
        {
            if (!chains.TryGetValue(sc, out var c)) return XrResult.ErrorHandleInvalid;
            if (c.Acquired < 0) { Invalid("wait without acquire"); return XrResult.ErrorCallOrderInvalid; }
            c.Waited = c.Acquired;
            return XrResult.Success;
        }

        [UnmanagedCallersOnly]
        static XrResult ReleaseSwapchainImage(ulong sc, void* info)
        {
            if (!chains.TryGetValue(sc, out var c)) return XrResult.ErrorHandleInvalid;
            if (c.Waited < 0) { Invalid("release without wait"); return XrResult.ErrorCallOrderInvalid; }
            c.LastReleased = c.Acquired; c.Acquired = c.Waited = -1;
            return XrResult.Success;
        }

        // ------------------------------------------------------------------ frames
        static bool frameWaited, frameBegun;

        [UnmanagedCallersOnly]
        static XrResult WaitFrame(ulong s, void* info, XrFrameState* fs)
        {
            if (state < XrSessionState.Synchronized || state > XrSessionState.Stopping) return XrResult.ErrorSessionNotRunning;
            long period = hz > 0 ? 1_000_000_000L / hz : 11_111_111L;
            if (hz > 0)
            {
                long next = lastWait + period;
                long wait = next - Now();
                if (wait > 0) Thread.Sleep(TimeSpan.FromTicks(wait / 100));
            }
            lastWait = Now();
            waitFrames++;
            fs->PredictedDisplayTime = lastWait + period;
            lastPredicted = fs->PredictedDisplayTime;
            fs->PredictedDisplayPeriod = period;
            fs->ShouldRender = state == XrSessionState.Visible || state == XrSessionState.Focused ? 1u : 0u;
            frameWaited = true;
            return XrResult.Success;
        }

        [UnmanagedCallersOnly]
        static XrResult BeginFrame(ulong s, void* info)
        {
            if (!frameWaited) { Invalid("xrBeginFrame without xrWaitFrame"); return XrResult.ErrorCallOrderInvalid; }
            var r = frameBegun ? XrResult.FrameDiscarded : XrResult.Success;
            frameWaited = false; frameBegun = true;
            return r;
        }

        [UnmanagedCallersOnly]
        static XrResult EndFrame(ulong s, XrFrameEndInfo* fe)
        {
            try
            {
                if (!frameBegun) { Invalid("xrEndFrame without xrBeginFrame"); return XrResult.ErrorCallOrderInvalid; }
                frameBegun = false;
                framesEnded++;
                bool alphaMode = fe->EnvironmentBlendMode == XrConst.BlendAlpha && alphaBlendOffered;
                if (fe->EnvironmentBlendMode != XrConst.BlendOpaque && !alphaMode) { Invalid("blend mode " + fe->EnvironmentBlendMode); return XrResult.ErrorEnvironmentBlendModeUnsupported; }
                if (fe->LayerCount == 0) return XrResult.Success;
                if (fe->LayerCount > 16) { Invalid("more layers than maxLayerCount"); return XrResult.ErrorLayerLimitExceeded; }
                // layers composite in order: a passthrough layer (XR_FB_passthrough) under the projection layer
                XrCompositionLayerProjection* p = null; bool roomUnder = false;
                for (int li = 0; li < fe->LayerCount; li++)
                {
                    var l = fe->Layers[li];
                    if (l->Type == XrType.CompositionLayerPassthroughFB)
                    {
                        var pl = (XrCompositionLayerPassthroughFB*)l;
                        if (!passthroughEnabled) { Invalid("passthrough layer without XR_FB_passthrough"); return XrResult.ErrorLayerInvalid; }
                        if (pl->LayerHandle == 0 || pl->LayerHandle != ptLayerHandle) { Invalid("passthrough layer with an unknown layer handle"); return XrResult.ErrorHandleInvalid; }
                        if (p != null) Invalid("passthrough layer over the projection layer (the game would be hidden)");
                        roomUnder = ptRunning && ptLayerRunning;
                        continue;
                    }
                    if (l->Type != XrType.CompositionLayerProjection) { Invalid("layer type " + l->Type); return XrResult.ErrorLayerInvalid; }
                    if (p != null) { Invalid("two projection layers"); return XrResult.ErrorLayerInvalid; }
                    p = (XrCompositionLayerProjection*)l;
                }
                if (p == null) return XrResult.Success;
                // the room shows through where the game's alpha lets it: ALPHA_BLEND, or a running passthrough layer under a
                // projection layer that blends by its texture's alpha
                bool mixed = alphaMode || (roomUnder && (p->LayerFlags & XrConst.LayerBlendTextureSourceAlpha) != 0);
                if (mixed && framesMixed++ == 0) Log.Info($"XR mock: first frame blended over the room ({(alphaMode ? "ALPHA_BLEND" : "passthrough layer")})");
                lastMixed = mixed;
                if (p->ViewCount != 2) { Invalid("projection layer with " + p->ViewCount + " views"); return XrResult.ErrorValidationFailure; }
                for (int e = 0; e < 2; e++)
                {
                    var v = p->Views[e];
                    if (!chains.TryGetValue(v.SubImage.Swapchain, out var c)) { Invalid("unknown swapchain in layer"); return XrResult.ErrorHandleInvalid; }
                    if (c.Acquired >= 0) { Invalid("layer image still acquired"); return XrResult.ErrorLayerInvalid; }
                    if (c.LastReleased < 0) { Invalid("layer image never released"); return XrResult.ErrorLayerInvalid; }
                    if (v.SubImage.ImageRect.Width <= 0 || v.SubImage.ImageRect.Width > c.W || v.SubImage.ImageRect.Height > c.H) { Invalid("image rect"); return XrResult.ErrorSwapchainRectInvalid; }
                    float qlen = v.Pose.Orientation.X * v.Pose.Orientation.X + v.Pose.Orientation.Y * v.Pose.Orientation.Y + v.Pose.Orientation.Z * v.Pose.Orientation.Z + v.Pose.Orientation.W * v.Pose.Orientation.W;
                    if (MathF.Abs(qlen - 1) > 0.01f) { Invalid("non-unit view orientation"); return XrResult.ErrorPoseInvalid; }
                }
                framesWithLayers++;
                if (framesWithLayers == 1) Log.Info("XR mock: first frame with a projection layer");
                for (int i = 0; i < shots.Count; i++)
                    if (framesWithLayers == shots[i].frame)
                    {
                        var c0 = chains[p->Views[0].SubImage.Swapchain]; var c1 = chains[p->Views[1].SubImage.Swapchain];
                        SaveEyes(shots[i].path, c0, c1, mixed);
                    }
                return XrResult.Success;
            }
            catch (Exception e) { return Fail(e); }
        }

        [UnmanagedCallersOnly]
        static XrResult LocateViews(ulong s, XrViewLocateInfo* li, XrViewState* vs, uint cap, uint* count, XrView* views)
        {
            *count = 2;
            if (cap == 0) return XrResult.Success;
            if (cap < 2) return XrResult.ErrorSizeInsufficient;
            var head = HeadRotation();
            for (int e = 0; e < 2; e++)
            {
                var offset = Vector3.Transform(new Vector3((e == 0 ? -0.5f : 0.5f) * Ipd, 0, 0), head);
                views[e].Pose = new XrPosef { Orientation = XrMath.FromUnity(head), Position = XrMath.FromUnity(headPos + offset) };
                views[e].Fov = e == 0
                    ? new XrFovf { AngleLeft = -Outer, AngleRight = Inner, AngleUp = Up, AngleDown = -Down }
                    : new XrFovf { AngleLeft = -Inner, AngleRight = Outer, AngleUp = Up, AngleDown = -Down };
            }
            vs->ViewStateFlags = 0xF;
            return XrResult.Success;
        }

        // ------------------------------------------------------------------ paths and actions (controllers: present, idle)
        [UnmanagedCallersOnly]
        static XrResult StringToPath(ulong inst, byte* str, ulong* path)
        {
            var s = Str(str);
            if (string.IsNullOrEmpty(s) || s[0] != '/') return XrResult.ErrorPathFormatInvalid;
            if (!pathIds.TryGetValue(s, out var id)) { id = (ulong)pathNames.Count; pathNames.Add(s); pathIds[s] = id; }
            *path = id;
            return XrResult.Success;
        }

        [UnmanagedCallersOnly]
        static XrResult PathToString(ulong inst, ulong path, uint cap, uint* count, byte* buf)
        {
            if (path == 0 || path >= (ulong)pathNames.Count) return XrResult.ErrorPathInvalid;
            var b = Encoding.UTF8.GetBytes(pathNames[(int)path]);
            *count = (uint)b.Length + 1;
            if (cap == 0) return XrResult.Success;
            if (cap < b.Length + 1) return XrResult.ErrorSizeInsufficient;
            WriteString(buf, (int)cap, pathNames[(int)path]);
            return XrResult.Success;
        }

        [UnmanagedCallersOnly] static XrResult CreateActionSet(ulong inst, XrActionSetCreateInfo* ci, ulong* set) { *set = NewHandle(); return XrResult.Success; }
        [UnmanagedCallersOnly] static XrResult CreateAction(ulong set, XrActionCreateInfo* ci, ulong* action) { *action = NewHandle(); actionNames[*action] = Str(ci->ActionName); return XrResult.Success; }
        [UnmanagedCallersOnly]
        static XrResult SuggestBindings(ulong inst, XrInteractionProfileSuggestedBinding* sb)
        {
            for (int i = 0; i < sb->CountSuggestedBindings; i++)
                if (sb->SuggestedBindings[i].Binding == 0 || sb->SuggestedBindings[i].Binding >= (ulong)pathNames.Count) { Invalid("binding path"); return XrResult.ErrorPathUnsupported; }
            return XrResult.Success;
        }
        [UnmanagedCallersOnly] static XrResult AttachActionSets(ulong s, XrSessionActionSetsAttachInfo* ai) => XrResult.Success;
        [UnmanagedCallersOnly] static XrResult GetCurrentInteractionProfile(ulong s, ulong top, XrBaseHeader* st) { *(ulong*)((byte*)st + 16) = 0; return XrResult.Success; }
        [UnmanagedCallersOnly]
        static XrResult SyncActions(ulong s, XrActionsSyncInfo* si)
        {
            if (state != XrSessionState.Focused) return XrResult.SessionNotFocused;
            synced = true;
            return XrResult.Success;
        }

        // a scripted hand's value for an action, by the action's name
        static bool Scripted(XrActionStateGetInfo* gi, out MockHands.Key k, out string name)
        {
            k = default; name = null;
            if (!synced) { Invalid("action state read before xrSyncActions"); return false; }
            if (!actionNames.TryGetValue(gi->Action, out name)) { Invalid("action state of an unknown action"); return false; }
            int h = HandOf(gi->SubactionPath);
            if (h < 0 || !MockHands.Has(h)) return false;
            k = MockHands.At(h, waitFrames);
            return !k.Hand;   // a bare hand: its controller isn't there
        }
        [UnmanagedCallersOnly]
        static XrResult GetActionStateBoolean(ulong s, XrActionStateGetInfo* gi, XrActionStateBoolean* st)
        {
            bool on = Scripted(gi, out var k, out var name);
            st->IsActive = on ? 1u : 0u; st->CurrentState = on && name == "primary" && k.Primary ? 1u : 0u; st->ChangedSinceLastSync = 0;
            return XrResult.Success;
        }
        [UnmanagedCallersOnly]
        static XrResult GetActionStateFloat(ulong s, XrActionStateGetInfo* gi, XrActionStateFloat* st)
        {
            bool on = Scripted(gi, out var k, out var name);
            st->IsActive = on ? 1u : 0u; st->CurrentState = !on ? 0 : name == "trigger" ? k.Trigger : name == "squeeze" ? k.Squeeze : 0; st->ChangedSinceLastSync = 0;
            return XrResult.Success;
        }
        [UnmanagedCallersOnly]
        static XrResult GetActionStateVector2f(ulong s, XrActionStateGetInfo* gi, XrActionStateVector2f* st)
        {
            bool on = Scripted(gi, out var k, out var name);
            st->IsActive = on ? 1u : 0u; st->CurrentState = on && name == "thumbstick" ? new XrVector2f { X = k.Stick.X, Y = k.Stick.Y } : default; st->ChangedSinceLastSync = 0;
            return XrResult.Success;
        }
        [UnmanagedCallersOnly] static XrResult GetActionStatePose(ulong s, XrActionStateGetInfo* gi, XrActionStatePose* st) { st->IsActive = Scripted(gi, out _, out _) ? 1u : 0u; return XrResult.Success; }
        [UnmanagedCallersOnly] static XrResult ApplyHaptic(ulong s, XrHapticActionInfo* hi, XrHapticVibration* v) { hapticCalls++; return XrResult.Success; }
        [UnmanagedCallersOnly] static XrResult StopHaptic(ulong s, XrHapticActionInfo* hi) => XrResult.Success;

        // ------------------------------------------------------------------ XR_EXT_hand_tracking
        [UnmanagedCallersOnly]
        static XrResult CreateHandTracker(ulong s, XrHandTrackerCreateInfoEXT* ci, ulong* tracker)
        {
            if (!handTrackingEnabled) { Invalid("xrCreateHandTrackerEXT without the extension"); return XrResult.ErrorFunctionUnsupported; }
            if (s == 0 || s != session) { Invalid("xrCreateHandTrackerEXT without a session"); return XrResult.ErrorHandleInvalid; }
            if (ci->Type != XrType.HandTrackerCreateInfoEXT) { Invalid("hand tracker create info type " + ci->Type); return XrResult.ErrorValidationFailure; }
            if (ci->Hand != XrConst.HandLeft && ci->Hand != XrConst.HandRight) { Invalid("hand " + ci->Hand); return XrResult.ErrorValidationFailure; }
            if (ci->HandJointSet != XrConst.HandJointSetDefault) return XrResult.ErrorValidationFailure;
            *tracker = NewHandle();
            handTrackers[*tracker] = ci->Hand == XrConst.HandLeft ? 0 : 1;
            Log.Info($"XR mock: hand tracker for the {(ci->Hand == XrConst.HandLeft ? "left" : "right")} hand");
            return XrResult.Success;
        }

        [UnmanagedCallersOnly]
        static XrResult DestroyHandTracker(ulong tracker)
        {
            if (!handTrackers.Remove(tracker)) { Invalid("xrDestroyHandTrackerEXT of an unknown tracker"); return XrResult.ErrorHandleInvalid; }
            if (session == 0) Invalid("hand tracker destroyed after its session");
            return XrResult.Success;
        }

        [UnmanagedCallersOnly]
        static XrResult LocateHandJoints(ulong tracker, XrHandJointsLocateInfoEXT* li, XrHandJointLocationsEXT* locs)
        {
            if (!handTrackers.TryGetValue(tracker, out int hand)) { Invalid("xrLocateHandJointsEXT on an unknown tracker"); return XrResult.ErrorHandleInvalid; }
            if (li->Type != XrType.HandJointsLocateInfoEXT || locs->Type != XrType.HandJointLocationsEXT) { Invalid("hand joints struct types"); return XrResult.ErrorValidationFailure; }
            if (!spaces.Contains(li->BaseSpace)) { Invalid("xrLocateHandJointsEXT in an unknown space"); return XrResult.ErrorHandleInvalid; }
            if (li->Time <= 0 || lastPredicted == 0 || li->Time > lastPredicted) { Invalid($"xrLocateHandJointsEXT at time {li->Time} (last predicted {lastPredicted})"); return XrResult.ErrorTimeInvalid; }
            if (locs->JointCount != XrConst.HandJointCount || locs->JointLocations == null) { Invalid("joint count " + locs->JointCount); return XrResult.ErrorValidationFailure; }
            jointLocates++;
            var j = locs->JointLocations;
            if (!MockHands.IsHand(hand, waitFrames))
            {
                locs->IsActive = 0;
                for (int i = 0; i < XrConst.HandJointCount; i++) { j[i].LocationFlags = 0; j[i].Pose = XrPosef.Identity; j[i].Radius = 0; }
                return XrResult.Success;
            }
            MockHands.Joints(hand, MockHands.At(hand, waitFrames), jPos, jRot, jRad);
            for (int i = 0; i < XrConst.HandJointCount; i++)
            {
                j[i].LocationFlags = 0xF;
                j[i].Pose = new XrPosef { Orientation = XrMath.FromUnity(jRot[i]), Position = XrMath.FromUnity(jPos[i]) };
                j[i].Radius = jRad[i];
            }
            locs->IsActive = 1;
            if (jointLocatesTracked++ == 0) Log.Info($"XR mock: first hand joints located ({(hand == 0 ? "left" : "right")} hand, frame {waitFrames})");
            return XrResult.Success;
        }

        // ------------------------------------------------------------------ readback: what the "headset" got
        static bool lastMixed;

        static void SaveEyes(string path, Chain left, Chain right, bool mixed)
        {
            var a = ReadImage(left.Images[left.LastReleased], left.Format, out int w0, out int h0);
            var b = ReadImage(right.Images[right.LastReleased], right.Format, out int w1, out int h1);
            if (mixed) { OverRoom(a, w0, h0, 0); OverRoom(b, w1, h1, 1); }
            else { for (int i = 3; i < a.Length; i += 4) a[i] = 255; for (int i = 3; i < b.Length; i += 4) b[i] = 255; }
            int w = w0 + w1, h = Math.Max(h0, h1);
            var px = new byte[w * h * 4];
            for (int y = 0; y < h0; y++) Buffer.BlockCopy(a, y * w0 * 4, px, y * w * 4, w0 * 4);
            for (int y = 0; y < h1; y++) Buffer.BlockCopy(b, y * w1 * 4, px, (y * w + w0) * 4, w1 * 4);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            using (var fs = File.Create(path))
                new StbImageWriteSharp.ImageWriter().WritePng(px, w, h, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha, fs);
            Log.Info($"XR mock: saved the submitted eyes of frame {framesWithLayers} to {path}");
        }

        /// <summary>What the cameras would see in place of the room: a plain wall with a picture rail over a wooden floor
        /// (the eyes a few pixels apart), for the game's unpremultiplied alpha to blend over.</summary>
        static void OverRoom(byte[] px, int w, int h, int eye)
        {
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int o = (y * w + x) * 4;
                    float t = px[o + 3] / 255f;
                    int xs = x + (eye == 0 ? 6 : -6);
                    float r, g, bl;
                    if (y < h * 0.62f)
                    {
                        bool rail = Math.Abs(y - h * 0.22f) < 3;
                        bool frame = xs > w * 0.30f && xs < w * 0.55f && y > h * 0.28f && y < h * 0.48f;
                        (r, g, bl) = rail ? (150f, 120f, 90f) : frame ? (70f, 95f, 120f) : (214f, 204f, 186f);
                    }
                    else
                    {
                        bool seam = ((xs + (int)(y * 0.4f)) % 90) < 3;
                        (r, g, bl) = seam ? (96f, 64f, 40f) : (150f, 106f, 70f);
                    }
                    px[o] = (byte)(px[o] * t + r * (1 - t));
                    px[o + 1] = (byte)(px[o + 1] * t + g * (1 - t));
                    px[o + 2] = (byte)(px[o + 2] * t + bl * (1 - t));
                    px[o + 3] = 255;
                }
        }

        // ------------------------------------------------------------------ XR_FB_passthrough
        [UnmanagedCallersOnly]
        static XrResult CreatePassthrough(ulong s, XrPassthroughCreateInfoFB* ci, ulong* h)
        {
            if (!passthroughEnabled) { Invalid("xrCreatePassthroughFB without the extension"); return XrResult.ErrorFunctionUnsupported; }
            if (s == 0 || s != session) { Invalid("xrCreatePassthroughFB without a session"); return XrResult.ErrorHandleInvalid; }
            if (ci->Type != XrType.PassthroughCreateInfoFB) { Invalid("passthrough create info type " + ci->Type); return XrResult.ErrorValidationFailure; }
            if (ptHandle != 0) { Invalid("a second passthrough"); return XrResult.ErrorValidationFailure; }
            ptHandle = NewHandle(); *h = ptHandle;
            ptRunning = (ci->Flags & XrConst.PassthroughIsRunningAtCreation) != 0;
            Log.Info($"XR mock: passthrough created ({(ptRunning ? "running" : "paused")})");
            return XrResult.Success;
        }

        [UnmanagedCallersOnly]
        static XrResult DestroyPassthrough(ulong h)
        {
            if (h != ptHandle || h == 0) { Invalid("xrDestroyPassthroughFB on an unknown handle"); return XrResult.ErrorHandleInvalid; }
            if (ptLayerHandle != 0) Invalid("passthrough destroyed before its layer");
            ptHandle = 0; ptRunning = false;
            return XrResult.Success;
        }

        [UnmanagedCallersOnly] static XrResult PassthroughStart(ulong h) { if (h != ptHandle || h == 0) { Invalid("xrPassthroughStartFB handle"); return XrResult.ErrorHandleInvalid; } ptRunning = true; Log.Info("XR mock: passthrough started"); return XrResult.Success; }
        [UnmanagedCallersOnly] static XrResult PassthroughPause(ulong h) { if (h != ptHandle || h == 0) { Invalid("xrPassthroughPauseFB handle"); return XrResult.ErrorHandleInvalid; } ptRunning = false; Log.Info("XR mock: passthrough paused"); return XrResult.Success; }

        [UnmanagedCallersOnly]
        static XrResult CreatePassthroughLayer(ulong s, XrPassthroughLayerCreateInfoFB* ci, ulong* h)
        {
            if (!passthroughEnabled) { Invalid("xrCreatePassthroughLayerFB without the extension"); return XrResult.ErrorFunctionUnsupported; }
            if (s == 0 || s != session) { Invalid("xrCreatePassthroughLayerFB without a session"); return XrResult.ErrorHandleInvalid; }
            if (ci->Type != XrType.PassthroughLayerCreateInfoFB) { Invalid("passthrough layer create info type " + ci->Type); return XrResult.ErrorValidationFailure; }
            if (ci->Passthrough != ptHandle || ptHandle == 0) { Invalid("passthrough layer for an unknown passthrough"); return XrResult.ErrorHandleInvalid; }
            if (ci->Purpose != XrConst.PassthroughPurposeReconstruction) return XrResult.ErrorFeatureUnsupported;
            ptLayerHandle = NewHandle(); *h = ptLayerHandle;
            ptLayerRunning = (ci->Flags & XrConst.PassthroughIsRunningAtCreation) != 0;
            return XrResult.Success;
        }

        [UnmanagedCallersOnly]
        static XrResult DestroyPassthroughLayer(ulong h)
        {
            if (h != ptLayerHandle || h == 0) { Invalid("xrDestroyPassthroughLayerFB on an unknown handle"); return XrResult.ErrorHandleInvalid; }
            ptLayerHandle = 0; ptLayerRunning = false;
            return XrResult.Success;
        }

        [UnmanagedCallersOnly] static XrResult PassthroughLayerResume(ulong h) { if (h != ptLayerHandle || h == 0) { Invalid("xrPassthroughLayerResumeFB handle"); return XrResult.ErrorHandleInvalid; } ptLayerRunning = true; return XrResult.Success; }
        [UnmanagedCallersOnly] static XrResult PassthroughLayerPause(ulong h) { if (h != ptLayerHandle || h == 0) { Invalid("xrPassthroughLayerPauseFB handle"); return XrResult.ErrorHandleInvalid; } ptLayerRunning = false; return XrResult.Success; }

        static byte[] ReadImage(ID3D12Resource img, long format, out int w, out int h)
        {
            var desc = img.Description;
            w = (int)desc.Width; h = (int)desc.Height;
            PlacedSubresourceFootPrint layout; uint rowCount; ulong rowSize;
            device.GetCopyableFootprints(desc, 0, 1, 0, &layout, &rowCount, &rowSize, out ulong total);
            var layouts = new[] { layout };
            using var rb = device.CreateCommittedResource(new HeapProperties(HeapType.Readback), HeapFlags.None, ResourceDescription.Buffer(total), ResourceStates.CopyDest, null);
            using var alloc = device.CreateCommandAllocator(CommandListType.Direct);
            using var list = device.CreateCommandList<ID3D12GraphicsCommandList>(0, CommandListType.Direct, alloc, null);
            list.ResourceBarrierTransition(img, ResourceStates.RenderTarget, ResourceStates.CopySource);
            list.CopyTextureRegion(new TextureCopyLocation(rb, layouts[0]), 0, 0, 0, new TextureCopyLocation(img, 0), null);
            list.ResourceBarrierTransition(img, ResourceStates.CopySource, ResourceStates.RenderTarget);
            list.Close();
            queue.ExecuteCommandList(list);
            using var fence = device.CreateFence(0, FenceFlags.None);
            queue.Signal(fence, 1);
            using var done = new ManualResetEvent(false);
            fence.SetEventOnCompletion(1, done).CheckError();
            done.WaitOne();
            var px = new byte[w * h * 4];
            void* mapped;
            rb.Map(0, null, &mapped).CheckError();
            byte* src = (byte*)mapped;
            int pitch = (int)layouts[0].Footprint.RowPitch;
            bool bgra = format == 91 || format == 87;
            for (int y = 0; y < h; y++)
            {
                byte* row = src + (long)y * pitch;
                for (int x = 0; x < w; x++)
                {
                    int o = (y * w + x) * 4;
                    px[o] = row[x * 4 + (bgra ? 2 : 0)]; px[o + 1] = row[x * 4 + 1]; px[o + 2] = row[x * 4 + (bgra ? 0 : 2)]; px[o + 3] = row[x * 4 + 3];
                }
            }
            rb.Unmap(0);
            return px;
        }
    }
}
