using System.Diagnostics;
using System.Numerics;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Milestone 4: temporal antialiasing. Against a 4×4 supersampled picture, TAA's edges must come much closer
/// than one sample a pixel's, standing still and with the camera moving.</summary>
static class AntialiasingChecks
{
    const int W = 480, H = 270, S = 4;

    static byte[] Downsample(byte[] big)
    {
        var small = new byte[W * H * 4];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
                for (int c = 0; c < 3; c++)
                {
                    int sum = 0;
                    for (int j = 0; j < S; j++)
                        for (int i = 0; i < S; i++) sum += big[((y * S + j) * W * S + x * S + i) * 4 + c];
                    small[(y * W + x) * 4 + c] = (byte)((sum + S * S / 2) / (S * S));
                }
        for (int i = 3; i < small.Length; i += 4) small[i] = 255;
        return small;
    }

    /// <summary>How far off the supersampled picture a picture is where one sample a pixel gets it wrong (the
    /// jagged edges), on average per channel. The dither's ±1 elsewhere doesn't count.</summary>
    static double Error(byte[] picture, byte[] plain, byte[] reference)
    {
        double e = 0; int n = 0;
        for (int i = 0; i < picture.Length; i += 4)
        {
            int aliased = Math.Max(Math.Abs(plain[i] - reference[i]), Math.Max(Math.Abs(plain[i + 1] - reference[i + 1]), Math.Abs(plain[i + 2] - reference[i + 2])));
            if (aliased <= 6) continue;
            e += (Math.Abs(picture[i] - reference[i]) + Math.Abs(picture[i + 1] - reference[i + 1]) + Math.Abs(picture[i + 2] - reference[i + 2])) / 3.0;
            n++;
        }
        return n == 0 ? 0 : e / n;
    }

    [Check("render-taa", Order = 41)]
    static void Temporal()
    {
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
        var still = new Vector3(0, 1.7f, -10);
        var look = Quaternion.CreateFromYawPitchRoll(0, 3 * MathF.PI / 180, 0);
        var moved = still + new Vector3(0.6f, 0, 0);

        byte[] reference, movedReference;
        using (var big = RenderChecks.NewRenderer(W * S, H * S))
        {
            big.SetCamera(still, look, 60);
            reference = Downsample(big.RenderAndRead(scene));
            big.SetCamera(moved, look, 60);
            movedReference = Downsample(big.RenderAndRead(scene));
        }

        using var rr = RenderChecks.NewRenderer(W, H);
        rr.SetCamera(still, look, 60);
        var plain = rr.RenderAndRead(scene);
        rr.TemporalAntialiasing = true;
        byte[] taa = null;
        for (int i = 0; i < 24; i++) taa = rr.RenderAndRead(scene);
        Expect.That(rr.Graph.Contains("taa:") && rr.Graph.Contains("taa-keep:"), "TAA passes in the frame:\n" + rr.Graph);
        double ePlain = Error(plain, plain, reference), eTaa = Error(taa, plain, reference);
        string scratch = Paths.Scratch("taa");
        GpuDevice.WritePng(Path.Combine(scratch, "reference.png"), reference, W, H);
        GpuDevice.WritePng(Path.Combine(scratch, "plain.png"), plain, W, H);
        GpuDevice.WritePng(Path.Combine(scratch, "taa.png"), taa, W, H);
        Expect.That(eTaa < ePlain * 0.75, $"standing still: edges {eTaa:F1} off the supersampled picture with TAA vs {ePlain:F1} without");

        // the camera slides sideways over 24 frames; the history follows by reprojection
        for (int i = 1; i <= 24; i++)
        {
            rr.SetCamera(Vector3.Lerp(still, moved, i / 24f), look, 60);
            taa = rr.RenderAndRead(scene);
        }
        GpuDevice.WritePng(Path.Combine(scratch, "taa-moved.png"), taa, W, H);
        rr.TemporalAntialiasing = false;
        var plainMoved = rr.RenderAndRead(scene);
        double eMovedPlain = Error(plainMoved, plainMoved, movedReference), eMovedTaa = Error(taa, plainMoved, movedReference);
        Expect.That(eMovedTaa < eMovedPlain * 0.9, $"moving: edges {eMovedTaa:F1} off with TAA vs {eMovedPlain:F1} without (no trails)");

        // a close look: the far pillars without and with TAA, three times bigger
        int cx = 190, cy = 80, cw = 160, ch = 90, z = 3;
        var sheet = new byte[cw * z * 2 * ch * z * 4];
        void Paste(byte[] from, int ox)
        {
            for (int y = 0; y < ch * z; y++)
                for (int x = 0; x < cw * z; x++)
                    Array.Copy(from, ((cy + y / z) * W + cx + x / z) * 4, sheet, (y * cw * z * 2 + ox + x) * 4, 4);
        }
        Paste(plainMoved, 0);
        Paste(taa, cw * z);
        GpuDevice.WritePng(Paths.Of("docs/status/m4-taa.png"), sheet, cw * z * 2, ch * z);

        rr.TemporalAntialiasing = true;
        for (int i = 0; i < 3; i++) rr.Render(scene);
        rr.Device.WaitIdle();
        var sw = Stopwatch.StartNew();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++) rr.Render(scene);
        rr.Device.WaitIdle();
        Expect.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before, "bytes over 20 frames with TAA");
        Note.Add($"edges off a 4×4 supersampled picture: still {ePlain:F1} → {eTaa:F1}, moving {eMovedPlain:F1} → {eMovedTaa:F1}; {sw.Elapsed.TotalMilliseconds / 20:F1} ms a frame at {W}x{H}, 0 B");
        rr.UseSceneCamera();
    }
}
