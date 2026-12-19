using Kettle.Platform;

namespace Kettle.Checks;

/// <summary>Streaming rows into a texture the GPU may still be using (GameUI's glyph atlas grows a few rows at a time):
/// each upload changes only its own rows. SDL's "cycle" would hand back a fresh texture holding only the new rows.</summary>
static class GpuUploadChecks
{
    [Check("gpu-partial-uploads", Order = 36)]
    static void PartialUploads()
    {
        var device = RenderChecks.Device;
        const int W = 8, H = 8;
        var texture = device.CreateTexture(W, H, GpuFormat.Rgba8, new byte[W * H * 4], "partial uploads");
        try
        {
            // frame 1: the top two rows red, submitted without waiting; frame 2: rows 4..5 green, then read back
            var red = Fill(2, 255, 0, 0);
            var green = Fill(2, 0, 255, 0);
            device.BeginFrame().UploadRows(texture, red, 0, 2);
            device.EndFrame(null);
            device.BeginFrame().UploadRows(texture, green, 4, 2);
            var pixels = device.EndFrameAndRead(texture);
            Expect.Equal((255, 0, 0), Px(pixels, W, 3, 1), "the first upload's rows stay after a second upload in the next frame");
            Expect.Equal((0, 255, 0), Px(pixels, W, 3, 5), "the second upload's rows are there");
            Expect.Equal((0, 0, 0), Px(pixels, W, 3, 3), "rows neither upload touched keep what they held");

            // a whole upload may replace it all
            device.BeginFrame().UploadRows(texture, Fill(H, 0, 0, 255), 0, H);
            pixels = device.EndFrameAndRead(texture);
            Expect.Equal((0, 0, 255), Px(pixels, W, 3, 1), "a whole upload replaces every row");
            Note.Add("two partial uploads in consecutive frames both land; untouched rows keep their pixels");
        }
        finally { texture.Dispose(); }

        static byte[] Fill(int rows, byte r, byte g, byte b)
        {
            var p = new byte[rows * W * 4];
            for (int i = 0; i < p.Length; i += 4) { p[i] = r; p[i + 1] = g; p[i + 2] = b; p[i + 3] = 255; }
            return p;
        }
    }

    static (int, int, int) Px(byte[] p, int width, int x, int y) { int i = (y * width + x) * 4; return (p[i], p[i + 1], p[i + 2]); }
}
