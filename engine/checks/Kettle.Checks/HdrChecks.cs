using System.Numerics;
using System.Runtime.InteropServices;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>HDR output: with no HDR screen here, the renderer is told to make HDR10 and scRGB pictures headless and
/// they are decoded back to nits and set against the SDR picture of the same frame.</summary>
static class HdrChecks
{
    /// <summary>A UI stand-in: a layer that covers the right half with red at half opacity (8-bit sRGB pipeline,
    /// alpha blending, as the UI modules draw).</summary>
    sealed class HalfRed : IOverlay, IDisposable
    {
        readonly GpuPipeline pipeline;
        readonly GpuTexture layer;
        readonly GpuSampler sampler;
        public int Draws;

        public HalfRed(SceneRenderer rr, int w, int h)
        {
            var d = rr.Device;
            using (var vs = d.CreateShader(rr.Shaders("copy", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain"))
            using (var ps = d.CreateShader(rr.Shaders("copy", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 1))
                pipeline = d.CreatePipeline(new PipelineDesc { Name = "half-red", Vertex = vs, Fragment = ps, Color = GpuFormat.Rgba8Srgb, Blend = Kettle.Platform.BlendMode.Alpha, Cull = CullMode.None });
            var px = new byte[w * h * 4];
            for (int y = 0; y < h; y++) for (int x = w / 2; x < w; x++) { int i = (y * w + x) * 4; px[i] = 255; px[i + 3] = 128; }
            layer = d.CreateTexture(w, h, GpuFormat.Rgba8Srgb, px, "half-red");
            sampler = d.CreateSampler(linear: false);
        }

        public void Upload(GpuFrame frame) { }
        public void Draw(GpuPass pass, int width, int height)
        {
            pass.Bind(pipeline);
            pass.BindFragmentTexture(0, layer, sampler);
            pass.Draw(3);
            Draws++;
        }
        public void Dispose() { pipeline.Dispose(); layer.Dispose(); sampler.Dispose(); }
    }

    static float ToLinear(float s) => s <= 0.04045f ? s / 12.92f : MathF.Pow((s + 0.055f) / 1.055f, 2.4f);
    static float ToSrgb(float l) => l <= 0.0031308f ? l * 12.92f : 1.055f * MathF.Pow(l, 1 / 2.4f) - 0.055f;

    static float PqToNits(float e)
    {
        const float m1 = 2610f / 16384, m2 = 2523f / 4096 * 128, c1 = 3424f / 4096, c2 = 2413f / 4096 * 32, c3 = 2392f / 4096 * 32;
        float p = MathF.Pow(Math.Clamp(e, 0, 1), 1 / m2);
        return 10000 * MathF.Pow(MathF.Max(p - c1, 0) / (c2 - c3 * p), 1 / m1);
    }

    // BT.2020 → BT.709 (the inverse of the encode pass's matrix)
    static Vector3 From2020(Vector3 c) => new(
        1.6604910f * c.X - 0.5876411f * c.Y - 0.0728499f * c.Z,
        -0.1245505f * c.X + 1.1328999f * c.Y - 0.0083494f * c.Z,
        -0.0181508f * c.X - 0.1005789f * c.Y + 1.1187297f * c.Z);

    /// <summary>Each pixel's linear BT.709 colour in nits.</summary>
    static Vector3[] Nits(byte[] raw, DisplayOutput o)
    {
        var h = MemoryMarshal.Cast<byte, Half>(raw);
        var n = new Vector3[h.Length / 4];
        for (int i = 0; i < n.Length; i++)
        {
            var v = new Vector3((float)h[i * 4], (float)h[i * 4 + 1], (float)h[i * 4 + 2]);
            n[i] = o == DisplayOutput.Hdr10 ? From2020(new Vector3(PqToNits(v.X), PqToNits(v.Y), PqToNits(v.Z))) : v * 80;
        }
        return n;
    }

    [Check("render-hdr", Order = 40)]
    static void Hdr()
    {
        const int W = 480, H = 270;
        const float paper = 200, peakNits = 1000;
        using var rr = RenderChecks.NewRenderer(W, H);
        using var ui = new HalfRed(rr, W, H);
        rr.Overlay = ui;
        rr.TemporalAntialiasing = false;   // the same frame each time
        rr.PaperWhite = paper; rr.PeakBrightness = peakNits;
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(true), "valley"), "valley");

        if (Environment.GetEnvironmentVariable("KETTLE_HDR") == null) Expect.Equal(HdrMode.Off, rr.Hdr, "HDR is off unless asked for");
        rr.Hdr = HdrMode.Off;
        var sdr = rr.RenderAndRead(scene);
        Expect.That(rr.ActiveOutput == DisplayOutput.Sdr && ReferenceEquals(rr.Presented, rr.Output) && sdr.Length == W * H * 4, "Off: the SDR picture, 8-bit");
        Expect.That(!rr.Graph.Contains("hdr-encode"), "no encode pass in SDR");
        rr.Hdr = HdrMode.Auto;
        rr.RenderAndRead(scene);
        Expect.Equal(DisplayOutput.Sdr, rr.ActiveOutput, "Auto without an HDR screen (headless) stays SDR");

        rr.Hdr = HdrMode.Hdr10;
        var pq = rr.RenderAndRead(scene);
        Expect.That(rr.ActiveOutput == DisplayOutput.Hdr10 && pq.Length == W * H * 8 && rr.Graph.Contains("hdr-encode"), "HDR10: a 16-bit encoded picture from the encode pass");
        rr.Hdr = HdrMode.ScRgb;
        var sc = rr.RenderAndRead(scene);
        Expect.Equal(DisplayOutput.ScRgb, rr.ActiveOutput, "scRGB");
        var a = Nits(pq, DisplayOutput.Hdr10); var b = Nits(sc, DisplayOutput.ScRgb);

        // HDR10 and scRGB are two encodings of the same light
        int disagree = 0;
        for (int i = 0; i < a.Length; i++)
            if (Vector3.Distance(a[i], b[i]) > 0.02f * b[i].Length() + 1) disagree++;
        Expect.That(disagree <= a.Length / 1000, $"HDR10 and scRGB decode to the same nits ({disagree} of {a.Length} pixels apart)");

        // the SDR picture beside the HDR one shown two stops darker (nits / 4× paper white), so its highlights show
        var view = new byte[W * 2 * H * 4];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int s = (y * W + x) * 4, o = (y * W * 2 + x) * 4, o2 = o + W * 4;
                for (int c = 0; c < 3; c++)
                {
                    view[o + c] = sdr[s + c];
                    float rel = b[y * W + x].GetElement(c) / paper;
                    view[o2 + c] = (byte)Math.Clamp(MathF.Round(ToSrgb(Math.Clamp(rel / 4, 0, 1)) * 255), 0, 255);
                }
                view[o + 3] = view[o2 + 3] = 255;
            }
        GpuDevice.WritePng(Paths.Of("docs/status/render/hdr.png"), view, W * 2, H);
        // well below the shoulder (dark after the vignette too), HDR is the SDR picture at paper white; brighter tones
        // gain the screen's headroom (a sunlit sky comes out brighter than paper white, as it should)
        int compared = 0, off = 0; float worst = 0;
        float brightest = 0;
        for (int i = 0; i < b.Length; i++)
        {
            brightest = MathF.Max(brightest, MathF.Max(b[i].X, MathF.Max(b[i].Y, b[i].Z)));
            if (i % W >= W / 2 || i / W < H / 2) continue;   // not the UI's half, nor the sky (bright before the vignette dims it)
            if (MathF.Max(sdr[i * 4], MathF.Max(sdr[i * 4 + 1], sdr[i * 4 + 2])) > 200) continue;   // below the shoulder (linear < 0.58)
            for (int c = 0; c < 3; c++)
            {
                float s = sdr[i * 4 + c] / 255f;
                float h = ToSrgb(Math.Clamp(b[i].GetElement(c) / paper, 0, 1));
                float d = MathF.Abs(h - s) * 255;
                worst = MathF.Max(worst, d);
                compared++;
                if (d > 3) off++;
            }
        }
        Expect.That(compared > b.Length / 8 && off <= compared / 200, $"dark and mid tones match SDR at paper white: {off} of {compared} values more than 3/255 off (worst {worst:F1})");
        Expect.That(brightest > 1.5f * paper && brightest <= peakNits * 1.01f, $"highlights rise above paper white and stay under the peak: brightest {brightest:F0} nits");
        // the UI layer: half red over the right half, in both
        var left = b[(H / 2) * W + W / 4]; var right = b[(H / 2) * W + 3 * W / 4];
        Expect.That(right.X > right.Z * 2 && ui.Draws >= 4, $"the UI is drawn over the HDR picture (right {right / paper}, left {left / paper}); {ui.Draws} overlay draws");

        // nothing allocated a frame in HDR, and back to SDR gives the same picture as before
        rr.Hdr = HdrMode.Hdr10;
        var buffer = new byte[W * H * 8];
        for (int i = 0; i < 5; i++) rr.RenderAndRead(scene, buffer);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 30; i++) rr.RenderAndRead(scene, buffer);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Expect.That(bytes <= 30 * 16, $"30 HDR frames allocated {bytes} B");
        rr.Hdr = HdrMode.Off;
        var again = rr.RenderAndRead(scene);
        Expect.That(again.AsSpan().SequenceEqual(sdr), "the SDR picture is unchanged after drawing HDR");

        Note.Add($"HDR10 and scRGB agree; tones under the shoulder match SDR (worst {worst:F1}/255); highlights to {brightest:F0} of {peakNits:F0} nits at paper white {paper:F0}; {bytes} B over 30 frames");
    }
}
