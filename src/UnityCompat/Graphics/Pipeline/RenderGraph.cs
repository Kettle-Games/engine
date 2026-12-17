using UnityEngine;
using System;
using System.Collections.Generic;
using Kettle;
using UnityEngine.Experimental.Rendering;
using Kettle.Compat;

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
        internal int index;     // 0 = null; >0 graph texture (1-based into CreatedTextures); <0 imported / external
        internal RTHandle imported;
        internal int external;  // >0: an engine-side texture id (camera colour/depth/back buffer), see RenderGraph.ImportExternal
        /// <summary>1-based index into <see cref="RenderGraph.CreatedTextures"/> when &gt; 0.</summary>
        public int CreatedIndex => index > 0 ? index : 0;
        /// <summary>The imported RTHandle (null unless imported).</summary>
        public RTHandle Imported => imported;
        /// <summary>The engine's id for an external texture (0 if none).</summary>
        public int ExternalId => external;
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
        /// <summary>Colour attachments by index (SetRenderAttachment), and the depth attachment.</summary>
        public readonly TextureHandle[] ColorAttachments = new TextureHandle[8];
        public TextureHandle DepthAttachment;
        internal Action<RecordedPass, RasterCommandBuffer> invoker;
        /// <summary>Runs the pass's render function, recording into `cmd` (call cmd.Reset() first). Then draw cmd.Commands into
        /// ColorAttachments[0] (+ DepthAttachment).</summary>
        public void Execute(RasterCommandBuffer cmd)
        {
            if (invoker == null) return;
            try { invoker(this, cmd); } catch (Exception e) { Log.Exception(e, "RenderGraph pass " + Name); }
        }
        internal void Reset() { Name = null; Reads.Clear(); Writes.Clear(); PassData = null; RenderFunc = null; invoker = null; AllowCulling = true; AllowGlobalState = false; Array.Clear(ColorAttachments); DepthAttachment = default; }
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
            foreach (var p in Passes) { if (p.PassData != null) Pool(p.PassData); p.Reset(); passPool.Push(p); }
            Passes.Clear(); created.Clear(); importedList.Clear();
        }
        readonly Stack<RecordedPass> passPool = new Stack<RecordedPass>();
        readonly Builder builder = new Builder();
        RecordedPass NewPass(string passName, object data)
        {
            var p = passPool.Count > 0 ? passPool.Pop() : new RecordedPass();
            p.Name = passName; p.PassData = data;
            Passes.Add(p);
            return p;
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
        public TextureHandle ImportBackbuffer(RenderTargetIdentifier rt) => ImportExternal(-1, new TextureDesc(ScreenState.Width, ScreenState.Height) { name = "Backbuffer" });
        /// <summary>Engine-side: wraps one of the renderer's own textures (camera colour, depth, back buffer...) by an id the renderer
        /// chooses, with its description. Use it to fill UniversalResourceData before recording.</summary>
        public TextureHandle ImportExternal(int externalId, TextureDesc desc)
        {
            created.Add(desc);
            return new TextureHandle { index = -1_000_000 - created.Count, external = externalId == 0 ? -1 : externalId };
        }
        /// <summary>Textures the recorded passes asked the graph to create this frame (TextureHandle.CreatedIndex is 1-based into it).</summary>
        public IReadOnlyList<TextureDesc> CreatedTextures => created;
        public TextureHandle CreateTexture(in TextureDesc desc)
        {
            created.Add(desc);
            return new TextureHandle { index = created.Count };
        }
        public TextureHandle CreateTexture(TextureHandle texture) => CreateTexture(GetTextureDesc(texture));
        public TextureDesc GetTextureDesc(TextureHandle h)
        {
            if (h.index > 0 && h.index <= created.Count) return created[h.index - 1];
            if (h.index < -1_000_000 && -1_000_000 - h.index <= created.Count) return created[-1_000_000 - h.index - 1];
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
            builder.pass = NewPass(passName, passData); return builder;
        }
        public IRasterRenderGraphBuilder AddRasterRenderPass<PassData>(string passName, out PassData passData, ProfilingSampler sampler) where PassData : class, new()
            => AddRasterRenderPass(passName, out passData);
        public IComputeRenderGraphBuilder AddComputePass<PassData>(string passName, out PassData passData) where PassData : class, new()
        {
            passData = Rent<PassData>();
            builder.pass = NewPass(passName, passData); return builder;
        }
        public IUnsafeRenderGraphBuilder AddUnsafePass<PassData>(string passName, out PassData passData) where PassData : class, new()
        {
            passData = Rent<PassData>();
            builder.pass = NewPass(passName, passData); return builder;
        }
        public void AddBlitPass(TextureHandle source, TextureHandle destination, Vector2 scale, Vector2 offset, int sourceSlice = 0, int destinationSlice = 0, int numSlices = -1, int sourceMip = 0, int destinationMip = 0, int numMips = 1, string passName = "Blit Pass")
            => Log.NotYet("RenderGraph.AddBlitPass");

        sealed class Builder : IRasterRenderGraphBuilder, IComputeRenderGraphBuilder, IUnsafeRenderGraphBuilder
        {
            internal RecordedPass pass;
            public void UseTexture(in TextureHandle input, AccessFlags flags = AccessFlags.Read)
            {
                if ((flags & AccessFlags.Read) != 0) pass.Reads.Add(input);
                if ((flags & AccessFlags.Write) != 0) pass.Writes.Add(input);
            }
            public void UseGlobalTexture(int propertyId, AccessFlags flags = AccessFlags.Read) { }
            public void UseAllGlobalTextures(bool enable) { }
            public void SetGlobalTextureAfterPass(in TextureHandle input, int propertyId) { }
            public void SetRenderAttachment(TextureHandle tex, int index, AccessFlags flags = AccessFlags.Write) { pass.Writes.Add(tex); if ((uint)index < 8u) pass.ColorAttachments[index] = tex; }
            public void SetRenderAttachment(TextureHandle tex, int index, AccessFlags flags, int mipLevel, int depthSlice) => SetRenderAttachment(tex, index, flags);
            public void SetRenderAttachmentDepth(TextureHandle tex, AccessFlags flags = AccessFlags.Write) { pass.Writes.Add(tex); pass.DepthAttachment = tex; }
            public void SetInputAttachment(TextureHandle tex, int index, AccessFlags flags = AccessFlags.Read) => pass.Reads.Add(tex);
            public void AllowPassCulling(bool value) => pass.AllowCulling = value;
            public void AllowGlobalStateModification(bool value) => pass.AllowGlobalState = value;
            public void EnableFoveatedRasterization(bool value) { }
            public void UseRendererList(in RendererListHandle input) { }
            public void UseBuffer(in BufferHandle input, AccessFlags flags = AccessFlags.Read) { }
            public void SetRenderFunc<PassData>(BaseRenderFunc<PassData, RasterGraphContext> renderFunc) where PassData : class, new()
            {
                pass.RenderFunc = renderFunc;
                pass.invoker = Invoker<PassData>.Raster;
            }
            public void SetRenderFunc<PassData>(BaseRenderFunc<PassData, ComputeGraphContext> renderFunc) where PassData : class, new() => pass.RenderFunc = renderFunc;
            public void SetRenderFunc<PassData>(BaseRenderFunc<PassData, UnsafeGraphContext> renderFunc) where PassData : class, new() => pass.RenderFunc = renderFunc;
            public void Dispose() { }
        }

        /// <summary>One cached invoker per pass-data type (no per-frame closure).</summary>
        static class Invoker<PassData> where PassData : class, new()
        {
            public static readonly Action<RecordedPass, RasterCommandBuffer> Raster = (p, cmd) =>
                ((BaseRenderFunc<PassData, RasterGraphContext>)p.RenderFunc)((PassData)p.PassData, new RasterGraphContext { cmd = cmd });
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
