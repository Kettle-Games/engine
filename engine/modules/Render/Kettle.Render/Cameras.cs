namespace Kettle.Render;

/// <summary>Unity's RenderTextureFormat. Kettle draws every camera picture as 8-bit sRGB colour whatever is asked
/// (tone mapped, as the screen gets it); the format is kept for scripts.</summary>
public enum RenderTextureFormat
{
    ARGB32 = 0, Depth = 1, ARGBHalf = 2, Shadowmap = 3, RGB565 = 4, ARGB4444 = 5, ARGB1555 = 6, Default = 7,
    ARGB2101010 = 8, DefaultHDR = 9, ARGB64 = 10, ARGBFloat = 11, RGFloat = 12, RGHalf = 13, RFloat = 14, RHalf = 15,
    R8 = 16, ARGBInt = 17, RGInt = 18, RInt = 19, BGRA32 = 20, RGB111110Float = 22, RG32 = 23, RGBAUShort = 24,
    RG16 = 25, BGRA10101010_XR = 26, BGR101010_XR = 27, R16 = 28,
}

/// <summary>Unity's RenderTextureReadWrite (kept: camera pictures are sRGB).</summary>
public enum RenderTextureReadWrite { Default, Linear, sRGB }

/// <summary>
/// A picture a camera draws into (Unity's RenderTexture): set it as a <see cref="Camera.targetTexture"/> and the
/// camera draws there, every frame, instead of to the screen. It is made on the GPU the first time a camera draws to
/// it (or by <see cref="Create"/>) and let go by <see cref="Release"/>; its size is fixed once made, as in Unity.
/// </summary>
public sealed class RenderTexture : Texture
{
    int w, h;
    public int depth;
    public readonly RenderTextureFormat format;
    public int antiAliasing = 1;
    public bool useMipMap, autoGenerateMips = true, enableRandomWrite;
    internal bool created;
    /// <summary>Bumped each time a camera draws into it.</summary>
    public int updateCount { get; internal set; }

    public RenderTexture(int width, int height, int depth) : this(width, height, depth, RenderTextureFormat.Default) { }
    public RenderTexture(int width, int height, int depth, RenderTextureFormat format) : this(width, height, depth, format, RenderTextureReadWrite.Default) { }
    public RenderTexture(int width, int height, int depth, RenderTextureFormat format, RenderTextureReadWrite readWrite)
    {
        if (width <= 0 || height <= 0) throw new ArgumentException($"a render texture of {width}×{height}");
        w = width; h = height; this.depth = depth; this.format = format;
    }
    public RenderTexture(RenderTexture source) : this(source.w, source.h, source.depth, source.format) { }

    public override int width => w;
    public override int height => h;

    public bool Create() { created = true; return true; }
    public bool IsCreated() => created;
    /// <summary>Lets the GPU picture go (the renderer frees it before its next frame); drawing to it again makes it anew.</summary>
    public void Release() => created = false;
    public void DiscardContents() { }

    /// <summary>What a renderer made of it: for renderers only.</summary>
    internal object gpu;
    /// <summary>The GPU picture its camera last drew (8-bit sRGB, rows top to bottom; null before the first frame and
    /// after <see cref="Release"/>): for the game UI's RawImage and other drawers.</summary>
    public Kettle.Platform.GpuTexture gpuTexture => gpu as Kettle.Platform.GpuTexture;

    protected override Object Copy() => new RenderTexture(this) { name = name };

    /// <summary>Unity's active render texture: kept for scripts (Kettle's ReadPixels reads no GPU picture).</summary>
    public static RenderTexture active { get; set; }

    // temporary textures, reused by size and format
    static readonly List<RenderTexture> pool = new();
    public static RenderTexture GetTemporary(int width, int height, int depthBuffer = 0, RenderTextureFormat format = RenderTextureFormat.Default)
    {
        for (int i = 0; i < pool.Count; i++)
        {
            var t = pool[i];
            if (t.w == width && t.h == height && t.depth == depthBuffer && t.format == format) { pool.RemoveAt(i); return t; }
        }
        return new RenderTexture(width, height, depthBuffer, format) { name = "TempBuffer" };
    }
    public static void ReleaseTemporary(RenderTexture temp) { if (temp != null && !pool.Contains(temp)) pool.Add(temp); }
}

/// <summary>URP's camera kinds: a base camera draws the picture; an overlay camera in a base camera's
/// <see cref="UniversalAdditionalCameraData.cameraStack"/> draws on top of it, its own depth cleared.</summary>
public enum CameraRenderType { Base, Overlay }

/// <summary>URP's per-camera settings: its kind and, for a base camera, the overlay cameras stacked on it (drawn
/// in order, after the base camera's scene, nearer than everything it drew).</summary>
public sealed class UniversalAdditionalCameraData : Behaviour
{
    public CameraRenderType renderType = CameraRenderType.Base;
    /// <summary>Kept for scripts: the volumes' effects apply to the whole picture, overlays included.</summary>
    public bool renderPostProcessing = true;
    public bool renderShadows = true;
    /// <summary>Kept for scripts: depth and the opaque picture are always made when an effect needs them.</summary>
    public bool requiresDepthTexture, requiresColorTexture;
    /// <summary>Kept for scripts: Kettle's anti-aliasing is temporal, set by the quality level.</summary>
    public AntialiasingMode antialiasing = AntialiasingMode.None;
    public AntialiasingQuality antialiasingQuality = AntialiasingQuality.High;
    /// <summary>The overlay cameras drawn on top, in order (live only: lists of references aren't saved).</summary>
    [NonSerialized] public List<Camera> cameraStack = new();
}

public enum AntialiasingMode { None, FastApproximateAntialiasing, SubpixelMorphologicalAntiAliasing, TemporalAntiAliasing }
public enum AntialiasingQuality { Low, Medium, High }

public static class CameraExtensions
{
    /// <summary>URP's settings for this camera, added the first time they're asked for (as URP does).</summary>
    public static UniversalAdditionalCameraData GetUniversalAdditionalCameraData(this Camera camera)
        => camera.Data ?? camera.entity.AddComponent<UniversalAdditionalCameraData>();
}

/// <summary>Unity's SystemInfo questions about render formats (Kettle.Core's SystemInfo is extended here, where the
/// formats live).</summary>
public static class RenderSystemInfo
{
    extension(SystemInfo)
    {
        /// <summary>Every format a RenderTexture can name is drawn (as 8-bit sRGB, see notes/render.md).</summary>
        public static bool SupportsRenderTextureFormat(RenderTextureFormat format) => true;
        public static bool SupportsTextureFormat(TextureFormat format) => true;
        public static bool supportsInstancing => true;
        public static int maxTextureSize => 16384;
    }
}
