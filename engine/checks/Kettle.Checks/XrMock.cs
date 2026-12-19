using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Kettle.Platform;
using Kettle.Platform.Xr;

namespace Kettle.Checks;

/// <summary>
/// A headset-less OpenXR runtime in C#, for the xr-session check: an <see cref="XrApi"/> whose functions are
/// [UnmanagedCallersOnly] methods here (no loader, no DLL), and <see cref="XrSessionHooks"/> that make the session
/// and the swapchain images as ordinary textures. It walks the session through Idle, Ready, Synchronized, Visible and
/// Focused, paces nothing, answers views, the head and two controllers from scripted poses, and checks the frame
/// loop's order (wait, begin, acquire, wait image, release, end) and every submitted layer. Written for Kettle
/// from the OpenXR 1.0 specification; main's mock did the same through a jump-stub DLL and D3D12.
/// Per-frame functions allocate nothing.
/// </summary>
static unsafe class XrMock
{
    public const ulong Instance = 0x1157, SystemId = 0x5157, SessionHandle = 0x5E55;
    public const int EyeSize = 480;
    const long Period = 11_111_111;   // 90 Hz

    // scripted poses, OpenXR handedness (right-handed, -Z forward), in the LOCAL space
    public static XrPosef Head = new() { Orientation = XrQuaternionf.Identity, Position = new XrVector3f { Y = 1.6f } };
    public static XrPosef[] Grip = new XrPosef[2];
    public static float RightTrigger = 0.8f;
    public static XrVector2f LeftStick = new() { X = 0, Y = 0.9f };
    public static bool RightPrimary;

    // what happened
    public static int Errors, SubmittedFrames, EmptyFrames, Waits, Begins, Ends, Syncs, Suggested, EventsSent;
    public static string FirstError;
    public static float HapticAmplitude; public static int HapticHand = -1;
    public static bool SessionEnded, SessionDestroyed;
    public static XrSessionState State;

    static readonly XrSessionState[] queue = new XrSessionState[16];
    static int queued, sent;
    static long time;
    static bool frameBegun, waited;
    static ulong nextHandle = 100;
    static ulong localSpace, viewSpace;
    static readonly ulong[] spaceAction = new ulong[64], spaceHand = new ulong[64];   // action spaces: action, subaction path
    static readonly int[] actionKind = new int[64];
    const int KindAim = 1, KindGrip = 2, KindTrigger = 3, KindSqueeze = 4, KindStick = 5, KindPrimary = 6, KindHaptic = 7;
    static ulong leftPath, rightPath;
    static readonly Dictionary<string, ulong> paths = new();
    static readonly ulong[] chainHandle = new ulong[2];
    static readonly int[] chainIndex = new int[2], chainPhase = new int[2];   // 0 free, 1 acquired, 2 waited
    public static readonly GpuTexture[][] Images = new GpuTexture[2][];
    static Dictionary<string, IntPtr> functions;

    static void Fail(string what) { Errors++; FirstError ??= what; }

    public static void Reset()
    {
        Errors = SubmittedFrames = EmptyFrames = Waits = Begins = Ends = Syncs = Suggested = EventsSent = 0; FirstError = null;
        HapticAmplitude = 0; HapticHand = -1; SessionEnded = SessionDestroyed = false; State = XrSessionState.Unknown;
        queued = sent = 0; time = 1_000_000_000; frameBegun = waited = false; nextHandle = 100;
        Array.Clear(spaceAction); Array.Clear(spaceHand); Array.Clear(actionKind); Array.Clear(chainPhase); Array.Clear(chainIndex);
        paths.Clear();
        Grip[0] = new XrPosef { Orientation = XrQuaternionf.Identity, Position = new XrVector3f { X = -0.2f, Y = 1.2f, Z = -0.35f } };
        Grip[1] = new XrPosef { Orientation = XrQuaternionf.Identity, Position = new XrVector3f { X = 0.12f, Y = 1.45f, Z = -0.35f } };
        RightPrimary = false;
    }

    static void Enqueue(XrSessionState s) { queue[queued++ % queue.Length] = s; }

    public static XrApi Api()
    {
        functions ??= new Dictionary<string, IntPtr>
        {
            ["xrPollEvent"] = (IntPtr)(delegate* unmanaged<ulong, XrEventDataBuffer*, XrResult>)&PollEvent,
            ["xrGetInstanceProperties"] = (IntPtr)(delegate* unmanaged<ulong, XrInstanceProperties*, XrResult>)&GetInstanceProperties,
            ["xrGetSystemProperties"] = (IntPtr)(delegate* unmanaged<ulong, ulong, XrSystemProperties*, XrResult>)&GetSystemProperties,
            ["xrEnumerateViewConfigurationViews"] = (IntPtr)(delegate* unmanaged<ulong, ulong, int, uint, uint*, XrViewConfigurationView*, XrResult>)&EnumerateViews,
            ["xrCreateReferenceSpace"] = (IntPtr)(delegate* unmanaged<ulong, XrReferenceSpaceCreateInfo*, ulong*, XrResult>)&CreateReferenceSpace,
            ["xrDestroySpace"] = (IntPtr)(delegate* unmanaged<ulong, XrResult>)&Ok1,
            ["xrLocateSpace"] = (IntPtr)(delegate* unmanaged<ulong, ulong, long, XrSpaceLocation*, XrResult>)&LocateSpace,
            ["xrBeginSession"] = (IntPtr)(delegate* unmanaged<ulong, XrSessionBeginInfo*, XrResult>)&BeginSession,
            ["xrEndSession"] = (IntPtr)(delegate* unmanaged<ulong, XrResult>)&EndSession,
            ["xrRequestExitSession"] = (IntPtr)(delegate* unmanaged<ulong, XrResult>)&RequestExit,
            ["xrDestroySession"] = (IntPtr)(delegate* unmanaged<ulong, XrResult>)&DestroySession,
            ["xrDestroyInstance"] = (IntPtr)(delegate* unmanaged<ulong, XrResult>)&Ok1,
            ["xrWaitFrame"] = (IntPtr)(delegate* unmanaged<ulong, void*, XrFrameState*, XrResult>)&WaitFrame,
            ["xrBeginFrame"] = (IntPtr)(delegate* unmanaged<ulong, void*, XrResult>)&BeginFrame,
            ["xrEndFrame"] = (IntPtr)(delegate* unmanaged<ulong, XrFrameEndInfo*, XrResult>)&EndFrame,
            ["xrLocateViews"] = (IntPtr)(delegate* unmanaged<ulong, XrViewLocateInfo*, XrViewState*, uint, uint*, XrView*, XrResult>)&LocateViews,
            ["xrAcquireSwapchainImage"] = (IntPtr)(delegate* unmanaged<ulong, void*, uint*, XrResult>)&Acquire,
            ["xrWaitSwapchainImage"] = (IntPtr)(delegate* unmanaged<ulong, XrSwapchainImageWaitInfo*, XrResult>)&WaitImage,
            ["xrReleaseSwapchainImage"] = (IntPtr)(delegate* unmanaged<ulong, void*, XrResult>)&Release,
            ["xrStringToPath"] = (IntPtr)(delegate* unmanaged<ulong, byte*, ulong*, XrResult>)&StringToPath,
            ["xrCreateActionSet"] = (IntPtr)(delegate* unmanaged<ulong, XrActionSetCreateInfo*, ulong*, XrResult>)&CreateActionSet,
            ["xrCreateAction"] = (IntPtr)(delegate* unmanaged<ulong, XrActionCreateInfo*, ulong*, XrResult>)&CreateAction,
            ["xrSuggestInteractionProfileBindings"] = (IntPtr)(delegate* unmanaged<ulong, XrInteractionProfileSuggestedBinding*, XrResult>)&Suggest,
            ["xrAttachSessionActionSets"] = (IntPtr)(delegate* unmanaged<ulong, XrSessionActionSetsAttachInfo*, XrResult>)&Attach,
            ["xrSyncActions"] = (IntPtr)(delegate* unmanaged<ulong, XrActionsSyncInfo*, XrResult>)&Sync,
            ["xrGetActionStateBoolean"] = (IntPtr)(delegate* unmanaged<ulong, XrActionStateGetInfo*, XrActionStateBoolean*, XrResult>)&GetBool,
            ["xrGetActionStateFloat"] = (IntPtr)(delegate* unmanaged<ulong, XrActionStateGetInfo*, XrActionStateFloat*, XrResult>)&GetFloat,
            ["xrGetActionStateVector2f"] = (IntPtr)(delegate* unmanaged<ulong, XrActionStateGetInfo*, XrActionStateVector2f*, XrResult>)&GetVector2,
            ["xrGetActionStatePose"] = (IntPtr)(delegate* unmanaged<ulong, XrActionStateGetInfo*, XrActionStatePose*, XrResult>)&GetPose,
            ["xrCreateActionSpace"] = (IntPtr)(delegate* unmanaged<ulong, XrActionSpaceCreateInfo*, ulong*, XrResult>)&CreateActionSpace,
            ["xrApplyHapticFeedback"] = (IntPtr)(delegate* unmanaged<ulong, XrHapticActionInfo*, XrHapticVibration*, XrResult>)&Haptic,
        };
        return XrApi.Load(Instance, (IntPtr)(delegate* unmanaged<ulong, byte*, IntPtr*, XrResult>)&GetProc);
    }

    /// <summary>The hooks that stand in for SDL: the session, and three colour targets per eye as its images.</summary>
    public static XrSessionHooks Hooks(GpuDevice device) => new()
    {
        CreateSession = () => { Enqueue(XrSessionState.Idle); Enqueue(XrSessionState.Ready); return SessionHandle; },
        CreateSwapchain = (eye, w, h) =>
        {
            if (w != EyeSize || h != EyeSize) Fail($"swapchain {w}x{h}, recommended {EyeSize}");
            var images = new GpuTexture[3];
            for (int i = 0; i < 3; i++) images[i] = device.CreateTarget(w, h, GpuFormat.Rgba8Srgb, sampled: true, $"xr mock eye {eye} image {i}");
            Images[eye] = images;
            chainHandle[eye] = 0xC0 + (ulong)eye;
            return (chainHandle[eye], images);
        },
    };

    public static void DisposeImages()
    {
        for (int e = 0; e < 2; e++) { if (Images[e] != null) foreach (var t in Images[e]) t.Dispose(); Images[e] = null; }
    }

    [UnmanagedCallersOnly]
    static XrResult GetProc(ulong instance, byte* name, IntPtr* fn)
    {
        *fn = IntPtr.Zero;
        var s = Marshal.PtrToStringUTF8((IntPtr)name);   // at load only
        if (s == null || !functions.TryGetValue(s, out var p)) return XrResult.ErrorFunctionUnsupported;
        *fn = p;
        return XrResult.Success;
    }

    [UnmanagedCallersOnly] static XrResult Ok1(ulong h) => XrResult.Success;

    [UnmanagedCallersOnly]
    static XrResult PollEvent(ulong instance, XrEventDataBuffer* ev)
    {
        if (sent == queued) return XrResult.EventUnavailable;
        var s = queue[sent++ % queue.Length];
        var e = (XrEventDataSessionStateChanged*)ev;
        e->Type = XrType.EventDataSessionStateChanged; e->Next = null; e->Session = SessionHandle; e->State = s; e->Time = time;
        State = s;
        EventsSent++;
        return XrResult.Success;
    }

    [UnmanagedCallersOnly]
    static XrResult GetInstanceProperties(ulong instance, XrInstanceProperties* p)
    {
        if (instance != Instance) Fail("instance handle");
        XrApi.SetString(p->RuntimeName, 128, "Kettle mock runtime");
        p->RuntimeVersion = XrConst.Version(1, 0, 0);
        return XrResult.Success;
    }

    [UnmanagedCallersOnly]
    static XrResult GetSystemProperties(ulong instance, ulong system, XrSystemProperties* p)
    {
        if (system != SystemId) Fail("system id");
        p->SystemId = system;
        XrApi.SetString(p->SystemName, 256, "Mock headset");
        p->OrientationTracking = p->PositionTracking = 1;
        return XrResult.Success;
    }

    [UnmanagedCallersOnly]
    static XrResult EnumerateViews(ulong instance, ulong system, int config, uint capacity, uint* count, XrViewConfigurationView* views)
    {
        if (config != XrConst.ViewConfigPrimaryStereo) return XrResult.ErrorViewConfigurationTypeUnsupported;
        *count = 2;
        if (capacity == 0) return XrResult.Success;
        if (capacity < 2) return XrResult.ErrorSizeInsufficient;
        for (int i = 0; i < 2; i++)
        {
            views[i].RecommendedImageRectWidth = views[i].RecommendedImageRectHeight = EyeSize;
            views[i].MaxImageRectWidth = views[i].MaxImageRectHeight = 4096;
            views[i].RecommendedSwapchainSampleCount = views[i].MaxSwapchainSampleCount = 1;
        }
        return XrResult.Success;
    }

    [UnmanagedCallersOnly]
    static XrResult CreateReferenceSpace(ulong session, XrReferenceSpaceCreateInfo* ci, ulong* space)
    {
        if (session != SessionHandle) Fail("session handle");
        *space = nextHandle++;
        if (ci->ReferenceSpaceType == XrConst.SpaceLocal) localSpace = *space;
        else if (ci->ReferenceSpaceType == XrConst.SpaceView) viewSpace = *space;
        else return XrResult.ErrorReferenceSpaceUnsupported;
        return XrResult.Success;
    }

    [UnmanagedCallersOnly]
    static XrResult CreateActionSpace(ulong session, XrActionSpaceCreateInfo* ci, ulong* space)
    {
        *space = nextHandle++;
        spaceAction[*space % 64] = ci->Action; spaceHand[*space % 64] = ci->SubactionPath;
        return XrResult.Success;
    }

    const ulong AllValid = XrConst.SpaceLocationOrientationValid | XrConst.SpaceLocationPositionValid | XrConst.SpaceLocationOrientationTracked | XrConst.SpaceLocationPositionTracked;

    [UnmanagedCallersOnly]
    static XrResult LocateSpace(ulong space, ulong baseSpace, long t, XrSpaceLocation* loc)
    {
        if (baseSpace != localSpace) Fail("located against a space other than LOCAL");
        if (space == viewSpace) { loc->Pose = Head; loc->LocationFlags = AllValid; return XrResult.Success; }
        ulong action = spaceAction[space % 64];
        if (action == 0) return XrResult.ErrorHandleInvalid;
        int hand = spaceHand[space % 64] == rightPath ? 1 : 0;
        loc->Pose = Grip[hand];
        loc->LocationFlags = AllValid;
        return XrResult.Success;
    }

    [UnmanagedCallersOnly]
    static XrResult BeginSession(ulong session, XrSessionBeginInfo* bi)
    {
        if (State != XrSessionState.Ready) { Fail("xrBeginSession before READY"); return XrResult.ErrorSessionNotReady; }
        if (bi->PrimaryViewConfigurationType != XrConst.ViewConfigPrimaryStereo) Fail("view configuration");
        Enqueue(XrSessionState.Synchronized); Enqueue(XrSessionState.Visible); Enqueue(XrSessionState.Focused);
        return XrResult.Success;
    }

    [UnmanagedCallersOnly]
    static XrResult RequestExit(ulong session) { Enqueue(XrSessionState.Visible); Enqueue(XrSessionState.Synchronized); Enqueue(XrSessionState.Stopping); return XrResult.Success; }

    [UnmanagedCallersOnly]
    static XrResult EndSession(ulong session)
    {
        if (State != XrSessionState.Stopping) { Fail("xrEndSession before STOPPING"); return XrResult.ErrorSessionNotStopping; }
        SessionEnded = true;
        Enqueue(XrSessionState.Idle); Enqueue(XrSessionState.Exiting);
        return XrResult.Success;
    }

    [UnmanagedCallersOnly] static XrResult DestroySession(ulong session) { SessionDestroyed = true; return XrResult.Success; }

    static bool Rendering => State is XrSessionState.Visible or XrSessionState.Focused;

    [UnmanagedCallersOnly]
    static XrResult WaitFrame(ulong session, void* info, XrFrameState* fs)
    {
        if (State is not (XrSessionState.Synchronized or XrSessionState.Visible or XrSessionState.Focused)) return XrResult.ErrorSessionNotRunning;
        if (waited) Fail("xrWaitFrame twice without xrBeginFrame");
        waited = true; Waits++;
        time += Period;
        fs->PredictedDisplayTime = time; fs->PredictedDisplayPeriod = Period; fs->ShouldRender = Rendering ? 1u : 0u;
        return XrResult.Success;
    }

    [UnmanagedCallersOnly]
    static XrResult BeginFrame(ulong session, void* info)
    {
        if (!waited) { Fail("xrBeginFrame without xrWaitFrame"); return XrResult.ErrorCallOrderInvalid; }
        waited = false; frameBegun = true; Begins++;
        return XrResult.Success;
    }

    [UnmanagedCallersOnly]
    static XrResult LocateViews(ulong session, XrViewLocateInfo* li, XrViewState* vs, uint capacity, uint* count, XrView* views)
    {
        *count = 2;
        if (capacity < 2) return XrResult.ErrorSizeInsufficient;
        if (li->Space != localSpace) Fail("views located in a space other than LOCAL");
        vs->ViewStateFlags = XrConst.ViewStateOrientationValid | XrConst.ViewStatePositionValid;
        // eyes 64 mm apart along the head's right; a slightly wider field outwards, as headsets have
        var q = Head.Orientation;
        var right = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitX, new System.Numerics.Quaternion(q.X, q.Y, q.Z, q.W));
        for (int e = 0; e < 2; e++)
        {
            float side = e == 0 ? -0.032f : 0.032f;
            views[e].Pose = new XrPosef
            {
                Orientation = q,
                Position = new XrVector3f { X = Head.Position.X + right.X * side, Y = Head.Position.Y + right.Y * side, Z = Head.Position.Z + right.Z * side },
            };
            float outer = 50 * MathF.PI / 180, inner = 42 * MathF.PI / 180, v = 45 * MathF.PI / 180;
            views[e].Fov = e == 0
                ? new XrFovf { AngleLeft = -outer, AngleRight = inner, AngleUp = v, AngleDown = -v }
                : new XrFovf { AngleLeft = -inner, AngleRight = outer, AngleUp = v, AngleDown = -v };
        }
        return XrResult.Success;
    }

    static int Eye(ulong chain) => chain == chainHandle[0] ? 0 : chain == chainHandle[1] ? 1 : -1;

    [UnmanagedCallersOnly]
    static XrResult Acquire(ulong chain, void* info, uint* index)
    {
        int e = Eye(chain);
        if (e < 0) return XrResult.ErrorHandleInvalid;
        if (chainPhase[e] != 0) { Fail("acquired twice"); return XrResult.ErrorCallOrderInvalid; }
        chainIndex[e] = (chainIndex[e] + 1) % 3;
        *index = (uint)chainIndex[e];
        chainPhase[e] = 1;
        return XrResult.Success;
    }

    [UnmanagedCallersOnly]
    static XrResult WaitImage(ulong chain, XrSwapchainImageWaitInfo* wi)
    {
        int e = Eye(chain);
        if (e < 0 || chainPhase[e] != 1) { Fail("waited on an image not acquired"); return XrResult.ErrorCallOrderInvalid; }
        chainPhase[e] = 2;
        return XrResult.Success;
    }

    [UnmanagedCallersOnly]
    static XrResult Release(ulong chain, void* info)
    {
        int e = Eye(chain);
        if (e < 0 || chainPhase[e] != 2) { Fail("released an image not waited on"); return XrResult.ErrorCallOrderInvalid; }
        chainPhase[e] = 0;
        return XrResult.Success;
    }

    [UnmanagedCallersOnly]
    static XrResult EndFrame(ulong session, XrFrameEndInfo* fe)
    {
        if (!frameBegun) { Fail("xrEndFrame without xrBeginFrame"); return XrResult.ErrorCallOrderInvalid; }
        frameBegun = false; Ends++;
        if (fe->DisplayTime != time) Fail("display time isn't the predicted one");
        if (chainPhase[0] != 0 || chainPhase[1] != 0) Fail("an image still held at xrEndFrame");
        if (fe->LayerCount == 0) { EmptyFrames++; return XrResult.Success; }
        if (!Rendering) Fail("layers submitted while not visible");
        var l = (XrCompositionLayerProjection*)fe->Layers[0];
        if (l->Type != XrType.CompositionLayerProjection || l->ViewCount != 2 || l->Space != localSpace) { Fail("a malformed projection layer"); return XrResult.ErrorValidationFailure; }
        for (int e = 0; e < 2; e++)
        {
            var v = l->Views[e];
            if (v.SubImage.Swapchain != chainHandle[e] || v.SubImage.ImageRect.Width != EyeSize || v.SubImage.ImageRect.Height != EyeSize) Fail("a view's sub-image");
            if (MathF.Abs(v.Pose.Position.Y - Head.Position.Y) > 1e-4f) Fail("a view's pose isn't the located one");
            if (v.Fov.AngleLeft >= 0 || v.Fov.AngleRight <= 0) Fail("a view's field of view");
        }
        SubmittedFrames++;
        return XrResult.Success;
    }

    [UnmanagedCallersOnly]
    static XrResult StringToPath(ulong instance, byte* s, ulong* path)
    {
        var str = Marshal.PtrToStringUTF8((IntPtr)s);   // at set-up only
        if (!paths.TryGetValue(str, out var p)) paths[str] = p = (ulong)paths.Count + 1;
        if (str == "/user/hand/left") leftPath = p;
        if (str == "/user/hand/right") rightPath = p;
        *path = p;
        return XrResult.Success;
    }

    [UnmanagedCallersOnly] static XrResult CreateActionSet(ulong instance, XrActionSetCreateInfo* ci, ulong* set) { *set = nextHandle++; return XrResult.Success; }

    [UnmanagedCallersOnly]
    static XrResult CreateAction(ulong set, XrActionCreateInfo* ci, ulong* action)
    {
        *action = nextHandle++;
        var name = Marshal.PtrToStringUTF8((IntPtr)ci->ActionName);   // at set-up only
        actionKind[*action % 64] = name switch
        {
            "aim" => KindAim, "grip" => KindGrip, "trigger" => KindTrigger, "squeeze" => KindSqueeze,
            "thumbstick" => KindStick, "primary" => KindPrimary, "haptic" => KindHaptic, _ => 0,
        };
        return XrResult.Success;
    }

    [UnmanagedCallersOnly] static XrResult Suggest(ulong instance, XrInteractionProfileSuggestedBinding* sb) { Suggested++; return XrResult.Success; }
    [UnmanagedCallersOnly] static XrResult Attach(ulong session, XrSessionActionSetsAttachInfo* ai) => ai->CountActionSets == 1 ? XrResult.Success : XrResult.ErrorValidationFailure;

    [UnmanagedCallersOnly]
    static XrResult Sync(ulong session, XrActionsSyncInfo* si)
    {
        Syncs++;
        return State == XrSessionState.Focused ? XrResult.Success : XrResult.SessionNotFocused;
    }

    static int HandOf(XrActionStateGetInfo* gi) => gi->SubactionPath == rightPath ? 1 : 0;

    [UnmanagedCallersOnly]
    static XrResult GetBool(ulong session, XrActionStateGetInfo* gi, XrActionStateBoolean* st)
    {
        st->IsActive = 1;
        st->CurrentState = actionKind[gi->Action % 64] == KindPrimary && HandOf(gi) == 1 && RightPrimary ? 1u : 0u;
        return XrResult.Success;
    }

    [UnmanagedCallersOnly]
    static XrResult GetFloat(ulong session, XrActionStateGetInfo* gi, XrActionStateFloat* st)
    {
        st->IsActive = 1;
        st->CurrentState = actionKind[gi->Action % 64] == KindTrigger && HandOf(gi) == 1 ? RightTrigger : 0;
        return XrResult.Success;
    }

    [UnmanagedCallersOnly]
    static XrResult GetVector2(ulong session, XrActionStateGetInfo* gi, XrActionStateVector2f* st)
    {
        st->IsActive = 1;
        st->CurrentState = actionKind[gi->Action % 64] == KindStick && HandOf(gi) == 0 ? LeftStick : default;
        return XrResult.Success;
    }

    [UnmanagedCallersOnly] static XrResult GetPose(ulong session, XrActionStateGetInfo* gi, XrActionStatePose* st) { st->IsActive = 1; return XrResult.Success; }

    [UnmanagedCallersOnly]
    static XrResult Haptic(ulong session, XrHapticActionInfo* hi, XrHapticVibration* v)
    {
        if (actionKind[hi->Action % 64] != KindHaptic) Fail("haptics on a non-haptic action");
        HapticHand = hi->SubactionPath == rightPath ? 1 : 0;
        HapticAmplitude = v->Amplitude;
        return XrResult.Success;
    }
}
