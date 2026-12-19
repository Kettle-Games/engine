using System.Diagnostics;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Milestone 4: quality tiers. Each tier's frame has the passes it should and draws without allocating;
/// the times are noted (lavapipe's are too noisy to compare tiers by).</summary>
static class QualityChecks
{
    [Check("render-quality", Order = 40)]
    static void Tiers()
    {
        const int W = 960, H = 540;
        using var rr = RenderChecks.NewRenderer(W, H);
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(true), "valley"), "valley");
        Expect.Equal(RenderQuality.High, rr.Quality, "a renderer starts at high");
        Expect.That(SceneRenderer.TryParseQuality("Ultra", out var u) && u == RenderQuality.Ultra && !SceneRenderer.TryParseQuality("epic", out _), "tier names");

        var tiles = new byte[W * H * 4];
        var notes = new List<string>();
        byte[] low = null, high = null;
        foreach (var q in Enum.GetValues<RenderQuality>())
        {
            rr.Quality = q;
            var picture = rr.RenderAndRead(scene);
            string g = rr.Graph;
            int blooms = g.Split('\n').Count(l => l.StartsWith("bloom-") && !l.StartsWith("bloom-up"));
            bool dof = g.Contains("dof-coc");
            int expectBloom = q switch { RenderQuality.Low => 0, RenderQuality.Medium => 4, RenderQuality.High => 6, _ => 7 };
            Expect.Equal(expectBloom, blooms, $"{q}: bloom levels\n{g}");
            Expect.Equal(q != RenderQuality.Low, dof, $"{q}: depth of field pass");
            Expect.Equal(q switch { RenderQuality.Low => 1, RenderQuality.Medium => 2, _ => 4 }, rr.ShadowCascades, $"{q}: cascades");
            if (q == RenderQuality.Low) low = picture;
            if (q == RenderQuality.High) high = picture;

            for (int i = 0; i < 3; i++) rr.Render(scene);
            rr.Device.WaitIdle();
            var sw = Stopwatch.StartNew();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10; i++) rr.Render(scene);
            rr.Device.WaitIdle();
            double ms = sw.Elapsed.TotalMilliseconds / 10;
            Expect.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before, $"{q}: bytes over 10 frames");
            notes.Add($"{q.ToString().ToLowerInvariant()} {ms:F0} ms");

            // a quarter of the sheet, halved
            int ox = (int)q % 2 * W / 2, oy = (int)q / 2 * H / 2;
            for (int y = 0; y < H / 2; y++)
                for (int x = 0; x < W / 2; x++)
                    for (int c = 0; c < 4; c++)
                    {
                        int s = picture[((2 * y) * W + 2 * x) * 4 + c] + picture[((2 * y) * W + 2 * x + 1) * 4 + c]
                              + picture[((2 * y + 1) * W + 2 * x) * 4 + c] + picture[((2 * y + 1) * W + 2 * x + 1) * 4 + c];
                        tiles[((oy + y) * W + ox + x) * 4 + c] = (byte)((s + 2) / 4);
                    }
        }
        double diff = 0;
        for (int i = 0; i < low.Length; i++) diff += Math.Abs(low[i] - high[i]);
        diff /= low.Length;
        Expect.That(diff > 0.5, $"low and high look different (mean {diff:F2})");
        GpuDevice.WritePng(Paths.Of("docs/status/m4-tiers.png"), tiles, W, H);
        rr.Quality = RenderQuality.High;
        Note.Add($"{string.Join(", ", notes)} at {W}x{H} on lavapipe; passes per tier as planned; 0 B a frame each");
    }
}
