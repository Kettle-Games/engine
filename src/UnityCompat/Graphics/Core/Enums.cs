using UnityEngine;
using System;

namespace UnityEngine
{
    public enum MeshTopology { Triangles = 0, Quads = 2, Lines = 3, LineStrip = 4, Points = 5 }
    public enum TextureFormat
    {
        Alpha8 = 1, ARGB4444 = 2, RGB24 = 3, RGBA32 = 4, ARGB32 = 5, RGB565 = 7, R16 = 9, DXT1 = 10, DXT5 = 12, RGBA4444 = 13,
        BGRA32 = 14, RHalf = 15, RGHalf = 16, RGBAHalf = 17, RFloat = 18, RGFloat = 19, RGBAFloat = 20, YUY2 = 21, RGB9e5Float = 22,
        BC4 = 26, BC5 = 27, BC6H = 24, BC7 = 25, DXT1Crunched = 28, DXT5Crunched = 29, RG16 = 62, R8 = 63, RG32 = 72, RGB48 = 73, RGBA64 = 74,
    }
    public enum FilterMode { Point = 0, Bilinear = 1, Trilinear = 2 }
    public enum TextureWrapMode { Repeat = 0, Clamp = 1, Mirror = 2, MirrorOnce = 3 }
    public enum RenderTextureFormat
    {
        ARGB32 = 0, Depth = 1, ARGBHalf = 2, Shadowmap = 3, RGB565 = 4, ARGB4444 = 5, ARGB1555 = 6, Default = 7, ARGB2101010 = 8,
        DefaultHDR = 9, ARGB64 = 10, ARGBFloat = 11, RGFloat = 12, RGHalf = 13, RFloat = 14, RHalf = 15, R8 = 16, ARGBInt = 17,
        RGInt = 18, RInt = 19, BGRA32 = 20, RGB111110Float = 22, RG32 = 23, RGBAUShort = 24, RG16 = 25, BGRA10101010_XR = 26,
        BGR101010_XR = 27, R16 = 28,
    }
    public enum RenderTextureReadWrite { Default = 0, Linear = 1, sRGB = 2 }
    public enum RenderTextureMemoryless { None = 0, Color = 1, Depth = 2, MSAA = 4 }
    public enum RenderTextureCreationFlags { MipMap = 1, AutoGenerateMips = 2, SRGB = 4, EyeTexture = 8, EnableRandomWrite = 16, CreatedFromScript = 32, AllowVerticalFlip = 128, NoResolvedColorSurface = 256, DynamicallyScalable = 1024, BindMS = 2048 }
    public enum VRTextureUsage { None, OneEye, TwoEyes, DeviceSpecific }
    public enum NPOTSupport { None = 0, Restricted = 1, Full = 2 }
    public enum CubemapFace { Unknown = -1, PositiveX = 0, NegativeX = 1, PositiveY = 2, NegativeY = 3, PositiveZ = 4, NegativeZ = 5 }
    public enum SpriteMeshType { FullRect = 0, Tight = 1 }
    public enum SpritePackingMode { Tight = 0, Rectangle = 1 }
    public enum SpriteDrawMode { Simple = 0, Sliced = 1, Tiled = 2 }
    public enum SpriteTileMode { Continuous = 0, Adaptive = 1 }
    public enum SpriteMaskInteraction { None = 0, VisibleInsideMask = 1, VisibleOutsideMask = 2 }
    public enum SpriteSortPoint { Center = 0, Pivot = 1 }
    public enum LineAlignment { View = 0, TransformZ = 1, [Obsolete] Local = 1 }
    public enum LineTextureMode { Stretch = 0, Tile = 1, DistributePerSegment = 2, RepeatPerSegment = 3, Static = 4 }
    public enum LightType { Spot = 0, Directional = 1, Point = 2, Area = 3, Rectangle = 3, Disc = 4, Pyramid = 5, Box = 6, Tube = 7 }
    public enum LightShadows { None = 0, Hard = 1, Soft = 2 }
    public enum LightRenderMode { Auto = 0, ForcePixel = 1, ForceVertex = 2 }
    public enum LightmapBakeType { Realtime = 4, Baked = 2, Mixed = 1 }
    public enum LightShadowResolution { FromQualitySettings = -1, Low = 0, Medium = 1, High = 2, VeryHigh = 3 }
    public enum CameraClearFlags { Skybox = 1, Color = 2, SolidColor = 2, Depth = 3, Nothing = 4 }
    [Flags] public enum CameraType { Game = 1, SceneView = 2, Preview = 4, VR = 8, Reflection = 16 }
    [Flags] public enum DepthTextureMode { None = 0, Depth = 1, DepthNormals = 2, MotionVectors = 4 }
    public enum RenderingPath { UsePlayerSettings = -1, VertexLit = 0, Forward = 1, DeferredLighting = 2, DeferredShading = 3 }
    public enum TransparencySortMode { Default = 0, Perspective = 1, Orthographic = 2, CustomAxis = 3 }
    public enum StereoTargetEyeMask { None = 0, Left = 1, Right = 2, Both = 3 }
    public enum FogMode { Linear = 1, Exponential = 2, ExponentialSquared = 3 }
    public enum ShadowQuality { Disable = 0, HardOnly = 1, All = 2 }
    public enum ShadowResolution { Low = 0, Medium = 1, High = 2, VeryHigh = 3 }
    public enum ShadowProjection { CloseFit = 0, StableFit = 1 }
    public enum ShadowmaskMode { Shadowmask = 0, DistanceShadowmask = 1 }
    public enum AnisotropicFiltering { Disable = 0, Enable = 1, ForceEnable = 2 }
    public enum SkinWeights { None = 0, OneBone = 1, TwoBones = 2, FourBones = 4, Unlimited = 255 }
    public enum SkinQuality { Auto = 0, Bone1 = 1, Bone2 = 2, Bone4 = 4 }
    public enum FullScreenMode { ExclusiveFullScreen = 0, FullScreenWindow = 1, MaximizedWindow = 2, Windowed = 3 }
    public enum ScreenOrientation { Portrait = 1, PortraitUpsideDown = 2, LandscapeLeft = 3, LandscapeRight = 4, AutoRotation = 5, Landscape = 3 }
    public enum ColorSpace { Uninitialized = -1, Gamma = 0, Linear = 1 }
    public enum ColorGamut { sRGB, Rec709, Rec2020, DisplayP3, HDR10, DolbyHDR, P3D65G22 }
    public enum MotionVectorGenerationMode { Camera = 0, Object = 1, ForceNoMotion = 2 }
    public enum LODFadeMode { None = 0, CrossFade = 1, SpeedTree = 2 }
    public enum TerrainRenderFlags { Heightmap = 1, Trees = 2, Details = 4, All = 7 }
    public enum TerrainHeightmapSyncControl { None = 0, HeightOnly = 1, HeightAndLod = 2 }
    public enum TerrainChangedFlags { Heightmap = 1, TreeInstances = 2, DelayedHeightmapUpdate = 4, FlushEverythingImmediately = 8, RemoveDirtyDetailsImmediately = 16, HeightmapResolution = 32, Holes = 64, DelayedHolesUpdate = 128, WillBeDestroyed = 256 }
    public enum DetailRenderMode { GrassBillboard = 0, VertexLit = 1, Grass = 2 }
    public enum TreeMotionVectorModeOverride { CameraOnly, PerObject, ForceNoMotion, InheritFromPrototype }

    // ---- particles ----
    public enum ParticleSystemSimulationSpace { Local = 0, World = 1, Custom = 2 }
    public enum ParticleSystemScalingMode { Hierarchy = 0, Local = 1, Shape = 2 }
    public enum ParticleSystemStopBehavior { StopEmittingAndClear = 0, StopEmitting = 1 }
    public enum ParticleSystemStopAction { None = 0, Disable = 1, Destroy = 2, Callback = 3 }
    public enum ParticleSystemCullingMode { Automatic = 0, PauseAndCatchup = 1, Pause = 2, AlwaysSimulate = 3 }
    public enum ParticleSystemRingBufferMode { Disabled = 0, PauseUntilReplaced = 1, LoopUntilReplaced = 2 }
    public enum ParticleSystemEmitterVelocityMode { Transform = 0, Rigidbody = 1, Custom = 2 }
    public enum ParticleSystemShapeType
    {
        Sphere = 0, SphereShell = 1, Hemisphere = 2, HemisphereShell = 3, Cone = 4, Box = 5, Mesh = 6, ConeShell = 7, ConeVolume = 8,
        ConeVolumeShell = 9, Circle = 10, CircleEdge = 11, SingleSidedEdge = 12, MeshRenderer = 13, SkinnedMeshRenderer = 14,
        BoxShell = 15, BoxEdge = 16, Donut = 17, Rectangle = 18, Sprite = 19, SpriteRenderer = 20,
    }
    public enum ParticleSystemShapeMultiModeValue { Random = 0, Loop = 1, PingPong = 2, BurstSpread = 3 }
    public enum ParticleSystemMeshShapeType { Vertex = 0, Edge = 1, Triangle = 2 }
    public enum ParticleSystemCurveMode { Constant = 0, Curve = 1, TwoCurves = 2, TwoConstants = 3 }
    public enum ParticleSystemGradientMode { Color = 0, Gradient = 1, TwoColors = 2, TwoGradients = 3, RandomColor = 4 }
    public enum ParticleSystemRenderMode { Billboard = 0, Stretch = 1, HorizontalBillboard = 2, VerticalBillboard = 3, Mesh = 4, None = 5 }
    public enum ParticleSystemSortMode { None = 0, Distance = 1, OldestInFront = 2, YoungestInFront = 3, Depth = 4 }
    public enum ParticleSystemRenderSpace { View = 0, World = 1, Local = 2, Facing = 3, Velocity = 4 }
    public enum ParticleSystemNoiseQuality { Low = 0, Medium = 1, High = 2 }
    public enum ParticleSystemInheritVelocityMode { Initial = 0, Current = 1 }
    public enum ParticleSystemGameObjectFilter { LayerMask = 0, List = 1, LayerMaskAndList = 2 }
    public enum ParticleSystemCustomData { Custom1 = 0, Custom2 = 1 }
    public enum ParticleSystemVertexStream { Position, Normal, Tangent, Color, UV, UV2, UV3, UV4, AnimBlend, AnimFrame, Center, VertexID, SizeX, SizeXY, SizeXYZ, Rotation, Rotation3D, RotationSpeed, Rotation3DSpeed, Velocity, Speed, AgePercent, InvStartLifetime, StableRandomX }
    public enum ParticleSystemMeshDistribution { UniformRandom = 0, NonUniformRandom = 1 }
}

namespace UnityEngine.Rendering
{
    public enum ShadowCastingMode { Off = 0, On = 1, TwoSided = 2, ShadowsOnly = 3 }
    public enum IndexFormat { UInt16 = 0, UInt32 = 1 }
    [Flags] public enum MeshUpdateFlags { Default = 0, DontValidateIndices = 1, DontResetBoneBounds = 2, DontNotifyMeshUsers = 4, DontRecalculateBounds = 8 }
    public enum VertexAttribute { Position = 0, Normal = 1, Tangent = 2, Color = 3, TexCoord0 = 4, TexCoord1 = 5, TexCoord2 = 6, TexCoord3 = 7, TexCoord4 = 8, TexCoord5 = 9, TexCoord6 = 10, TexCoord7 = 11, BlendWeight = 12, BlendIndices = 13 }
    public enum VertexAttributeFormat { Float32 = 0, Float16 = 1, UNorm8 = 2, SNorm8 = 3, UNorm16 = 4, SNorm16 = 5, UInt8 = 6, SInt8 = 7, UInt16 = 8, SInt16 = 9, UInt32 = 10, SInt32 = 11 }
    public enum LightProbeUsage { Off = 0, BlendProbes = 1, UseProxyVolume = 2, CustomProvided = 4 }
    public enum ReflectionProbeUsage { Off = 0, BlendProbes = 1, BlendProbesAndSkybox = 2, Simple = 3 }
    public enum OpaqueSortMode { Default = 0, FrontToBack = 1, NoDistanceSort = 2 }
    public enum CompareFunction { Disabled = 0, Never = 1, Less = 2, Equal = 3, LessEqual = 4, Greater = 5, NotEqual = 6, GreaterEqual = 7, Always = 8 }
    public enum BlendMode { Zero = 0, One = 1, DstColor = 2, SrcColor = 3, OneMinusDstColor = 4, SrcAlpha = 5, OneMinusSrcColor = 6, DstAlpha = 7, OneMinusDstAlpha = 8, SrcAlphaSaturate = 9, OneMinusSrcAlpha = 10 }
    public enum BlendOp { Add = 0, Subtract = 1, ReverseSubtract = 2, Min = 3, Max = 4 }
    public enum CullMode { Off = 0, Front = 1, Back = 2 }
    [Flags] public enum ColorWriteMask { Alpha = 1, Blue = 2, Green = 4, Red = 8, All = 15 }
    public enum StencilOp { Keep = 0, Zero = 1, Replace = 2, IncrementSaturate = 3, DecrementSaturate = 4, Invert = 5, IncrementWrap = 6, DecrementWrap = 7 }
    public enum RenderQueue { Background = 1000, Geometry = 2000, AlphaTest = 2450, GeometryLast = 2500, Transparent = 3000, Overlay = 4000 }
    public enum ShaderPropertyType { Color = 0, Vector = 1, Float = 2, Range = 3, Texture = 4, Int = 5 }
    [Flags] public enum ShaderPropertyFlags { None = 0, HideInInspector = 1, PerRendererData = 2, NoScaleOffset = 4, Normal = 8, HDR = 16, Gamma = 32, NonModifiableTextureData = 64, MainTexture = 128, MainColor = 256 }
    public enum TextureDimension { Unknown = -1, None = 0, Any = 1, Tex2D = 2, Tex3D = 3, Cube = 4, Tex2DArray = 5, CubeArray = 6 }
    public enum DefaultReflectionMode { Skybox = 0, Custom = 1 }
    public enum AmbientMode { Skybox = 0, Trilight = 1, Flat = 3, Custom = 4 }
    public enum GraphicsDeviceType { Direct3D11 = 2, Null = 4, OpenGLES3 = 11, Metal = 16, OpenGLCore = 17, Direct3D12 = 18, Vulkan = 21, Switch = 22, XboxOne = 14, PlayStation4 = 13, WebGPU = 25 }
    public enum GraphicsTier { Tier1 = 0, Tier2 = 1, Tier3 = 2 }
    public enum CameraEvent { BeforeDepthTexture, AfterDepthTexture, BeforeDepthNormalsTexture, AfterDepthNormalsTexture, BeforeGBuffer, AfterGBuffer, BeforeLighting, AfterLighting, BeforeFinalPass, AfterFinalPass, BeforeForwardOpaque, AfterForwardOpaque, BeforeImageEffectsOpaque, AfterImageEffectsOpaque, BeforeSkybox, AfterSkybox, BeforeForwardAlpha, AfterForwardAlpha, BeforeImageEffects, AfterImageEffects, AfterEverything, BeforeReflections, AfterReflections, BeforeHaloAndLensFlares, AfterHaloAndLensFlares }
    public enum BuiltinRenderTextureType { PropertyName = -4, BufferPtr = -3, RenderTexture = -2, BindableTexture = -1, None = 0, CurrentActive = 1, CameraTarget = 2, Depth = 3, DepthNormals = 4, ResolvedDepth = 5, GBuffer0 = 10, GBuffer1 = 11, GBuffer2 = 12, GBuffer3 = 13, Reflections = 14, MotionVectors = 15 }
    public enum RenderBufferLoadAction { Load = 0, Clear = 1, DontCare = 2 }
    public enum RenderBufferStoreAction { Store = 0, Resolve = 1, StoreAndResolve = 2, DontCare = 3 }
    [Flags] public enum RTClearFlags { None = 0, Color = 1, Depth = 2, Stencil = 4, All = 7, DepthStencil = 6, ColorDepth = 3, ColorStencil = 5 }
    public enum LightShadowCasterMode { Default, NonLightmappedOnly, Everything }
    [Flags] public enum PerObjectData { None = 0, LightProbe = 1, ReflectionProbes = 2, LightProbeProxyVolume = 4, Lightmaps = 8, LightData = 16, MotionVectors = 32, LightIndices = 64, ReflectionProbeData = 128, OcclusionProbe = 256, OcclusionProbeProxyVolume = 512, ShadowMask = 1024 }
    public enum SortingCriteria { None = 0, SortingLayer = 1, RenderQueue = 2, BackToFront = 4, QuantizedFrontToBack = 8, OptimizeStateChanges = 16, CanvasOrder = 32, RendererPriority = 64, CommonOpaque = 59, CommonTransparent = 23 }
    public enum ComputeQueueType { Default, Background, Urgent }
}

namespace UnityEngine.Experimental.Rendering
{
    public enum GraphicsFormat
    {
        None = 0, R8_SRGB = 1, R8G8_SRGB = 2, R8G8B8_SRGB = 3, R8G8B8A8_SRGB = 4, R8_UNorm = 5, R8G8_UNorm = 6, R8G8B8_UNorm = 7, R8G8B8A8_UNorm = 8,
        R8_SNorm = 9, R8G8_SNorm = 10, R8G8B8_SNorm = 11, R8G8B8A8_SNorm = 12, R8_UInt = 13, R8G8_UInt = 14, R8G8B8_UInt = 15, R8G8B8A8_UInt = 16,
        R8_SInt = 17, R8G8_SInt = 18, R8G8B8_SInt = 19, R8G8B8A8_SInt = 20, R16_UNorm = 21, R16G16_UNorm = 22, R16G16B16_UNorm = 23, R16G16B16A16_UNorm = 24,
        R16_SNorm = 25, R16G16_SNorm = 26, R16G16B16_SNorm = 27, R16G16B16A16_SNorm = 28, R16_UInt = 29, R16G16_UInt = 30, R16G16B16_UInt = 31, R16G16B16A16_UInt = 32,
        R16_SInt = 33, R16G16_SInt = 34, R16G16B16_SInt = 35, R16G16B16A16_SInt = 36, R32_UInt = 37, R32G32_UInt = 38, R32G32B32_UInt = 39, R32G32B32A32_UInt = 40,
        R32_SInt = 41, R32G32_SInt = 42, R32G32B32_SInt = 43, R32G32B32A32_SInt = 44, R16_SFloat = 45, R16G16_SFloat = 46, R16G16B16_SFloat = 47, R16G16B16A16_SFloat = 48,
        R32_SFloat = 49, R32G32_SFloat = 50, R32G32B32_SFloat = 51, R32G32B32A32_SFloat = 52, B8G8R8_SRGB = 56, B8G8R8A8_SRGB = 57, B8G8R8_UNorm = 58, B8G8R8A8_UNorm = 59,
        R4G4B4A4_UNormPack16 = 66, B5G6R5_UNormPack16 = 70, A2B10G10R10_UNormPack32 = 76, B10G11R11_UFloatPack32 = 74, E5B9G9R9_UFloatPack32 = 75,
        D16_UNorm = 90, D24_UNorm = 91, D24_UNorm_S8_UInt = 92, D32_SFloat = 93, D32_SFloat_S8_UInt = 94, S8_UInt = 95,
        RGBA_DXT1_SRGB = 96, RGBA_DXT1_UNorm = 97, RGBA_DXT5_SRGB = 100, RGBA_DXT5_UNorm = 101, R_BC4_UNorm = 102, RG_BC5_UNorm = 104, RGB_BC6H_UFloat = 107, RGBA_BC7_SRGB = 108, RGBA_BC7_UNorm = 109,
    }
    public enum DefaultFormat { LDR = 0, HDR = 1, DepthStencil = 2, Shadow = 3, Video = 4 }
    [Flags] public enum TextureCreationFlags { None = 0, MipChain = 1, DontInitializePixels = 4, Crunch = 64, DontUploadUponCreate = 1024, IgnoreMipmapLimit = 2048 }
    public enum FormatUsage { Sample = 0, Linear = 1, Sparse = 2, Render = 3, Blend = 4, GetPixels = 5, SetPixels = 6, SetPixels32 = 7, ReadPixels = 8, LoadStore = 9, MSAA2x = 10, MSAA4x = 11, MSAA8x = 12, StencilSampling = 13 }
    [Flags] public enum GraphicsFormatUsage { None = 0, Sample = 1, Linear = 2, Sparse = 4, Render = 16, Blend = 32, GetPixels = 64, SetPixels = 128, SetPixels32 = 256, ReadPixels = 512, LoadStore = 1024, MSAA2x = 2048, MSAA4x = 4096, MSAA8x = 8192, StencilSampling = 65536 }
}
