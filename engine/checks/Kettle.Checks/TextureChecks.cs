using System.Numerics;
using BCnEncoder.Decoder;
using BCnEncoder.Shared;
using Kettle.Platform;
using Kettle.Render;
using Kettle.Render.Import;

namespace Kettle.Checks;

/// <summary>Compressed textures: BC7/BC5 for desktop targets, ASTC 4×4 for phones and Quest, RGBA8 otherwise. The
/// cooked forms must look like the uncompressed ones (the default look doesn't change), read back from KTX2, and decode
/// on the CPU for a GPU that lacks the format.</summary>
static class TextureChecks
{
    /// <summary>A test picture with what compression finds hard: smooth gradients, hard edges, fine noise and lines.</summary>
    internal static byte[] Detail(int size, bool alpha = false)
    {
        var px = new byte[size * size * 4];
        var rng = new Random(7);
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float u = x / (float)size, v = y / (float)size;
                float r = 0.5f + 0.5f * MathF.Sin(u * 9 + v * 3), g = 0.3f + 0.6f * v, b = 0.6f - 0.4f * u;
                if (((x / 16) + (y / 16)) % 2 == 0 && x < size / 2) { r = 0.9f; g = 0.2f; b = 0.15f; }    // hard-edged tiles
                if (y > size * 3 / 4) { float n = rng.NextSingle() * 0.25f; r += n; g += n; b += n; }       // grain
                if (x % 21 == 0) { r *= 0.3f; g *= 0.3f; b *= 0.3f; }                                     // thin lines
                int i = (y * size + x) * 4;
                px[i] = (byte)Math.Clamp(r * 255, 0, 255); px[i + 1] = (byte)Math.Clamp(g * 255, 0, 255); px[i + 2] = (byte)Math.Clamp(b * 255, 0, 255);
                px[i + 3] = alpha ? (byte)Math.Clamp(255 * (0.5f + 0.5f * MathF.Cos(u * 7)), 0, 255) : (byte)255;
            }
        return px;
    }

    /// <summary>A tangent-space normal map of round bumps.</summary>
    internal static byte[] Bumps(int size)
    {
        var px = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float u = x / (float)size * MathF.PI * 8, v = y / (float)size * MathF.PI * 8;
                var n = Vector3.Normalize(new Vector3(0.6f * MathF.Cos(u) * MathF.Sin(v), 0.6f * MathF.Sin(u) * MathF.Cos(v), 1));
                int i = (y * size + x) * 4;
                px[i] = (byte)MathF.Round((n.X * 0.5f + 0.5f) * 255); px[i + 1] = (byte)MathF.Round((n.Y * 0.5f + 0.5f) * 255);
                px[i + 2] = (byte)MathF.Round((n.Z * 0.5f + 0.5f) * 255); px[i + 3] = 255;
            }
        return px;
    }

    static double Psnr(byte[] a, byte[] b, int channels)
    {
        double se = 0; long n = 0;
        for (int i = 0; i < a.Length; i += 4)
            for (int c = 0; c < channels; c++) { double d = a[i + c] - b[i + c]; se += d * d; n++; }
        return se == 0 ? 99 : 10 * Math.Log10(255.0 * 255 / (se / n));
    }

    static byte[] Bytes(ColorRgba32[] c)
    {
        var o = new byte[c.Length * 4];
        for (int i = 0; i < c.Length; i++) { o[i * 4] = c[i].r; o[i * 4 + 1] = c[i].g; o[i * 4 + 2] = c[i].b; o[i * 4 + 3] = c[i].a; }
        return o;
    }

    [Check("texture-compression", Order = 38)]
    static void Compression()
    {
        const int S = 128;
        var detail = TextureData.WithMips("detail", S, S, Detail(S), true);
        var alpha = TextureData.WithMips("alpha", S, S, Detail(S, alpha: true), true);
        var bumps = TextureData.WithMips("bumps", S, S, Bumps(S), false);
        var noise = new byte[S * S * 4];
        new Random(3).NextBytes(noise);
        for (int i = 3; i < noise.Length; i += 4) noise[i] = 255;
        var noisy = TextureData.WithMips("noise", S, S, noise, true);

        var notes = new List<string>();
        void Quality(TextureData src, string family, bool normal, int channels, double min, string what)
        {
            var c = TextureCompression.Compress(src, family, normal);
            Expect.That(c.Encoding != TextureEncoding.Rgba8 && c.Levels.Count == src.Levels.Count, $"{what}: compressed with every level ({c.Encoding}, {c.Levels.Count} levels)");
            for (int l = 0; l < c.Levels.Count; l++)
            {
                int w = Math.Max(1, S >> l);
                Expect.Equal(GpuTexture.LevelSize(GpuFormat.Bc7, w, w), c.Levels[l].Length, $"{what} level {l}: whole 16-byte blocks");
            }
            var back = TextureDecode.ToRgba8(c);
            double psnr = Psnr(src.Levels[0], back.Levels[0], channels);
            Expect.That(psnr >= min, $"{what}: {psnr:F1} dB against the original (want ≥ {min})");
            notes.Add($"{what} {psnr:F1} dB");
            // our CPU decoder reads BC exactly as BCnEncoder's does
            if (c.Encoding is TextureEncoding.Bc7 or TextureEncoding.Bc5)
            {
                var theirs = Bytes(new BcDecoder().DecodeRaw(c.Levels[0], S, S, c.Encoding == TextureEncoding.Bc7 ? CompressionFormat.Bc7 : CompressionFormat.Bc5));
                int worst = 0;
                for (int i = 0; i < theirs.Length; i++)
                    if (i % 4 < (c.Encoding == TextureEncoding.Bc5 ? 2 : 4)) worst = Math.Max(worst, Math.Abs(theirs[i] - back.Levels[0][i]));
                Expect.That(worst <= 1, $"{what}: Kettle's {c.Encoding} decoder against BCnEncoder's: {worst} off at worst");
            }
            // KTX2 keeps it as it is
            var k = Ktx2.Read(Ktx2.Write(c));
            Expect.That(k.Encoding == c.Encoding && k.Srgb == c.Srgb && k.Levels.Count == c.Levels.Count && k.Levels.Zip(c.Levels).All(p => p.First.AsSpan().SequenceEqual(p.Second)),
                $"{what}: KTX2 round trip");
        }
        Quality(detail, "bc", false, 3, 38, "BC7 detail");
        Quality(alpha, "bc", false, 4, 38, "BC7 alpha");
        Quality(bumps, "bc", true, 2, 40, "BC5 normals");
        Quality(detail, "astc", false, 3, 33, "ASTC detail");
        Quality(alpha, "astc", false, 4, 30, "ASTC alpha");
        Quality(bumps, "astc", true, 3, 32, "ASTC normals");
        Quality(noisy, "astc", false, 3, 12, "ASTC noise");
        Quality(noisy, "bc", false, 3, 12, "BC7 noise");

        // what stays RGBA8: other families, sizes that aren't whole blocks
        Expect.Equal(TextureEncoding.Rgba8, TextureCompression.Compress(detail, "basis").Encoding, "basis (web) keeps RGBA8 for now");
        Expect.Equal(TextureEncoding.Rgba8, TextureCompression.Compress(TextureData.WithMips("odd", 30, 30, new byte[30 * 30 * 4], true), "bc").Encoding, "30×30 keeps RGBA8");
        // the KTX2 formats are Vulkan's
        uint Vk(TextureData t) => BitConverter.ToUInt32(Ktx2.Write(t), 12);
        Expect.Equal(146u, Vk(TextureCompression.Compress(detail, "bc")), "BC7 sRGB is VK_FORMAT_BC7_SRGB_BLOCK");
        Expect.Equal(141u, Vk(TextureCompression.Compress(bumps, "bc", true)), "BC5 is VK_FORMAT_BC5_UNORM_BLOCK");
        Expect.Equal(158u, Vk(TextureCompression.Compress(detail, "astc")), "ASTC sRGB is VK_FORMAT_ASTC_4x4_SRGB_BLOCK");

        // the build: textures cook by the target's family, and the cache key says which
        var png = GltfFixture.Checker(64, 4, (230, 60, 50), (250, 240, 220));
        var linux = Kettle.Pipeline.Targets.Default("linux");
        var android = Kettle.Pipeline.Targets.Default("android");
        Expect.Equal(146u, BitConverter.ToUInt32(Kettle.Pipeline.Cookers.Cook("textures/c.png", png, linux), 12), "a .png cooked for linux is BC7");
        Expect.Equal(158u, BitConverter.ToUInt32(Kettle.Pipeline.Cookers.Cook("textures/c.png", png, android), 12), "a .png cooked for android is ASTC");
        Expect.Equal(43u, BitConverter.ToUInt32(Kettle.Pipeline.Cookers.Cook("textures/c.png", png, null), 12), "a .png cooked without a target is RGBA8");
        Expect.That(Kettle.Pipeline.Cookers.Settings("a.png", linux) != Kettle.Pipeline.Cookers.Settings("a.png", android), "texture cache keys differ by family");
        var model = ModelFormat.Read(Kettle.Pipeline.Cookers.Cook("models/t.glb", GltfFixture.TestModel(), linux), "t");
        Expect.Equal(TextureEncoding.Bc7, model.Textures[0].Encoding, "a model's textures cook to BC7 for linux");
        var kmodel = ModelFormat.Write(GltfImport.Import(GltfFixture.TestModel(), "t"));
        Expect.Equal(TextureEncoding.Astc4x4, ModelFormat.Read(Kettle.Pipeline.Cookers.Cook("models/t.kmodel", kmodel, android), "t").Textures[0].Encoding, "a .kmodel (the Unity converter's) cooks to ASTC for android");
        Expect.That(Kettle.Pipeline.Cookers.Cook("models/t.kmodel", kmodel, null).AsSpan().SequenceEqual(kmodel), "a .kmodel without a target is copied as it is");
        Note.Add(string.Join(", ", notes));
    }

    /// <summary>The test model with a detailed base colour and a bump normal map on the box, its textures as a target
    /// would cook them.</summary>
    static ModelData Model(string family)
    {
        var m = GltfImport.Import(GltfFixture.TestModel(), "test");
        m.Textures[0] = TextureData.WithMips("detail", 128, 128, Detail(128), true);
        m.Textures.Add(TextureData.WithMips("bumps", 128, 128, Bumps(128), false));
        m.Materials[0].NormalTexture = 1;
        if (family != null) TextureCompression.Compress(m, family);
        return ModelFormat.Read(ModelFormat.Write(m), "test");
    }

    [Check("render-texture-compression", Order = 38)]
    static void Render()
    {
        const int W = 480, H = 270;
        int warnings = Log.Warnings;
        byte[] Shot(string family, bool decode)
        {
            using var rr = RenderChecks.NewRenderer(W, H);
            var data = Model(family);
            rr.ModelLoader = _ => data;
            SceneRenderer.ForceTextureDecode = decode;
            try
            {
                var scene = ModelChecks.Load(ModelChecks.Scene(new[] { ("test.glb", Vector3.Zero, 1f, 0f) }, new Vector3(-0.2f, 1.6f, -2.2f), new Vector3(30, 0, 0), 50));
                for (int i = 0; i < 8; i++) rr.Render(scene);
                return rr.RenderAndRead(scene);
            }
            finally { SceneRenderer.ForceTextureDecode = false; }
        }
        using (var probe = RenderChecks.NewRenderer(16, 16))
            Note.Add($"this GPU samples BC7 {probe.Device.SupportsFormat(GpuFormat.Bc7Srgb)}, BC5 {probe.Device.SupportsFormat(GpuFormat.Bc5)}, ASTC {probe.Device.SupportsFormat(GpuFormat.Astc4x4Srgb)}");

        var reference = Shot(null, false);
        var shots = new List<(string name, byte[] px)> { ("RGBA8", reference), ("BC7+BC5", Shot("bc", false)), ("ASTC", Shot("astc", false)), ("BC on the CPU", Shot("bc", true)) };
        int expectedWarnings = 0;
        using (var probe = RenderChecks.NewRenderer(16, 16))
        {
            if (!probe.Device.SupportsFormat(GpuFormat.Bc7Srgb)) expectedWarnings += 2;
            if (!probe.Device.SupportsFormat(GpuFormat.Astc4x4Srgb)) expectedWarnings += 2;
        }
        expectedWarnings += 2;   // the forced CPU decode warns once per compressed texture
        Expect.Equal(warnings + expectedWarnings, Log.Warnings, "warnings: only the CPU decodes");

        var notes = new List<string>();
        foreach (var (name, px) in shots.Skip(1))
        {
            double sum = 0; int far = 0;
            for (int i = 0; i < px.Length; i += 4)
            {
                int d = Math.Max(Math.Abs(px[i] - reference[i]), Math.Max(Math.Abs(px[i + 1] - reference[i + 1]), Math.Abs(px[i + 2] - reference[i + 2])));
                sum += d; if (d > 24) far++;
            }
            double mean = sum / (W * H), farPct = 100.0 * far / (W * H);
            Expect.That(mean < 2.5 && farPct < 0.5, $"{name}: {mean:F2}/255 mean off the RGBA8 picture, {farPct:F2}% of pixels more than 24 off");
            notes.Add($"{name} {mean:F2} mean, {farPct:F2}% far");
        }
        // the four side by side, and the BC difference ×8 under them
        var sheet = new byte[W * 2 * H * 2 * 4];
        for (int s = 0; s < 4; s++)
        {
            var px = shots[s].px;
            int ox = s % 2 * W, oy = s / 2 * H;
            for (int y = 0; y < H; y++) px.AsSpan(y * W * 4, W * 4).CopyTo(sheet.AsSpan(((oy + y) * W * 2 + ox) * 4));
        }
        GpuDevice.WritePng(Paths.Of("docs/status/render/texture-compression.png"), sheet, W * 2, H * 2);
        var diff = new byte[W * H * 4];
        for (int i = 0; i < diff.Length; i += 4)
        {
            for (int c = 0; c < 3; c++) diff[i + c] = (byte)Math.Min(255, Math.Abs(shots[1].px[i + c] - reference[i + c]) * 8);
            diff[i + 3] = 255;
        }
        GpuDevice.WritePng(Paths.Of("docs/status/render/texture-compression-diff.png"), diff, W, H);
        Note.Add(string.Join(", ", notes));
    }
}
