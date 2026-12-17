using UnityEngine;
using System;
using System.Collections.Generic;
using Kettle;
using Kettle.Compat;
using UnityEngine.Experimental.Rendering;

namespace UnityEngine.Rendering
{
    /// <summary>The SRP callbacks. The renderer raises them through <see cref="Kettle.Compat.RenderCallbacks"/>.
    /// Handlers are invoked in subscription order; an exception in one is logged and the rest still run.</summary>
    public static class RenderPipelineManager
    {
        // Each event keeps a snapshot array of its handlers (rebuilt on subscribe/unsubscribe) so raising it allocates
        // nothing and one throwing handler doesn't stop the others.
        sealed class Handlers<T>
        {
            Action<ScriptableRenderContext, T> all;
            Action<ScriptableRenderContext, T>[] list = Array.Empty<Action<ScriptableRenderContext, T>>();
            public void Add(Action<ScriptableRenderContext, T> h) { all += h; Rebuild(); }
            public void Remove(Action<ScriptableRenderContext, T> h) { all -= h; Rebuild(); }
            void Rebuild()
            {
                if (all == null) { list = Array.Empty<Action<ScriptableRenderContext, T>>(); return; }
                var d = all.GetInvocationList();
                var a = new Action<ScriptableRenderContext, T>[d.Length];
                for (int i = 0; i < d.Length; i++) a[i] = (Action<ScriptableRenderContext, T>)d[i];
                list = a;
            }
            public void Raise(T arg)
            {
                var l = list;
                for (int i = 0; i < l.Length; i++)
                {
                    try { l[i](default, arg); }
                    catch (Exception e) { Log.Exception(e, "RenderPipelineManager callback " + l[i].Method.DeclaringType?.Name + "." + l[i].Method.Name); }
                }
            }
            public int Count => list.Length;
        }
        static readonly Handlers<List<Camera>> beginContext = new Handlers<List<Camera>>(), endContext = new Handlers<List<Camera>>();
        static readonly Handlers<Camera> beginCamera = new Handlers<Camera>(), endCamera = new Handlers<Camera>();

        public static event Action<ScriptableRenderContext, List<Camera>> beginContextRendering { add => beginContext.Add(value); remove => beginContext.Remove(value); }
        public static event Action<ScriptableRenderContext, List<Camera>> endContextRendering { add => endContext.Add(value); remove => endContext.Remove(value); }
        public static event Action<ScriptableRenderContext, Camera> beginCameraRendering { add => beginCamera.Add(value); remove => beginCamera.Remove(value); }
        public static event Action<ScriptableRenderContext, Camera> endCameraRendering { add => endCamera.Add(value); remove => endCamera.Remove(value); }
        [Obsolete] public static event Action<ScriptableRenderContext, Camera[]> beginFrameRendering { add { } remove { } }
        [Obsolete] public static event Action<ScriptableRenderContext, Camera[]> endFrameRendering { add { } remove { } }
        public static event Action activeRenderPipelineTypeChanged;
        public static event Action activeRenderPipelineAssetChanged;
        public static event Action activeRenderPipelineCreated;
        public static event Action activeRenderPipelineDisposed;
        public static RenderPipeline currentPipeline { get; internal set; }
        public static bool pipelineSwitchCompleted => true;
        /// <summary>Subscriber counts (for diagnostics).</summary>
        public static int BeginCameraHandlerCount => beginCamera.Count;

        internal static void InvokeBeginContext(List<Camera> cams) => beginContext.Raise(cams);
        internal static void InvokeEndContext(List<Camera> cams) => endContext.Raise(cams);
        internal static void InvokeBeginCamera(Camera cam) => beginCamera.Raise(cam);
        internal static void InvokeEndCamera(Camera cam) => endCamera.Raise(cam);
        internal static void RaisePipelineChanged() { activeRenderPipelineTypeChanged?.Invoke(); activeRenderPipelineAssetChanged?.Invoke(); }
    }

    public abstract class RenderPipeline
    {
        public bool disposed { get; private set; }
        public virtual RenderPipelineGlobalSettings defaultSettings => null;
        protected virtual void Render(ScriptableRenderContext context, List<Camera> cameras) { }
        public void Dispose() { disposed = true; }
    }

    public abstract class RenderPipelineGlobalSettings : ScriptableObject { }

    public abstract class RenderPipelineAsset : ScriptableObject
    {
        public virtual Type pipelineType => typeof(RenderPipeline);
        public virtual string renderPipelineShaderTag => "UniversalPipeline";
        public virtual Material defaultMaterial => null;
        public virtual Shader defaultShader => null;
        public virtual Material defaultParticleMaterial => null;
        public virtual Material defaultLineMaterial => null;
        public virtual Material defaultTerrainMaterial => null;
        public virtual Material defaultUIMaterial => null;
        public virtual int[] renderingLayerMaskNames => null;
        protected virtual RenderPipeline CreatePipeline() => null;
    }

    /// <summary>The active pipeline asset. The asset loader sets <see cref="defaultRenderPipeline"/> from the project's
    /// GraphicsSettings (or the renderer creates a UniversalRenderPipelineAsset).</summary>
    public static class GraphicsSettings
    {
        static RenderPipelineAsset defaultPipeline;
        public static RenderPipelineAsset defaultRenderPipeline
        {
            get => defaultPipeline;
            set { if (defaultPipeline == value) return; defaultPipeline = value; RenderPipelineManager.RaisePipelineChanged(); }
        }
        [Obsolete] public static RenderPipelineAsset renderPipelineAsset { get => defaultRenderPipeline; set => defaultRenderPipeline = value; }
        public static RenderPipelineAsset currentRenderPipeline => QualitySettings.renderPipeline != null ? QualitySettings.renderPipeline : defaultPipeline;
        public static Type currentRenderPipelineAssetType => currentRenderPipeline?.GetType();
        public static bool lightsUseLinearIntensity { get; set; } = true;
        public static bool lightsUseColorTemperature { get; set; } = true;
        public static bool useScriptableRenderPipelineBatching { get; set; } = true;
        public static bool logWhenShaderIsCompiled { get; set; }
        public static uint defaultRenderingLayerMask => 1;
        public static TransparencySortMode transparencySortMode { get; set; }
        public static Vector3 transparencySortAxis { get; set; } = Vector3.forward;
        public static bool HasShaderDefine(BuiltinShaderDefine define) => false;
        public static T GetRenderPipelineSettings<T>() where T : class => null;
        public static bool TryGetRenderPipelineSettings<T>(out T settings) where T : class { settings = null; return false; }
        public static Object GetCustomShader(BuiltinShaderType type) => null;
        public static void SetCustomShader(BuiltinShaderType type, Shader shader) { }
    }
    public enum BuiltinShaderDefine { UNITY_NO_DXT5nm, UNITY_ENABLE_REFLECTION_BUFFERS, UNITY_FRAMEBUFFER_FETCH_AVAILABLE }
    public enum BuiltinShaderType { DeferredShading, DeferredReflections, LegacyDeferredLighting, ScreenSpaceShadows, DepthNormals, MotionVectors, LightHalo, LensFlare }

    /// <summary>Unity passes this to the pipeline callbacks. Here it carries nothing: Bards only forwards it.</summary>
    public struct ScriptableRenderContext : IEquatable<ScriptableRenderContext>
    {
        public void Submit() { }
        public bool SubmitForRenderPassValidation() => true;
        public void ExecuteCommandBuffer(CommandBuffer commandBuffer) => Log.NotYet("ScriptableRenderContext.ExecuteCommandBuffer");
        public void ExecuteCommandBufferAsync(CommandBuffer commandBuffer, ComputeQueueType queueType) => Log.NotYet("ScriptableRenderContext.ExecuteCommandBufferAsync");
        public void SetupCameraProperties(Camera camera, bool stereoSetup = false) { }
        public void DrawSkybox(Camera camera) => Log.NotYet("ScriptableRenderContext.DrawSkybox");
        public void InvokeOnRenderObjectCallback() { }
        public void DrawGizmos(Camera camera, GizmoSubset gizmoSubset) { }
        public bool Equals(ScriptableRenderContext other) => true;
        public override bool Equals(object obj) => obj is ScriptableRenderContext;
        public override int GetHashCode() => 0;
        public static bool operator ==(ScriptableRenderContext a, ScriptableRenderContext b) => true;
        public static bool operator !=(ScriptableRenderContext a, ScriptableRenderContext b) => false;
    }
    public enum GizmoSubset { PreImageEffects = 0, PostImageEffects = 1 }

    public readonly struct RenderTargetIdentifier : IEquatable<RenderTargetIdentifier>
    {
        public readonly BuiltinRenderTextureType type;
        public readonly int nameID;
        public readonly Texture texture;
        public RenderTargetIdentifier(BuiltinRenderTextureType type) { this.type = type; nameID = 0; texture = null; }
        public RenderTargetIdentifier(string name) { type = BuiltinRenderTextureType.PropertyName; nameID = ShaderIds.Get(name); texture = null; }
        public RenderTargetIdentifier(int nameID) { type = BuiltinRenderTextureType.PropertyName; this.nameID = nameID; texture = null; }
        public RenderTargetIdentifier(Texture tex) { type = BuiltinRenderTextureType.RenderTexture; nameID = 0; texture = tex; }
        public static implicit operator RenderTargetIdentifier(BuiltinRenderTextureType type) => new RenderTargetIdentifier(type);
        public static implicit operator RenderTargetIdentifier(string name) => new RenderTargetIdentifier(name);
        public static implicit operator RenderTargetIdentifier(int nameID) => new RenderTargetIdentifier(nameID);
        public static implicit operator RenderTargetIdentifier(Texture tex) => new RenderTargetIdentifier(tex);
        public bool Equals(RenderTargetIdentifier o) => type == o.type && nameID == o.nameID && ReferenceEquals(texture, o.texture);
        public override bool Equals(object o) => o is RenderTargetIdentifier r && Equals(r);
        public override int GetHashCode() => HashCode.Combine(type, nameID, texture);
        public static bool operator ==(RenderTargetIdentifier a, RenderTargetIdentifier b) => a.Equals(b);
        public static bool operator !=(RenderTargetIdentifier a, RenderTargetIdentifier b) => !a.Equals(b);
    }

    /// <summary>Command buffers are recorded but not executed yet (the renderer reimplements Bards' effects natively).</summary>
    public class CommandBuffer : IDisposable
    {
        public string name { get; set; } = "Unnamed command buffer";
        public int sizeInBytes => 0;
        public CommandBuffer() { }
        public void Clear() { }
        public void Release() { }
        public void Dispose() { }
        void Not(string what) => Log.NotYet("CommandBuffer." + what);
        public void Blit(Texture source, RenderTargetIdentifier dest) => Not("Blit");
        public void Blit(Texture source, RenderTargetIdentifier dest, Material mat) => Not("Blit");
        public void Blit(Texture source, RenderTargetIdentifier dest, Material mat, int pass) => Not("Blit");
        public void Blit(RenderTargetIdentifier source, RenderTargetIdentifier dest) => Not("Blit");
        public void Blit(RenderTargetIdentifier source, RenderTargetIdentifier dest, Material mat) => Not("Blit");
        public void Blit(RenderTargetIdentifier source, RenderTargetIdentifier dest, Material mat, int pass) => Not("Blit");
        public void SetRenderTarget(RenderTargetIdentifier rt) => Not("SetRenderTarget");
        public void SetRenderTarget(RenderTargetIdentifier color, RenderTargetIdentifier depth) => Not("SetRenderTarget");
        public void SetRenderTarget(RenderTargetIdentifier rt, RenderBufferLoadAction load, RenderBufferStoreAction store) => Not("SetRenderTarget");
        public void ClearRenderTarget(bool clearDepth, bool clearColor, Color backgroundColor, float depth = 1f) => Not("ClearRenderTarget");
        public void ClearRenderTarget(RTClearFlags clearFlags, Color backgroundColor, float depth = 1f, uint stencil = 0) => Not("ClearRenderTarget");
        public void DrawMesh(Mesh mesh, Matrix4x4 matrix, Material material, int submeshIndex = 0, int shaderPass = -1, MaterialPropertyBlock properties = null) => Not("DrawMesh");
        public void DrawRenderer(Renderer renderer, Material material, int submeshIndex = 0, int shaderPass = -1) => Not("DrawRenderer");
        public void DrawMeshInstanced(Mesh mesh, int submeshIndex, Material material, int shaderPass, Matrix4x4[] matrices, int count = -1, MaterialPropertyBlock properties = null) => Not("DrawMeshInstanced");
        public void DrawProcedural(Matrix4x4 matrix, Material material, int shaderPass, MeshTopology topology, int vertexCount, int instanceCount = 1, MaterialPropertyBlock properties = null) => Not("DrawProcedural");
        public void GetTemporaryRT(int nameID, int width, int height, int depthBuffer = 0, FilterMode filter = FilterMode.Point, RenderTextureFormat format = RenderTextureFormat.Default) => Not("GetTemporaryRT");
        public void GetTemporaryRT(int nameID, RenderTextureDescriptor desc, FilterMode filter = FilterMode.Point) => Not("GetTemporaryRT");
        public void ReleaseTemporaryRT(int nameID) { }
        public void SetGlobalFloat(int id, float value) => Shader.SetGlobalFloat(id, value);
        public void SetGlobalFloat(string name, float value) => Shader.SetGlobalFloat(name, value);
        public void SetGlobalInt(int id, int value) => Shader.SetGlobalInt(id, value);
        public void SetGlobalVector(int id, Vector4 value) => Shader.SetGlobalVector(id, value);
        public void SetGlobalVector(string name, Vector4 value) => Shader.SetGlobalVector(name, value);
        public void SetGlobalColor(int id, Color value) => Shader.SetGlobalColor(id, value);
        public void SetGlobalMatrix(int id, Matrix4x4 value) => Shader.SetGlobalMatrix(id, value);
        public void SetGlobalTexture(int id, RenderTargetIdentifier value) { if (value.texture != null) Shader.SetGlobalTexture(id, value.texture); else Not("SetGlobalTexture(id)"); }
        public void SetGlobalTexture(string name, RenderTargetIdentifier value) => SetGlobalTexture(ShaderIds.Get(name), value);
        public void SetGlobalVectorArray(int id, Vector4[] values) => Shader.SetGlobalVectorArray(id, values);
        public void EnableShaderKeyword(string keyword) => Shader.EnableKeyword(keyword);
        public void DisableShaderKeyword(string keyword) => Shader.DisableKeyword(keyword);
        public void SetKeyword(in GlobalKeyword keyword, bool value) => Shader.SetKeyword(keyword, value);
        public void SetViewProjectionMatrices(Matrix4x4 view, Matrix4x4 proj) => Not("SetViewProjectionMatrices");
        public void SetViewport(Rect pixelRect) => Not("SetViewport");
        public void BeginSample(string name) { }
        public void EndSample(string name) { }
        public void BeginSample(ProfilingSampler sampler) { }
        public void EndSample(ProfilingSampler sampler) { }
        public void CopyTexture(RenderTargetIdentifier src, RenderTargetIdentifier dst) => Not("CopyTexture");
        public void SetInvertCulling(bool invert) { }
    }

    public class ProfilingSampler
    {
        public string name { get; }
        public ProfilingSampler(string name) { this.name = name; }
        public static ProfilingSampler Get<T>(T marker) where T : Enum => new ProfilingSampler(marker.ToString());
        public bool enableRecording { get; set; }
        public float gpuElapsedTime => 0f;
        public float cpuElapsedTime => 0f;
    }

    public struct ProfilingScope : IDisposable
    {
        public ProfilingScope(CommandBuffer cmd, ProfilingSampler sampler) { }
        public ProfilingScope(ProfilingSampler sampler) { }
        public void Dispose() { }
    }

    /// <summary>Helpers from SRP Core that Bards calls.</summary>
    public static class CoreUtils
    {
        public static Material CreateEngineMaterial(Shader shader)
        {
            if (shader == null) { Debug.LogError("CoreUtils.CreateEngineMaterial: shader is null"); return null; }
            return new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        }
        public static Material CreateEngineMaterial(string shaderPath)
        {
            var s = Shader.Find(shaderPath);
            return s != null ? CreateEngineMaterial(s) : null;
        }
        public static void Destroy(Object obj) { if (obj != null) Object.Destroy(obj); }
        public static void Destroy(params Object[] objs) { if (objs != null) foreach (var o in objs) Destroy(o); }
        public static void SetKeyword(Material material, string keyword, bool state) { if (material == null) return; if (state) material.EnableKeyword(keyword); else material.DisableKeyword(keyword); }
        public static void SetKeyword(CommandBuffer cmd, string keyword, bool state) { if (state) Shader.EnableKeyword(keyword); else Shader.DisableKeyword(keyword); }
        public static void SetRenderTarget(CommandBuffer cmd, RenderTargetIdentifier rt) => cmd?.SetRenderTarget(rt);
        public static void Swap<T>(ref T a, ref T b) { var t = a; a = b; b = t; }
        public static int GetTextureAutoScale(int size, float scale) => Mathf.Max(1, Mathf.RoundToInt(size * scale));
        public static bool IsSceneViewFogEnabled(Camera camera) => true;
        public static bool ArePostProcessesEnabled(Camera camera) => true;
        public static bool AreAnimatedMaterialsEnabled(Camera camera) => true;
        public static void DrawFullScreen(CommandBuffer cmd, Material material, MaterialPropertyBlock properties = null, int shaderPassId = 0) => Log.NotYet("CoreUtils.DrawFullScreen");
    }

    /// <summary>SRP Core's blit helper. Inside a render-graph pass it records a <see cref="RasterCommand"/> (full-screen draw of
    /// `material`/`pass` reading `source` as _BlitTexture with _BlitScaleBias, into the pass's colour attachment).</summary>
    public static class Blitter
    {
        public static void BlitTexture(RasterCommandBuffer cmd, RTHandle source, Vector4 scaleBias, Material material, int pass)
            => cmd?.Record(new RasterCommand { Kind = RasterCommandKind.Blit, SourceRT = source, ScaleBias = scaleBias, Material = material, Pass = pass });
        public static void BlitTexture(RasterCommandBuffer cmd, RenderGraphModule.TextureHandle source, Vector4 scaleBias, Material material, int pass)
            => cmd?.Record(new RasterCommand { Kind = RasterCommandKind.Blit, Source = source, ScaleBias = scaleBias, Material = material, Pass = pass });
        public static void BlitTexture(RasterCommandBuffer cmd, RTHandle source, Vector4 scaleBias, float mipLevel, bool bilinear)
            => cmd?.Record(new RasterCommand { Kind = RasterCommandKind.Blit, SourceRT = source, ScaleBias = scaleBias, Pass = -1, MipLevel = mipLevel, Bilinear = bilinear });
        public static void BlitTexture(RasterCommandBuffer cmd, RenderGraphModule.TextureHandle source, Vector4 scaleBias, float mipLevel, bool bilinear)
            => cmd?.Record(new RasterCommand { Kind = RasterCommandKind.Blit, Source = source, ScaleBias = scaleBias, Pass = -1, MipLevel = mipLevel, Bilinear = bilinear });
        public static void BlitTexture(CommandBuffer cmd, RTHandle source, Vector4 scaleBias, Material material, int pass) => Log.NotYet("Blitter.BlitTexture(CommandBuffer)");
        public static void BlitCameraTexture(CommandBuffer cmd, RTHandle source, RTHandle destination, Material material, int pass) => Log.NotYet("Blitter.BlitCameraTexture");
        public static void BlitCameraTexture(CommandBuffer cmd, RTHandle source, RTHandle destination) => Log.NotYet("Blitter.BlitCameraTexture");
    }

    public enum RasterCommandKind { Blit, DrawMesh, DrawProcedural, Clear }

    /// <summary>One recorded raster command. The renderer resolves texture handles via the RenderGraph that recorded them.</summary>
    public struct RasterCommand
    {
        public RasterCommandKind Kind;
        public RenderGraphModule.TextureHandle Source;
        public RTHandle SourceRT;
        public Vector4 ScaleBias;
        public Material Material;
        public int Pass;
        public float MipLevel;
        public bool Bilinear;
        public Mesh Mesh;
        public int SubMesh;
        public Matrix4x4 Matrix;
        public MaterialPropertyBlock Properties;
        public MeshTopology Topology;
        public int VertexCount, InstanceCount;
        public bool ClearColor, ClearDepth;
        public Color BackgroundColor;
        public float Depth;
    }

    /// <summary>The raster command buffer a render-graph pass records into. Global-state setters apply immediately (the pass
    /// runs right before its commands are drawn); draws are appended to <see cref="Commands"/> for the renderer.</summary>
    public class RasterCommandBuffer
    {
        /// <summary>Recorded draws, in order. The renderer clears it (<see cref="Reset"/>) before running a pass.</summary>
        public readonly List<RasterCommand> Commands = new List<RasterCommand>(8);
        public void Reset() => Commands.Clear();
        internal void Record(in RasterCommand c) => Commands.Add(c);
        public string name { get; set; }
        public void SetGlobalFloat(int id, float value) => Shader.SetGlobalFloat(id, value);
        public void SetGlobalInt(int id, int value) => Shader.SetGlobalInt(id, value);
        public void SetGlobalVector(int id, Vector4 value) => Shader.SetGlobalVector(id, value);
        public void SetGlobalColor(int id, Color value) => Shader.SetGlobalColor(id, value);
        public void SetGlobalMatrix(int id, Matrix4x4 value) => Shader.SetGlobalMatrix(id, value);
        public void SetGlobalVectorArray(int id, Vector4[] values) => Shader.SetGlobalVectorArray(id, values);
        public void EnableShaderKeyword(string keyword) => Shader.EnableKeyword(keyword);
        public void DisableShaderKeyword(string keyword) => Shader.DisableKeyword(keyword);
        public void SetKeyword(in GlobalKeyword keyword, bool value) => Shader.SetKeyword(keyword, value);
        public void DrawMesh(Mesh mesh, Matrix4x4 matrix, Material material, int submeshIndex = 0, int shaderPass = -1, MaterialPropertyBlock properties = null)
            => Record(new RasterCommand { Kind = RasterCommandKind.DrawMesh, Mesh = mesh, Matrix = matrix, Material = material, SubMesh = submeshIndex, Pass = shaderPass, Properties = properties });
        public void DrawProcedural(Matrix4x4 matrix, Material material, int shaderPass, MeshTopology topology, int vertexCount, int instanceCount = 1, MaterialPropertyBlock properties = null)
            => Record(new RasterCommand { Kind = RasterCommandKind.DrawProcedural, Matrix = matrix, Material = material, Pass = shaderPass, Topology = topology, VertexCount = vertexCount, InstanceCount = instanceCount, Properties = properties });
        public void SetViewport(Rect pixelRect) { }
        public void ClearRenderTarget(bool clearDepth, bool clearColor, Color backgroundColor, float depth = 1f)
            => Record(new RasterCommand { Kind = RasterCommandKind.Clear, ClearDepth = clearDepth, ClearColor = clearColor, BackgroundColor = backgroundColor, Depth = depth });
    }

    public enum DepthBits { None = 0, Depth8 = 8, Depth16 = 16, Depth24 = 24, Depth32 = 32 }
    public enum MSAASamples { None = 1, MSAA2x = 2, MSAA4x = 4, MSAA8x = 8 }

    /// <summary>A render texture handle (SRP Core). Wraps a RenderTexture created from its parameters.</summary>
    public class RTHandle
    {
        public RenderTexture rt { get; internal set; }
        public Texture externalTexture { get; internal set; }
        public string name { get; internal set; }
        public Vector2 scaleFactor { get; internal set; } = Vector2.one;
        public bool useScaling { get; internal set; }
        public Vector2Int referenceSize => rt != null ? new Vector2Int(rt.width, rt.height) : Vector2Int.zero;
        public RenderTargetIdentifier nameID => rt != null ? new RenderTargetIdentifier(rt) : new RenderTargetIdentifier(externalTexture);
        public bool isMSAAEnabled => rt != null && rt.antiAliasing > 1;
        public void Release()
        {
            if (rt != null) { rt.Release(); Object.DestroyImmediate(rt); }
            rt = null;
        }
        public Vector2Int GetScaledSize() => referenceSize;
        public Vector2Int GetScaledSize(Vector2Int refSize) => referenceSize;
        public static implicit operator RenderTexture(RTHandle h) => h?.rt;
        public static implicit operator Texture(RTHandle h) => h?.rt != null ? h.rt : h?.externalTexture;
        public static implicit operator RenderTargetIdentifier(RTHandle h) => h?.nameID ?? default;
    }

    public static class RTHandles
    {
        public static RTHandle Alloc(int width, int height, int slices = 1, DepthBits depthBufferBits = DepthBits.None,
            GraphicsFormat colorFormat = GraphicsFormat.R8G8B8A8_SRGB, FilterMode filterMode = FilterMode.Point, TextureWrapMode wrapMode = TextureWrapMode.Repeat,
            TextureDimension dimension = TextureDimension.Tex2D, bool enableRandomWrite = false, bool useMipMap = false, bool autoGenerateMips = true,
            bool isShadowMap = false, int anisoLevel = 1, float mipMapBias = 0f, MSAASamples msaaSamples = MSAASamples.None, bool bindTextureMS = false,
            bool useDynamicScale = false, RenderTextureMemoryless memoryless = RenderTextureMemoryless.None, VRTextureUsage vrUsage = VRTextureUsage.None, string name = "")
        {
            var desc = new RenderTextureDescriptor(width, height, colorFormat, (int)depthBufferBits)
            {
                volumeDepth = slices, dimension = dimension, enableRandomWrite = enableRandomWrite, useMipMap = useMipMap,
                autoGenerateMips = autoGenerateMips, msaaSamples = (int)msaaSamples, bindMS = bindTextureMS, memoryless = memoryless, vrUsage = vrUsage,
            };
            var rt = new RenderTexture(desc) { name = name, filterMode = filterMode, wrapMode = wrapMode, anisoLevel = anisoLevel, mipMapBias = mipMapBias, hideFlags = HideFlags.HideAndDontSave };
            rt.Create();
            return new RTHandle { rt = rt, name = name };
        }
        public static RTHandle Alloc(RenderTextureDescriptor descriptor, FilterMode filterMode = FilterMode.Point, TextureWrapMode wrapMode = TextureWrapMode.Repeat,
            bool isShadowMap = false, int anisoLevel = 1, float mipMapBias = 0f, string name = "")
        {
            var rt = new RenderTexture(descriptor) { name = name, filterMode = filterMode, wrapMode = wrapMode, anisoLevel = anisoLevel, hideFlags = HideFlags.HideAndDontSave };
            rt.Create();
            return new RTHandle { rt = rt, name = name };
        }
        public static RTHandle Alloc(RenderTexture texture) => new RTHandle { rt = texture, name = texture?.name };
        public static RTHandle Alloc(Texture texture) => texture is RenderTexture rt ? Alloc(rt) : new RTHandle { externalTexture = texture, name = texture?.name };
        public static RTHandle Alloc(RenderTargetIdentifier id) => new RTHandle { externalTexture = id.texture, rt = id.texture as RenderTexture };
        public static void Release(RTHandle handle) => handle?.Release();
    }

    /// <summary>Unity's on-demand rendering & dynamic resolution stubs.</summary>
    public static class OnDemandRendering
    {
        public static int renderFrameInterval { get; set; } = 1;
        public static bool willCurrentFrameRender => true;
        public static int effectiveRenderFrameRate => Application.targetFrameRate;
    }
}
