using System.Numerics;
using Kettle.Platform;
using Kettle.Render;
using Kettle.Terrain;
using TerrainComponent = Kettle.Terrain.Terrain;

namespace Kettle.Checks;

/// <summary>Bards' terrain look: a Terrain whose materialTemplate is on "Kettle/Flat Terrain" (Bards' Atmosphere sets
/// it) draws its first layer's picture across it, times _Brightness, in Bards' flat lighting; without that template
/// it keeps Kettle's two colours.</summary>
static class FlatTerrainChecks
{
    const int W = 320, H = 180;

    internal static (double r, double g, double b) At(byte[] px, int x0, int y0, int x1, int y1)
    {
        double r = 0, g = 0, b = 0; int n = 0;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++) { int i = (y * W + x) * 4; r += px[i]; g += px[i + 1]; b += px[i + 2]; n++; }
        return (r / n, g / n, b / n);
    }

    internal static int Changed(byte[] a, byte[] b)
    {
        int k = 0;
        for (int i = 0; i < a.Length; i += 4) if (Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]) >= 12) k++;
        return k;
    }

    /// <summary>The colours' standard deviation in a box (the stones' pattern).</summary>
    internal static double Spread(byte[] px, int x0, int y0, int x1, int y1)
    {
        var (r, g, b) = At(px, x0, y0, x1, y1);
        double sum = 0; int n = 0;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                int i = (y * W + x) * 4;
                sum += (px[i] - r) * (px[i] - r) + (px[i + 1] - g) * (px[i + 1] - g) + (px[i + 2] - b) * (px[i + 2] - b);
                n++;
            }
        return Math.Sqrt(sum / (3 * n));
    }

    [Check("render-flat-terrain", Order = 43)]
    static void FlatTerrain()
    {
        using var rr = RenderChecks.NewRenderer(W, H);
        rr.TemporalAntialiasing = false;
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
        int logged = 0;
        void Count(string level, string line) { if (line.Contains("Flat Terrain")) logged++; }
        Log.Written += Count;
        try
        {
            // a flat terrain 32 m square in front of the camera (at (0, 1.7, -10) looking down +Z), over the valley's ground
            var data = new TerrainData { Resolution = 33, Size = new Vector3(32, 10, 32), BaseHeight = 0.05f };
            data.Rebuild();
            var e = scene.Spawn("Terrain");
            e.transform.position = new Vector3(-16, 0, -8);
            var terrain = e.AddComponent<TerrainComponent>();
            terrain.terrainData = data;
            var kettle = rr.RenderAndRead(scene);

            // on Bards' shader with no layer: its colour in Bards' lighting
            var template = new Material(Shader.Find("Kettle/Flat Terrain")) { name = "Bards Flat Terrain (Atmosphere)" };
            terrain.materialTemplate = template;
            var flat = rr.RenderAndRead(scene);
            Expect.That(Changed(kettle, flat) > 1000, $"Bards' lighting, not Kettle's: {Changed(kettle, flat)} px");

            // its one layer, as Bards' Ground layer: a picture over the whole terrain (tile size = terrain size), red on
            // the left (x < 16 m), blue on the right; Unity's row 0 is z = 0, the near edge, which is darker
            var picture = new Texture2D(32, 32) { name = "Ground" };
            for (int y = 0; y < 32; y++)
                for (int x = 0; x < 32; x++)
                {
                    float k = y < 8 ? 0.35f : 1f;
                    picture.SetPixel(x, y, x < 16 ? new Color(0.8f * k, 0.15f * k, 0.1f * k) : new Color(0.1f * k, 0.2f * k, 0.8f * k));
                }
            picture.Apply();
            data.terrainLayers = [new TerrainLayer { diffuseTexture = picture, tileSize = new Vector2(32, 32) }];
            var painted = rr.RenderAndRead(scene);
            GpuDevice.WritePng(Paths.Of("docs/status/render/flat-terrain.png"), painted, W, H);
            // its far, bright part is a band just under the horizon (beside the valley's pillars); its near 8 m, the bottom
            var left = At(painted, 20, 92, 70, 104);
            var right = At(painted, 250, 92, 300, 104);
            Expect.That(left.r > left.b * 1.5 && right.b > right.r * 1.5, $"left red {left}, right blue {right}");
            var near = At(painted, 250, 150, 300, 178);
            Expect.That(near.b < right.b * 0.75, $"the near rows darker (Unity's row 0 at z = 0): {near} vs {right}");

            // a brush painting rows of it (Texture2D.ApplyRows): only those rows go up, flipped as the whole picture
            // was, and the frame allocates nothing once the row buffer has grown; the same picture as a whole Apply
            void PaintNear(Color c, bool whole)
            {
                var px = picture.PixelsToChange;
                for (int y = 2; y < 6; y++) for (int x = 16; x < 32; x++)
                {
                    int i = (y * 32 + x) * 4;
                    px[i] = (byte)(c.r * 255); px[i + 1] = (byte)(c.g * 255); px[i + 2] = (byte)(c.b * 255); px[i + 3] = 255;
                }
                if (whole) picture.Apply(); else picture.ApplyRows(2, 5);
            }
            var green = new Color(0.1f, 0.7f, 0.1f);
            PaintNear(green, whole: false);
            var rowsPainted = rr.RenderAndRead(scene);
            var nearGreen = At(rowsPainted, 250, 118, 300, 140);
            Expect.That(nearGreen.g > nearGreen.b * 1.3 && nearGreen.g > nearGreen.r * 1.3, $"rows 2..5 painted green: {nearGreen}");
            var farStill = At(rowsPainted, 250, 92, 300, 104);
            Expect.That(Math.Abs(farStill.b - right.b) < 3, $"the rows not painted kept: {farStill} vs {right}");
            PaintNear(green, whole: true);
            Expect.Equal(0, Changed(rowsPainted, rr.RenderAndRead(scene)), "rows painted = the whole picture applied");
            var rowsInto = new byte[W * H * 4];
            long rowBytes = 0;
            for (int f = 0; f < 4; f++)
            {
                PaintNear(f % 2 == 0 ? new Color(0.1f, 0.2f, 0.8f) : green, whole: false);
                long at = GC.GetAllocatedBytesForCurrentThread();
                rr.RenderAndRead(scene, rowsInto);
                if (f >= 1) rowBytes += GC.GetAllocatedBytesForCurrentThread() - at;
            }
            Expect.That(rowBytes <= 256, $"3 frames painting rows allocate {rowBytes} B");
            // back as it was (the near rows dark blue)
            for (int y = 0; y < 8; y++) for (int x = 16; x < 32; x++) picture.SetPixel(x, y, new Color(0.1f * 0.35f, 0.2f * 0.35f, 0.8f * 0.35f));
            picture.Apply();

            // _Brightness scales it
            template.SetFloat("_Brightness", 1.6f);
            var bright = At(rr.RenderAndRead(scene), 250, 150, 300, 178);   // the dark band, clear of the tonemapper's top
            Expect.That(bright.b > near.b * 1.2, $"brighter: {bright.b:F0} vs {near.b:F0}");
            template.SetFloat("_Brightness", 1);

            // nothing allocated a frame
            var into = new byte[W * H * 4];
            long bytes = 0;
            for (int f = 0; f < 13; f++)
            {
                r.Step();
                long at = GC.GetAllocatedBytesForCurrentThread();
                rr.RenderAndRead(scene, into);
                if (f >= 3) bytes += GC.GetAllocatedBytesForCurrentThread() - at;
            }
            Expect.That(bytes <= 1024, $"10 frames allocate {bytes} B");

            // off Bards' shader again: Kettle's look, as before
            terrain.materialTemplate = null;
            Expect.Equal(0, Changed(kettle, rr.RenderAndRead(scene)), "without the template, Kettle's two colours");
            Note.Add($"left {left.r:F0},{left.g:F0},{left.b:F0}, right {right.r:F0},{right.g:F0},{right.b:F0}; {bytes} B over 10 frames");
        }
        finally { Log.Written -= Count; }
        Expect.Equal(0, logged, "no \"not yet\" for Flat Terrain");
    }
}
