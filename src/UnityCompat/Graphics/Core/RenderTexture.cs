using UnityEngine;
using System;
using System.Collections.Generic;
using Kettle;
using Kettle.Compat;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace UnityEngine
{
    public struct RenderTextureDescriptor
    {
        public int width { get; set; }
        public int height { get; set; }
        public int msaaSamples { get; set; }
        public int volumeDepth { get; set; }
        public int mipCount { get; set; }
        public GraphicsFormat graphicsFormat { get; set; }
        public GraphicsFormat stencilFormat { get; set; }
        public GraphicsFormat depthStencilFormat { get; set; }
        public int depthBufferBits
        {
            get => depthStencilFormat == GraphicsFormat.None ? 0 : depthStencilFormat == GraphicsFormat.D16_UNorm ? 16 : depthStencilFormat == GraphicsFormat.D32_SFloat ? 32 : 24;
            set => depthStencilFormat = value <= 0 ? GraphicsFormat.None : value <= 16 ? GraphicsFormat.D16_UNorm : GraphicsFormat.D24_UNorm_S8_UInt;
        }
        public TextureDimension dimension { get; set; }
        public ShadowSamplingMode shadowSamplingMode { get; set; }
        public VRTextureUsage vrUsage { get; set; }
        public RenderTextureCreationFlags flags { get; set; }
        public RenderTextureMemoryless memoryless { get; set; }
        public bool sRGB { get; set; }
        public bool useMipMap { get; set; }
        public bool autoGenerateMips { get; set; }
        public bool enableRandomWrite { get; set; }
        public bool bindMS { get; set; }
        public bool useDynamicScale { get; set; }
        public RenderTextureFormat colorFormat
        {
            get => RenderTexture.ToRenderTextureFormat(graphicsFormat);
            set { graphicsFormat = RenderTexture.ToGraphicsFormat(value, sRGB); }
        }

        public RenderTextureDescriptor(int width, int height) : this(width, height, RenderTextureFormat.Default, 0) { }
        public RenderTextureDescriptor(int width, int height, RenderTextureFormat colorFormat) : this(width, height, colorFormat, 0) { }
        public RenderTextureDescriptor(int width, int height, RenderTextureFormat colorFormat, int depthBufferBits) : this(width, height, colorFormat, depthBufferBits, 1) { }
        public RenderTextureDescriptor(int width, int height, RenderTextureFormat colorFormat, int depthBufferBits, int mipCount) : this()
        {
            this.width = width; this.height = height;
            msaaSamples = 1; volumeDepth = 1; this.mipCount = mipCount;
            dimension = TextureDimension.Tex2D;
            sRGB = colorFormat == RenderTextureFormat.Default || colorFormat == RenderTextureFormat.ARGB32 || colorFormat == RenderTextureFormat.BGRA32;
            graphicsFormat = RenderTexture.ToGraphicsFormat(colorFormat, sRGB);
            this.depthBufferBits = depthBufferBits;
            autoGenerateMips = true;
        }
        public RenderTextureDescriptor(int width, int height, GraphicsFormat colorFormat, int depthBufferBits) : this(width, height, colorFormat, depthBufferBits, 1) { }
        public RenderTextureDescriptor(int width, int height, GraphicsFormat colorFormat, int depthBufferBits, int mipCount) : this()
        {
            this.width = width; this.height = height;
            msaaSamples = 1; volumeDepth = 1; this.mipCount = mipCount;
            dimension = TextureDimension.Tex2D;
            graphicsFormat = colorFormat;
            sRGB = colorFormat.ToString().Contains("SRGB");
            this.depthBufferBits = depthBufferBits;
            autoGenerateMips = true;
        }
        public RenderTextureDescriptor(int width, int height, GraphicsFormat colorFormat, GraphicsFormat depthStencilFormat) : this(width, height, colorFormat, 0)
        {
            this.depthStencilFormat = depthStencilFormat;
        }
    }

    public enum ShadowSamplingMode { CompareDepths = 0, RawDepth = 1, None = 2 }

    /// <summary>A GPU render target. This side keeps the descriptor; the renderer creates the GPU texture
    /// (keyed on <see cref="Texture.version"/>) and stores it in <see cref="Texture.RendererData"/>.</summary>
    public partial class RenderTexture : Texture
    {
        RenderTextureDescriptor desc;
        bool created;

        public RenderTexture(RenderTextureDescriptor desc) { ObjectRegistry.Register(this); SetDescriptor(desc); }
        public RenderTexture(RenderTexture textureToCopy) : this(textureToCopy.desc) { }
        public RenderTexture(int width, int height, int depth) : this(new RenderTextureDescriptor(width, height, RenderTextureFormat.Default, depth)) { }
        public RenderTexture(int width, int height, int depth, RenderTextureFormat format) : this(new RenderTextureDescriptor(width, height, format, depth)) { }
        public RenderTexture(int width, int height, int depth, RenderTextureFormat format, RenderTextureReadWrite readWrite)
            : this(Linearize(new RenderTextureDescriptor(width, height, format, depth), format, readWrite)) { }
        public RenderTexture(int width, int height, int depth, RenderTextureFormat format, int mipCount) : this(new RenderTextureDescriptor(width, height, format, depth, mipCount)) { }
        public RenderTexture(int width, int height, int depth, GraphicsFormat format) : this(new RenderTextureDescriptor(width, height, format, depth)) { }
        public RenderTexture(int width, int height, int depth, GraphicsFormat format, int mipCount) : this(new RenderTextureDescriptor(width, height, format, depth, mipCount)) { }
        public RenderTexture(int width, int height, GraphicsFormat colorFormat, GraphicsFormat depthStencilFormat) : this(new RenderTextureDescriptor(width, height, colorFormat, depthStencilFormat)) { }
        public RenderTexture(int width, int height, int depth, DefaultFormat format)
            : this(new RenderTextureDescriptor(width, height, format == DefaultFormat.HDR ? RenderTextureFormat.DefaultHDR : RenderTextureFormat.Default, depth)) { }

        static RenderTextureDescriptor Linearize(RenderTextureDescriptor d, RenderTextureFormat f, RenderTextureReadWrite rw)
        {
            bool srgb = rw == RenderTextureReadWrite.sRGB || (rw == RenderTextureReadWrite.Default && d.sRGB);
            d.sRGB = srgb;
            d.graphicsFormat = ToGraphicsFormat(f, srgb);
            return d;
        }

        void SetDescriptor(RenderTextureDescriptor d)
        {
            if (d.msaaSamples <= 0) d.msaaSamples = 1;
            if (d.volumeDepth <= 0) d.volumeDepth = 1;
            if (d.dimension == TextureDimension.None || d.dimension == TextureDimension.Unknown) d.dimension = TextureDimension.Tex2D;
            desc = d;
            widthValue = d.width; heightValue = d.height;
            version++;
        }
        void Change(Func<RenderTextureDescriptor, RenderTextureDescriptor> f)
        {
            if (created) Log.Warn("RenderTexture: setting a property of a created texture has no effect until Release()");
            SetDescriptor(f(desc));
        }

        public RenderTextureDescriptor descriptor { get => desc; set => SetDescriptor(value); }
        public override int width { get => desc.width; set => Change(d => { d.width = value; return d; }); }
        public override int height { get => desc.height; set => Change(d => { d.height = value; return d; }); }
        public int depth { get => desc.depthBufferBits; set => Change(d => { d.depthBufferBits = value; return d; }); }
        public int depthBufferBits { get => desc.depthBufferBits; set => depth = value; }
        public RenderTextureFormat format { get => desc.colorFormat; set => Change(d => { d.colorFormat = value; return d; }); }
        public override GraphicsFormat graphicsFormat => desc.graphicsFormat;
        public GraphicsFormat depthStencilFormat { get => desc.depthStencilFormat; set => Change(d => { d.depthStencilFormat = value; return d; }); }
        public int antiAliasing { get => desc.msaaSamples; set => Change(d => { d.msaaSamples = Math.Max(1, value); return d; }); }
        public bool useMipMap { get => desc.useMipMap; set => Change(d => { d.useMipMap = value; return d; }); }
        public bool autoGenerateMips { get => desc.autoGenerateMips; set => Change(d => { d.autoGenerateMips = value; return d; }); }
        public bool enableRandomWrite { get => desc.enableRandomWrite; set => Change(d => { d.enableRandomWrite = value; return d; }); }
        public bool bindTextureMS { get => desc.bindMS; set => Change(d => { d.bindMS = value; return d; }); }
        public bool useDynamicScale { get => desc.useDynamicScale; set => Change(d => { d.useDynamicScale = value; return d; }); }
        public int volumeDepth { get => desc.volumeDepth; set => Change(d => { d.volumeDepth = value; return d; }); }
        public RenderTextureMemoryless memorylessMode { get => desc.memoryless; set => Change(d => { d.memoryless = value; return d; }); }
        public VRTextureUsage vrUsage { get => desc.vrUsage; set => Change(d => { d.vrUsage = value; return d; }); }
        public bool sRGB => desc.sRGB;
        internal override bool IsLinear => !desc.sRGB;
        public override TextureDimension dimension { get => desc.dimension; set => Change(d => { d.dimension = value; return d; }); }
        public override bool isReadable => false;
        public override int mipmapCount => desc.useMipMap ? 1 + (int)Math.Floor(Math.Log(Math.Max(desc.width, desc.height), 2)) : 1;
        public bool isPowerOfTwo { get => Mathf.IsPowerOfTwo(desc.width) && Mathf.IsPowerOfTwo(desc.height); set { } }
        public RenderBuffer colorBuffer => new RenderBuffer(this, false);
        public RenderBuffer depthBuffer => new RenderBuffer(this, true);
        public float mipMapBiasValue => mipMapBias;

        public bool Create() { if (!created) { created = true; version++; } return true; }
        public void Release()
        {
            if (!created && RendererData == null) return;
            created = false;
            version++;
            ReleaseHook?.Invoke(this);
            RendererData = null;
        }
        public bool IsCreated() => created;
        public void DiscardContents() { }
        public void DiscardContents(bool discardColor, bool discardDepth) { }
        public void MarkRestoreExpected() { }
        public void GenerateMips() { }
        public void ResolveAntiAliasedSurface() { }
        public void ResolveAntiAliasedSurface(RenderTexture target) { }
        public void SetGlobalShaderProperty(string propertyName) => Shader.SetGlobalTexture(propertyName, this);

        /// <summary>Called by Release so the renderer frees the GPU texture.</summary>
        public static Action<RenderTexture> ReleaseHook;

        internal override void DestroyNow()
        {
            Release();
            base.DestroyNow();
        }

        // ---- RenderTexture.active ----
        static RenderTexture activeRT;
        public static RenderTexture active { get => activeRT; set => activeRT = value; }

        // ---- temporary pool (keyed on the descriptor; released textures are reused for a few frames) ----
        struct PoolEntry { public RenderTexture rt; public int releasedFrame; }
        static readonly List<PoolEntry> pool = new List<PoolEntry>();
        static readonly HashSet<RenderTexture> inUse = new HashSet<RenderTexture>();

        static bool SameDesc(in RenderTextureDescriptor a, in RenderTextureDescriptor b) =>
            a.width == b.width && a.height == b.height && a.graphicsFormat == b.graphicsFormat && a.depthStencilFormat == b.depthStencilFormat
            && a.msaaSamples == b.msaaSamples && a.dimension == b.dimension && a.volumeDepth == b.volumeDepth && a.useMipMap == b.useMipMap
            && a.enableRandomWrite == b.enableRandomWrite;

        public static RenderTexture GetTemporary(RenderTextureDescriptor desc)
        {
            if (desc.msaaSamples <= 0) desc.msaaSamples = 1;
            if (desc.volumeDepth <= 0) desc.volumeDepth = 1;
            if (desc.dimension == TextureDimension.None || desc.dimension == TextureDimension.Unknown) desc.dimension = TextureDimension.Tex2D;
            for (int i = 0; i < pool.Count; i++)
            {
                var rt = pool[i].rt;
                if (rt != null && SameDesc(rt.desc, desc))
                {
                    pool.RemoveAt(i);
                    inUse.Add(rt);
                    return rt;
                }
            }
            var n = new RenderTexture(desc) { name = "TempBuffer " + (inUse.Count + pool.Count + 1), hideFlags = HideFlags.HideAndDontSave };
            n.Create();
            inUse.Add(n);
            return n;
        }
        public static RenderTexture GetTemporary(int width, int height) => GetTemporary(width, height, 0, RenderTextureFormat.Default);
        public static RenderTexture GetTemporary(int width, int height, int depthBuffer) => GetTemporary(width, height, depthBuffer, RenderTextureFormat.Default);
        public static RenderTexture GetTemporary(int width, int height, int depthBuffer, RenderTextureFormat format) => GetTemporary(width, height, depthBuffer, format, RenderTextureReadWrite.Default);
        public static RenderTexture GetTemporary(int width, int height, int depthBuffer, RenderTextureFormat format, RenderTextureReadWrite readWrite) => GetTemporary(width, height, depthBuffer, format, readWrite, 1);
        public static RenderTexture GetTemporary(int width, int height, int depthBuffer, RenderTextureFormat format, RenderTextureReadWrite readWrite, int antiAliasing)
            => GetTemporary(Linearize(new RenderTextureDescriptor(width, height, format, depthBuffer) { msaaSamples = Math.Max(1, antiAliasing) }, format, readWrite));
        public static RenderTexture GetTemporary(int width, int height, int depthBuffer, GraphicsFormat format)
            => GetTemporary(new RenderTextureDescriptor(width, height, format, depthBuffer));
        public static RenderTexture GetTemporary(int width, int height, int depthBuffer, GraphicsFormat format, int antiAliasing)
            => GetTemporary(new RenderTextureDescriptor(width, height, format, depthBuffer) { msaaSamples = Math.Max(1, antiAliasing) });
        public static void ReleaseTemporary(RenderTexture temp)
        {
            if ((object)temp == null || !inUse.Remove(temp)) return;
            pool.Add(new PoolEntry { rt = temp, releasedFrame = Time.frameCount });
        }
        /// <summary>Frees pooled temporaries unused for a few frames. The renderer (or GraphicsSystems) calls it once a frame.</summary>
        public static void CollectTemporaries(int keepFrames = 15)
        {
            int now = Time.frameCount;
            for (int i = pool.Count - 1; i >= 0; i--)
                if (now - pool[i].releasedFrame > keepFrames) { var rt = pool[i].rt; pool.RemoveAt(i); if (rt != null) DestroyImmediate(rt); }
        }

        public static bool SupportsStencil(RenderTexture rt) => rt != null && rt.desc.depthStencilFormat != GraphicsFormat.None;

        internal static GraphicsFormat ToGraphicsFormat(RenderTextureFormat f, bool srgb) => f switch
        {
            RenderTextureFormat.ARGB32 or RenderTextureFormat.Default or RenderTextureFormat.BGRA32 => srgb ? GraphicsFormat.R8G8B8A8_SRGB : GraphicsFormat.R8G8B8A8_UNorm,
            RenderTextureFormat.ARGBHalf or RenderTextureFormat.DefaultHDR => GraphicsFormat.R16G16B16A16_SFloat,
            RenderTextureFormat.ARGBFloat => GraphicsFormat.R32G32B32A32_SFloat,
            RenderTextureFormat.RGFloat => GraphicsFormat.R32G32_SFloat,
            RenderTextureFormat.RGHalf => GraphicsFormat.R16G16_SFloat,
            RenderTextureFormat.RFloat => GraphicsFormat.R32_SFloat,
            RenderTextureFormat.RHalf => GraphicsFormat.R16_SFloat,
            RenderTextureFormat.R8 => GraphicsFormat.R8_UNorm,
            RenderTextureFormat.RG16 => GraphicsFormat.R8G8_UNorm,
            RenderTextureFormat.R16 => GraphicsFormat.R16_UNorm,
            RenderTextureFormat.RG32 => GraphicsFormat.R16G16_UNorm,
            RenderTextureFormat.ARGB64 or RenderTextureFormat.RGBAUShort => GraphicsFormat.R16G16B16A16_UNorm,
            RenderTextureFormat.RGB111110Float => GraphicsFormat.B10G11R11_UFloatPack32,
            RenderTextureFormat.ARGB2101010 => GraphicsFormat.A2B10G10R10_UNormPack32,
            RenderTextureFormat.RInt => GraphicsFormat.R32_SInt,
            RenderTextureFormat.RGInt => GraphicsFormat.R32G32_SInt,
            RenderTextureFormat.ARGBInt => GraphicsFormat.R32G32B32A32_SInt,
            RenderTextureFormat.Depth or RenderTextureFormat.Shadowmap => GraphicsFormat.None,
            _ => GraphicsFormat.R8G8B8A8_UNorm,
        };
        internal static RenderTextureFormat ToRenderTextureFormat(GraphicsFormat f) => f switch
        {
            GraphicsFormat.R8G8B8A8_SRGB or GraphicsFormat.R8G8B8A8_UNorm or GraphicsFormat.B8G8R8A8_SRGB or GraphicsFormat.B8G8R8A8_UNorm => RenderTextureFormat.ARGB32,
            GraphicsFormat.R16G16B16A16_SFloat => RenderTextureFormat.ARGBHalf,
            GraphicsFormat.R32G32B32A32_SFloat => RenderTextureFormat.ARGBFloat,
            GraphicsFormat.R32G32_SFloat => RenderTextureFormat.RGFloat,
            GraphicsFormat.R16G16_SFloat => RenderTextureFormat.RGHalf,
            GraphicsFormat.R32_SFloat => RenderTextureFormat.RFloat,
            GraphicsFormat.R16_SFloat => RenderTextureFormat.RHalf,
            GraphicsFormat.R8_UNorm => RenderTextureFormat.R8,
            GraphicsFormat.R8G8_UNorm => RenderTextureFormat.RG16,
            GraphicsFormat.B10G11R11_UFloatPack32 => RenderTextureFormat.RGB111110Float,
            GraphicsFormat.None => RenderTextureFormat.Depth,
            _ => RenderTextureFormat.Default,
        };
    }

    public struct RenderBuffer
    {
        readonly RenderTexture owner;
        readonly bool isDepth;
        internal RenderBuffer(RenderTexture owner, bool depth) { this.owner = owner; isDepth = depth; }
        public RenderBufferLoadAction loadAction { get; set; }
        public RenderBufferStoreAction storeAction { get; set; }
        public IntPtr GetNativeRenderBufferPtr() => IntPtr.Zero;
    }

    /// <summary>A sprite: a rectangle of a texture with a pivot (in pixels), border and pixels-per-unit.
    /// Its quad mesh (vertices in local units, uv) is generated for UI and SpriteRenderer.</summary>
    public sealed partial class Sprite : Object
    {
        Texture2D tex;
        Rect rectValue;
        Vector2 pivotPixels;
        float ppu = 100f;
        Vector4 borderValue;
        SpriteMeshType meshTypeValue;
        Vector2[] verts, uvs;
        ushort[] tris;

        public Texture2D texture => tex;
        public Rect rect => rectValue;
        public Rect textureRect => rectValue;
        public Vector2 textureRectOffset => Vector2.zero;
        /// <summary>Pivot in pixels from the rect's bottom-left (Unity's Sprite.pivot).</summary>
        public Vector2 pivot => pivotPixels;
        public float pixelsPerUnit => ppu;
        public float spriteAtlasTextureScale => 1f;
        public Vector4 border => borderValue;
        public bool packed => false;
        public SpritePackingMode packingMode => SpritePackingMode.Rectangle;
        public SpriteMeshType meshType => meshTypeValue;
        public Texture2D associatedAlphaSplitTexture => null;
        public uint extrude => 0;
        public Bounds bounds
        {
            get
            {
                var size = new Vector2(rectValue.width / ppu, rectValue.height / ppu);
                var center = new Vector2((rectValue.width * 0.5f - pivotPixels.x) / ppu, (rectValue.height * 0.5f - pivotPixels.y) / ppu);
                return new Bounds(new Vector3(center.x, center.y, 0), new Vector3(size.x, size.y, 0));
            }
        }
        /// <summary>Quad corners in local units (bottom-left, top-left, top-right, bottom-right... Unity's FullRect order).</summary>
        public Vector2[] vertices { get { BuildMesh(); return (Vector2[])verts.Clone(); } }
        public Vector2[] uv { get { BuildMesh(); return (Vector2[])uvs.Clone(); } }
        public ushort[] triangles { get { BuildMesh(); return (ushort[])tris.Clone(); } }
        /// <summary>The geometry without copies (engine use; don't modify).</summary>
        public Vector2[] Vertices { get { BuildMesh(); return verts; } }
        public Vector2[] UVs { get { BuildMesh(); return uvs; } }
        public ushort[] Triangles { get { BuildMesh(); return tris; } }

        void BuildMesh()
        {
            if (verts != null) return;
            float x0 = -pivotPixels.x / ppu, y0 = -pivotPixels.y / ppu;
            float x1 = (rectValue.width - pivotPixels.x) / ppu, y1 = (rectValue.height - pivotPixels.y) / ppu;
            verts = new[] { new Vector2(x0, y1), new Vector2(x1, y1), new Vector2(x0, y0), new Vector2(x1, y0) };
            float tw = tex != null ? tex.width : 1, th = tex != null ? tex.height : 1;
            float u0 = rectValue.xMin / tw, u1 = rectValue.xMax / tw, v0 = rectValue.yMin / th, v1 = rectValue.yMax / th;
            uvs = new[] { new Vector2(u0, v1), new Vector2(u1, v1), new Vector2(u0, v0), new Vector2(u1, v0) };
            tris = new ushort[] { 0, 1, 3, 3, 2, 0 };
        }

        /// <summary>Outer UV rectangle in the texture (x0, y0, x1, y1) — what UI's DataUtility.GetOuterUV returns.</summary>
        public Vector4 OuterUV
        {
            get
            {
                float tw = tex != null ? tex.width : 1, th = tex != null ? tex.height : 1;
                return new Vector4(rectValue.xMin / tw, rectValue.yMin / th, rectValue.xMax / tw, rectValue.yMax / th);
            }
        }
        /// <summary>Inner (border-inset) UV rectangle (x0, y0, x1, y1) — DataUtility.GetInnerUV.</summary>
        public Vector4 InnerUV
        {
            get
            {
                float tw = tex != null ? tex.width : 1, th = tex != null ? tex.height : 1;
                return new Vector4((rectValue.xMin + borderValue.x) / tw, (rectValue.yMin + borderValue.y) / th,
                                   (rectValue.xMax - borderValue.z) / tw, (rectValue.yMax - borderValue.w) / th);
            }
        }

        public static Sprite Create(Texture2D texture, Rect rect, Vector2 pivot) => Create(texture, rect, pivot, 100f, 0, SpriteMeshType.Tight, Vector4.zero, false);
        public static Sprite Create(Texture2D texture, Rect rect, Vector2 pivot, float pixelsPerUnit) => Create(texture, rect, pivot, pixelsPerUnit, 0, SpriteMeshType.Tight, Vector4.zero, false);
        public static Sprite Create(Texture2D texture, Rect rect, Vector2 pivot, float pixelsPerUnit, uint extrude) => Create(texture, rect, pivot, pixelsPerUnit, extrude, SpriteMeshType.Tight, Vector4.zero, false);
        public static Sprite Create(Texture2D texture, Rect rect, Vector2 pivot, float pixelsPerUnit, uint extrude, SpriteMeshType meshType) => Create(texture, rect, pivot, pixelsPerUnit, extrude, meshType, Vector4.zero, false);
        public static Sprite Create(Texture2D texture, Rect rect, Vector2 pivot, float pixelsPerUnit, uint extrude, SpriteMeshType meshType, Vector4 border) => Create(texture, rect, pivot, pixelsPerUnit, extrude, meshType, border, false);
        public static Sprite Create(Texture2D texture, Rect rect, Vector2 pivot, float pixelsPerUnit, uint extrude, SpriteMeshType meshType, Vector4 border, bool generateFallbackPhysicsShape)
        {
            if (texture == null) { Debug.LogError("Sprite.Create: texture is null"); return null; }
            var s = new Sprite
            {
                tex = texture,
                rectValue = rect,
                pivotPixels = new Vector2(pivot.x * rect.width, pivot.y * rect.height),
                ppu = pixelsPerUnit > 0 ? pixelsPerUnit : 100f,
                borderValue = border,
                meshTypeValue = meshType,
                name = texture.name,
            };
            ObjectRegistry.Register(s);
            return s;
        }
        /// <summary>For the asset loader (sprites from texture .meta files): pivot in pixels.</summary>
        public static Sprite CreateFromAsset(Texture2D texture, Rect rect, Vector2 pivotPixels, float pixelsPerUnit, Vector4 border, string name)
        {
            var s = new Sprite { tex = texture, rectValue = rect, pivotPixels = pivotPixels, ppu = pixelsPerUnit > 0 ? pixelsPerUnit : 100f, borderValue = border, name = name };
            ObjectRegistry.Register(s);
            return s;
        }

        public void OverrideGeometry(Vector2[] vertices, ushort[] triangles) { verts = vertices; tris = triangles; Log.NotYet("Sprite.OverrideGeometry (uv)"); }
    }
}
