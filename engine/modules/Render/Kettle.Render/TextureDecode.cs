namespace Kettle.Render;

/// <summary>Turns compressed texture blocks back into RGBA8 on the CPU: what a GPU without the cooked format gets
/// (load time only). BC7 and BC5 are decoded in full, from the format descriptions in Khronos' Data Format
/// Specification; ASTC only in the block modes Kettle's own encoder writes. The BC7 partition and anchor tables are
/// the specification's (dumped from BCnEncoder.Net, MIT; see THIRD_PARTY.md).</summary>
public static class TextureDecode
{
    /// <summary>The same texture with every level as RGBA8 pixels (itself when it already is).</summary>
    public static TextureData ToRgba8(TextureData t)
    {
        if (t.Encoding == TextureEncoding.Rgba8) return t;
        var o = new TextureData { Name = t.Name, Width = t.Width, Height = t.Height, Srgb = t.Srgb };
        for (int l = 0; l < t.Levels.Count; l++)
        {
            int w = Math.Max(1, t.Width >> l), h = Math.Max(1, t.Height >> l);
            o.Levels.Add(Level(t.Levels[l], w, h, t.Encoding));
        }
        return o;
    }

    /// <summary>One level of w×h texels from its 4×4 blocks.</summary>
    public static byte[] Level(ReadOnlySpan<byte> blocks, int w, int h, TextureEncoding encoding)
    {
        var rgba = new byte[w * h * 4];
        Span<byte> block = stackalloc byte[64];
        int bw = (w + 3) / 4, bh = (h + 3) / 4;
        for (int by = 0; by < bh; by++)
            for (int bx = 0; bx < bw; bx++)
            {
                var src = blocks.Slice((by * bw + bx) * 16, 16);
                switch (encoding)
                {
                    case TextureEncoding.Bc7: Bc7(src, block); break;
                    case TextureEncoding.Bc5: Bc5(src, block); break;
                    case TextureEncoding.Astc4x4: Astc(src, block); break;
                    default: throw new ArgumentException($"{encoding} isn't a block format");
                }
                for (int y = 0; y < 4; y++)
                    for (int x = 0; x < 4; x++)
                    {
                        int px = bx * 4 + x, py = by * 4 + y;
                        if (px < w && py < h) block.Slice((y * 4 + x) * 4, 4).CopyTo(rgba.AsSpan((py * w + px) * 4, 4));
                    }
            }
        return rgba;
    }

    // ---- BC5: two BC4 blocks (red, green); blue samples as 0, alpha as 1 ----

    public static void Bc5(ReadOnlySpan<byte> src, Span<byte> rgba)
    {
        Span<byte> r = stackalloc byte[16], g = stackalloc byte[16];
        Bc4(src[..8], r); Bc4(src.Slice(8, 8), g);
        for (int i = 0; i < 16; i++) { rgba[i * 4] = r[i]; rgba[i * 4 + 1] = g[i]; rgba[i * 4 + 2] = 0; rgba[i * 4 + 3] = 255; }
    }

    static void Bc4(ReadOnlySpan<byte> s, Span<byte> o)
    {
        int e0 = s[0], e1 = s[1];
        Span<byte> pal = stackalloc byte[8];
        pal[0] = (byte)e0; pal[1] = (byte)e1;
        if (e0 > e1) for (int i = 2; i < 8; i++) pal[i] = (byte)(((8 - i) * e0 + (i - 1) * e1 + 3) / 7);
        else { for (int i = 2; i < 6; i++) pal[i] = (byte)(((6 - i) * e0 + (i - 1) * e1 + 2) / 5); pal[6] = 0; pal[7] = 255; }
        ulong bits = 0;
        for (int i = 0; i < 6; i++) bits |= (ulong)s[2 + i] << (8 * i);
        for (int i = 0; i < 16; i++) o[i] = pal[(int)(bits >> (3 * i)) & 7];
    }

    // ---- BC7 ----

    struct Bits
    {
        ulong lo, hi; int at;
        public Bits(ReadOnlySpan<byte> s) { lo = BitConverter.ToUInt64(s); hi = BitConverter.ToUInt64(s[8..]); at = 0; }
        public int Read(int n)
        {
            int v = 0;
            for (int i = 0; i < n; i++, at++) v |= (int)((at < 64 ? lo >> at : hi >> (at - 64)) & 1) << i;
            return v;
        }
    }

    // per mode: subsets, partition bits, rotation bits, index-selection bit, colour bits, alpha bits,
    // per-endpoint p-bits, shared p-bits, index bits, second index bits
    static readonly byte[,] Modes =
    {
        { 3, 4, 0, 0, 4, 0, 1, 0, 3, 0 }, { 2, 6, 0, 0, 6, 0, 0, 1, 3, 0 }, { 3, 6, 0, 0, 5, 0, 0, 0, 2, 0 },
        { 2, 6, 0, 0, 7, 0, 1, 0, 2, 0 }, { 1, 0, 2, 1, 5, 6, 0, 0, 2, 3 }, { 1, 0, 2, 0, 7, 8, 0, 0, 2, 2 },
        { 1, 0, 0, 0, 7, 7, 1, 0, 4, 0 }, { 2, 6, 0, 0, 5, 5, 1, 0, 2, 0 },
    };
    static readonly byte[] W2 = { 0, 21, 43, 64 }, W3 = { 0, 9, 18, 27, 37, 46, 55, 64 }, W4 = { 0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64 };
    const string Partitions2 = "0011001100110011000100010001000101110111011101110001001100110111000000010001001100110111011111110001001101111111000000010011011100000000000100110011011111111111000000010111111100000000000101110001011111111111000000001111111100001111111111110000000000001111000010001110111101110001000000000000000010001110011100110001000000110001000000000000100011001110000000001000110001110011001100010011000100010000000010001000110001100110011001100011011001101100000101111110100000001111111100000111000110001110001110011001110001010101010101010000111100001111010110100101101000110011110011000011110000111100010101011010101001101001011010010101101010100101011100111100111000010011110010000011001001001100001110111101110001101001100101100011110011000011011001101001100100000110011000000100111001000000001001110010000000000010011100100000010011100100011011001001001100110110110010010110001110011100001110011100011001101100110010010110001100111001011111101000000100011000111001110000111100110011001100111111000000100010111011100100010001110111";
    const string Partitions3 = "0011001102212222000100112211222100002001221122110222002200110111000000001122112200110011002200220022002211111111001100112211221100000000111122220000111111112222000011112222222200120012001200120112011201120112012201220122012200110112112212220011200122002220000100110112112201110011200122000000112211221122002200220022111101110111022202220001000122212221000000110122012200001100221022100122012200110000001200121122222201101221122101100000011012211221002211021102002201100110200222220011012201220011000020002211222100000002112212220222002200120011001100120022022201200120012001200000111122220000012012012012012001202012120101200011220011220011001111222200001101010101222222220000000021212121002211220022112200220011002200110220122102201221010122222222010100002121212121210101010101012222022201110222011100021112000211120000211221122112022201110111022200021112111200020110011001102222000000002112211201100110222222220022001100110022002211221122002200000000000021120002000100020001022212220222122201012222222222220111201122012220";
    static readonly byte[] Anchor2 = { 15,15,15,15,15,15,15,15,15,15,15,15,15,15,15,15,15,2,8,2,2,8,8,15,2,8,2,2,8,8,2,2,15,15,6,8,2,8,15,15,2,8,2,2,2,15,15,6,6,2,6,8,15,15,2,2,15,15,15,15,15,2,2,15 };
    static readonly byte[] Anchor3a = { 3,3,15,15,8,3,15,15,8,8,6,6,6,5,3,3,3,3,8,15,3,3,6,10,5,8,8,6,8,5,15,15,8,15,3,5,6,10,8,15,15,3,15,5,15,15,15,15,3,15,5,5,5,8,5,10,5,10,8,13,15,12,3,3 };
    static readonly byte[] Anchor3b = { 15,8,8,3,15,15,3,8,15,15,15,15,15,15,15,8,15,8,15,3,15,8,15,8,3,15,6,10,15,15,10,8,15,3,15,10,10,8,9,10,6,15,8,15,3,6,6,8,15,3,15,15,15,15,15,15,15,15,15,15,3,15,15,8 };

    public static void Bc7(ReadOnlySpan<byte> src, Span<byte> rgba)
    {
        int mode = 0;
        while (mode < 8 && (src[mode >> 3] >> (mode & 7) & 1) == 0) mode++;
        if (mode == 8) { rgba[..64].Clear(); return; }
        var b = new Bits(src);
        b.Read(mode + 1);
        int ns = Modes[mode, 0], partition = b.Read(Modes[mode, 1]), rotation = b.Read(Modes[mode, 2]), isb = b.Read(Modes[mode, 3]);
        int cb = Modes[mode, 4], ab = Modes[mode, 5], epb = Modes[mode, 6], spb = Modes[mode, 7], ib = Modes[mode, 8], ib2 = Modes[mode, 9];
        Span<int> e = stackalloc int[6 * 4];   // endpoint (subset*2 + 0/1) × channel
        for (int c = 0; c < 3; c++)
            for (int i = 0; i < ns * 2; i++) e[i * 4 + c] = b.Read(cb);
        for (int i = 0; i < ns * 2; i++) e[i * 4 + 3] = ab > 0 ? b.Read(ab) : 255;
        int cbits = cb, abits = ab;
        if (epb != 0)
        {
            for (int i = 0; i < ns * 2; i++) { int p = b.Read(1); for (int c = 0; c < 4; c++) if (c < 3 || ab > 0) e[i * 4 + c] = e[i * 4 + c] << 1 | p; }
            cbits++; if (ab > 0) abits++;
        }
        else if (spb != 0)
        {
            for (int s = 0; s < ns; s++) { int p = b.Read(1); for (int k = 0; k < 2; k++) for (int c = 0; c < 3; c++) e[(s * 2 + k) * 4 + c] = e[(s * 2 + k) * 4 + c] << 1 | p; }
            cbits++;
        }
        for (int i = 0; i < ns * 2; i++)
        {
            for (int c = 0; c < 3; c++) e[i * 4 + c] = Expand(e[i * 4 + c], cbits);
            if (ab > 0) e[i * 4 + 3] = Expand(e[i * 4 + 3], abits);
        }
        Span<byte> subset = stackalloc byte[16];
        for (int i = 0; i < 16; i++) subset[i] = (byte)(ns == 2 ? Partitions2[partition * 16 + i] - '0' : ns == 3 ? Partitions3[partition * 16 + i] - '0' : 0);
        bool Anchor(int i) => i == 0 || ns == 2 && i == Anchor2[partition] || ns == 3 && (i == Anchor3a[partition] || i == Anchor3b[partition]);
        Span<int> idx = stackalloc int[16], idx2 = stackalloc int[16];
        for (int i = 0; i < 16; i++) idx[i] = b.Read(Anchor(i) ? ib - 1 : ib);
        if (ib2 > 0) for (int i = 0; i < 16; i++) idx2[i] = b.Read(i == 0 ? ib2 - 1 : ib2);
        for (int i = 0; i < 16; i++)
        {
            int s = subset[i];
            int ci = idx[i], cBits = ib, ai = ib2 > 0 ? idx2[i] : idx[i], aBits = ib2 > 0 ? ib2 : ib;
            if (isb == 1) { (ci, ai) = (ai, ci); (cBits, aBits) = (aBits, cBits); }
            int cw = Weight(ci, cBits), aw = Weight(ai, aBits);
            for (int c = 0; c < 4; c++)
            {
                int w = c == 3 ? aw : cw, e0 = e[(s * 2) * 4 + c], e1 = e[(s * 2 + 1) * 4 + c];
                rgba[i * 4 + c] = (byte)(((64 - w) * e0 + w * e1 + 32) >> 6);
            }
            if (rotation != 0) (rgba[i * 4 + 3], rgba[i * 4 + rotation - 1]) = (rgba[i * 4 + rotation - 1], rgba[i * 4 + 3]);
        }
    }

    static int Expand(int v, int bits) => bits >= 8 ? v : v << (8 - bits) | v >> (2 * bits - 8);
    static int Weight(int i, int bits) => bits == 2 ? W2[i] : bits == 3 ? W3[i] : W4[i];

    // ---- ASTC 4×4: the two block modes Kettle's encoder writes ----

    /// <summary>The block mode for a 4×4 weight grid of 3-bit weights (range 8), one plane.</summary>
    public const int AstcMode3Bit = 0x53;
    /// <summary>The block mode for a 4×4 weight grid of 2-bit weights (range 4), one plane.</summary>
    public const int AstcMode2Bit = 0x42;
    /// <summary>Colour endpoint modes: LDR RGB direct (6 values) and LDR RGBA direct (8 values).</summary>
    public const int AstcRgb = 8, AstcRgba = 12;

    public static void Astc(ReadOnlySpan<byte> src, Span<byte> rgba)
    {
        var b = new Bits(src);
        int mode = b.Read(11), parts = b.Read(2), cem = b.Read(4);
        int wbits = mode == AstcMode3Bit ? 3 : mode == AstcMode2Bit ? 2 : 0;
        if (wbits == 0 || parts != 0 || cem != AstcRgb && cem != AstcRgba)
        {
            for (int i = 0; i < 16; i++) { rgba[i * 4] = 255; rgba[i * 4 + 1] = 0; rgba[i * 4 + 2] = 255; rgba[i * 4 + 3] = 255; }   // the error colour
            return;
        }
        Span<int> v = stackalloc int[8];
        int n = cem == AstcRgb ? 6 : 8;
        for (int i = 0; i < n; i++) v[i] = b.Read(8);
        if (n == 6) { v[6] = 255; v[7] = 255; }
        // endpoints (the encoder keeps the second endpoint's RGB sum ≥ the first's, so no blue contraction)
        ulong lo = BitConverter.ToUInt64(src), hi = BitConverter.ToUInt64(src[8..]);
        for (int i = 0; i < 16; i++)
        {
            int q = 0;
            for (int k = 0; k < wbits; k++)
            {
                int bit = 127 - (i * wbits + k);
                q |= (int)((bit < 64 ? lo >> bit : hi >> (bit - 64)) & 1) << k;
            }
            int w = AstcWeight(q, wbits);
            for (int c = 0; c < 4; c++)
            {
                int e0 = v[c * 2] * 257, e1 = v[c * 2 + 1] * 257;
                rgba[i * 4 + c] = (byte)((((64 - w) * e0 + w * e1 + 32) >> 6) >> 8);
            }
        }
    }

    /// <summary>A quantized weight as 0..64: bits replicated to six, then values above 32 nudged up one.</summary>
    public static int AstcWeight(int q, int bits)
    {
        int w = bits == 3 ? q << 3 | q : q << 4 | q << 2 | q;
        return w > 32 ? w + 1 : w;
    }
}
