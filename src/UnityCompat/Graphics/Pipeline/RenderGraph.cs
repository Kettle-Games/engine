using UnityEngine;
using System;
using System.Collections.Generic;
using Kettle;
using UnityEngine.Experimental.Rendering;

namespace UnityEngine.Rendering
{
    /// <summary>Per-frame data a render pass reads (URP puts UniversalResourceData, UniversalCameraData... in it).</summary>
    public abstract class ContextItem
    {
        public abstract void Reset();
    }

    public class ContextContainer : IDisposable
    {
        readonly Dictionary<Type, ContextItem> items = new Dictionary<Type, ContextItem>();
        public T Get<T>() where T : ContextItem, new()
        {
            if (!items.TryGetValue(typeof(T), out var item)) { item = new T(); items[typeof(T)] = item; }
            return (T)item;
        }
        public T Create<T>() where T : ContextItem, new() => Get<T>();
        public T GetOrCreate<T>() where T : ContextItem, new() => Get<T>();
        public bool Contains<T>() where T : ContextItem, new() => items.ContainsKey(typeof(T));
        public void Dispose() { foreach (var i in items.Values) i.Reset(); }
    }
}

namespace UnityEngine.Rendering.RenderGraphModule
{
    [Flags] public enum AccessFlags { None = 0, Read = 1, Write = 2, Discard = 4, WriteAll = 6, ReadWrite = 3 }
    public enum TextureSizeMode { Explicit, Scale, Functor }
    public enum DepthAccess { Read = 1, Write = 2, ReadWrite = 3 }

    public delegate void BaseRenderFunc<PassData, ContextType>(PassData data, ContextType renderGraphContext) where PassData : class, new();

    /// <summary>A handle to a texture in the graph: an imported RTHandle or a graph-created texture (by index into the graph).</summary>
    public struct TextureHandle : IEquatable<TextureHandle>
    {
        internal int index;     // 0 = null; >0 graph texture; <0 imported
        internal RTHandle imported;
        public static TextureHandle nullHandle => default;
        public bool IsValid() => index != 0;
        public bool Equals(TextureHandle o) => index == o.index && imported == o.imported;
        public override bool Equals(object o) => o is TextureHandle t && Equals(t);
        public override int GetHashCode() => index;
        public static implicit operator Texture(TextureHandle h) => h.imported?.rt;
        public static implicit operator RTHandle(TextureHandle h) => h.imported;
        public TextureDesc GetDescriptor(RenderGraph graph) => graph != null ? graph.GetTextureDesc(this) : default;
    }

    public struct BufferHandle { internal int index; public bool IsValid() => index != 0; }
    public struct RendererListHandle { public bool IsValid() => false; }

    public struct TextureDesc
    {
        public TextureSizeMode sizeMode;
        public int width, height, slices;
        public Vector2 scale;
        public GraphicsFormat format;
        public GraphicsFormat colorFormat { get => format; set => format = value; }
        public DepthBits depthBufferBits;
        public FilterMode filterMode;
        public TextureWrapMode wrapMode;
        public TextureDimension dimension;
        public bool enableRandomWrite, useMipMap, autoGenerateMips, isShadowMap, bindTextureMS, useDynamicScale, clearBuffer, discardBuffer;
        public int anisoLevel;
        public float mipMapBias;
        public MSAASamples msaaSamples;
        public Color clearColor;
        public string name;
        public RenderTextureMemoryless memoryless;
        public VRTextureUsage vrUsage;
        public TextureDesc(int width, int height, bool dynamicResolution = false, bool xrReady = false) : this()
        {
            sizeMode = TextureSizeMode.Explicit; this.width = width; this.height = height; slices = 1; scale = Vector2.one;
            dimension = TextureDimension.Tex2D; msaaSamples = MSAASamples.None; anisoLevel = 1; clearBuffer = true; format = GraphicsFormat.R8G8B8A8_SRGB;
        }
        public TextureDesc(Vector2 scale, bool dynamicResolution = false, bool xrReady = false) : this(0, 0) { sizeMode = TextureSizeMode.Scale; this.scale = scale; }
        public TextureDesc(RenderTextureDescriptor input) : this(input.width, input.height) { format = input.graphicsFormat; msaaSamples = (MSAASamples)Math.Max(1, input.msaaSamples); }
        public TextureDesc(TextureDesc input) { this = input; }
    }

    /// <summary>A recorded pass (Bards' frosted glass records blits). The renderer can inspect <see cref="RenderGraph.Passes"/>;
    /// actual execution is native (not through this graph) for now.</summary>
    public sealed class RecordedPass
    {
        public string Name;
        public readonly List<TextureHandle> Reads = new List<TextureHandle>();
        public readonly List<TextureHandle> Writes = new List<TextureHandle>();
        public object PassData;
        public Delegate RenderFunc;
        public bool AllowCulling = true, AllowGlobalState;
    }

    public class RenderGraph
    {
        public string name { get; }
        public bool nativeRenderPassesEnabled { get; set; }
        public static bool isRenderGraphViewerActive => false;
        readonly List<TextureDesc> created = new List<TextureDesc>();
        readonly List<RTHandle> importedList = new List<RTHandle>();
        public readonly List<RecordedPass> Passes = new List<RecordedPass>();
        readonly Dictionary<Type, Stack<object>> dataPool = new Dictionary<Type, Stack<object>>();

        public RenderGraph(string name = "RenderGraph") { this.name = name; }

        /// <summary>Starts a new frame of recording (the renderer calls it per camera).</summary>
        public void BeginRecording()
        {
            foreach (var p in Passes) if (p.PassData != null) Pool(p.PassData);
            Passes.Clear(); created.Clear(); importedList.Clear();
        }
        void Pool(object data)
        {
            if (!dataPool.TryGetValue(data.GetType(), out var st)) dataPool[data.GetType()] = st = new Stack<object>();
            st.Push(data);
        }
        T Rent<T>() where T : class, new()
        {
            if (dataPool.TryGetValue(typeof(T), out var st) && st.Count > 0) return (T)st.Pop();
            return new T();
        }

        public TextureHandle ImportTexture(RTHandle rt)
        {
            importedList.Add(rt);
            return new TextureHandle { index = -importedList.Count, imported = rt };
        }
        public TextureHandle ImportTexture(RTHandle rt, ImportResourceParams importParams) => ImportTexture(rt);
        public TextureHandle ImportBackbuffer(RenderTargetIdentifier rt) => new TextureHandle { index = -1_000_000 };
        public TextureHandle CreateTexture(in TextureDesc desc)
        {
            created.Add(desc);
            return new TextureHandle { index = created.Count };
        }
        public TextureHandle CreateTexture(TextureHandle texture) => CreateTexture(GetTextureDesc(texture));
        public TextureDesc GetTextureDesc(TextureHandle h)
        {
            if (h.index > 0 && h.index <= created.Count) return created[h.index - 1];
            if (h.imported?.rt != null) { var rt = h.imported.rt; return new TextureDesc(rt.width, rt.height) { format = rt.graphicsFormat, name = rt.name }; }
            return default;
        }
        public RenderTextureDescriptor GetRenderTextureDesc(TextureHandle h)
        {
            var d = GetTextureDesc(h);
            return new RenderTextureDescriptor(Math.Max(1, d.width), Math.Max(1, d.height), d.format, (int)d.depthBufferBits);
        }

        public IRasterRenderGraphBuilder AddRasterRenderPass<PassData>(string passName, out PassData passData) where PassData : class, new()
        {
            passData = Rent<PassData>();
            var p = new RecordedPass { Name = passName, PassData = passData };
            Passes.Add(p);
            return new Builder(p);
        }
        public IRasterRenderGraphBuilder AddRasterRenderPass<PassData>(string passName, out PassData passData, ProfilingSampler sampler) where PassData : class, new()
            => AddRasterRenderPass(passName, out passData);
        public IComputeRenderGraphBuilder AddComputePass<PassData>(string passName, out PassData passData) where PassData : class, new()
        {
            passData = Rent<PassData>();
            var p = new RecordedPass { Name = passName, PassData = passData };
            Passes.Add(p);
            return new Builder(p);
        }
        public IUnsafeRenderGraphBuilder AddUnsafePass<PassData>(string passName, out PassData passData) where PassData : class, new()
        {
            passData = Rent<PassData>();
            var p = new RecordedPass { Name = passName, PassData = passData };
            Passes.Add(p);
            return new Builder(p);
        }
        public void AddBlitPass(TextureHandle source, TextureHandle destination, Vector2 scale, Vector2 offset, int sourceSlice = 0, int destinationSlice = 0, int numSlices = -1, int sourceMip = 0, int destinationMip = 0, int numMips = 1, string passName = "Blit Pass")
            => Log.NotYet("RenderGraph.AddBlitPass");

        sealed class Builder : IRasterRenderGraphBuilder, IComputeRenderGraphBuilder, IUnsafeRenderGraphBuilder
        {
            readonly RecordedPass pass;
            public Builder(RecordedPass p) { pass = p; }
            public void UseTexture(in TextureHandle input, AccessFlags flags = AccessFlags.Read)
            {
                if ((flags & AccessFlags.Read) != 0) pass.Reads.Add(input);
                if ((flags & AccessFlags.Write) != 0) pass.Writes.Add(input);
            }
            public void UseGlobalTexture(int propertyId, AccessFlags flags = AccessFlags.Read) { }
            public void UseAllGlobalTextures(bool enable) { }
            public void SetGlobalTextureAfterPass(in TextureHandle input, int propertyId) { }
            public void SetRenderAttachment(TextureHandle tex, int index, AccessFlags flags = AccessFlags.Write) => pass.Writes.Add(tex);
            public void SetRenderAttachment(TextureHandle tex, int index, AccessFlags flags, int mipLevel, int depthSlice) => pass.Writes.Add(tex);
            public void SetRenderAttachmentDepth(TextureHandle tex, AccessFlags flags = AccessFlags.Write) => pass.Writes.Add(tex);
            public void SetInputAttachment(TextureHandle tex, int index, AccessFlags flags = AccessFlags.Read) => pass.Reads.Add(tex);
            public void AllowPassCulling(bool value) => pass.AllowCulling = value;
            public void AllowGlobalStateModification(bool value) => pass.AllowGlobalState = value;
            public void EnableFoveatedRasterization(bool value) { }
            public void UseRendererList(in RendererListHandle input) { }
            public void UseBuffer(in BufferHandle input, AccessFlags flags = AccessFlags.Read) { }
            public void SetRenderFunc<PassData>(BaseRenderFunc<PassData, RasterGraphContext> renderFunc) where PassData : class, new() => pass.RenderFunc = renderFunc;
            public void SetRenderFunc<PassData>(BaseRenderFunc<PassData, ComputeGraphContext> renderFunc) where PassData : class, new() => pass.RenderFunc = renderFunc;
            public void SetRenderFunc<PassData>(BaseRenderFunc<PassData, UnsafeGraphContext> renderFunc) where PassData : class, new() => pass.RenderFunc = renderFunc;
            public void Dispose() { }
        }
    }

    public struct ImportResourceParams { public bool clearOnFirstUse; public Color clearColor; public bool discardOnLastUse; }

    public interface IBaseRenderGraphBuilder : IDisposable
    {
        void UseTexture(in TextureHandle input, AccessFlags flags = AccessFlags.Read);
        void UseGlobalTexture(int propertyId, AccessFlags flags = AccessFlags.Read);
        void UseAllGlobalTextures(bool enable);
        void SetGlobalTextureAfterPass(in TextureHandle input, int propertyId);
        void AllowPassCulling(bool value);
        void AllowGlobalStateModification(bool value);
        void UseRendererList(in RendererListHandle input);
        void UseBuffer(in BufferHandle input, AccessFlags flags = AccessFlags.Read);
    }
    public interface IRasterRenderGraphBuilder : IBaseRenderGraphBuilder
    {
        void SetRenderAttachment(TextureHandle tex, int index, AccessFlags flags = AccessFlags.Write);
        void SetRenderAttachment(TextureHandle tex, int index, AccessFlags flags, int mipLevel, int depthSlice);
        void SetRenderAttachmentDepth(TextureHandle tex, AccessFlags flags = AccessFlags.Write);
        void SetInputAttachment(TextureHandle tex, int index, AccessFlags flags = AccessFlags.Read);
        void EnableFoveatedRasterization(bool value);
        void SetRenderFunc<PassData>(BaseRenderFunc<PassData, RasterGraphContext> renderFunc) where PassData : class, new();
    }
    public interface IComputeRenderGraphBuilder : IBaseRenderGraphBuilder
    {
        void SetRenderFunc<PassData>(BaseRenderFunc<PassData, ComputeGraphContext> renderFunc) where PassData : class, new();
    }
    public interface IUnsafeRenderGraphBuilder : IBaseRenderGraphBuilder
    {
        void SetRenderAttachment(TextureHandle tex, int index, AccessFlags flags = AccessFlags.Write);
        void SetRenderAttachmentDepth(TextureHandle tex, AccessFlags flags = AccessFlags.Write);
        void SetRenderFunc<PassData>(BaseRenderFunc<PassData, UnsafeGraphContext> renderFunc) where PassData : class, new();
    }

    public struct RasterGraphContext { public RasterCommandBuffer cmd; }
    public struct ComputeGraphContext { public ComputeCommandBuffer cmd; }
    public struct UnsafeGraphContext { public UnsafeCommandBuffer cmd; }
    public class ComputeCommandBuffer { }
    public class UnsafeCommandBuffer : RasterCommandBuffer { }
}
