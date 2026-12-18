using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;

namespace Kettle.Formats
{
    /// <summary>
    /// A small PNG encoder/decoder for texture sidecars (font atlases): 8-bit grey / grey+alpha / RGB / RGBA / palette,
    /// not interlaced, all five row filters. Enough for the files Kettle writes and for typical edits of them.
    /// </summary>
    public static class Png
    {
        static readonly byte[] Signature = { 137, 80, 78, 71, 13, 10, 26, 10 };
        static readonly uint[] CrcTable = MakeCrcTable();

        static uint[] MakeCrcTable()
        {
            var t = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                t[n] = c;
            }
            return t;
        }

        static uint Crc(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
        {
            uint c = 0xFFFFFFFFu;
            foreach (byte x in a) c = CrcTable[(c ^ x) & 0xFF] ^ (c >> 8);
            foreach (byte x in b) c = CrcTable[(c ^ x) & 0xFF] ^ (c >> 8);
            return c ^ 0xFFFFFFFFu;
        }

        /// <summary>Encodes top-down rows of <paramref name="channels"/> (1 grey, 2 grey+alpha, 3 RGB, 4 RGBA) bytes per pixel.</summary>
        public static byte[] Encode(ReadOnlySpan<byte> pixels, int width, int height, int channels)
        {
            if (pixels.Length != width * height * channels) throw new ArgumentException("pixel buffer size");
            byte colorType = channels switch { 1 => 0, 2 => 4, 3 => 2, 4 => 6, _ => throw new ArgumentException("channels") };
            int stride = width * channels;
            var filtered = new byte[(stride + 1) * height];
            for (int y = 0; y < height; y++)
            {
                // "Up" filter: good for the smooth SDF atlases, and cheap
                int o = y * (stride + 1);
                var row = pixels.Slice(y * stride, stride);
                if (y == 0) { filtered[o] = 0; row.CopyTo(filtered.AsSpan(o + 1)); continue; }
                filtered[o] = 2;
                var prev = pixels.Slice((y - 1) * stride, stride);
                for (int x = 0; x < stride; x++) filtered[o + 1 + x] = (byte)(row[x] - prev[x]);
            }
            byte[] idat;
            using (var ms = new MemoryStream())
            {
                using (var z = new ZLibStream(ms, CompressionLevel.SmallestSize, true)) z.Write(filtered);
                idat = ms.ToArray();
            }
            using var o2 = new MemoryStream(idat.Length + 64);
            o2.Write(Signature);
            Span<byte> ihdr = stackalloc byte[13];
            BinaryPrimitives.WriteInt32BigEndian(ihdr, width);
            BinaryPrimitives.WriteInt32BigEndian(ihdr.Slice(4), height);
            ihdr[8] = 8; ihdr[9] = colorType; ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0;
            WriteChunk(o2, "IHDR"u8, ihdr);
            WriteChunk(o2, "IDAT"u8, idat);
            WriteChunk(o2, "IEND"u8, default);
            return o2.ToArray();
        }

        static void WriteChunk(Stream s, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
        {
            Span<byte> b = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(b, data.Length);
            s.Write(b);
            s.Write(type);
            s.Write(data);
            BinaryPrimitives.WriteUInt32BigEndian(b, Crc(type, data));
            s.Write(b);
        }

        /// <summary>Decodes to top-down rows; <paramref name="channels"/> is 1, 2, 3 or 4 (palette images come out as RGBA).</summary>
        public static byte[] Decode(ReadOnlySpan<byte> png, out int width, out int height, out int channels)
        {
            if (png.Length < 8 || !png.Slice(0, 8).SequenceEqual(Signature)) throw new InvalidDataException("not a PNG");
            int p = 8;
            width = height = channels = 0;
            int depth = 0, colorType = -1, interlace = 0;
            byte[] palette = null, trns = null;
            using var idat = new MemoryStream();
            while (p + 8 <= png.Length)
            {
                int len = BinaryPrimitives.ReadInt32BigEndian(png.Slice(p));
                var type = png.Slice(p + 4, 4);
                if (len < 0 || p + 12 + len > png.Length) throw new InvalidDataException("truncated PNG chunk");
                var data = png.Slice(p + 8, len);
                if (type.SequenceEqual("IHDR"u8))
                {
                    width = BinaryPrimitives.ReadInt32BigEndian(data);
                    height = BinaryPrimitives.ReadInt32BigEndian(data.Slice(4));
                    depth = data[8]; colorType = data[9]; interlace = data[12];
                }
                else if (type.SequenceEqual("PLTE"u8)) palette = data.ToArray();
                else if (type.SequenceEqual("tRNS"u8)) trns = data.ToArray();
                else if (type.SequenceEqual("IDAT"u8)) idat.Write(data);
                else if (type.SequenceEqual("IEND"u8)) break;
                p += 12 + len;
            }
            if (depth != 8) throw new InvalidDataException($"PNG bit depth {depth} (only 8 is supported)");
            if (interlace != 0) throw new InvalidDataException("interlaced PNG");
            int src = colorType switch { 0 => 1, 4 => 2, 2 => 3, 6 => 4, 3 => 1, _ => throw new InvalidDataException($"PNG colour type {colorType}") };
            int stride = width * src;
            var raw = new byte[stride * height];
            idat.Position = 0;
            using (var z = new ZLibStream(idat, CompressionMode.Decompress))
            {
                var line = new byte[stride + 1];
                var prev = new byte[stride];
                for (int y = 0; y < height; y++)
                {
                    z.ReadExactly(line);
                    var cur = raw.AsSpan(y * stride, stride);
                    Unfilter(line[0], line.AsSpan(1), prev, cur, src);
                    cur.CopyTo(prev);
                }
            }
            if (colorType != 3) { channels = src; return raw; }
            if (palette == null) throw new InvalidDataException("palette PNG without PLTE");
            channels = 4;
            var rgba = new byte[width * height * 4];
            for (int i = 0; i < width * height; i++)
            {
                int ix = raw[i];
                rgba[i * 4] = palette[ix * 3]; rgba[i * 4 + 1] = palette[ix * 3 + 1]; rgba[i * 4 + 2] = palette[ix * 3 + 2];
                rgba[i * 4 + 3] = trns != null && ix < trns.Length ? trns[ix] : (byte)255;
            }
            return rgba;
        }

        static void Unfilter(byte filter, ReadOnlySpan<byte> line, ReadOnlySpan<byte> prev, Span<byte> cur, int bpp)
        {
            for (int x = 0; x < line.Length; x++)
            {
                int a = x >= bpp ? cur[x - bpp] : 0, b = prev[x], c = x >= bpp ? prev[x - bpp] : 0;
                int v = filter switch
                {
                    0 => line[x],
                    1 => line[x] + a,
                    2 => line[x] + b,
                    3 => line[x] + ((a + b) >> 1),
                    4 => line[x] + Paeth(a, b, c),
                    _ => throw new InvalidDataException($"PNG row filter {filter}"),
                };
                cur[x] = (byte)v;
            }
        }

        static int Paeth(int a, int b, int c)
        {
            int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }
    }

    /// <summary>Unity Texture2D raw data (bottom row first) ↔ PNG (top row first) for the formats YAML textures use.</summary>
    public static class TexturePixels
    {
        /// <summary>Bytes per pixel of the Unity texture formats a sidecar can hold: Alpha8 (1), R8 (63), RGB24 (3), RGBA32 (4), ARGB32 (5); 0 otherwise.</summary>
        public static int BytesPerPixel(int format) => format switch { 1 => 1, 63 => 1, 3 => 3, 4 => 4, 5 => 4, _ => 0 };

        public static byte[] ToPng(byte[] raw, int w, int h, int format)
        {
            int bpp = BytesPerPixel(format);
            var top = new byte[raw.Length];
            int stride = w * bpp;
            for (int y = 0; y < h; y++) Array.Copy(raw, (h - 1 - y) * stride, top, y * stride, stride);
            if (format == 5)   // ARGB → RGBA
                for (int i = 0; i < top.Length; i += 4) { byte a = top[i]; top[i] = top[i + 1]; top[i + 1] = top[i + 2]; top[i + 2] = top[i + 3]; top[i + 3] = a; }
            return Png.Encode(top, w, h, bpp);
        }

        /// <summary>Back to Unity's layout. A PNG with other channels than written is accepted: grey images fill every
        /// channel, extra channels are dropped (the first one is kept for one-channel formats).</summary>
        public static byte[] FromPng(byte[] png, int w, int h, int format)
        {
            byte[] px = Png.Decode(png, out int pw, out int ph, out int ch);
            if (pw != w || ph != h) throw new InvalidDataException($"atlas PNG is {pw}x{ph}, the texture says {w}x{h}");
            int bpp = BytesPerPixel(format);
            if (bpp == 0) throw new InvalidDataException($"texture format {format}");
            var dst = new byte[w * h * bpp];
            int stride = w * bpp;
            for (int y = 0; y < h; y++)
            {
                int srcRow = y * w, dstRow = (h - 1 - y) * stride;
                for (int x = 0; x < w; x++)
                {
                    int s = (srcRow + x) * ch, d = dstRow + x * bpp;
                    byte r = px[s], g = ch >= 3 ? px[s + 1] : px[s], b = ch >= 3 ? px[s + 2] : px[s];
                    byte a = ch == 4 ? px[s + 3] : ch == 2 ? px[s + 1] : (byte)255;
                    switch (format)
                    {
                        case 1: case 63: dst[d] = r; break;
                        case 3: dst[d] = r; dst[d + 1] = g; dst[d + 2] = b; break;
                        case 4: dst[d] = r; dst[d + 1] = g; dst[d + 2] = b; dst[d + 3] = a; break;
                        case 5: dst[d] = a; dst[d + 1] = r; dst[d + 2] = g; dst[d + 3] = b; break;
                    }
                }
            }
            return dst;
        }
    }
}
