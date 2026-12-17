using UnityEngine;
using System;
using System.Collections.Generic;
using Kettle;
using Kettle.Compat;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace UnityEngine.Rendering.Universal
{
    public enum CameraRenderType { Base = 0, Overlay = 1 }
    public enum AntialiasingMode { None = 0, FastApproximateAntialiasing = 1, SubpixelMorphologicalAntiAliasing = 2, TemporalAntiAliasing = 3 }
    public enum AntialiasingQuality { Low = 0, Medium = 1, High = 2 }
    public enum CameraOverrideOption { Off = 0, On = 1, UsePipelineSettings = 2 }
    public enum RendererOverrideOption { Custom = 0, UsePipelineSettings = 1 }
    public enum ShadowResolution { _256 = 256, _512 = 512, _1024 = 1024, _2048 = 2048, _4096 = 4096, _8192 = 8192 }
    public enum MsaaQuality { Disabled = 1, _2x = 2, _4x = 4, _8x = 8 }
    public enum LightRenderingMode { Disabled = 0, PerVertex = 2, PerPixel = 1 }
    public enum ShadowQuality { Disabled, HardShadows, SoftShadows }
    public enum UpscalingFilterSelection { Auto, Linear, Point, FSR, STP }
    public enum ColorGradingMode { LowDynamicRange, HighDynamicRange }
    public enum RenderPassEvent
    {
        BeforeRendering = 0, BeforeRenderingShadows = 50, AfterRenderingShadows = 100, BeforeRenderingPrePasses = 150, AfterRenderingPrePasses = 200,
        BeforeRenderingGbuffer = 210, AfterRenderingGbuffer = 220, BeforeRenderingDeferredLights = 230, AfterRenderingDeferredLights = 240,
        BeforeRenderingOpaques = 250, AfterRenderingOpaques = 300, BeforeRenderingSkybox = 350, AfterRenderingSkybox = 400,
        BeforeRenderingTransparents = 450, AfterRenderingTransparents = 500, BeforeRenderingPostProcessing = 550, AfterRenderingPostProcessing = 600,
        AfterRendering = 1000,
    }
    [Flags] public enum ScriptableRenderPassInput { None = 0, Depth = 1, Normal = 2, Color = 4, Motion = 8 }

    /// <summary>The URP asset: the quality knobs Bards reads and writes (render scale, MSAA...). The renderer reads them.</summary>
    public class UniversalRenderPipelineAsset : RenderPipelineAsset
    {
        public int version;
        float scale = 1f;
        int msaa = 4;
        public float renderScale { get => scale; set { scale = Mathf.Clamp(value, 0.1f, 2f); version++; } }
        public int msaaSampleCount { get => msaa; set { msaa = value <= 1 ? 1 : value <= 2 ? 2 : value <= 4 ? 4 : 8; version++; } }
        public bool supportsHDR { get; set; } = true;
        public bool supportsCameraDepthTexture { get; set; } = true;
        public bool supportsCameraOpaqueTexture { get; set; } = true;
        public Downsampling opaqueDownsampling { get; set; } = Downsampling._2xBilinear;
        public float shadowDistance { get; set; } = 90f;
        public int shadowCascadeCount { get; set; } = 4;
        public float cascade2Split { get; set; } = 0.25f;
        public Vector2 cascade3Split { get; set; } = new Vector2(0.1f, 0.3f);
        public Vector3 cascade4Split { get; set; } = new Vector3(0.067f, 0.2f, 0.467f);
        public float cascadeBorder { get; set; } = 0.2f;
        public float shadowDepthBias { get; set; } = 1f;
        public float shadowNormalBias { get; set; } = 1f;
        public bool supportsSoftShadows { get; set; } = true;
        public int mainLightShadowmapResolution { get; set; } = 4096;
        public int additionalLightsShadowmapResolution { get; set; } = 2048;
        public LightRenderingMode mainLightRenderingMode { get; set; } = LightRenderingMode.PerPixel;
        public bool supportsMainLightShadows { get; set; } = true;
        public LightRenderingMode additionalLightsRenderingMode { get; set; } = LightRenderingMode.PerPixel;
        public int maxAdditionalLightsCount { get; set; } = 4;
        public bool supportsAdditionalLightShadows { get; set; }
        public bool useSRPBatcher { get; set; } = true;
        public bool supportsDynamicBatching { get; set; }
        public ColorGradingMode colorGradingMode { get; set; } = ColorGradingMode.HighDynamicRange;
        public int colorGradingLutSize { get; set; } = 32;
        public UpscalingFilterSelection upscalingFilter { get; set; }
        public bool useAdaptivePerformance { get; set; }
        public int lodCrossFadeDitheringType { get; set; }
        public override string renderPipelineShaderTag => "UniversalPipeline";
        /// <summary>Renderer features declared on the renderer data (the asset loader fills this).</summary>
        public readonly List<ScriptableRendererFeature> rendererFeatures = new List<ScriptableRendererFeature>();
        public ScriptableRenderer scriptableRenderer => ScriptableRenderer.Main;
        public ScriptableRenderer GetRenderer(int index) => ScriptableRenderer.Main;
    }
    public enum Downsampling { None, _2xBilinear, _4xBox, _4xBilinear }

    public static class UniversalRenderPipeline
    {
        public static UniversalRenderPipelineAsset asset => GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
        public static float maxShadowBias => 10f;
        public static float minRenderScale => 0.1f;
        public static float maxRenderScale => 2f;
        public static int maxPerObjectLights => 8;
        public static int maxVisibleAdditionalLights => 256;
    }

    /// <summary>URP's per-camera settings. Kept as data; the renderer reads renderType / cameraStack / post flags.</summary>
    public class UniversalAdditionalCameraData : MonoBehaviour
    {
        public int version;
        CameraRenderType type = CameraRenderType.Base;
        public CameraRenderType renderType { get => type; set { type = value; version++; } }
        public List<Camera> cameraStack { get; } = new List<Camera>();
        public bool renderPostProcessing { get; set; } = true;
        public AntialiasingMode antialiasing { get; set; }
        public AntialiasingQuality antialiasingQuality { get; set; } = AntialiasingQuality.High;
        public bool renderShadows { get; set; } = true;
        public bool requiresDepthTexture { get; set; }
        public bool requiresColorTexture { get; set; }
        public CameraOverrideOption requiresDepthOption { get; set; } = CameraOverrideOption.UsePipelineSettings;
        public CameraOverrideOption requiresColorOption { get; set; } = CameraOverrideOption.UsePipelineSettings;
        public LayerMask volumeLayerMask { get; set; } = 1;
        public Transform volumeTrigger { get; set; }
        public bool stopNaN { get; set; }
        public bool dithering { get; set; }
        public bool clearDepth { get; set; } = true;
        public bool allowXRRendering { get; set; } = true;
        public bool allowHDROutput { get; set; } = true;
        public bool useScreenCoordOverride { get; set; }
        public int rendererIndex { get; private set; } = -1;
        public ScriptableRenderer scriptableRenderer => ScriptableRenderer.Main;
        public void SetRenderer(int index) { rendererIndex = index; version++; }
        public VolumeStack volumeStack { get; set; }
        public bool requiresVolumeFrameworkUpdate => true;
        public TemporalAAQuality taaQuality { get; set; }
        public Camera camera => GetComponent<Camera>();
        public void UpdateCameraStack() { cameraStack.RemoveAll(c => c == null); }
    }
    public enum TemporalAAQuality { VeryLow, Low, Medium, High, VeryHigh }

    public class UniversalAdditionalLightData : MonoBehaviour
    {
        public bool usePipelineSettings { get; set; } = true;
        public int additionalLightsShadowResolutionTier { get; set; } = 2;
        public uint renderingLayers { get; set; } = 1;
        public bool customShadowLayers { get; set; }
        public uint shadowRenderingLayers { get; set; } = 1;
        public LightLayerEnum lightLayerMask { get; set; } = LightLayerEnum.LightLayerDefault;
        public bool softShadowQualityOverride { get; set; }
    }
    [Flags] public enum LightLayerEnum { Nothing = 0, LightLayerDefault = 1, Everything = 255 }

    public static class CameraExtensions
    {
        public static UniversalAdditionalCameraData GetUniversalAdditionalCameraData(this Camera camera)
        {
            if (camera == null) return null;
            if (!camera.gameObject.TryGetComponent<UniversalAdditionalCameraData>(out var data))
                data = camera.gameObject.AddComponent<UniversalAdditionalCameraData>();
            return data;
        }
        public static VolumeFrameworkUpdateMode GetVolumeFrameworkUpdateMode(this Camera camera) => VolumeFrameworkUpdateMode.EveryFrame;
        public static void SetVolumeFrameworkUpdateMode(this Camera camera, VolumeFrameworkUpdateMode mode) { }
        public static void UpdateVolumeStack(this Camera camera) { }
    }
    public static class LightExtensions
    {
        public static UniversalAdditionalLightData GetUniversalAdditionalLightData(this Light light)
        {
            if (light == null) return null;
            if (!light.gameObject.TryGetComponent<UniversalAdditionalLightData>(out var data))
                data = light.gameObject.AddComponent<UniversalAdditionalLightData>();
            return data;
        }
    }
    public enum VolumeFrameworkUpdateMode { EveryFrame = 0, ViaScripting = 1, UsePipelineSettings = 2 }

    // ---- renderer features ----

    public struct CameraData
    {
        public Camera camera;
        public CameraType cameraType;
        public CameraRenderType renderType;
        public RenderTextureDescriptor cameraTargetDescriptor;
        public Rect pixelRect;
        public int pixelWidth, pixelHeight;
        public float aspectRatio;
        public float renderScale;
        public bool isSceneViewCamera, isPreviewCamera, isHdrEnabled, postProcessEnabled, requiresDepthTexture, requiresOpaqueTexture;
        public RenderTexture targetTexture;
        public AntialiasingMode antialiasing;
        public float maxShadowDistance;
        public Matrix4x4 GetViewMatrix(int viewIndex = 0) => camera != null ? camera.worldToCameraMatrix : Matrix4x4.identity;
        public Matrix4x4 GetProjectionMatrix(int viewIndex = 0) => camera != null ? camera.projectionMatrix : Matrix4x4.identity;
        public bool IsCameraProjectionMatrixFlipped() => false;
    }
    public struct LightData { public int mainLightIndex; public int additionalLightsCount; public bool shadeAdditionalLightsPerVertex; }
    public struct ShadowData { public bool supportsMainLightShadows; public int mainLightShadowmapWidth, mainLightShadowmapHeight, mainLightShadowCascadesCount; }
    public struct PostProcessingData { public ColorGradingMode gradingMode; public int lutSize; }

    /// <summary>Unity's RenderingData (compatibility mode). <see cref="cameraData"/> is a field so Bards can take it by ref.</summary>
    public struct RenderingData
    {
        public CameraData cameraData;
        public LightData lightData;
        public ShadowData shadowData;
        public PostProcessingData postProcessingData;
        public bool supportsDynamicBatching;
        public PerObjectData perObjectData;
        public bool postProcessingEnabled;

        /// <summary>Builds the data for one camera (the renderer calls this before AddRenderPasses).</summary>
        public static RenderingData For(Camera cam)
        {
            var d = new RenderingData();
            if (cam == null) return d;
            var urp = cam.GetComponent<UniversalAdditionalCameraData>();
            var size = cam.TargetSize;
            var asset = UniversalRenderPipeline.asset;
            d.cameraData = new CameraData
            {
                camera = cam,
                cameraType = cam.cameraType,
                renderType = urp != null ? urp.renderType : CameraRenderType.Base,
                cameraTargetDescriptor = new RenderTextureDescriptor(Math.Max(1, (int)cam.pixelRect.width), Math.Max(1, (int)cam.pixelRect.height),
                    cam.allowHDR ? GraphicsFormat.B10G11R11_UFloatPack32 : GraphicsFormat.R8G8B8A8_SRGB, 32) { msaaSamples = asset != null && cam.allowMSAA ? asset.msaaSampleCount : 1 },
                pixelRect = cam.pixelRect, pixelWidth = cam.pixelWidth, pixelHeight = cam.pixelHeight, aspectRatio = cam.aspect,
                renderScale = asset != null ? asset.renderScale : 1f, isHdrEnabled = cam.allowHDR,
                postProcessEnabled = urp == null || urp.renderPostProcessing, targetTexture = cam.targetTexture,
                antialiasing = urp != null ? urp.antialiasing : AntialiasingMode.None,
                maxShadowDistance = asset != null ? asset.shadowDistance : QualitySettings.shadowDistance,
            };
            d.postProcessingEnabled = d.cameraData.postProcessEnabled;
            return d;
        }
    }

    /// <summary>A renderer feature: Create once, AddRenderPasses per camera (the renderer calls <see cref="ScriptableRenderer.Main"/>'s
    /// SetupFeatures each camera and reads the enqueued passes). Pass execution itself is the renderer's own native code.</summary>
    public abstract class ScriptableRendererFeature : ScriptableObject, IDisposable
    {
        bool activeFlag = true, created;
        public bool isActive => activeFlag;
        public void SetActive(bool active) => activeFlag = active;
        public abstract void Create();
        public abstract void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData);
        public virtual void SetupRenderPasses(ScriptableRenderer renderer, in RenderingData renderingData) { }
        public virtual void OnCameraPreCull(ScriptableRenderer renderer, in CameraData cameraData) { }
        protected virtual void Dispose(bool disposing) { }
        public void Dispose() { Dispose(true); GC.SuppressFinalize(this); }
        internal void EnsureCreated() { if (created) return; created = true; try { Create(); } catch (Exception e) { Log.Exception(e, GetType().Name + ".Create"); } }
        public void Recreate() { created = false; EnsureCreated(); }
    }

    public abstract class ScriptableRenderPass
    {
        public RenderPassEvent renderPassEvent { get; set; } = RenderPassEvent.AfterRenderingOpaques;
        public ProfilingSampler profilingSampler { get; set; }
        public bool requiresIntermediateTexture { get; set; }
        public ScriptableRenderPassInput input { get; private set; }
        public Color clearColor { get; private set; }
        public ClearFlag clearFlag { get; private set; }
        public void ConfigureInput(ScriptableRenderPassInput passInput) => input = passInput;
        public void ConfigureClear(ClearFlag flag, Color color) { clearFlag = flag; clearColor = color; }
        public virtual void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData) => Log.NotYet(GetType().Name + ".RecordRenderGraph (base)");
        public virtual void OnCameraSetup(CommandBuffer cmd, ref RenderingData renderingData) { }
        public virtual void OnCameraCleanup(CommandBuffer cmd) { }
        public virtual void Configure(CommandBuffer cmd, RenderTextureDescriptor cameraTextureDescriptor) { }
        [Obsolete] public virtual void Execute(ScriptableRenderContext context, ref RenderingData renderingData) { }
        public static bool operator <(ScriptableRenderPass lhs, ScriptableRenderPass rhs) => lhs.renderPassEvent < rhs.renderPassEvent;
        public static bool operator >(ScriptableRenderPass lhs, ScriptableRenderPass rhs) => lhs.renderPassEvent > rhs.renderPassEvent;
    }
    [Flags] public enum ClearFlag { None = 0, Color = 1, Depth = 2, Stencil = 4, DepthStencil = 6, ColorStencil = 5, All = 7 }

    /// <summary>The URP renderer. One shared instance; it holds the features and collects the passes they enqueue for a camera.</summary>
    public class ScriptableRenderer : IDisposable
    {
        public static readonly ScriptableRenderer Main = new ScriptableRenderer();
        public readonly List<ScriptableRendererFeature> Features = new List<ScriptableRendererFeature>();
        /// <summary>The passes enqueued for the camera being set up (cleared by SetupFeatures).</summary>
        public readonly List<ScriptableRenderPass> ActivePasses = new List<ScriptableRenderPass>();
        public RTHandle cameraColorTargetHandle { get; set; }
        public RTHandle cameraDepthTargetHandle { get; set; }
        protected List<ScriptableRendererFeature> rendererFeatures => Features;
        public void EnqueuePass(ScriptableRenderPass pass) { if (pass != null) ActivePasses.Add(pass); }

        /// <summary>The renderer calls this per camera: creates features once, then lets each active one enqueue passes.</summary>
        public void SetupFeatures(Camera camera)
        {
            ActivePasses.Clear();
            var data = RenderingData.For(camera);
            for (int i = 0; i < Features.Count; i++)
            {
                var f = Features[i];
                if (f == null || !f.isActive) continue;
                f.EnsureCreated();
                try { f.AddRenderPasses(this, ref data); f.SetupRenderPasses(this, data); }
                catch (Exception e) { Log.Exception(e, f.GetType().Name + ".AddRenderPasses"); }
            }
        }
        /// <summary>Data from the last SetupFeatures (the camera the passes were enqueued for).</summary>
        public RenderingData LastRenderingData;

        /// <summary>Engine-side, per camera: SetupFeatures, sort the enqueued passes by event, fill the camera data in `frameData`.
        /// Then, at each point of the frame, call <see cref="RecordPasses"/> for the event range and execute graph.Passes.</summary>
        public void BeginCamera(Camera camera, ContextContainer frameData)
        {
            SetupFeatures(camera);
            LastRenderingData = RenderingData.For(camera);
            for (int i = 1; i < ActivePasses.Count; i++)
            {
                var x = ActivePasses[i]; int j = i - 1;
                while (j >= 0 && ActivePasses[j].renderPassEvent > x.renderPassEvent) { ActivePasses[j + 1] = ActivePasses[j]; j--; }
                ActivePasses[j + 1] = x;
            }
            frameData?.Get<UniversalCameraData>().From(LastRenderingData.cameraData);
        }

        /// <summary>Records every enqueued pass with from &lt;= renderPassEvent &lt; to into `graph` (BeginRecording first).
        /// Returns how many passes recorded. The caller fills UniversalResourceData (activeColorTexture etc., via
        /// graph.ImportExternal) beforehand, then runs each graph.Passes[i].Execute(cmd) and draws cmd.Commands.</summary>
        public int RecordPasses(RenderGraph graph, ContextContainer frameData, RenderPassEvent from, RenderPassEvent to)
        {
            int n = 0;
            for (int i = 0; i < ActivePasses.Count; i++)
            {
                var p = ActivePasses[i];
                if (p.renderPassEvent < from || p.renderPassEvent >= to) continue;
                try { p.RecordRenderGraph(graph, frameData); n++; }
                catch (Exception e) { Log.Exception(e, p.GetType().Name + ".RecordRenderGraph"); }
            }
            return n;
        }

        public void Dispose() { foreach (var f in Features) f?.Dispose(); }
        public static void SetCameraMatrices(CommandBuffer cmd, ref CameraData cameraData, bool setInverseMatrices) { }
    }

    public abstract class ScriptableRendererData : ScriptableObject
    {
        public List<ScriptableRendererFeature> rendererFeatures { get; } = new List<ScriptableRendererFeature>();
        public void SetDirty() { }
    }
    public class UniversalRendererData : ScriptableRendererData { }

    // ---- render-graph frame data (URP) ----

    public class UniversalResourceData : ContextItem
    {
        public bool isActiveTargetBackBuffer { get; set; }
        public TextureHandle activeColorTexture { get; set; }
        public TextureHandle activeDepthTexture { get; set; }
        public TextureHandle cameraColor { get; set; }
        public TextureHandle cameraDepth { get; set; }
        public TextureHandle cameraDepthTexture { get; set; }
        public TextureHandle cameraNormalsTexture { get; set; }
        public TextureHandle cameraOpaqueTexture { get; set; }
        public TextureHandle backBufferColor { get; set; }
        public TextureHandle backBufferDepth { get; set; }
        public TextureHandle mainShadowsTexture { get; set; }
        public override void Reset() { isActiveTargetBackBuffer = false; activeColorTexture = default; activeDepthTexture = default; }
    }
    public class UniversalCameraData : ContextItem
    {
        public Camera camera;
        public CameraType cameraType;
        public CameraRenderType renderType;
        public RenderTextureDescriptor cameraTargetDescriptor;
        public bool isSceneViewCamera, isPreviewCamera, isHdrEnabled, postProcessEnabled, requiresDepthTexture, requiresOpaqueTexture;
        public float renderScale = 1f;
        public Rect pixelRect;
        public int pixelWidth, pixelHeight;
        public AntialiasingMode antialiasing;
        public Matrix4x4 GetViewMatrix(int viewIndex = 0) => camera != null ? camera.worldToCameraMatrix : Matrix4x4.identity;
        public Matrix4x4 GetProjectionMatrix(int viewIndex = 0) => camera != null ? camera.projectionMatrix : Matrix4x4.identity;
        public override void Reset() { camera = null; }
        public void From(in CameraData d)
        {
            camera = d.camera; cameraType = d.cameraType; renderType = d.renderType; cameraTargetDescriptor = d.cameraTargetDescriptor;
            isHdrEnabled = d.isHdrEnabled; postProcessEnabled = d.postProcessEnabled; renderScale = d.renderScale; pixelRect = d.pixelRect;
            pixelWidth = d.pixelWidth; pixelHeight = d.pixelHeight; antialiasing = d.antialiasing;
        }
    }
    public class UniversalRenderingData : ContextItem { public override void Reset() { } }
    public class UniversalLightData : ContextItem { public int mainLightIndex = -1; public override void Reset() { mainLightIndex = -1; } }
    public class UniversalShadowData : ContextItem { public override void Reset() { } }
    public class UniversalPostProcessingData : ContextItem { public override void Reset() { } }

    // ---- post-processing volume components (data only; the renderer reads them via VolumeStack) ----

    public enum TonemappingMode { None = 0, Neutral = 1, ACES = 2 }
    public enum NeutralRangeReductionMode { Reinhard = 1, BT2390 = 2 }
    public enum HDRACESPreset { ACES1000Nits = 2, ACES2000Nits = 3, ACES4000Nits = 4 }
    public enum DepthOfFieldMode { Off = 0, Gaussian = 1, Bokeh = 2 }
    public enum BloomDownscaleMode { Half = 0, Quarter = 1 }
    public enum FilmGrainLookup { Thin1, Thin2, Medium1, Medium2, Medium3, Medium4, Medium5, Medium6, Large01, Large02, Custom }
    public enum MotionBlurMode { CameraOnly, CameraAndObjects }
    public enum MotionBlurQuality { Low, Medium, High }

    [Serializable] public sealed class TonemappingModeParameter : VolumeParameter<TonemappingMode> { public TonemappingModeParameter(TonemappingMode value, bool overrideState = false) : base(value, overrideState) { } }
    [Serializable] public sealed class NeutralRangeReductionModeParameter : VolumeParameter<NeutralRangeReductionMode> { public NeutralRangeReductionModeParameter(NeutralRangeReductionMode value, bool overrideState = false) : base(value, overrideState) { } }
    [Serializable] public sealed class HDRACESPresetParameter : VolumeParameter<HDRACESPreset> { public HDRACESPresetParameter(HDRACESPreset value, bool overrideState = false) : base(value, overrideState) { } }
    [Serializable] public sealed class DepthOfFieldModeParameter : VolumeParameter<DepthOfFieldMode> { public DepthOfFieldModeParameter(DepthOfFieldMode value, bool overrideState = false) : base(value, overrideState) { } }
    [Serializable] public sealed class DownscaleParameter : VolumeParameter<BloomDownscaleMode> { public DownscaleParameter(BloomDownscaleMode value, bool overrideState = false) : base(value, overrideState) { } }
    [Serializable] public sealed class FilmGrainLookupParameter : VolumeParameter<FilmGrainLookup> { public FilmGrainLookupParameter(FilmGrainLookup value, bool overrideState = false) : base(value, overrideState) { } }
    [Serializable] public sealed class MotionBlurModeParameter : VolumeParameter<MotionBlurMode> { public MotionBlurModeParameter(MotionBlurMode value, bool overrideState = false) : base(value, overrideState) { } }
    [Serializable] public sealed class MotionBlurQualityParameter : VolumeParameter<MotionBlurQuality> { public MotionBlurQualityParameter(MotionBlurQuality value, bool overrideState = false) : base(value, overrideState) { } }

    public interface IPostProcessComponent { bool IsActive(); bool IsTileCompatible(); }

    [Serializable] public sealed class Bloom : VolumeComponent, IPostProcessComponent
    {
        public MinFloatParameter threshold = new MinFloatParameter(0.9f, 0f);
        public MinFloatParameter intensity = new MinFloatParameter(0f, 0f);
        public ClampedFloatParameter scatter = new ClampedFloatParameter(0.7f, 0f, 1f);
        public MinFloatParameter clamp = new MinFloatParameter(65472f, 0f);
        public ColorParameter tint = new ColorParameter(Color.white, false, false, true);
        public BoolParameter highQualityFiltering = new BoolParameter(false);
        public DownscaleParameter downscale = new DownscaleParameter(BloomDownscaleMode.Half);
        public ClampedIntParameter maxIterations = new ClampedIntParameter(6, 2, 8);
        public TextureParameter dirtTexture = new TextureParameter(null);
        public MinFloatParameter dirtIntensity = new MinFloatParameter(0f, 0f);
        public bool IsActive() => intensity.value > 0f;
        public bool IsTileCompatible() => false;
    }
    [Serializable] public sealed class Tonemapping : VolumeComponent, IPostProcessComponent
    {
        public TonemappingModeParameter mode = new TonemappingModeParameter(TonemappingMode.None);
        public NeutralRangeReductionModeParameter neutralHDRRangeReductionMode = new NeutralRangeReductionModeParameter(NeutralRangeReductionMode.BT2390);
        public HDRACESPresetParameter acesPreset = new HDRACESPresetParameter(HDRACESPreset.ACES1000Nits);
        public ClampedFloatParameter hueShiftAmount = new ClampedFloatParameter(0f, 0f, 1f);
        public BoolParameter detectPaperWhite = new BoolParameter(false);
        public ClampedFloatParameter paperWhite = new ClampedFloatParameter(300f, 0f, 400f);
        public BoolParameter detectBrightnessLimits = new BoolParameter(true);
        public ClampedFloatParameter minNits = new ClampedFloatParameter(0.005f, 0f, 50f);
        public ClampedFloatParameter maxNits = new ClampedFloatParameter(1000f, 0f, 5000f);
        public bool IsActive() => mode.value != TonemappingMode.None;
        public bool IsTileCompatible() => true;
    }
    [Serializable] public sealed class ColorAdjustments : VolumeComponent, IPostProcessComponent
    {
        public FloatParameter postExposure = new FloatParameter(0f);
        public ClampedFloatParameter contrast = new ClampedFloatParameter(0f, -100f, 100f);
        public ColorParameter colorFilter = new ColorParameter(Color.white, true, false, true);
        public ClampedFloatParameter hueShift = new ClampedFloatParameter(0f, -180f, 180f);
        public ClampedFloatParameter saturation = new ClampedFloatParameter(0f, -100f, 100f);
        public bool IsActive() => postExposure.value != 0f || contrast.value != 0f || colorFilter.value != Color.white || hueShift.value != 0f || saturation.value != 0f;
        public bool IsTileCompatible() => true;
    }
    [Serializable] public sealed class WhiteBalance : VolumeComponent, IPostProcessComponent
    {
        public ClampedFloatParameter temperature = new ClampedFloatParameter(0f, -100f, 100f);
        public ClampedFloatParameter tint = new ClampedFloatParameter(0f, -100f, 100f);
        public bool IsActive() => temperature.value != 0f || tint.value != 0f;
        public bool IsTileCompatible() => true;
    }
    [Serializable] public sealed class SplitToning : VolumeComponent, IPostProcessComponent
    {
        public ColorParameter shadows = new ColorParameter(Color.grey, false, false, true);
        public ColorParameter highlights = new ColorParameter(Color.grey, false, false, true);
        public ClampedFloatParameter balance = new ClampedFloatParameter(0f, -100f, 100f);
        public bool IsActive() => shadows.value != Color.grey || highlights.value != Color.grey;
        public bool IsTileCompatible() => true;
    }
    [Serializable] public sealed class ColorCurves : VolumeComponent, IPostProcessComponent
    {
        public TextureCurveParameter master = new TextureCurveParameter(new TextureCurve(new[] { new Keyframe(0f, 0f, 1f, 1f), new Keyframe(1f, 1f, 1f, 1f) }, 0f, false, new Vector2(0f, 1f)));
        public TextureCurveParameter red = new TextureCurveParameter(new TextureCurve(new[] { new Keyframe(0f, 0f, 1f, 1f), new Keyframe(1f, 1f, 1f, 1f) }, 0f, false, new Vector2(0f, 1f)));
        public TextureCurveParameter green = new TextureCurveParameter(new TextureCurve(new[] { new Keyframe(0f, 0f, 1f, 1f), new Keyframe(1f, 1f, 1f, 1f) }, 0f, false, new Vector2(0f, 1f)));
        public TextureCurveParameter blue = new TextureCurveParameter(new TextureCurve(new[] { new Keyframe(0f, 0f, 1f, 1f), new Keyframe(1f, 1f, 1f, 1f) }, 0f, false, new Vector2(0f, 1f)));
        public TextureCurveParameter hueVsHue = new TextureCurveParameter(new TextureCurve(new Keyframe[0], 0.5f, true, new Vector2(0f, 1f)));
        public TextureCurveParameter hueVsSat = new TextureCurveParameter(new TextureCurve(new Keyframe[0], 0.5f, true, new Vector2(0f, 1f)));
        public TextureCurveParameter satVsSat = new TextureCurveParameter(new TextureCurve(new Keyframe[0], 0.5f, false, new Vector2(0f, 1f)));
        public TextureCurveParameter lumVsSat = new TextureCurveParameter(new TextureCurve(new Keyframe[0], 0.5f, false, new Vector2(0f, 1f)));
        public bool IsActive() => true;
        public bool IsTileCompatible() => true;
    }
    [Serializable] public sealed class DepthOfField : VolumeComponent, IPostProcessComponent
    {
        public DepthOfFieldModeParameter mode = new DepthOfFieldModeParameter(DepthOfFieldMode.Off);
        public MinFloatParameter gaussianStart = new MinFloatParameter(10f, 0f);
        public MinFloatParameter gaussianEnd = new MinFloatParameter(30f, 0f);
        public ClampedFloatParameter gaussianMaxRadius = new ClampedFloatParameter(1f, 0.5f, 1.5f);
        public BoolParameter highQualitySampling = new BoolParameter(false);
        public MinFloatParameter focusDistance = new MinFloatParameter(10f, 0.1f);
        public ClampedFloatParameter aperture = new ClampedFloatParameter(5.6f, 1f, 32f);
        public ClampedFloatParameter focalLength = new ClampedFloatParameter(50f, 1f, 300f);
        public ClampedIntParameter bladeCount = new ClampedIntParameter(5, 3, 9);
        public ClampedFloatParameter bladeCurvature = new ClampedFloatParameter(1f, 0f, 1f);
        public ClampedFloatParameter bladeRotation = new ClampedFloatParameter(0f, -180f, 180f);
        public bool IsActive() => mode.value != DepthOfFieldMode.Off;
        public bool IsTileCompatible() => false;
    }
    [Serializable] public sealed class Vignette : VolumeComponent, IPostProcessComponent
    {
        public ColorParameter color = new ColorParameter(Color.black, false, false, true);
        public Vector2Parameter center = new Vector2Parameter(new Vector2(0.5f, 0.5f));
        public ClampedFloatParameter intensity = new ClampedFloatParameter(0f, 0f, 1f);
        public ClampedFloatParameter smoothness = new ClampedFloatParameter(0.2f, 0.01f, 1f);
        public BoolParameter rounded = new BoolParameter(false);
        public bool IsActive() => intensity.value > 0f;
        public bool IsTileCompatible() => true;
    }
    [Serializable] public sealed class LiftGammaGain : VolumeComponent, IPostProcessComponent
    {
        public Vector4Parameter lift = new Vector4Parameter(new Vector4(1f, 1f, 1f, 0f));
        public Vector4Parameter gamma = new Vector4Parameter(new Vector4(1f, 1f, 1f, 0f));
        public Vector4Parameter gain = new Vector4Parameter(new Vector4(1f, 1f, 1f, 0f));
        public bool IsActive() => lift.value != new Vector4(1f, 1f, 1f, 0f) || gamma.value != new Vector4(1f, 1f, 1f, 0f) || gain.value != new Vector4(1f, 1f, 1f, 0f);
        public bool IsTileCompatible() => true;
    }
    [Serializable] public sealed class ShadowsMidtonesHighlights : VolumeComponent, IPostProcessComponent
    {
        public Vector4Parameter shadows = new Vector4Parameter(new Vector4(1f, 1f, 1f, 0f));
        public Vector4Parameter midtones = new Vector4Parameter(new Vector4(1f, 1f, 1f, 0f));
        public Vector4Parameter highlights = new Vector4Parameter(new Vector4(1f, 1f, 1f, 0f));
        public MinFloatParameter shadowsStart = new MinFloatParameter(0f, 0f);
        public MinFloatParameter shadowsEnd = new MinFloatParameter(0.3f, 0f);
        public MinFloatParameter highlightsStart = new MinFloatParameter(0.55f, 0f);
        public MinFloatParameter highlightsEnd = new MinFloatParameter(1f, 0f);
        public bool IsActive() => true;
        public bool IsTileCompatible() => true;
    }
    [Serializable] public sealed class ChannelMixer : VolumeComponent, IPostProcessComponent
    {
        public ClampedFloatParameter redOutRedIn = new ClampedFloatParameter(100f, -200f, 200f);
        public ClampedFloatParameter redOutGreenIn = new ClampedFloatParameter(0f, -200f, 200f);
        public ClampedFloatParameter redOutBlueIn = new ClampedFloatParameter(0f, -200f, 200f);
        public ClampedFloatParameter greenOutRedIn = new ClampedFloatParameter(0f, -200f, 200f);
        public ClampedFloatParameter greenOutGreenIn = new ClampedFloatParameter(100f, -200f, 200f);
        public ClampedFloatParameter greenOutBlueIn = new ClampedFloatParameter(0f, -200f, 200f);
        public ClampedFloatParameter blueOutRedIn = new ClampedFloatParameter(0f, -200f, 200f);
        public ClampedFloatParameter blueOutGreenIn = new ClampedFloatParameter(0f, -200f, 200f);
        public ClampedFloatParameter blueOutBlueIn = new ClampedFloatParameter(100f, -200f, 200f);
        public bool IsActive() => true;
        public bool IsTileCompatible() => true;
    }
    [Serializable] public sealed class ChromaticAberration : VolumeComponent, IPostProcessComponent
    {
        public ClampedFloatParameter intensity = new ClampedFloatParameter(0f, 0f, 1f);
        public bool IsActive() => intensity.value > 0f;
        public bool IsTileCompatible() => false;
    }
    [Serializable] public sealed class FilmGrain : VolumeComponent, IPostProcessComponent
    {
        public FilmGrainLookupParameter type = new FilmGrainLookupParameter(FilmGrainLookup.Thin1);
        public ClampedFloatParameter intensity = new ClampedFloatParameter(0f, 0f, 1f);
        public ClampedFloatParameter response = new ClampedFloatParameter(0.8f, 0f, 1f);
        public TextureParameter texture = new TextureParameter(null);
        public bool IsActive() => intensity.value > 0f;
        public bool IsTileCompatible() => true;
    }
    [Serializable] public sealed class LensDistortion : VolumeComponent, IPostProcessComponent
    {
        public ClampedFloatParameter intensity = new ClampedFloatParameter(0f, -1f, 1f);
        public ClampedFloatParameter xMultiplier = new ClampedFloatParameter(1f, 0f, 1f);
        public ClampedFloatParameter yMultiplier = new ClampedFloatParameter(1f, 0f, 1f);
        public Vector2Parameter center = new Vector2Parameter(new Vector2(0.5f, 0.5f));
        public ClampedFloatParameter scale = new ClampedFloatParameter(1f, 0.01f, 5f);
        public bool IsActive() => intensity.value != 0f;
        public bool IsTileCompatible() => false;
    }
    [Serializable] public sealed class MotionBlur : VolumeComponent, IPostProcessComponent
    {
        public MotionBlurModeParameter mode = new MotionBlurModeParameter(MotionBlurMode.CameraOnly);
        public MotionBlurQualityParameter quality = new MotionBlurQualityParameter(MotionBlurQuality.Low);
        public ClampedFloatParameter intensity = new ClampedFloatParameter(0f, 0f, 1f);
        public ClampedFloatParameter clamp = new ClampedFloatParameter(0.05f, 0f, 0.2f);
        public bool IsActive() => intensity.value > 0f;
        public bool IsTileCompatible() => false;
    }
    [Serializable] public sealed class PaniniProjection : VolumeComponent, IPostProcessComponent
    {
        public ClampedFloatParameter distance = new ClampedFloatParameter(0f, 0f, 1f);
        public ClampedFloatParameter cropToFit = new ClampedFloatParameter(1f, 0f, 1f);
        public bool IsActive() => distance.value > 0f;
        public bool IsTileCompatible() => false;
    }
}
