using System.Numerics;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Bards' flat look ("Bards/Flat Lit"): matte, faceted from per-pixel face normals, the baked vertex shades,
/// a property block's tint, emission, wind sway and Bards' fog, through the foliage shader's flat mode.</summary>
static class FlatLitChecks
{
    const int W = 480, H = 270;

    /// <summary>A coarse ball with smooth normals and a dark band of vertex colours round its middle.</summary>
    static Mesh Ball()
    {
        var v = new List<Vector3>(); var n = new List<Vector3>(); var c = new List<Color>(); var t = new List<int>();
        const int Around = 10, Up = 6;
        for (int j = 0; j <= Up; j++)
            for (int i = 0; i <= Around; i++)
            {
                float th = MathF.PI * j / Up, ph = 2 * MathF.PI * i / Around;
                var p = new Vector3(MathF.Sin(th) * MathF.Cos(ph), MathF.Cos(th), MathF.Sin(th) * MathF.Sin(ph));
                v.Add(p * 0.8f); n.Add(p);
                float shade = j == Up / 2 || j == Up / 2 + 1 ? 0.35f : 1f;
                c.Add(new Color(shade, shade, shade, 1));
            }
        for (int j = 0; j < Up; j++)
            for (int i = 0; i < Around; i++)
            {
                int a = j * (Around + 1) + i, b = a + Around + 1;
                t.AddRange([a, a + 1, b, a + 1, b + 1, b]);
            }
        var m = new Mesh { name = "ball" };
        m.SetVertices(v); m.SetNormals(n); m.SetColors(c); m.SetTriangles(t, 0);
        m.RecalculateBounds();
        return m;
    }

    static int Changed(byte[] a, byte[] b)
    {
        int k = 0;
        for (int i = 0; i < a.Length; i += 4) if (Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]) >= 12) k++;
        return k;
    }

    static (double r, double g, double b) Mean(byte[] px, byte[] bare)
    {
        double r = 0, g = 0, b = 0; int k = 0;
        for (int i = 0; i < px.Length; i += 4)
        {
            if (Math.Abs(px[i] - bare[i]) + Math.Abs(px[i + 1] - bare[i + 1]) + Math.Abs(px[i + 2] - bare[i + 2]) < 12) continue;
            r += px[i]; g += px[i + 1]; b += px[i + 2]; k++;
        }
        return k == 0 ? (0, 0, 0) : (r / k, g / k, b / k);
    }

    [Check("render-flat-lit", Order = 42)]
    static void FlatLit()
    {
        using var rr = RenderChecks.NewRenderer(W, H);
        rr.TemporalAntialiasing = false;
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
        var eye = new Vector3(0, 1.4f, -4);
        rr.SetCamera(eye, RenderChecks.Look(eye, new Vector3(0, 1, 0)), 50);
        Shader.SetGlobalVector("_BardsWind", Vector4.Zero);
        int logged = 0;
        void Count(string level, string line) { if (line.Contains("\"Bards/Flat Lit\"")) logged++; }
        Log.Written += Count;
        try
        {
            byte[] Draw() { r.Step(); return rr.RenderAndRead(scene); }
            var bare = Draw();
            var mat = new Material(Shader.Find("Bards/Flat Lit")) { name = "flat" };
            mat.SetColor("_BaseColor", new Color(0.8f, 0.3f, 0.2f));
            var ball = scene.Spawn("Ball");
            ball.transform.position = new Vector3(0, 1, 0);
            ball.AddComponent<MeshFilter>().sharedMesh = Ball();
            var mr = ball.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;

            var faceted = Draw();
            GpuDevice.WritePng(Paths.Of("docs/status/render/flat-lit.png"), faceted, W, H);
            Expect.That(rr.FoliageCopies == 1, $"drawn with the flat look: {rr.FoliageCopies} copies");
            var (fr, fg, fb) = Mean(faceted, bare);
            Expect.That(fr > fg * 1.5 && fr > fb * 1.5, $"in its own colour: ({fr:F0}, {fg:F0}, {fb:F0})");
            mat.SetFloat("_Faceted", 0);
            var smooth = Draw();
            int facets = Changed(faceted, smooth);
            Expect.That(facets > 300, $"faceted differs from smooth: {facets} px");
            mat.SetFloat("_Faceted", 1);

            // the baked shades: the dark band shows only with Vertex Colour on
            mat.SetFloat("_VertexColor", 1);
            var shaded = Draw();
            int band = Changed(faceted, shaded);
            Expect.That(band > 300 && Mean(shaded, bare).r < fr, $"vertex shades darken it: {band} px");
            mat.SetFloat("_VertexColor", 0);

            // a property block's colour wins, as Unity's MaterialPropertyBlock tints
            var block = new MaterialPropertyBlock();
            block.SetColor("_BaseColor", new Color(0.2f, 0.3f, 0.9f));
            mr.SetPropertyBlock(block);
            var (br, bg, bb) = Mean(Draw(), bare);
            Expect.That(bb > br * 1.5, $"the block's tint: ({br:F0}, {bg:F0}, {bb:F0})");
            mr.SetPropertyBlock(null);

            // emission and brightness
            mat.SetColor("_EmissionColor", new Color(0.3f, 0.3f, 0.3f));
            var lit = Mean(Draw(), bare);
            mat.SetColor("_EmissionColor", Color.black);
            Expect.That(lit.g > fg + 10, $"emission adds light: {lit.g:F0} against {fg:F0}");
            mat.SetFloat("_Brightness", 0.5f);
            var dim = Mean(Draw(), bare);
            mat.SetFloat("_Brightness", 1);
            Expect.That(dim.r < fr - 10, $"brightness scales it: {dim.r:F0} against {fr:F0}");

            // wind sway: still air keeps it still; a wind leans it
            mat.SetFloat("_WindSway", 1); mat.SetFloat("_WindHeight", 0.8f);
            var still = Draw();
            Shader.SetGlobalVector("_BardsWind", new Vector4(0.4f, 0, 0, 0.3f));
            var leaning = Draw();
            Shader.SetGlobalVector("_BardsWind", Vector4.Zero);
            int moved = Changed(still, leaning);
            Expect.That(moved > 100, $"the wind leans it: {moved} px");
            mat.SetFloat("_WindSway", 0);

            // nothing allocated a frame
            var into = new byte[W * H * 4];
            for (int f = 0; f < 3; f++) { r.Step(); rr.RenderAndRead(scene, into); }
            long bytes = 0;
            for (int f = 0; f < 10; f++)
            {
                r.Step();
                long at = GC.GetAllocatedBytesForCurrentThread();
                rr.RenderAndRead(scene, into);
                bytes += GC.GetAllocatedBytesForCurrentThread() - at;
            }
            Expect.That(bytes <= 1024, $"10 frames allocate {bytes} B");
            Note.Add($"({fr:F0}, {fg:F0}, {fb:F0}); faceted vs smooth {facets} px, vertex shades {band} px, tint ({br:F0}, {bg:F0}, {bb:F0}), wind {moved} px; {bytes} B over 10 frames");
        }
        finally { Log.Written -= Count; }
        Expect.Equal(0, logged, "no \"not yet\" for the flat look");
    }
}
