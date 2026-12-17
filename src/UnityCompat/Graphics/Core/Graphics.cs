using UnityEngine;
using System;
using System.Collections.Generic;
using Kettle;
using Kettle.Compat;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace UnityEngine
{
    public struct RenderParams
    {
        public RenderParams(Material mat)
        {
            layer = 0; renderingLayerMask = 1; rendererPriority = 0; worldBounds = default; camera = null;
            motionVectorMode = MotionVectorGenerationMode.Camera; reflectionProbeUsage = ReflectionProbeUsage.Off;
            material = mat; matProps = null; shadowCastingMode = ShadowCastingMode.Off; receiveShadows = false;
            lightProbeUsage = LightProbeUsage.Off; overrideSceneCullingMask = false; sceneCullingMask = 0; instanceID = 0;
        }
        public int layer { get; set; }
        public uint renderingLayerMask { get; set; }
        public int rendererPriority { get; set; }
        public Bounds worldBounds { get; set; }
        public Camera camera { get; set; }
        public MotionVectorGenerationMode motionVectorMode { get; set; }
        public ReflectionProbeUsage reflectionProbeUsage { get; set; }
        public Material material { get; set; }
        public MaterialPropertyBlock matProps { get; set; }
        public ShadowCastingMode shadowCastingMode { get; set; }
        public bool receiveShadows { get; set; }
        public LightProbeUsage lightProbeUsage { get; set; }
        public bool overrideSceneCullingMask { get; set; }
        public ulong sceneCullingMask { get; set; }
        public int instanceID { get; set; }
    }

    public struct RenderTargetSetup
    {
        public RenderBuffer[] color;
        public RenderBuffer depth;
    }

    /// <summary>Immediate drawing. Draws go to <see cref="RenderWorld.Draws"/> for the renderer (this frame only);
    /// Blit / CopyTexture are queued in <see cref="RenderWorld.Commands"/> and executed in order by the renderer.</summary>
    public static class Graphics
    {
        public static RenderBuffer activeColorBuffer => default;
        public static RenderBuffer activeDepthBuffer => default;
        public static GraphicsTier activeTier { get; set; } = GraphicsTier.Tier3;
        public static ColorGamut activeColorGamut => ColorGamut.sRGB;
        public static bool preserveFramebufferAlpha => false;
        public static OpenGLESVersion minOpenGLESVersion => OpenGLESVersion.None;

        // ---- RenderMesh* ----
        public static void RenderMesh(in RenderParams rparams, Mesh mesh, int submeshIndex, Matrix4x4 objectToWorld, Matrix4x4? prevObjectToWorld = null)
        {
            Span<Matrix4x4> one = stackalloc Matrix4x4[1];
            one[0] = objectToWorld;
            RenderWorld.Submit(rparams, mesh, submeshIndex, one);
        }
        public static void RenderMeshInstanced(in RenderParams rparams, Mesh mesh, int submeshIndex, Matrix4x4[] instanceData, int instanceCount = -1, int startInstance = 0)
        {
            if (instanceData == null) return;
            int n = instanceCount < 0 ? instanceData.Length - startInstance : Math.Min(instanceCount, instanceData.Length - startInstance);
            if (n <= 0) return;
            RenderWorld.Submit(rparams, mesh, submeshIndex, new ReadOnlySpan<Matrix4x4>(instanceData, startInstance, n));
        }
        public static void RenderMeshInstanced(in RenderParams rparams, Mesh mesh, int submeshIndex, List<Matrix4x4> instanceData, int instanceCount = -1, int startInstance = 0)
        {
            if (instanceData == null) return;
            var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(instanceData);
            int n = instanceCount < 0 ? span.Length - startInstance : Math.Min(instanceCount, span.Length - startInstance);
            if (n <= 0) return;
            RenderWorld.Submit(rparams, mesh, submeshIndex, span.Slice(startInstance, n));
        }
        public static void RenderMeshInstanced<T>(in RenderParams rparams, Mesh mesh, int submeshIndex, T[] instanceData, int instanceCount = -1, int startInstance = 0) where T : unmanaged
        {
            if (instanceData is Matrix4x4[] m) { RenderMeshInstanced(rparams, mesh, submeshIndex, m, instanceCount, startInstance); return; }
            Log.NotYet("Graphics.RenderMeshInstanced<" + typeof(T).Name + ">");
        }
        public static void RenderMeshInstanced<T>(in RenderParams rparams, Mesh mesh, int submeshIndex, List<T> instanceData, int instanceCount = -1, int startInstance = 0) where T : unmanaged
        {
            if (instanceData is List<Matrix4x4> m) { RenderMeshInstanced(rparams, mesh, submeshIndex, m, instanceCount, startInstance); return; }
            Log.NotYet("Graphics.RenderMeshInstanced<" + typeof(T).Name + ">");
        }
        public static void RenderMeshIndirect(in RenderParams rparams, Mesh mesh, GraphicsBuffer commandBuffer, int commandCount = 1, int startCommand = 0) => Log.NotYet("Graphics.RenderMeshIndirect");
        public static void RenderPrimitives(in RenderParams rparams, MeshTopology topology, int vertexCount, int instanceCount = 1) => Log.NotYet("Graphics.RenderPrimitives");

        // ---- legacy DrawMesh* ----
        public static void DrawMesh(Mesh mesh, Vector3 position, Quaternion rotation, Material material, int layer)
            => DrawMesh(mesh, Matrix4x4.TRS(position, rotation, Vector3.one), material, layer, null, 0, null, true, true);
        public static void DrawMesh(Mesh mesh, Vector3 position, Quaternion rotation, Material material, int layer, Camera camera, int submeshIndex = 0, MaterialPropertyBlock properties = null, bool castShadows = true, bool receiveShadows = true, bool useLightProbes = true)
            => DrawMesh(mesh, Matrix4x4.TRS(position, rotation, Vector3.one), material, layer, camera, submeshIndex, properties, castShadows, receiveShadows);
        public static void DrawMesh(Mesh mesh, Matrix4x4 matrix, Material material, int layer)
            => DrawMesh(mesh, matrix, material, layer, null, 0, null, true, true);
        public static void DrawMesh(Mesh mesh, Matrix4x4 matrix, Material material, int layer, Camera camera, int submeshIndex = 0, MaterialPropertyBlock properties = null, bool castShadows = true, bool receiveShadows = true, bool useLightProbes = true)
            => RenderWorld.Submit(mesh, submeshIndex, material, matrix, layer, camera, properties, castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off, receiveShadows);
        public static void DrawMesh(Mesh mesh, Matrix4x4 matrix, Material material, int layer, Camera camera, int submeshIndex, MaterialPropertyBlock properties, ShadowCastingMode castShadows, bool receiveShadows = true, Transform probeAnchor = null, bool useLightProbes = true)
            => RenderWorld.Submit(mesh, submeshIndex, material, matrix, layer, camera, properties, castShadows, receiveShadows);
        public static void DrawMeshInstanced(Mesh mesh, int submeshIndex, Material material, Matrix4x4[] matrices, int count = -1, MaterialPropertyBlock properties = null, ShadowCastingMode castShadows = ShadowCastingMode.On, bool receiveShadows = true, int layer = 0, Camera camera = null)
        {
            var rp = new RenderParams(material) { matProps = properties, shadowCastingMode = castShadows, receiveShadows = receiveShadows, layer = layer, camera = camera };
            RenderMeshInstanced(rp, mesh, submeshIndex, matrices, count);
        }
        public static void DrawMeshInstanced(Mesh mesh, int submeshIndex, Material material, List<Matrix4x4> matrices, MaterialPropertyBlock properties = null, ShadowCastingMode castShadows = ShadowCastingMode.On, bool receiveShadows = true, int layer = 0, Camera camera = null)
        {
            var rp = new RenderParams(material) { matProps = properties, shadowCastingMode = castShadows, receiveShadows = receiveShadows, layer = layer, camera = camera };
            RenderMeshInstanced(rp, mesh, submeshIndex, matrices);
        }
        public static void DrawMeshNow(Mesh mesh, Vector3 position, Quaternion rotation) => Log.NotYet("Graphics.DrawMeshNow");
        public static void DrawMeshNow(Mesh mesh, Matrix4x4 matrix) => Log.NotYet("Graphics.DrawMeshNow");
        public static void DrawMeshNow(Mesh mesh, Matrix4x4 matrix, int materialIndex) => Log.NotYet("Graphics.DrawMeshNow");
        public static void DrawProcedural(Material material, Bounds bounds, MeshTopology topology, int vertexCount, int instanceCount = 1, Camera camera = null, MaterialPropertyBlock properties = null, ShadowCastingMode castShadows = ShadowCastingMode.On, bool receiveShadows = true, int layer = 0) => Log.NotYet("Graphics.DrawProcedural");
        public static void DrawTexture(Rect screenRect, Texture texture) => Log.NotYet("Graphics.DrawTexture");
        public static void DrawTexture(Rect screenRect, Texture texture, Material mat) => Log.NotYet("Graphics.DrawTexture");

        // ---- blits & copies (queued) ----
        public static void Blit(Texture source, RenderTexture dest) => Enqueue(source, dest, null, -1, Vector2.one, Vector2.zero);
        public static void Blit(Texture source, RenderTexture dest, Vector2 scale, Vector2 offset) => Enqueue(source, dest, null, -1, scale, offset);
        public static void Blit(Texture source, RenderTexture dest, Material mat) => Enqueue(source, dest, mat, -1, Vector2.one, Vector2.zero);
        public static void Blit(Texture source, RenderTexture dest, Material mat, int pass) => Enqueue(source, dest, mat, pass, Vector2.one, Vector2.zero);
        public static void Blit(Texture source, Material mat) => Enqueue(source, RenderTexture.active, mat, -1, Vector2.one, Vector2.zero);
        public static void Blit(Texture source, Material mat, int pass) => Enqueue(source, RenderTexture.active, mat, pass, Vector2.one, Vector2.zero);
        static void Enqueue(Texture src, RenderTexture dst, Material mat, int pass, Vector2 scale, Vector2 offset)
        {
            // Unity snapshots the material's values at the moment of the blit: copy them into a pooled block.
            MaterialPropertyBlock snap = null;
            if (mat != null)
            {
                snap = SnapshotPool.Take();
                snap.Sheet.CopyFrom(mat.Sheet);
            }
            RenderWorld.Commands.Add(new GpuCommand
            {
                Type = GpuCommand.Kind.Blit, Source = src, Destination = dst, Material = mat, Pass = pass, Scale = scale, Offset = offset, Properties = snap,
            });
        }
        public static void CopyTexture(Texture src, Texture dst)
        {
            if (src is Texture2D s2 && dst is Texture2D d2 && s2.width == d2.width && s2.height == d2.height)
            {
                if (s2.Pixels32 != null && d2.Pixels32 != null) Array.Copy(s2.Pixels32, d2.Pixels32, s2.Pixels32.Length);
                else d2.SetPixels(s2.GetPixels());
                d2.Apply(false);
                return;
            }
            RenderWorld.Commands.Add(new GpuCommand { Type = GpuCommand.Kind.CopyTexture, Source = src, Destination = dst as RenderTexture });
        }
        public static void CopyTexture(Texture src, int srcElement, Texture dst, int dstElement) => CopyTexture(src, dst);
        public static void CopyTexture(Texture src, int srcElement, int srcMip, Texture dst, int dstElement, int dstMip) => CopyTexture(src, dst);
        public static void ConvertTexture(Texture src, Texture dst) => CopyTexture(src, dst);
        public static void SetRenderTarget(RenderTexture rt) => RenderTexture.active = rt;
        public static void SetRenderTarget(RenderTexture rt, int mipLevel) => RenderTexture.active = rt;
        public static void SetRenderTarget(RenderBuffer colorBuffer, RenderBuffer depthBuffer) => Log.NotYet("Graphics.SetRenderTarget(RenderBuffer)");
        public static void ClearRandomWriteTargets() { }
        public static void ExecuteCommandBuffer(CommandBuffer buffer) => Log.NotYet("Graphics.ExecuteCommandBuffer");
        public static void WaitOnAsyncGraphicsFence(GraphicsFence fence) { }

        /// <summary>Reuses the blit snapshot blocks each frame (GraphicsSystems recycles it at end of frame).</summary>
        internal static class SnapshotPool
        {
            static readonly List<MaterialPropertyBlock> pool = new List<MaterialPropertyBlock>();
            static int used;
            public static MaterialPropertyBlock Take()
            {
                if (used == pool.Count) pool.Add(new MaterialPropertyBlock());
                return pool[used++];
            }
            public static void Recycle() => used = 0;
        }
    }

    public struct GraphicsFence { public bool passed => true; }
    public enum OpenGLESVersion { None, OpenGLES20, OpenGLES30, OpenGLES31, OpenGLES31AEP, OpenGLES32 }

    // ---- lights ----

    public sealed class Light : Behaviour
    {
        LightType typeValue = LightType.Point;
        public object RendererData;
        public int version;
        internal override void OnEngineEnable() { if (!RenderWorld.Lights.Contains(this)) RenderWorld.Lights.Add(this); }
        internal override void OnEngineDisable() => RenderWorld.Lights.Remove(this);
        internal override void CopyTo(Component t, Cloner.Map map) { base.CopyTo(t, map); ((Light)t).RendererData = null; }

        public LightType type { get => typeValue; set { typeValue = value; version++; } }
        public Color color { get; set; } = Color.white;
        public float intensity { get; set; } = 1f;
        public float range { get; set; } = 10f;
        public float spotAngle { get; set; } = 30f;
        public float innerSpotAngle { get; set; } = 21.8f;
        public LightShape shape { get; set; }
        public LightShadows shadows { get; set; } = LightShadows.None;
        public float shadowStrength { get; set; } = 1f;
        public float shadowBias { get; set; } = 0.05f;
        public float shadowNormalBias { get; set; } = 0.4f;
        public float shadowNearPlane { get; set; } = 0.2f;
        public LightShadowResolution shadowResolution { get; set; } = LightShadowResolution.FromQualitySettings;
        public int shadowCustomResolution { get; set; } = -1;
        public bool useShadowMatrixOverride { get; set; }
        public Matrix4x4 shadowMatrixOverride { get; set; } = Matrix4x4.identity;
        public float[] layerShadowCullDistances { get; set; }
        public int cullingMask { get; set; } = -1;
        public int renderingLayerMask { get; set; } = 1;
        public LightShadowCasterMode lightShadowCasterMode { get; set; }
        public float bounceIntensity { get; set; } = 1f;
        public bool useColorTemperature { get; set; }
        public float colorTemperature { get; set; } = 6570f;
        public bool useBoundingSphereOverride { get; set; }
        public Vector4 boundingSphereOverride { get; set; }
        public bool useViewFrustumForShadowCasterCull { get; set; } = true;
        public LightRenderMode renderMode { get; set; }
        public LightmapBakeType lightmapBakeType { get; set; } = LightmapBakeType.Realtime;
        public Texture cookie { get; set; }
        public float cookieSize { get; set; } = 10f;
        public Flare flare { get; set; }
        public Vector2 areaSize { get; set; } = Vector2.one;
        public float dilatedRange => range;
        public bool isBaked => false;
        public LightBakingOutput bakingOutput { get; set; }
        public static Light[] GetLights(LightType type, int layer)
        {
            var l = new List<Light>();
            foreach (var x in RenderWorld.Lights) if (x.type == type && (x.cullingMask & (1 << layer)) != 0) l.Add(x);
            return l.ToArray();
        }
        public void Reset() { }
        public void SetLightDirty() => version++;
    }
    public enum LightShape { Cone = 0, Pyramid = 1, Box = 2 }
    public struct LightBakingOutput { public int probeOcclusionLightIndex; public int occlusionMaskChannel; public bool isBaked; }
    public sealed class Flare : Object { }

    // ---- settings ----

    /// <summary>Scene render settings (fog, ambient, sun). The renderer reads them; <see cref="version"/> bumps on change.</summary>
    public sealed class RenderSettings : Object
    {
        public static int version;
        static bool fogOn;
        static FogMode fogModeValue = FogMode.ExponentialSquared;
        static Color fogColorValue = new Color(0.5f, 0.5f, 0.5f, 1f);
        static float fogDensityValue = 0.01f, fogStart = 0f, fogEnd = 300f;
        static Color ambientSky = new Color(0.212f, 0.227f, 0.259f), ambientEquator = new Color(0.114f, 0.125f, 0.133f), ambientGround = new Color(0.047f, 0.043f, 0.035f);
        static float ambientIntensityValue = 1f;
        static AmbientMode ambientModeValue = AmbientMode.Skybox;
        static Material skyboxValue;
        static Light sunValue;

        public static bool fog { get => fogOn; set { fogOn = value; version++; } }
        public static FogMode fogMode { get => fogModeValue; set { fogModeValue = value; version++; } }
        public static Color fogColor { get => fogColorValue; set { fogColorValue = value; version++; } }
        public static float fogDensity { get => fogDensityValue; set { fogDensityValue = value; version++; } }
        public static float fogStartDistance { get => fogStart; set { fogStart = value; version++; } }
        public static float fogEndDistance { get => fogEnd; set { fogEnd = value; version++; } }
        public static AmbientMode ambientMode { get => ambientModeValue; set { ambientModeValue = value; version++; } }
        public static Color ambientSkyColor { get => ambientSky; set { ambientSky = value; version++; } }
        public static Color ambientEquatorColor { get => ambientEquator; set { ambientEquator = value; version++; } }
        public static Color ambientGroundColor { get => ambientGround; set { ambientGround = value; version++; } }
        public static Color ambientLight { get => ambientSky; set { ambientSky = value; version++; } }
        public static float ambientIntensity { get => ambientIntensityValue; set { ambientIntensityValue = value; version++; } }
        public static SphericalHarmonicsL2 ambientProbe { get; set; }
        public static Material skybox { get => skyboxValue; set { skyboxValue = value; version++; } }
        public static Light sun { get => sunValue; set { sunValue = value; version++; } }
        public static Color subtractiveShadowColor { get; set; } = new Color(0.42f, 0.478f, 0.627f);
        public static float reflectionIntensity { get; set; } = 1f;
        public static int reflectionBounces { get; set; } = 1;
        public static DefaultReflectionMode defaultReflectionMode { get; set; }
        public static int defaultReflectionResolution { get; set; } = 128;
        public static Texture customReflectionTexture { get; set; }
        public static Cubemap customReflection { get; set; }
        public static float haloStrength { get; set; } = 0.5f;
        public static float flareStrength { get; set; } = 1f;
        public static float flareFadeSpeed { get; set; } = 3f;
    }

    public struct SphericalHarmonicsL2
    {
        float[] c;
        public float this[int rgb, int coefficient]
        {
            get => c == null ? 0f : c[rgb * 9 + coefficient];
            set { c ??= new float[27]; c[rgb * 9 + coefficient] = value; }
        }
        public void Clear() { if (c != null) Array.Clear(c, 0, c.Length); }
        public void AddAmbientLight(Color color) { this[0, 0] += color.r; this[1, 0] += color.g; this[2, 0] += color.b; }
        public void AddDirectionalLight(Vector3 direction, Color color, float intensity) { }
    }

    public static class QualitySettings
    {
        static int level = 0;
        public static string[] names { get; set; } = { "PC" };
        public static int GetQualityLevel() => level;
        public static void SetQualityLevel(int index) => SetQualityLevel(index, true);
        public static void SetQualityLevel(int index, bool applyExpensiveChanges) { level = Mathf.Clamp(index, 0, Math.Max(0, names.Length - 1)); activeQualityLevelChanged?.Invoke(level, level); }
        public static event Action<int, int> activeQualityLevelChanged;
        public static int count => names.Length;
        public static RenderPipelineAsset renderPipeline { get; set; }
        public static RenderPipelineAsset GetRenderPipelineAssetAt(int index) => renderPipeline;
        public static int vSyncCount { get; set; } = 1;
        public static int antiAliasing { get; set; }
        public static ShadowQuality shadows { get; set; } = ShadowQuality.All;
        public static ShadowResolution shadowResolution { get; set; } = ShadowResolution.VeryHigh;
        public static ShadowProjection shadowProjection { get; set; } = ShadowProjection.StableFit;
        public static float shadowDistance { get; set; } = 90f;
        public static int shadowCascades { get; set; } = 4;
        public static float shadowCascade2Split { get; set; } = 1f / 3f;
        public static Vector3 shadowCascade4Split { get; set; } = new Vector3(0.067f, 0.2f, 0.467f);
        public static float shadowNearPlaneOffset { get; set; } = 3f;
        public static ShadowmaskMode shadowmaskMode { get; set; }
        public static float lodBias { get; set; } = 2f;
        public static int maximumLODLevel { get; set; }
        public static int pixelLightCount { get; set; } = 4;
        public static AnisotropicFiltering anisotropicFiltering { get; set; } = AnisotropicFiltering.Enable;
        public static int globalTextureMipmapLimit { get; set; }
        public static int masterTextureLimit { get; set; }
        public static bool softParticles { get; set; }
        public static bool softVegetation { get; set; } = true;
        public static bool realtimeReflectionProbes { get; set; }
        public static bool billboardsFaceCameraPosition { get; set; } = true;
        public static SkinWeights skinWeights { get; set; } = SkinWeights.FourBones;
        public static int maxQueuedFrames { get; set; } = 2;
        public static int asyncUploadTimeSlice { get; set; } = 2;
        public static int asyncUploadBufferSize { get; set; } = 16;
        public static bool streamingMipmapsActive { get; set; }
        public static ColorSpace activeColorSpace => ColorSpace.Linear;
        public static ColorSpace desiredColorSpace => ColorSpace.Linear;
        public static void IncreaseLevel(bool applyExpensiveChanges = false) => SetQualityLevel(level + 1, applyExpensiveChanges);
        public static void DecreaseLevel(bool applyExpensiveChanges = false) => SetQualityLevel(level - 1, applyExpensiveChanges);
    }

    public struct RefreshRate : IEquatable<RefreshRate>, IComparable<RefreshRate>
    {
        public uint numerator, denominator;
        public double value => denominator == 0 ? 0 : (double)numerator / denominator;
        public bool Equals(RefreshRate o) => value == o.value;
        public int CompareTo(RefreshRate o) => value.CompareTo(o.value);
        public override string ToString() => value.ToString("0.##");
    }

    public struct Resolution
    {
        public int width { get; set; }
        public int height { get; set; }
        public RefreshRate refreshRateRatio { get; set; }
        [Obsolete] public int refreshRate { get => (int)Math.Round(refreshRateRatio.value); set => refreshRateRatio = new RefreshRate { numerator = (uint)value, denominator = 1 }; }
        public override string ToString() => $"{width} x {height} @ {refreshRateRatio}Hz";
    }

    public struct DisplayInfo
    {
        public int width, height;
        public RefreshRate refreshRate;
        public RectInt workArea;
        public string name;
    }

    /// <summary>Screen state through <see cref="ScreenState"/> (the host sets it each frame).</summary>
    public static class Screen
    {
        public static int width => ScreenState.Width;
        public static int height => ScreenState.Height;
        public static float dpi => ScreenState.Dpi;
        public static bool fullScreen
        {
            get => ScreenState.FullScreen;
            set
            {
                if (ScreenState.FullScreen == value) return;
                ScreenState.FullScreen = value;
                ScreenState.FullScreenMode = value ? FullScreenMode.FullScreenWindow : FullScreenMode.Windowed;
                ScreenState.ResolutionRequested?.Invoke(ScreenState.Width, ScreenState.Height, ScreenState.FullScreenMode);
            }
        }
        public static FullScreenMode fullScreenMode
        {
            get => ScreenState.FullScreenMode;
            set
            {
                ScreenState.FullScreenMode = value;
                ScreenState.FullScreen = value != FullScreenMode.Windowed;
                ScreenState.ResolutionRequested?.Invoke(ScreenState.Width, ScreenState.Height, value);
            }
        }
        public static Resolution currentResolution => new Resolution
        {
            width = ScreenState.DisplayWidth, height = ScreenState.DisplayHeight,
            refreshRateRatio = new RefreshRate { numerator = (uint)ScreenState.RefreshRateNumerator, denominator = (uint)Math.Max(1, ScreenState.RefreshRateDenominator) },
        };
        public static Resolution[] resolutions => (Resolution[])ScreenState.Resolutions.Clone();
        public static Rect safeArea => ScreenState.SafeArea;
        public static Rect[] cutouts => Array.Empty<Rect>();
        public static ScreenOrientation orientation { get; set; } = ScreenOrientation.LandscapeLeft;
        public static int sleepTimeout { get; set; }
        public static float brightness { get; set; } = 1f;
        public static bool autorotateToPortrait { get; set; }
        public static bool autorotateToLandscapeLeft { get; set; } = true;
        public static bool autorotateToLandscapeRight { get; set; } = true;
        public static bool autorotateToPortraitUpsideDown { get; set; }
        public static DisplayInfo mainWindowDisplayInfo => new DisplayInfo { width = ScreenState.DisplayWidth, height = ScreenState.DisplayHeight, name = "Display" };
        public static Vector2Int mainWindowPosition => Vector2Int.zero;
        public static void GetDisplayLayout(List<DisplayInfo> displayLayout) { displayLayout.Clear(); displayLayout.Add(mainWindowDisplayInfo); }
        public static void SetResolution(int width, int height, bool fullscreen) => SetResolution(width, height, fullscreen ? FullScreenMode.FullScreenWindow : FullScreenMode.Windowed);
        public static void SetResolution(int width, int height, FullScreenMode mode)
        {
            ScreenState.FullScreenMode = mode;
            ScreenState.FullScreen = mode != FullScreenMode.Windowed;
            if (ScreenState.ResolutionRequested != null) ScreenState.ResolutionRequested(width, height, mode);
            else { ScreenState.Width = width; ScreenState.Height = height; }
        }
        public static void SetResolution(int width, int height, FullScreenMode mode, RefreshRate refreshRate) => SetResolution(width, height, mode);
        public static void SetResolution(int width, int height, FullScreenMode mode, int preferredRefreshRate) => SetResolution(width, height, mode);
    }

    public static class SystemInfo
    {
        public const string unsupportedIdentifier = "n/a";
        public static string graphicsDeviceName { get; set; } = "Kettle (SDL3 GPU)";
        public static string graphicsDeviceVendor { get; set; } = "Kettle";
        public static string graphicsDeviceVersion { get; set; } = "SDL3 GPU";
        public static GraphicsDeviceType graphicsDeviceType { get; set; } = GraphicsDeviceType.Direct3D12;
        public static int graphicsMemorySize { get; set; } = 4096;
        public static int graphicsShaderLevel => 50;
        public static bool graphicsMultiThreaded => false;
        public static bool graphicsUVStartsAtTop => graphicsDeviceType != GraphicsDeviceType.OpenGLCore && graphicsDeviceType != GraphicsDeviceType.OpenGLES3;
        public static bool usesReversedZBuffer => true;
        public static int maxTextureSize => 16384;
        public static int maxRenderTextureSize => 16384;
        public static int supportedRenderTargetCount => 8;
        public static bool supportsInstancing => true;
        public static bool supportsComputeShaders => false;
        public static bool supportsShadows => true;
        public static bool supportsMotionVectors => true;
        public static bool supports3DTextures => true;
        public static bool supports2DArrayTextures => true;
        public static bool supportsAsyncGPUReadback => false;
        public static int supportsMultisampledTextures => 1;
        public static bool supportsMultisampleAutoResolve => true;
        public static NPOTSupport npotSupport => NPOTSupport.Full;
        public static int processorCount => Environment.ProcessorCount;
        public static string processorType => Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "CPU";
        public static int processorFrequency => 0;
        public static int systemMemorySize => (int)(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024));
        public static string operatingSystem => Environment.OSVersion.ToString();
        public static OperatingSystemFamily operatingSystemFamily => OperatingSystem.IsWindows() ? OperatingSystemFamily.Windows : OperatingSystem.IsMacOS() ? OperatingSystemFamily.MacOSX : OperatingSystem.IsLinux() ? OperatingSystemFamily.Linux : OperatingSystemFamily.Other;
        public static string deviceName => Environment.MachineName;
        public static string deviceModel => "PC";
        public static string deviceUniqueIdentifier => Environment.MachineName;
        public static DeviceType deviceType => DeviceType.Desktop;
        public static bool SupportsRenderTextureFormat(RenderTextureFormat format) => format != RenderTextureFormat.BGRA10101010_XR && format != RenderTextureFormat.BGR101010_XR;
        public static bool SupportsTextureFormat(TextureFormat format) => true;
        public static bool SupportsBlendingOnRenderTextureFormat(RenderTextureFormat format) => true;
        public static bool IsFormatSupported(GraphicsFormat format, FormatUsage usage) => true;
        public static bool IsFormatSupported(GraphicsFormat format, GraphicsFormatUsage usage) => true;
        public static GraphicsFormat GetGraphicsFormat(DefaultFormat format) => format switch
        {
            DefaultFormat.HDR => GraphicsFormat.B10G11R11_UFloatPack32,
            DefaultFormat.DepthStencil => GraphicsFormat.D24_UNorm_S8_UInt,
            DefaultFormat.Shadow => GraphicsFormat.D32_SFloat,
            _ => GraphicsFormat.R8G8B8A8_SRGB,
        };
        public static GraphicsFormat GetCompatibleFormat(GraphicsFormat format, FormatUsage usage) => format;
        public static GraphicsFormat GetCompatibleFormat(GraphicsFormat format, GraphicsFormatUsage usage) => format;
        public static int GetRenderTextureSupportedMSAASampleCount(RenderTextureDescriptor desc) => Math.Min(8, Math.Max(1, desc.msaaSamples));
    }
    public enum OperatingSystemFamily { Other, MacOSX, Windows, Linux }
    public enum DeviceType { Unknown, Handheld, Console, Desktop }

    public static class GeometryUtility
    {
        public static Plane[] CalculateFrustumPlanes(Camera camera) { var p = new Plane[6]; CalculateFrustumPlanes(camera, p); return p; }
        public static Plane[] CalculateFrustumPlanes(Matrix4x4 worldToProjectionMatrix) { var p = new Plane[6]; CalculateFrustumPlanes(worldToProjectionMatrix, p); return p; }
        public static void CalculateFrustumPlanes(Camera camera, Plane[] planes) => CalculateFrustumPlanes(camera.projectionMatrix * camera.worldToCameraMatrix, planes);
        public static void CalculateFrustumPlanes(Matrix4x4 worldToProjectionMatrix, Plane[] planes)
        {
            if (planes == null || planes.Length < 6) throw new ArgumentException("Planes array must be of length 6.");
            CameraMath.FrustumPlanes(worldToProjectionMatrix, planes);
        }
        public static bool TestPlanesAABB(Plane[] planes, Bounds bounds) => CameraMath.TestAABB(planes, bounds);
        public static Bounds CalculateBounds(Vector3[] positions, Matrix4x4 transform)
        {
            if (positions == null || positions.Length == 0) return default;
            var b = new Bounds(transform.MultiplyPoint3x4(positions[0]), Vector3.zero);
            for (int i = 1; i < positions.Length; i++) b.Encapsulate(transform.MultiplyPoint3x4(positions[i]));
            return b;
        }
        public static bool TryCreatePlaneFromPolygon(Vector3[] vertices, out Plane plane)
        {
            plane = default;
            if (vertices == null || vertices.Length < 3) return false;
            var n = Vector3.zero;
            for (int i = 0; i < vertices.Length; i++) { var a = vertices[i]; var b = vertices[(i + 1) % vertices.Length]; n += Vector3.Cross(a, b); }
            if (n.sqrMagnitude < 1e-12f) return false;
            plane = new Plane(n.normalized, vertices[0]);
            return true;
        }
    }
}
