using System.Numerics;
using Kettle.Platform;
using Kettle.Render;
using Kettle.Terrain;
using TerrainComponent = Kettle.Terrain.Terrain;

namespace Kettle.Checks;

/// <summary>Bards' terrain look: a Terrain whose materialTemplate is on "Bards/Flat Terrain" (Bards' Atmosphere sets
/// it) draws its first layer's picture across it, times _Brightness, in Bards' flat lighting; without that template
/// it keeps Kettle's two colours.</summary>
static class FlatTerrainChecks
{
    const int W = 320, H = 180;

    static (double r, double g, double b) At(byte[] px, int x0, int y0, int x1, int y1)
    {
        double r = 0, g = 0, b = 0; int n = 0;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++) { int i = (y * W + x) * 4; r += px[i]; g += px[i + 1]; b += px[i + 2]; n++; }
        return (r / n, g / n, b / n);
    }

    static int Changed(byte[] a, byte[] b)
    {
        int k = 0;
        for (int i = 0; i < a.Length; i += 4) if (Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]) >= 12) k++;
        return k;
    }

    /// <summary>The colours' standard deviation in a box (the stones' pattern).</summary>
    static double Spread(byte[] px, int x0, int y0, int x1, int y1)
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

    /// <summary>GroundDetail's globals as Bards' GroundDetail sets them, for the 32 m terrain at (-16, -8).</summary>
    static void SetGroundDetail(Texture2D mask, bool on)
    {
        Shader.SetGlobalTexture("_BardsRoadMask", mask);
        Shader.SetGlobalVector("_BardsRoadMaskInfo", new Vector4(64, 4, 8, 32f / 63));
        Shader.SetGlobalVector("_BardsTerrainRect", new Vector4(-16, -8, 1f / 32, 1f / 32));
        Shader.SetGlobalVector("_BardsGroundDetail", on ? new Vector4(1, 40, 60, 30) : Vector4.Zero);
        Shader.SetGlobalVector("_BardsGroundTone", new Vector4(0.1f, 0.08f, 0.5f, 0.04f));
        Shader.SetGlobalVector("_BardsGroundSpeck", new Vector4(4, 0.2f, 0.3f, 0.2f));
        Shader.SetGlobalVector("_BardsRoadEdge", new Vector4(0.3f, 0.5f, 0.2f, 0.5f));
        Shader.SetGlobalVector("_BardsRoadRuts", new Vector4(0.6f, 0.3f, 0.7f, 0.9f));
        Shader.SetGlobalVector("_BardsStone0", new Vector4(0.6f, 0.3f, 0.08f, 0.8f));
        Shader.SetGlobalVector("_BardsStone1", new Vector4(0.15f, 0.2f, 0.5f, 0.25f));
        Shader.SetGlobalVector("_BardsStoneWear", new Vector4(1, 0.5f, 0, 0.1f));
        Shader.SetGlobalVector("_BardsMoss", new Vector4(0.1f, 0.5f, 0.5f, 0.5f));
        Shader.SetGlobalVector("_BardsRoadDirtColor", new Vector4(0.25f, 0.16f, 0.08f, 0.5f));
        Shader.SetGlobalVector("_BardsRoadStoneColor", new Vector4(0.45f, 0.45f, 0.42f, 0.5f));
        Shader.SetGlobalVector("_BardsMossColor", new Vector4(0.1f, 0.2f, 0.05f, 0.1f));
        Shader.SetGlobalVector("_BardsStoneTint", new Vector4(0.5f, 0.45f, 0.4f, 0.1f));
        Shader.SetGlobalVector("_BardsJointColor", new Vector4(0.05f, 0.05f, 0.04f, 0.6f));
        Shader.SetGlobalVector("_BardsStoneGap", new Vector4(0.5f, 0.1f, 0.15f, 0.6f));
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
            var template = new Material(Shader.Find("Bards/Flat Terrain")) { name = "Bards Flat Terrain (Atmosphere)" };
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

            // Bards' ground detail (GroundDetail's globals): a cobbled road 4 m wide down the middle (world x = 0), from
            // a road mask whose red is the distance to its edge (R 0.5 at the edge, 8 m across R) and green/blue stone
            // and cobbles; tone patches and specks everywhere
            var plain = rr.RenderAndRead(scene);
            var mask = new Texture2D(64, 64) { name = "Road Mask" };
            for (int y = 0; y < 64; y++)
                for (int x = 0; x < 64; x++)
                {
                    float wx = -16 + 32f * x / 63, toEdge = MathF.Abs(wx) - 2;
                    mask.SetPixel(x, y, new Color(Math.Clamp((toEdge + 4) / 8, 0, 1), 1, 1, 1));
                }
            mask.Apply();
            SetGroundDetail(mask, on: true);
            var detailed = rr.RenderAndRead(scene);
            GpuDevice.WritePng(Paths.Of("docs/status/render/ground-detail.png"), detailed, W, H);
            // the road ahead: grey stone over the red and blue map, its joints a pattern (spread); the verge left as it was
            var roadBox = At(detailed, 150, 120, 170, 150);
            Expect.That(Math.Abs(roadBox.r - roadBox.b) < 25 && Math.Abs(roadBox.r - roadBox.g) < 25, $"the road is grey stone: {roadBox}");
            double spread = Spread(detailed, 145, 130, 175, 170), plainSpread = Spread(plain, 145, 130, 175, 170);
            Expect.That(spread > plainSpread + 6, $"stones and joints: spread {spread:F1} vs {plainSpread:F1} without");
            var verge = At(detailed, 20, 150, 60, 178);
            var vergePlain = At(plain, 20, 150, 60, 178);
            Expect.That(Math.Abs(verge.r - vergePlain.r) < 20 && Math.Abs(verge.b - vergePlain.b) < 20, $"the verge keeps the map: {verge} vs {vergePlain}");
            int roadPx = Changed(plain, detailed);
            SetGroundDetail(mask, on: false);
            Expect.Equal(0, Changed(plain, rr.RenderAndRead(scene)), "GroundDetail off: the map as before");
            SetGroundDetail(mask, on: true);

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

            SetGroundDetail(mask, on: false);
            // off Bards' shader again: Kettle's look, as before
            terrain.materialTemplate = null;
            Expect.Equal(0, Changed(kettle, rr.RenderAndRead(scene)), "without the template, Kettle's two colours");
            Note.Add($"left {left.r:F0},{left.g:F0},{left.b:F0}, right {right.r:F0},{right.g:F0},{right.b:F0}; ground detail: road {roadBox.r:F0},{roadBox.g:F0},{roadBox.b:F0}, spread {spread:F1} (was {plainSpread:F1}), {roadPx} px; {bytes} B over 10 frames");
        }
        finally { Log.Written -= Count; Shader.SetGlobalVector("_BardsGroundDetail", Vector4.Zero); }
        Expect.Equal(0, logged, "no \"not yet\" for Flat Terrain");
    }
}
