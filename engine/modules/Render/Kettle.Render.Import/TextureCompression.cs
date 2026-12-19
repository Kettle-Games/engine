using System.Numerics;
using BCnEncoder.Encoder;
using BCnEncoder.Shared;

namespace Kettle.Render.Import;

/// <summary>Compresses cooked textures for a target's GPUs: BC7 (colour and data) and BC5 (normal maps) for "bc"
/// targets (desktop), ASTC 4×4 for "astc" targets (phones, Quest). Any other family, and any texture whose size isn't a
/// multiple of 4, stays RGBA8. BC comes from BCnEncoder.Net (MIT); ASTC from <see cref="AstcEncoder"/>.</summary>
public static class TextureCompression
{
    /// <summary>The texture families that compress (<c>TargetProfile.Textures</c>).</summary>
    public static bool Compresses(string family) => family is "bc" or "astc";

    public static TextureData Compress(TextureData t, string family, bool normalMap = false)
    {
        if (t.Encoding != TextureEncoding.Rgba8 || !Compresses(family) || t.Width % 4 != 0 || t.Height % 4 != 0) return t;
        var encoding = family == "astc" ? TextureEncoding.Astc4x4 : normalMap ? TextureEncoding.Bc5 : TextureEncoding.Bc7;
        // normal maps hold vectors, not colours: never sRGB once compressed
        var o = new TextureData { Name = t.Name, Width = t.Width, Height = t.Height, Srgb = t.Srgb && !normalMap, Encoding = encoding };
        for (int l = 0; l < t.Levels.Count; l++)
        {
            int w = Math.Max(1, t.Width >> l), h = Math.Max(1, t.Height >> l);
            o.Levels.Add(encoding == TextureEncoding.Astc4x4 ? AstcEncoder.Encode(t.Levels[l], w, h) : Bc(t.Levels[l], w, h, encoding));
        }
        return o;
    }

    static byte[] Bc(byte[] rgba, int w, int h, TextureEncoding encoding)
    {
        // levels below a block (2×2, 1×1) are padded into one block by repeating their edge texels
        if (w < 4 || h < 4) { rgba = Pad(rgba, w, h); w = Math.Max(4, w); h = Math.Max(4, h); }
        var encoder = new BcEncoder();
        encoder.OutputOptions.GenerateMipMaps = false;
        encoder.OutputOptions.Quality = CompressionQuality.Balanced;
        encoder.OutputOptions.Format = encoding == TextureEncoding.Bc5 ? CompressionFormat.Bc5 : CompressionFormat.Bc7;
        return encoder.EncodeToRawBytes(rgba, w, h, PixelFormat.Rgba32)[0];
    }

    internal static byte[] Pad(byte[] rgba, int w, int h)
    {
        int pw = Math.Max(4, w), ph = Math.Max(4, h);
        var o = new byte[pw * ph * 4];
        for (int y = 0; y < ph; y++)
            for (int x = 0; x < pw; x++)
                rgba.AsSpan((Math.Min(y, h - 1) * w + Math.Min(x, w - 1)) * 4, 4).CopyTo(o.AsSpan((y * pw + x) * 4, 4));
        return o;
    }

    /// <summary>A model's textures compressed for <paramref name="family"/>; normal-map textures (any material's
    /// normal texture) become BC5 on "bc" targets.</summary>
    public static ModelData Compress(ModelData m, string family)
    {
        if (!Compresses(family)) return m;
        var normals = new HashSet<int>();
        foreach (var mat in m.Materials) if (mat.NormalTexture >= 0) normals.Add(mat.NormalTexture);
        for (int i = 0; i < m.Textures.Count; i++) m.Textures[i] = Compress(m.Textures[i], family, normals.Contains(i));
        return m;
    }
}

/// <summary>A small ASTC 4×4 encoder (LDR), written from Khronos' Data Format Specification. Each block is one
/// partition with direct endpoints at 8 bits: opaque blocks use RGB endpoints and 3-bit weights (8 steps), blocks with
/// alpha use RGBA endpoints and 2-bit weights. Endpoints come from the block's principal axis, refined by least
/// squares. Quality sits near BC7's simpler modes, well enough for the uncompressed look to hold.</summary>
public static class AstcEncoder
{
    public static byte[] Encode(byte[] rgba, int w, int h)
    {
        int bw = (w + 3) / 4, bh = (h + 3) / 4;
        var o = new byte[bw * bh * 16];
        Parallel.For(0, bh, by =>
        {
            Span<byte> px = stackalloc byte[64];
            for (int bx = 0; bx < bw; bx++)
            {
                for (int y = 0; y < 4; y++)
                    for (int x = 0; x < 4; x++)
                    {
                        int sx = Math.Min(w - 1, bx * 4 + x), sy = Math.Min(h - 1, by * 4 + y);
                        rgba.AsSpan((sy * w + sx) * 4, 4).CopyTo(px.Slice((y * 4 + x) * 4, 4));
                    }
                Block(px, o.AsSpan((by * bw + bx) * 16, 16));
            }
        });
        return o;
    }

    /// <summary>One 4×4 block of RGBA8 texels into 16 bytes.</summary>
    public static void Block(ReadOnlySpan<byte> px, Span<byte> dst)
    {
        bool alpha = false;
        for (int i = 0; i < 16; i++) if (px[i * 4 + 3] != 255) { alpha = true; break; }
        int channels = alpha ? 4 : 3, wbits = alpha ? 2 : 3;

        Span<float> p = stackalloc float[64];
        for (int i = 0; i < 64; i++) p[i] = px[i];
        // principal axis by power iteration on the covariance
        Span<float> mean = stackalloc float[4], axis = stackalloc float[4];
        for (int c = 0; c < channels; c++) { float s = 0; for (int i = 0; i < 16; i++) s += p[i * 4 + c]; mean[c] = s / 16; }
        Span<float> cov = stackalloc float[16];
        for (int i = 0; i < 16; i++)
            for (int a = 0; a < channels; a++)
                for (int b = 0; b < channels; b++)
                    cov[a * 4 + b] += (p[i * 4 + a] - mean[a]) * (p[i * 4 + b] - mean[b]);
        for (int c = 0; c < channels; c++) axis[c] = 1;
        Span<float> n = stackalloc float[4];
        for (int it = 0; it < 8; it++)
        {
            n.Clear();
            float len = 0;
            for (int a = 0; a < channels; a++) { for (int b = 0; b < channels; b++) n[a] += cov[a * 4 + b] * axis[b]; len += n[a] * n[a]; }
            if (len < 1e-12f) break;
            len = MathF.Sqrt(len);
            for (int a = 0; a < channels; a++) axis[a] = n[a] / len;
        }
        float tmin = float.MaxValue, tmax = float.MinValue;
        for (int i = 0; i < 16; i++)
        {
            float t = 0;
            for (int c = 0; c < channels; c++) t += (p[i * 4 + c] - mean[c]) * axis[c];
            tmin = MathF.Min(tmin, t); tmax = MathF.Max(tmax, t);
        }
        Span<int> e0 = stackalloc int[4], e1 = stackalloc int[4], best0 = stackalloc int[4], best1 = stackalloc int[4];
        Span<int> q = stackalloc int[16], bestQ = stackalloc int[16];
        for (int c = 0; c < 4; c++)
        {
            e0[c] = c < channels ? Q(mean[c] + tmin * axis[c]) : 255;
            e1[c] = c < channels ? Q(mean[c] + tmax * axis[c]) : 255;
        }
        long bestErr = long.MaxValue;
        Span<float> ax = stackalloc float[4], bx = stackalloc float[4];
        for (int pass = 0; pass < 3; pass++)
        {
            Order(e0, e1, channels);
            long err = Pick(px, e0, e1, channels, wbits, q);
            if (err < bestErr) { bestErr = err; e0.CopyTo(best0); e1.CopyTo(best1); q.CopyTo(bestQ); }
            if (err == 0) break;
            // least squares: the endpoints that best fit these weights
            float aa = 0, ab = 0, bb = 0;
            ax.Clear(); bx.Clear();
            for (int i = 0; i < 16; i++)
            {
                float wt = TextureDecode.AstcWeight(q[i], wbits) / 64f, a = 1 - wt;
                aa += a * a; ab += a * wt; bb += wt * wt;
                for (int c = 0; c < channels; c++) { ax[c] += a * p[i * 4 + c]; bx[c] += wt * p[i * 4 + c]; }
            }
            float det = aa * bb - ab * ab;
            if (MathF.Abs(det) < 1e-6f) break;
            for (int c = 0; c < channels; c++)
            {
                e0[c] = Q((ax[c] * bb - bx[c] * ab) / det);
                e1[c] = Q((bx[c] * aa - ax[c] * ab) / det);
            }
        }

        // pack: block mode, one partition, endpoint mode, endpoints from bit 17, weights from bit 127 down
        UInt128 bits = (UInt128)(uint)(alpha ? TextureDecode.AstcMode2Bit : TextureDecode.AstcMode3Bit);
        bits |= (UInt128)(uint)(alpha ? TextureDecode.AstcRgba : TextureDecode.AstcRgb) << 13;
        int at = 17;
        for (int c = 0; c < channels; c++)
        {
            bits |= (UInt128)(uint)best0[c] << at; at += 8;
            bits |= (UInt128)(uint)best1[c] << at; at += 8;
        }
        for (int i = 0; i < 16; i++)
            for (int k = 0; k < wbits; k++)
                if ((bestQ[i] >> k & 1) != 0) bits |= UInt128.One << (127 - (i * wbits + k));
        BitConverter.TryWriteBytes(dst, (ulong)bits);
        BitConverter.TryWriteBytes(dst[8..], (ulong)(bits >> 64));
    }

    static int Q(float v) => Math.Clamp((int)MathF.Round(v), 0, 255);

    /// <summary>Direct endpoint modes swap to blue contraction when the second endpoint's RGB sum is the smaller: keep
    /// it the larger (or equal) so decoders read the endpoints as written.</summary>
    static void Order(Span<int> e0, Span<int> e1, int channels)
    {
        if (e1[0] + e1[1] + e1[2] >= e0[0] + e0[1] + e0[2]) return;
        for (int c = 0; c < 4; c++) (e0[c], e1[c]) = (e1[c], e0[c]);
    }

    /// <summary>The nearest weight for every texel; returns the block's squared error.</summary>
    static long Pick(ReadOnlySpan<byte> px, ReadOnlySpan<int> e0, ReadOnlySpan<int> e1, int channels, int wbits, Span<int> q)
    {
        long total = 0;
        int steps = 1 << wbits;
        for (int i = 0; i < 16; i++)
        {
            long best = long.MaxValue;
            for (int s = 0; s < steps; s++)
            {
                int w = TextureDecode.AstcWeight(s, wbits);
                long err = 0;
                for (int c = 0; c < channels; c++)
                {
                    int v = (((64 - w) * e0[c] * 257 + w * e1[c] * 257 + 32) >> 6) >> 8;
                    int d = v - px[i * 4 + c];
                    err += d * d;
                }
                if (err < best) { best = err; q[i] = s; }
            }
            total += best;
        }
        return total;
    }
}
