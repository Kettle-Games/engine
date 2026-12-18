using System;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

// The slice of OpenXR 1.0 the engine and its mock runtime use, written from the spec's structure layouts
// (Khronos openxr.h, Apache-2.0). Handles, XrPath, XrSystemId and XrTime are 64-bit.
namespace Kettle.Render.Xr
{
    public enum XrResult : int
    {
        Success = 0, TimeoutExpired = 1, SessionLossPending = 3, EventUnavailable = 4, SpaceBoundsUnavailable = 7,
        SessionNotFocused = 8, FrameDiscarded = 9,
        ErrorValidationFailure = -1, ErrorRuntimeFailure = -2, ErrorOutOfMemory = -3, ErrorApiVersionUnsupported = -4,
        ErrorInitializationFailed = -6, ErrorFunctionUnsupported = -7, ErrorFeatureUnsupported = -8, ErrorExtensionNotPresent = -9,
        ErrorLimitReached = -10, ErrorSizeInsufficient = -11, ErrorHandleInvalid = -12, ErrorInstanceLost = -13,
        ErrorSessionRunning = -14, ErrorSessionNotRunning = -16, ErrorSessionLost = -17, ErrorSystemInvalid = -18,
        ErrorPathInvalid = -19, ErrorPathCountExceeded = -20, ErrorPathFormatInvalid = -21, ErrorPathUnsupported = -22,
        ErrorLayerInvalid = -23, ErrorLayerLimitExceeded = -24, ErrorSwapchainRectInvalid = -25, ErrorSwapchainFormatUnsupported = -26,
        ErrorActionTypeMismatch = -27, ErrorSessionNotReady = -28, ErrorSessionNotStopping = -29, ErrorTimeInvalid = -30,
        ErrorReferenceSpaceUnsupported = -31, ErrorFileAccessError = -32, ErrorFileContentsInvalid = -33,
        ErrorFormFactorUnsupported = -34, ErrorFormFactorUnavailable = -35, ErrorApiLayerNotPresent = -36,
        ErrorCallOrderInvalid = -37, ErrorGraphicsDeviceInvalid = -38, ErrorPoseInvalid = -39, ErrorIndexOutOfRange = -40,
        ErrorViewConfigurationTypeUnsupported = -41, ErrorEnvironmentBlendModeUnsupported = -42, ErrorNameDuplicated = -44,
        ErrorNameInvalid = -45, ErrorActionsetNotAttached = -46, ErrorActionsetsAlreadyAttached = -47,
        ErrorLocalizedNameDuplicated = -48, ErrorLocalizedNameInvalid = -49, ErrorGraphicsRequirementsCallMissing = -50,
        ErrorRuntimeUnavailable = -51,
    }

    public enum XrType : int
    {
        Unknown = 0, ApiLayerProperties = 1, ExtensionProperties = 2, InstanceCreateInfo = 3, SystemGetInfo = 4, SystemProperties = 5,
        ViewLocateInfo = 6, View = 7, SessionCreateInfo = 8, SwapchainCreateInfo = 9, SessionBeginInfo = 10, ViewState = 11,
        FrameEndInfo = 12, HapticVibration = 13, EventDataBuffer = 16, EventDataInstanceLossPending = 17,
        EventDataSessionStateChanged = 18, ActionStateBoolean = 23, ActionStateFloat = 24, ActionStateVector2f = 25,
        ActionStatePose = 27, ActionSetCreateInfo = 28, ActionCreateInfo = 29, InstanceProperties = 32, FrameWaitInfo = 33,
        CompositionLayerProjection = 35, ReferenceSpaceCreateInfo = 37, ActionSpaceCreateInfo = 38,
        EventDataReferenceSpaceChangePending = 40, ViewConfigurationView = 41, SpaceLocation = 42, FrameState = 44,
        ViewConfigurationProperties = 45, FrameBeginInfo = 46, CompositionLayerProjectionView = 48,
        InteractionProfileSuggestedBinding = 51, EventDataInteractionProfileChanged = 52, InteractionProfileState = 53,
        SwapchainImageAcquireInfo = 55, SwapchainImageWaitInfo = 56, SwapchainImageReleaseInfo = 57, ActionStateGetInfo = 58,
        HapticActionInfo = 59, SessionActionSetsAttachInfo = 60, ActionsSyncInfo = 61,
        GraphicsBindingD3D12KHR = 1000028000, SwapchainImageD3D12KHR = 1000028001, GraphicsRequirementsD3D12KHR = 1000028002,
        // XR_EXT_hand_tracking
        SystemHandTrackingPropertiesEXT = 1000051000, HandTrackerCreateInfoEXT = 1000051001, HandJointsLocateInfoEXT = 1000051002,
        HandJointLocationsEXT = 1000051003,
        // XR_FB_passthrough
        SystemPassthroughPropertiesFB = 1000118000, PassthroughCreateInfoFB = 1000118001, PassthroughLayerCreateInfoFB = 1000118002,
        CompositionLayerPassthroughFB = 1000118003,
    }

    /// <summary>XR_EXT_hand_tracking's default joint set (XrHandJointEXT): a palm, a wrist and four joints per finger
    /// (the thumb has no intermediate). Each joint's -Z (OpenXR) runs along the bone toward the fingertip, +Y out of
    /// the back of the hand.</summary>
    public enum XrHandJoint : int
    {
        Palm = 0, Wrist = 1,
        ThumbMetacarpal = 2, ThumbProximal = 3, ThumbDistal = 4, ThumbTip = 5,
        IndexMetacarpal = 6, IndexProximal = 7, IndexIntermediate = 8, IndexDistal = 9, IndexTip = 10,
        MiddleMetacarpal = 11, MiddleProximal = 12, MiddleIntermediate = 13, MiddleDistal = 14, MiddleTip = 15,
        RingMetacarpal = 16, RingProximal = 17, RingIntermediate = 18, RingDistal = 19, RingTip = 20,
        LittleMetacarpal = 21, LittleProximal = 22, LittleIntermediate = 23, LittleDistal = 24, LittleTip = 25,
    }

    public enum XrSessionState : int { Unknown = 0, Idle = 1, Ready = 2, Synchronized = 3, Visible = 4, Focused = 5, Stopping = 6, LossPending = 7, Exiting = 8 }
    public enum XrActionType : int { Boolean = 1, Float = 2, Vector2f = 3, Pose = 4, Vibration = 100 }

    public static class XrConst
    {
        public const int FormFactorHmd = 1;
        public const int ViewConfigPrimaryStereo = 2;
        public const int BlendOpaque = 1, BlendAdditive = 2, BlendAlpha = 3;
        public const ulong LayerBlendTextureSourceAlpha = 0x2, LayerUnpremultipliedAlpha = 0x4;
        public const string PassthroughExtension = "XR_FB_passthrough";
        public const ulong PassthroughIsRunningAtCreation = 0x1;
        public const int PassthroughPurposeReconstruction = 0;
        public const int SpaceView = 1, SpaceLocal = 2, SpaceStage = 3;
        public const ulong SwapchainUsageColorAttachment = 0x1, SwapchainUsageSampled = 0x20, SwapchainUsageTransferDst = 0x4;
        public const ulong SpaceLocationOrientationValid = 0x1, SpaceLocationPositionValid = 0x2, SpaceLocationOrientationTracked = 0x4, SpaceLocationPositionTracked = 0x8;
        public const ulong ViewStateOrientationValid = 0x1, ViewStatePositionValid = 0x2;
        public const long InfiniteDuration = 0x7fffffffffffffffL;
        public const string HandTrackingExtension = "XR_EXT_hand_tracking";
        public const int HandLeft = 1, HandRight = 2, HandJointSetDefault = 0, HandJointCount = 26;
        public static ulong Version(ulong major, ulong minor, ulong patch) => (major << 48) | (minor << 32) | patch;
    }

    [StructLayout(LayoutKind.Sequential)] public struct XrVector2f { public float X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct XrVector3f { public float X, Y, Z; }
    [StructLayout(LayoutKind.Sequential)] public struct XrQuaternionf { public float X, Y, Z, W; public static XrQuaternionf Identity => new XrQuaternionf { W = 1 }; }
    [StructLayout(LayoutKind.Sequential)] public struct XrPosef { public XrQuaternionf Orientation; public XrVector3f Position; public static XrPosef Identity => new XrPosef { Orientation = XrQuaternionf.Identity }; }
    [StructLayout(LayoutKind.Sequential)] public struct XrFovf { public float AngleLeft, AngleRight, AngleUp, AngleDown; }
    [StructLayout(LayoutKind.Sequential)] public struct XrRect2Di { public int X, Y, Width, Height; }

    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrBaseHeader { public XrType Type; public void* Next; }

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct XrApplicationInfo
    {
        public fixed byte ApplicationName[128]; public uint ApplicationVersion;
        public fixed byte EngineName[128]; public uint EngineVersion; public ulong ApiVersion;
    }
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct XrInstanceCreateInfo
    {
        public XrType Type; public void* Next; public ulong CreateFlags; public XrApplicationInfo ApplicationInfo;
        public uint EnabledApiLayerCount; public byte** EnabledApiLayerNames; public uint EnabledExtensionCount; public byte** EnabledExtensionNames;
    }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrExtensionProperties { public XrType Type; public void* Next; public fixed byte ExtensionName[128]; public uint ExtensionVersion; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrInstanceProperties { public XrType Type; public void* Next; public ulong RuntimeVersion; public fixed byte RuntimeName[128]; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrSystemGetInfo { public XrType Type; public void* Next; public int FormFactor; }
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct XrSystemProperties
    {
        public XrType Type; public void* Next; public ulong SystemId; public uint VendorId; public fixed byte SystemName[256];
        public uint MaxSwapchainImageHeight, MaxSwapchainImageWidth, MaxLayerCount;   // XrSystemGraphicsProperties
        public uint OrientationTracking, PositionTracking;                            // XrSystemTrackingProperties
    }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrSessionCreateInfo { public XrType Type; public void* Next; public ulong CreateFlags; public ulong SystemId; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrSessionBeginInfo { public XrType Type; public void* Next; public int PrimaryViewConfigurationType; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrEventDataBuffer { public XrType Type; public void* Next; public fixed byte Varying[4000]; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrEventDataSessionStateChanged { public XrType Type; public void* Next; public ulong Session; public XrSessionState State; public long Time; }
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct XrViewConfigurationView
    {
        public XrType Type; public void* Next;
        public uint RecommendedImageRectWidth, MaxImageRectWidth, RecommendedImageRectHeight, MaxImageRectHeight, RecommendedSwapchainSampleCount, MaxSwapchainSampleCount;
    }
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct XrSwapchainCreateInfo
    {
        public XrType Type; public void* Next; public ulong CreateFlags; public ulong UsageFlags; public long Format;
        public uint SampleCount, Width, Height, FaceCount, ArraySize, MipCount;
    }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrSwapchainImageWaitInfo { public XrType Type; public void* Next; public long Timeout; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrReferenceSpaceCreateInfo { public XrType Type; public void* Next; public int ReferenceSpaceType; public XrPosef PoseInReferenceSpace; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrSpaceLocation { public XrType Type; public void* Next; public ulong LocationFlags; public XrPosef Pose; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrFrameState { public XrType Type; public void* Next; public long PredictedDisplayTime; public long PredictedDisplayPeriod; public uint ShouldRender; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrFrameEndInfo { public XrType Type; public void* Next; public long DisplayTime; public int EnvironmentBlendMode; public uint LayerCount; public XrBaseHeader** Layers; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrViewLocateInfo { public XrType Type; public void* Next; public int ViewConfigurationType; public long DisplayTime; public ulong Space; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrViewState { public XrType Type; public void* Next; public ulong ViewStateFlags; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrView { public XrType Type; public void* Next; public XrPosef Pose; public XrFovf Fov; }
    [StructLayout(LayoutKind.Sequential)] public struct XrSwapchainSubImage { public ulong Swapchain; public XrRect2Di ImageRect; public uint ImageArrayIndex; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrCompositionLayerProjectionView { public XrType Type; public void* Next; public XrPosef Pose; public XrFovf Fov; public XrSwapchainSubImage SubImage; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrCompositionLayerProjection { public XrType Type; public void* Next; public ulong LayerFlags; public ulong Space; public uint ViewCount; public XrCompositionLayerProjectionView* Views; }

    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrActionSetCreateInfo { public XrType Type; public void* Next; public fixed byte ActionSetName[64]; public fixed byte LocalizedActionSetName[128]; public uint Priority; }
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct XrActionCreateInfo
    {
        public XrType Type; public void* Next; public fixed byte ActionName[64]; public XrActionType ActionType;
        public uint CountSubactionPaths; public ulong* SubactionPaths; public fixed byte LocalizedActionName[128];
    }
    [StructLayout(LayoutKind.Sequential)] public struct XrActionSuggestedBinding { public ulong Action; public ulong Binding; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrInteractionProfileSuggestedBinding { public XrType Type; public void* Next; public ulong InteractionProfile; public uint CountSuggestedBindings; public XrActionSuggestedBinding* SuggestedBindings; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrSessionActionSetsAttachInfo { public XrType Type; public void* Next; public uint CountActionSets; public ulong* ActionSets; }
    [StructLayout(LayoutKind.Sequential)] public struct XrActiveActionSet { public ulong ActionSet; public ulong SubactionPath; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrActionsSyncInfo { public XrType Type; public void* Next; public uint CountActiveActionSets; public XrActiveActionSet* ActiveActionSets; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrActionStateGetInfo { public XrType Type; public void* Next; public ulong Action; public ulong SubactionPath; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrActionStateBoolean { public XrType Type; public void* Next; public uint CurrentState; public uint ChangedSinceLastSync; public long LastChangeTime; public uint IsActive; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrActionStateFloat { public XrType Type; public void* Next; public float CurrentState; public uint ChangedSinceLastSync; public long LastChangeTime; public uint IsActive; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrActionStateVector2f { public XrType Type; public void* Next; public XrVector2f CurrentState; public uint ChangedSinceLastSync; public long LastChangeTime; public uint IsActive; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrActionStatePose { public XrType Type; public void* Next; public uint IsActive; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrActionSpaceCreateInfo { public XrType Type; public void* Next; public ulong Action; public ulong SubactionPath; public XrPosef PoseInActionSpace; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrHapticVibration { public XrType Type; public void* Next; public long Duration; public float Frequency; public float Amplitude; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrHapticActionInfo { public XrType Type; public void* Next; public ulong Action; public ulong SubactionPath; }

    // XR_EXT_hand_tracking
    // XR_FB_passthrough
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrPassthroughCreateInfoFB { public XrType Type; public void* Next; public ulong Flags; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrPassthroughLayerCreateInfoFB { public XrType Type; public void* Next; public ulong Passthrough; public ulong Flags; public int Purpose; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrCompositionLayerPassthroughFB { public XrType Type; public void* Next; public ulong Flags; public ulong Space; public ulong LayerHandle; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrSystemHandTrackingPropertiesEXT { public XrType Type; public void* Next; public uint SupportsHandTracking; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrHandTrackerCreateInfoEXT { public XrType Type; public void* Next; public int Hand; public int HandJointSet; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrHandJointsLocateInfoEXT { public XrType Type; public void* Next; public ulong BaseSpace; public long Time; }
    [StructLayout(LayoutKind.Sequential)] public struct XrHandJointLocationEXT { public ulong LocationFlags; public XrPosef Pose; public float Radius; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrHandJointLocationsEXT { public XrType Type; public void* Next; public uint IsActive; public uint JointCount; public XrHandJointLocationEXT* JointLocations; }

    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrGraphicsBindingD3D12KHR { public XrType Type; public void* Next; public IntPtr Device; public IntPtr Queue; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrSwapchainImageD3D12KHR { public XrType Type; public void* Next; public IntPtr Texture; }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct XrGraphicsRequirementsD3D12KHR { public XrType Type; public void* Next; public long AdapterLuid; public int MinFeatureLevel; }

    /// <summary>OpenXR functions the engine calls itself, looked up through the loader's xrGetInstanceProcAddr
    /// (SDL creates the instance, the session and the swapchains; acquire/wait/release and the frame loop are ours).</summary>
    public unsafe sealed class XrApi
    {
        public delegate* unmanaged<ulong, byte*, IntPtr*, XrResult> GetInstanceProcAddr;
        public delegate* unmanaged<ulong, XrEventDataBuffer*, XrResult> PollEvent;
        public delegate* unmanaged<ulong, XrResult, byte*, XrResult> ResultToString;
        public delegate* unmanaged<ulong, XrInstanceProperties*, XrResult> GetInstanceProperties;
        public delegate* unmanaged<ulong, ulong, XrSystemProperties*, XrResult> GetSystemProperties;
        public delegate* unmanaged<ulong, ulong, int, uint, uint*, XrViewConfigurationView*, XrResult> EnumerateViewConfigurationViews;
        public delegate* unmanaged<ulong, XrReferenceSpaceCreateInfo*, ulong*, XrResult> CreateReferenceSpace;
        public delegate* unmanaged<ulong, XrResult> DestroySpace;
        public delegate* unmanaged<ulong, ulong, long, XrSpaceLocation*, XrResult> LocateSpace;
        public delegate* unmanaged<ulong, XrSessionBeginInfo*, XrResult> BeginSession;
        public delegate* unmanaged<ulong, XrResult> EndSession;
        public delegate* unmanaged<ulong, XrResult> RequestExitSession;
        public delegate* unmanaged<ulong, XrResult> DestroySession;
        public delegate* unmanaged<ulong, XrResult> DestroyInstance;
        public delegate* unmanaged<ulong, void*, XrFrameState*, XrResult> WaitFrame;
        public delegate* unmanaged<ulong, void*, XrResult> BeginFrame;
        public delegate* unmanaged<ulong, XrFrameEndInfo*, XrResult> EndFrame;
        public delegate* unmanaged<ulong, XrViewLocateInfo*, XrViewState*, uint, uint*, XrView*, XrResult> LocateViews;
        public delegate* unmanaged<ulong, void*, uint*, XrResult> AcquireSwapchainImage;
        public delegate* unmanaged<ulong, XrSwapchainImageWaitInfo*, XrResult> WaitSwapchainImage;
        public delegate* unmanaged<ulong, void*, XrResult> ReleaseSwapchainImage;
        public delegate* unmanaged<ulong, byte*, ulong*, XrResult> StringToPath;
        public delegate* unmanaged<ulong, XrActionSetCreateInfo*, ulong*, XrResult> CreateActionSet;
        public delegate* unmanaged<ulong, XrActionCreateInfo*, ulong*, XrResult> CreateAction;
        public delegate* unmanaged<ulong, XrInteractionProfileSuggestedBinding*, XrResult> SuggestInteractionProfileBindings;
        public delegate* unmanaged<ulong, XrSessionActionSetsAttachInfo*, XrResult> AttachSessionActionSets;
        public delegate* unmanaged<ulong, XrActionsSyncInfo*, XrResult> SyncActions;
        public delegate* unmanaged<ulong, XrActionStateGetInfo*, XrActionStateBoolean*, XrResult> GetActionStateBoolean;
        public delegate* unmanaged<ulong, XrActionStateGetInfo*, XrActionStateFloat*, XrResult> GetActionStateFloat;
        public delegate* unmanaged<ulong, XrActionStateGetInfo*, XrActionStateVector2f*, XrResult> GetActionStateVector2f;
        public delegate* unmanaged<ulong, XrActionStateGetInfo*, XrActionStatePose*, XrResult> GetActionStatePose;
        public delegate* unmanaged<ulong, XrActionSpaceCreateInfo*, ulong*, XrResult> CreateActionSpace;
        public delegate* unmanaged<ulong, XrHapticActionInfo*, XrHapticVibration*, XrResult> ApplyHapticFeedback;
        // XR_EXT_hand_tracking (null unless the instance was created with it)
        public delegate* unmanaged<ulong, XrHandTrackerCreateInfoEXT*, ulong*, XrResult> CreateHandTracker;
        public delegate* unmanaged<ulong, XrResult> DestroyHandTracker;
        public delegate* unmanaged<ulong, XrHandJointsLocateInfoEXT*, XrHandJointLocationsEXT*, XrResult> LocateHandJoints;
        public bool HasHandTracking => CreateHandTracker != null && DestroyHandTracker != null && LocateHandJoints != null;
        public delegate* unmanaged<ulong, ulong, int, uint, uint*, int*, XrResult> EnumerateEnvironmentBlendModes;
        // XR_FB_passthrough (null unless the instance was created with it)
        public delegate* unmanaged<ulong, XrPassthroughCreateInfoFB*, ulong*, XrResult> CreatePassthrough;
        public delegate* unmanaged<ulong, XrResult> DestroyPassthrough, PassthroughStart, PassthroughPause;
        public delegate* unmanaged<ulong, XrPassthroughLayerCreateInfoFB*, ulong*, XrResult> CreatePassthroughLayer;
        public delegate* unmanaged<ulong, XrResult> DestroyPassthroughLayer, PassthroughLayerResume, PassthroughLayerPause;
        public bool HasPassthrough => CreatePassthrough != null && CreatePassthroughLayer != null && PassthroughStart != null && PassthroughLayerResume != null && PassthroughPause != null && PassthroughLayerPause != null;

        public ulong Instance;

        public static XrApi Load(ulong instance, IntPtr getInstanceProcAddr, bool handTracking = false, bool passthrough = false)
        {
            var a = new XrApi { Instance = instance, GetInstanceProcAddr = (delegate* unmanaged<ulong, byte*, IntPtr*, XrResult>)getInstanceProcAddr };
            a.PollEvent = (delegate* unmanaged<ulong, XrEventDataBuffer*, XrResult>)a.Get("xrPollEvent");
            a.ResultToString = (delegate* unmanaged<ulong, XrResult, byte*, XrResult>)a.Get("xrResultToString", optional: true);
            a.GetInstanceProperties = (delegate* unmanaged<ulong, XrInstanceProperties*, XrResult>)a.Get("xrGetInstanceProperties");
            a.GetSystemProperties = (delegate* unmanaged<ulong, ulong, XrSystemProperties*, XrResult>)a.Get("xrGetSystemProperties");
            a.EnumerateViewConfigurationViews = (delegate* unmanaged<ulong, ulong, int, uint, uint*, XrViewConfigurationView*, XrResult>)a.Get("xrEnumerateViewConfigurationViews");
            a.CreateReferenceSpace = (delegate* unmanaged<ulong, XrReferenceSpaceCreateInfo*, ulong*, XrResult>)a.Get("xrCreateReferenceSpace");
            a.DestroySpace = (delegate* unmanaged<ulong, XrResult>)a.Get("xrDestroySpace");
            a.LocateSpace = (delegate* unmanaged<ulong, ulong, long, XrSpaceLocation*, XrResult>)a.Get("xrLocateSpace");
            a.BeginSession = (delegate* unmanaged<ulong, XrSessionBeginInfo*, XrResult>)a.Get("xrBeginSession");
            a.EndSession = (delegate* unmanaged<ulong, XrResult>)a.Get("xrEndSession");
            a.RequestExitSession = (delegate* unmanaged<ulong, XrResult>)a.Get("xrRequestExitSession");
            a.DestroySession = (delegate* unmanaged<ulong, XrResult>)a.Get("xrDestroySession");
            a.DestroyInstance = (delegate* unmanaged<ulong, XrResult>)a.Get("xrDestroyInstance");
            a.WaitFrame = (delegate* unmanaged<ulong, void*, XrFrameState*, XrResult>)a.Get("xrWaitFrame");
            a.BeginFrame = (delegate* unmanaged<ulong, void*, XrResult>)a.Get("xrBeginFrame");
            a.EndFrame = (delegate* unmanaged<ulong, XrFrameEndInfo*, XrResult>)a.Get("xrEndFrame");
            a.LocateViews = (delegate* unmanaged<ulong, XrViewLocateInfo*, XrViewState*, uint, uint*, XrView*, XrResult>)a.Get("xrLocateViews");
            a.AcquireSwapchainImage = (delegate* unmanaged<ulong, void*, uint*, XrResult>)a.Get("xrAcquireSwapchainImage");
            a.WaitSwapchainImage = (delegate* unmanaged<ulong, XrSwapchainImageWaitInfo*, XrResult>)a.Get("xrWaitSwapchainImage");
            a.ReleaseSwapchainImage = (delegate* unmanaged<ulong, void*, XrResult>)a.Get("xrReleaseSwapchainImage");
            a.StringToPath = (delegate* unmanaged<ulong, byte*, ulong*, XrResult>)a.Get("xrStringToPath");
            a.CreateActionSet = (delegate* unmanaged<ulong, XrActionSetCreateInfo*, ulong*, XrResult>)a.Get("xrCreateActionSet");
            a.CreateAction = (delegate* unmanaged<ulong, XrActionCreateInfo*, ulong*, XrResult>)a.Get("xrCreateAction");
            a.SuggestInteractionProfileBindings = (delegate* unmanaged<ulong, XrInteractionProfileSuggestedBinding*, XrResult>)a.Get("xrSuggestInteractionProfileBindings");
            a.AttachSessionActionSets = (delegate* unmanaged<ulong, XrSessionActionSetsAttachInfo*, XrResult>)a.Get("xrAttachSessionActionSets");
            a.SyncActions = (delegate* unmanaged<ulong, XrActionsSyncInfo*, XrResult>)a.Get("xrSyncActions");
            a.GetActionStateBoolean = (delegate* unmanaged<ulong, XrActionStateGetInfo*, XrActionStateBoolean*, XrResult>)a.Get("xrGetActionStateBoolean");
            a.GetActionStateFloat = (delegate* unmanaged<ulong, XrActionStateGetInfo*, XrActionStateFloat*, XrResult>)a.Get("xrGetActionStateFloat");
            a.GetActionStateVector2f = (delegate* unmanaged<ulong, XrActionStateGetInfo*, XrActionStateVector2f*, XrResult>)a.Get("xrGetActionStateVector2f");
            a.GetActionStatePose = (delegate* unmanaged<ulong, XrActionStateGetInfo*, XrActionStatePose*, XrResult>)a.Get("xrGetActionStatePose");
            a.CreateActionSpace = (delegate* unmanaged<ulong, XrActionSpaceCreateInfo*, ulong*, XrResult>)a.Get("xrCreateActionSpace");
            a.ApplyHapticFeedback = (delegate* unmanaged<ulong, XrHapticActionInfo*, XrHapticVibration*, XrResult>)a.Get("xrApplyHapticFeedback");
            if (handTracking)
            {
                a.CreateHandTracker = (delegate* unmanaged<ulong, XrHandTrackerCreateInfoEXT*, ulong*, XrResult>)a.Get("xrCreateHandTrackerEXT", optional: true);
                a.DestroyHandTracker = (delegate* unmanaged<ulong, XrResult>)a.Get("xrDestroyHandTrackerEXT", optional: true);
                a.LocateHandJoints = (delegate* unmanaged<ulong, XrHandJointsLocateInfoEXT*, XrHandJointLocationsEXT*, XrResult>)a.Get("xrLocateHandJointsEXT", optional: true);
            }
            a.EnumerateEnvironmentBlendModes = (delegate* unmanaged<ulong, ulong, int, uint, uint*, int*, XrResult>)a.Get("xrEnumerateEnvironmentBlendModes", optional: true);
            if (passthrough)
            {
                a.CreatePassthrough = (delegate* unmanaged<ulong, XrPassthroughCreateInfoFB*, ulong*, XrResult>)a.Get("xrCreatePassthroughFB", optional: true);
                a.DestroyPassthrough = (delegate* unmanaged<ulong, XrResult>)a.Get("xrDestroyPassthroughFB", optional: true);
                a.PassthroughStart = (delegate* unmanaged<ulong, XrResult>)a.Get("xrPassthroughStartFB", optional: true);
                a.PassthroughPause = (delegate* unmanaged<ulong, XrResult>)a.Get("xrPassthroughPauseFB", optional: true);
                a.CreatePassthroughLayer = (delegate* unmanaged<ulong, XrPassthroughLayerCreateInfoFB*, ulong*, XrResult>)a.Get("xrCreatePassthroughLayerFB", optional: true);
                a.DestroyPassthroughLayer = (delegate* unmanaged<ulong, XrResult>)a.Get("xrDestroyPassthroughLayerFB", optional: true);
                a.PassthroughLayerResume = (delegate* unmanaged<ulong, XrResult>)a.Get("xrPassthroughLayerResumeFB", optional: true);
                a.PassthroughLayerPause = (delegate* unmanaged<ulong, XrResult>)a.Get("xrPassthroughLayerPauseFB", optional: true);
            }
            return a;
        }

        IntPtr Get(string name, bool optional = false)
        {
            IntPtr fn = IntPtr.Zero;
            var bytes = Encoding.ASCII.GetBytes(name + "\0");
            fixed (byte* p = bytes)
            {
                var r = GetInstanceProcAddr(Instance, p, &fn);
                if ((r < 0 || fn == IntPtr.Zero) && !optional) throw new Exception($"OpenXR: {name} not found ({r})");
            }
            return fn;
        }

        public string Describe(XrResult r)
        {
            if (ResultToString == null) return r.ToString();
            byte* buf = stackalloc byte[64];
            if (ResultToString(Instance, r, buf) < 0) return r.ToString();
            return Marshal.PtrToStringAnsi((IntPtr)buf);
        }

        public ulong Path(string s)
        {
            ulong p = 0;
            var bytes = Encoding.ASCII.GetBytes(s + "\0");
            fixed (byte* b = bytes) Check(StringToPath(Instance, b, &p), "xrStringToPath " + s);
            return p;
        }

        public void Check(XrResult r, string what)
        {
            if (r < 0) throw new Exception($"OpenXR: {what} failed: {Describe(r)}");
        }

        public static unsafe void SetString(byte* dst, int size, string s)
        {
            var b = Encoding.UTF8.GetBytes(s);
            int n = Math.Min(b.Length, size - 1);
            for (int i = 0; i < n; i++) dst[i] = b[i];
            dst[n] = 0;
        }
    }

    /// <summary>SDL3's OpenXR entry points (SDL_openxr.h). The C# binding has the device-creation property names but
    /// not these functions, so they are bound here.</summary>
    public static unsafe partial class SdlXr
    {
        const string Lib = "SDL3";
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern XrResult SDL_CreateGPUXRSession(IntPtr device, XrSessionCreateInfo* createinfo, ulong* session);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int* SDL_GetGPUXRSwapchainFormats(IntPtr device, ulong session, int* numFormats);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern XrResult SDL_CreateGPUXRSwapchain(IntPtr device, ulong session, XrSwapchainCreateInfo* createinfo, int format, ulong* swapchain, IntPtr** textures);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern XrResult SDL_DestroyGPUXRSwapchain(IntPtr device, ulong swapchain, IntPtr* textures);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr SDL_OpenXR_GetXrGetInstanceProcAddr();
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_OpenXR_LoadLibrary();
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern void SDL_OpenXR_UnloadLibrary();
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern void SDL_free(void* mem);
    }

    /// <summary>OpenXR (right-handed, -Z forward) ↔ engine/Unity (left-handed, +Z forward) conversions: flip Z.</summary>
    public static class XrMath
    {
        public static Vector3 ToUnity(XrVector3f v) => new Vector3(v.X, v.Y, -v.Z);
        public static Quaternion ToUnity(XrQuaternionf q) => new Quaternion(-q.X, -q.Y, q.Z, q.W);
        public static XrVector3f FromUnity(Vector3 v) => new XrVector3f { X = v.X, Y = v.Y, Z = -v.Z };
        public static XrQuaternionf FromUnity(Quaternion q) => new XrQuaternionf { X = -q.X, Y = -q.Y, Z = q.Z, W = q.W };
    }
}
