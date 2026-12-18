using UnityEngine;
using System;
using System.Collections.Generic;
using System.IO;
using Kettle;
using Kettle.Compat;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace UnityEngine
{
    /// <summary>Base of all textures: size, sampling state, and the renderer's cache slot. <see cref="version"/> bumps
    /// when the pixels or the sampler state change.</summary>
    public partial class Texture : Object
    {
        protected int widthValue, heightValue;
        FilterMode filter = FilterMode.Bilinear;
        TextureWrapMode wrapU = TextureWrapMode.Repeat, wrapV = TextureWrapMode.Repeat, wrapW = TextureWrapMode.Repeat;
        int aniso = 1;
        float mipBias;
        /// <summary>Bumped when the pixels or the sampler state change (the renderer re-uploads / re-creates the sampler).</summary>
        public int version;
        /// <summary>Bumped only when the sampler state (filter, wrap, aniso, bias) changes.</summary>
        public int samplerVersion;
        /// <summary>The renderer's GPU-side cache for this texture.</summary>
        public object RendererData;

        public virtual int width { get => widthValue; set { widthValue = value; version++; } }
        public virtual int height { get => heightValue; set { heightValue = value; version++; } }
        public virtual TextureDimension dimension { get => TextureDimension.Tex2D; set { } }
        public virtual bool isReadable => true;
        public virtual int mipmapCount => 1;
        public virtual GraphicsFormat graphicsFormat => GraphicsFormat.R8G8B8A8_UNorm;
        public bool isDataSRGB => !IsLinear;
        internal virtual bool IsLinear => false;

        public FilterMode filterMode { get => filter; set { if (filter != value) { filter = value; SamplerChanged(); } } }
        public TextureWrapMode wrapMode { get => wrapU; set { if (wrapU != value || wrapV != value || wrapW != value) { wrapU = wrapV = wrapW = value; SamplerChanged(); } } }
        public TextureWrapMode wrapModeU { get => wrapU; set { if (wrapU != value) { wrapU = value; SamplerChanged(); } } }
        public TextureWrapMode wrapModeV { get => wrapV; set { if (wrapV != value) { wrapV = value; SamplerChanged(); } } }
        public TextureWrapMode wrapModeW { get => wrapW; set { if (wrapW != value) { wrapW = value; SamplerChanged(); } } }
        public int anisoLevel { get => aniso; set { if (aniso != value) { aniso = value; SamplerChanged(); } } }
        public float mipMapBias { get => mipBias; set { if (mipBias != value) { mipBias = value; SamplerChanged(); } } }
        void SamplerChanged() { samplerVersion++; version++; }
        public Vector2 texelSize => new Vector2(widthValue > 0 ? 1f / widthValue : 0, heightValue > 0 ? 1f / heightValue : 0);
        public uint updateCount => (uint)version;
        public void IncrementUpdateCount() => version++;
        public Hash128 imageContentsHash { get; set; }
        public IntPtr GetNativeTexturePtr() => IntPtr.Zero;

        public static int masterTextureLimit { get; set; }
        public static int globalMipmapLimit { get; set; }
        public static AnisotropicFiltering anisotropicFiltering { get; set; } = AnisotropicFiltering.Enable;
        public static bool allowThreadedTextureCreation { get; set; } = true;
        public static void SetGlobalAnisotropicFilteringLimits(int forcedMin, int globalMax) { }
    }

    /// <summary>A CPU-side 2D texture. 8-bit formats keep <see cref="Pixels32"/>, float/half formats keep <see cref="PixelsHDR"/>;
    /// row 0 is the bottom row (Unity's convention). Apply bumps <see cref="Texture.version"/> so the renderer re-uploads;
    /// <see cref="mipChainRequested"/> tells it to build mips.</summary>
    public sealed partial class Texture2D : Texture
    {
        TextureFormat fmt;
        bool mipChain;
        bool linearData;
        bool readable = true;
        /// <summary>RGBA8 pixels (8-bit formats), bottom row first. Null for HDR formats.</summary>
        public Color32[] Pixels32;
        /// <summary>RGBA float pixels (half/float formats), bottom row first. Null for 8-bit formats.</summary>
        public Color[] PixelsHDR;
        /// <summary>True when the texture asked for a mip chain; the renderer generates it on upload.</summary>
        public bool mipChainRequested => mipChain;

        public Texture2D(int width, int height) : this(width, height, TextureFormat.RGBA32, true, false) { }
        public Texture2D(int width, int height, TextureFormat textureFormat, bool mipChain) : this(width, height, textureFormat, mipChain, false) { }
        public Texture2D(int width, int height, TextureFormat textureFormat, bool mipChain, bool linear)
        {
            ObjectRegistry.Register(this);
            Init(width, height, textureFormat, mipChain, linear);
        }
        public Texture2D(int width, int height, TextureFormat textureFormat, bool mipChain, bool linear, bool createUninitialized)
            : this(width, height, textureFormat, mipChain, linear) { }
        public Texture2D(int width, int height, TextureFormat textureFormat, int mipCount, bool linear)
            : this(width, height, textureFormat, mipCount != 1, linear) { }
        public Texture2D(int width, int height, GraphicsFormat format, TextureCreationFlags flags)
            : this(width, height, FromGraphicsFormat(format), (flags & TextureCreationFlags.MipChain) != 0, !IsSRGB(format)) { }
        public Texture2D(int width, int height, DefaultFormat format, TextureCreationFlags flags)
            : this(width, height, format == DefaultFormat.HDR ? TextureFormat.RGBAHalf : TextureFormat.RGBA32, (flags & TextureCreationFlags.MipChain) != 0, false) { }

        void Init(int w, int h, TextureFormat f, bool mips, bool linear)
        {
            widthValue = Math.Max(1, w);
            heightValue = Math.Max(1, h);
            fmt = f;
            mipChain = mips;
            linearData = linear;
            int n = widthValue * heightValue;
            if (IsHdr(f)) { PixelsHDR = new Color[n]; Pixels32 = null; }
            else { Pixels32 = new Color32[n]; PixelsHDR = null; }
            version++;
        }

        internal static bool IsHdr(TextureFormat f) =>
            f == TextureFormat.RHalf || f == TextureFormat.RGHalf || f == TextureFormat.RGBAHalf || f == TextureFormat.RFloat
            || f == TextureFormat.RGFloat || f == TextureFormat.RGBAFloat || f == TextureFormat.RGB9e5Float || f == TextureFormat.BC6H
            || f == TextureFormat.R16 || f == TextureFormat.RGB48 || f == TextureFormat.RGBA64;
        static bool IsSRGB(GraphicsFormat f) => f.ToString().Contains("SRGB");
        static TextureFormat FromGraphicsFormat(GraphicsFormat f) => f switch
        {
            GraphicsFormat.R8_UNorm or GraphicsFormat.R8_SRGB => TextureFormat.R8,
            GraphicsFormat.R16_SFloat => TextureFormat.RHalf,
            GraphicsFormat.R16G16_SFloat => TextureFormat.RGHalf,
            GraphicsFormat.R16G16B16A16_SFloat => TextureFormat.RGBAHalf,
            GraphicsFormat.R32_SFloat => TextureFormat.RFloat,
            GraphicsFormat.R32G32_SFloat => TextureFormat.RGFloat,
            GraphicsFormat.R32G32B32A32_SFloat => TextureFormat.RGBAFloat,
            _ => TextureFormat.RGBA32,
        };

        public TextureFormat format => fmt;
        public override bool isReadable => readable;
        internal override bool IsLinear => linearData;
        public bool linear => linearData;
        public override int mipmapCount => mipChain ? 1 + (int)Math.Floor(Math.Log(Math.Max(widthValue, heightValue), 2)) : 1;
        public override GraphicsFormat graphicsFormat => fmt switch
        {
            TextureFormat.R8 or TextureFormat.Alpha8 => GraphicsFormat.R8_UNorm,
            TextureFormat.RHalf => GraphicsFormat.R16_SFloat,
            TextureFormat.RGHalf => GraphicsFormat.R16G16_SFloat,
            TextureFormat.RGBAHalf => GraphicsFormat.R16G16B16A16_SFloat,
            TextureFormat.RFloat => GraphicsFormat.R32_SFloat,
            TextureFormat.RGFloat => GraphicsFormat.R32G32_SFloat,
            TextureFormat.RGBAFloat => GraphicsFormat.R32G32B32A32_SFloat,
            _ => linearData ? GraphicsFormat.R8G8B8A8_UNorm : GraphicsFormat.R8G8B8A8_SRGB,
        };
        public override int width { get => widthValue; set => Log.NotYet("Texture2D.width (set)"); }
        public override int height { get => heightValue; set => Log.NotYet("Texture2D.height (set)"); }
        public bool alphaIsTransparency { get; set; }
        public int requestedMipmapLevel { get; set; }
        public bool streamingMipmaps => false;

        // ---- pixels ----
        public void SetPixel(int x, int y, Color c) => SetPixel(x, y, c, 0);
        public void SetPixel(int x, int y, Color c, int mipLevel)
        {
            if (x < 0 || y < 0 || x >= widthValue || y >= heightValue) return;
            int i = y * widthValue + x;
            if (Pixels32 != null) Pixels32[i] = c; else PixelsHDR[i] = c;
        }
        public Color GetPixel(int x, int y) => GetPixel(x, y, 0);
        public Color GetPixel(int x, int y, int mipLevel)
        {
            x = Wrap(x, widthValue, wrapModeU);
            y = Wrap(y, heightValue, wrapModeV);
            int i = y * widthValue + x;
            return Pixels32 != null ? (Color)Pixels32[i] : PixelsHDR[i];
        }
        static int Wrap(int v, int size, TextureWrapMode m)
        {
            if (m == TextureWrapMode.Clamp || m == TextureWrapMode.MirrorOnce) return v < 0 ? 0 : v >= size ? size - 1 : v;
            if (m == TextureWrapMode.Mirror)
            {
                int p = size * 2;
                v %= p; if (v < 0) v += p;
                return v < size ? v : p - 1 - v;
            }
            v %= size; return v < 0 ? v + size : v;
        }
        public Color GetPixelBilinear(float u, float v) => GetPixelBilinear(u, v, 0);
        public Color GetPixelBilinear(float u, float v, int mipLevel)
        {
            float x = u * widthValue - 0.5f, y = v * heightValue - 0.5f;
            int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
            float fx = x - x0, fy = y - y0;
            var a = GetPixel(x0, y0); var b = GetPixel(x0 + 1, y0);
            var c = GetPixel(x0, y0 + 1); var d = GetPixel(x0 + 1, y0 + 1);
            return Color.LerpUnclamped(Color.LerpUnclamped(a, b, fx), Color.LerpUnclamped(c, d, fx), fy);
        }
        public void SetPixels(Color[] colors) => SetPixels(colors, 0);
        public void SetPixels(Color[] colors, int miplevel) => SetPixels(0, 0, widthValue, heightValue, colors, miplevel);
        public void SetPixels(int x, int y, int blockWidth, int blockHeight, Color[] colors) => SetPixels(x, y, blockWidth, blockHeight, colors, 0);
        public void SetPixels(int x, int y, int blockWidth, int blockHeight, Color[] colors, int miplevel)
        {
            if (colors == null || miplevel != 0) return;
            for (int j = 0; j < blockHeight; j++)
                for (int i = 0; i < blockWidth; i++)
                {
                    int src = j * blockWidth + i;
                    if (src >= colors.Length) return;
                    SetPixel(x + i, y + j, colors[src]);
                }
        }
        public void SetPixels32(Color32[] colors) => SetPixels32(colors, 0);
        public void SetPixels32(Color32[] colors, int miplevel)
        {
            if (colors == null || miplevel != 0) return;
            if (Pixels32 != null) Array.Copy(colors, Pixels32, Math.Min(colors.Length, Pixels32.Length));
            else for (int i = 0; i < Math.Min(colors.Length, PixelsHDR.Length); i++) PixelsHDR[i] = colors[i];
        }
        public void SetPixels32(int x, int y, int blockWidth, int blockHeight, Color32[] colors) => SetPixels32(x, y, blockWidth, blockHeight, colors, 0);
        public void SetPixels32(int x, int y, int blockWidth, int blockHeight, Color32[] colors, int miplevel)
        {
            if (colors == null || miplevel != 0) return;
            for (int j = 0; j < blockHeight; j++)
                for (int i = 0; i < blockWidth; i++)
                {
                    int src = j * blockWidth + i;
                    if (src >= colors.Length) return;
                    int px = x + i, py = y + j;
                    if (px < 0 || py < 0 || px >= widthValue || py >= heightValue) continue;
                    if (Pixels32 != null) Pixels32[py * widthValue + px] = colors[src];
                    else PixelsHDR[py * widthValue + px] = colors[src];
                }
        }
        public Color[] GetPixels() => GetPixels(0);
        public Color[] GetPixels(int miplevel)
        {
            var r = new Color[widthValue * heightValue];
            if (Pixels32 != null) for (int i = 0; i < r.Length; i++) r[i] = Pixels32[i];
            else Array.Copy(PixelsHDR, r, r.Length);
            return r;
        }
        public Color[] GetPixels(int x, int y, int blockWidth, int blockHeight) => GetPixels(x, y, blockWidth, blockHeight, 0);
        public Color[] GetPixels(int x, int y, int blockWidth, int blockHeight, int miplevel)
        {
            var r = new Color[blockWidth * blockHeight];
            for (int j = 0; j < blockHeight; j++) for (int i = 0; i < blockWidth; i++) r[j * blockWidth + i] = GetPixel(x + i, y + j);
            return r;
        }
        public Color32[] GetPixels32() => GetPixels32(0);
        public Color32[] GetPixels32(int miplevel)
        {
            if (Pixels32 != null) return (Color32[])Pixels32.Clone();
            var r = new Color32[PixelsHDR.Length];
            for (int i = 0; i < r.Length; i++) r[i] = PixelsHDR[i];
            return r;
        }
        /// <summary>Live reload: takes another texture's size and pixels (the objects using this one see the change).</summary>
        internal void TakePixels(Texture2D o)
        {
            Init(o.widthValue, o.heightValue, o.fmt, o.mipChain, o.linearData);
            if (o.Pixels32 != null) Array.Copy(o.Pixels32, Pixels32, Pixels32.Length);
            else if (o.PixelsHDR != null) Array.Copy(o.PixelsHDR, PixelsHDR, PixelsHDR.Length);
            readable = o.readable;
            version++;
        }

        public void Apply() => Apply(true, false);
        public void Apply(bool updateMipmaps) => Apply(updateMipmaps, false);
        /// <summary>Marks the pixels changed. With makeNoLongerReadable the CPU copy is kept (the renderer still needs it to
        /// upload) but isReadable turns false; the renderer may drop it after uploading.</summary>
        public void Apply(bool updateMipmaps, bool makeNoLongerReadable)
        {
            version++;
            if (makeNoLongerReadable) readable = false;
        }
        public bool Reinitialize(int width, int height) => Reinitialize(width, height, fmt, mipChain);
        public bool Reinitialize(int width, int height, TextureFormat format, bool hasMipMap)
        {
            Init(width, height, format, hasMipMap, linearData);
            return true;
        }
        public bool Reinitialize(int width, int height, GraphicsFormat format, bool hasMipMap) => Reinitialize(width, height, FromGraphicsFormat(format), hasMipMap);
        [Obsolete] public bool Resize(int width, int height) => Reinitialize(width, height);
        [Obsolete] public bool Resize(int width, int height, TextureFormat format, bool hasMipMap) => Reinitialize(width, height, format, hasMipMap);

        public byte[] GetRawTextureData()
        {
            if (Pixels32 != null)
            {
                var b = new byte[Pixels32.Length * 4];
                for (int i = 0; i < Pixels32.Length; i++) { var c = Pixels32[i]; b[i * 4] = c.r; b[i * 4 + 1] = c.g; b[i * 4 + 2] = c.b; b[i * 4 + 3] = c.a; }
                return b;
            }
            var f = new byte[PixelsHDR.Length * 16];
            Buffer.BlockCopy(PixelsHDR, 0, f, 0, f.Length);
            return f;
        }
        /// <summary>Raw RGBA32 (or RGBAFloat for HDR formats) bytes, bottom row first.</summary>
        public void LoadRawTextureData(byte[] data)
        {
            if (data == null) return;
            if (Pixels32 != null)
            {
                int n = Math.Min(Pixels32.Length, data.Length / 4);
                for (int i = 0; i < n; i++) Pixels32[i] = new Color32(data[i * 4], data[i * 4 + 1], data[i * 4 + 2], data[i * 4 + 3]);
            }
            else Buffer.BlockCopy(data, 0, PixelsHDR, 0, Math.Min(data.Length, PixelsHDR.Length * 16));
        }

        /// <summary>Decodes a PNG/JPG/TGA/BMP (StbImageSharp) into this texture: RGBA32, size from the image, bottom row first.</summary>
        public bool LoadImage(byte[] data) => LoadImage(data, false);
        public bool LoadImage(byte[] data, bool markNonReadable)
        {
            if (data == null || data.Length == 0) return false;
            StbImageSharp.ImageResult img;
            try { img = StbImageSharp.ImageResult.FromMemory(data, StbImageSharp.ColorComponents.RedGreenBlueAlpha); }
            catch (Exception e) { Log.Warn("Texture2D.LoadImage: " + e.Message); return false; }
            Init(img.Width, img.Height, TextureFormat.RGBA32, mipChain, linearData);
            var src = img.Data;
            int w = img.Width, h = img.Height;
            for (int y = 0; y < h; y++)
            {
                int srcRow = (h - 1 - y) * w * 4, dst = y * w;
                for (int x = 0; x < w; x++)
                {
                    int s = srcRow + x * 4;
                    Pixels32[dst + x] = new Color32(src[s], src[s + 1], src[s + 2], src[s + 3]);
                }
            }
            readable = !markNonReadable;
            version++;
            return true;
        }

        byte[] TopDownRgba()
        {
            int w = widthValue, h = heightValue;
            var b = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    Color32 c = Pixels32 != null ? Pixels32[y * w + x] : (Color32)PixelsHDR[y * w + x];
                    int d = ((h - 1 - y) * w + x) * 4;
                    b[d] = c.r; b[d + 1] = c.g; b[d + 2] = c.b; b[d + 3] = c.a;
                }
            return b;
        }
        public byte[] EncodeToPNG()
        {
            using var ms = new MemoryStream();
            new StbImageWriteSharp.ImageWriter().WritePng(TopDownRgba(), widthValue, heightValue, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha, ms);
            return ms.ToArray();
        }
        public byte[] EncodeToJPG() => EncodeToJPG(75);
        public byte[] EncodeToJPG(int quality)
        {
            using var ms = new MemoryStream();
            new StbImageWriteSharp.ImageWriter().WriteJpg(TopDownRgba(), widthValue, heightValue, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha, ms, quality);
            return ms.ToArray();
        }
        public byte[] EncodeToTGA()
        {
            using var ms = new MemoryStream();
            new StbImageWriteSharp.ImageWriter().WriteTga(TopDownRgba(), widthValue, heightValue, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha, ms);
            return ms.ToArray();
        }

        /// <summary>Copies pixels from the active RenderTexture. The renderer installs <see cref="ReadPixelsHook"/>.</summary>
        public void ReadPixels(Rect source, int destX, int destY) => ReadPixels(source, destX, destY, true);
        public void ReadPixels(Rect source, int destX, int destY, bool recalculateMipMaps)
        {
            if (ReadPixelsHook != null) ReadPixelsHook(this, RenderTexture.active, source, destX, destY);
            else Log.NotYet("Texture2D.ReadPixels");
        }
        /// <summary>(target, source (null = back buffer), rect, destX, destY): set by the renderer.</summary>
        public static Action<Texture2D, RenderTexture, Rect, int, int> ReadPixelsHook;

        public void Compress(bool highQuality) { }
        public Rect[] PackTextures(Texture2D[] textures, int padding) { Log.NotYet("Texture2D.PackTextures"); return new Rect[textures?.Length ?? 0]; }

        // ---- built-in textures ----
        static Texture2D white, black, gray, normal, red, linearGray;
        static Texture2D Solid(ref Texture2D cache, string name, Color32 c)
        {
            if (cache != null) return cache;
            var t = new Texture2D(4, 4, TextureFormat.RGBA32, false) { name = name, hideFlags = HideFlags.HideAndDontSave };
            for (int i = 0; i < t.Pixels32.Length; i++) t.Pixels32[i] = c;
            t.Apply(false, true);
            return cache = t;
        }
        public static Texture2D whiteTexture => Solid(ref white, "UnityWhite", new Color32(255, 255, 255, 255));
        public static Texture2D blackTexture => Solid(ref black, "UnityBlack", new Color32(0, 0, 0, 255));
        public static Texture2D grayTexture => Solid(ref gray, "UnityGrey", new Color32(128, 128, 128, 255));
        public static Texture2D linearGrayTexture => Solid(ref linearGray, "UnityLinearGrey", new Color32(188, 188, 188, 255));
        public static Texture2D normalTexture => Solid(ref normal, "UnityNormalMap", new Color32(128, 128, 255, 255));
        public static Texture2D redTexture => Solid(ref red, "UnityRed", new Color32(255, 0, 0, 255));
    }

    public static class ImageConversion
    {
        public static bool LoadImage(this Texture2D tex, byte[] data, bool markNonReadable) => tex.LoadImage(data, markNonReadable);
        public static bool LoadImage(this Texture2D tex, byte[] data) => tex.LoadImage(data, false);
        public static byte[] EncodeToPNG(this Texture2D tex) => tex.EncodeToPNG();
        public static byte[] EncodeToJPG(this Texture2D tex) => tex.EncodeToJPG();
        public static byte[] EncodeToJPG(this Texture2D tex, int quality) => tex.EncodeToJPG(quality);
        public static byte[] EncodeToTGA(this Texture2D tex) => tex.EncodeToTGA();
    }

    public struct Hash128 : IEquatable<Hash128>, IComparable<Hash128>
    {
        public ulong u64_0, u64_1;
        public Hash128(ulong a, ulong b) { u64_0 = a; u64_1 = b; }
        public bool isValid => u64_0 != 0 || u64_1 != 0;
        public static Hash128 Compute(string data)
        {
            ulong h1 = 14695981039346656037UL, h2 = 1099511628211UL;
            if (data != null) foreach (char c in data) { h1 = (h1 ^ c) * 1099511628211UL; h2 = (h2 + c) * 6364136223846793005UL + 1442695040888963407UL; }
            return new Hash128(h1, h2);
        }
        public void Append(string data) { var o = Compute(data); u64_0 = u64_0 * 31 ^ o.u64_0; u64_1 = u64_1 * 31 ^ o.u64_1; }
        public void Append(int data) => Append(data.ToString());
        public void Append(float data) => Append(data.ToString("R"));
        public bool Equals(Hash128 o) => u64_0 == o.u64_0 && u64_1 == o.u64_1;
        public override bool Equals(object o) => o is Hash128 h && Equals(h);
        public override int GetHashCode() => (u64_0 ^ u64_1).GetHashCode();
        public int CompareTo(Hash128 o) => u64_0 != o.u64_0 ? u64_0.CompareTo(o.u64_0) : u64_1.CompareTo(o.u64_1);
        public static bool operator ==(Hash128 a, Hash128 b) => a.Equals(b);
        public static bool operator !=(Hash128 a, Hash128 b) => !a.Equals(b);
        public override string ToString() => u64_0.ToString("x16") + u64_1.ToString("x16");
    }
}
