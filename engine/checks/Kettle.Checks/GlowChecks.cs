using System.Numerics;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Bards' muse glow: a "Bards/Inspiration Glow" material appended to a renderer's materials draws its mesh
/// again, added to the picture: a wash plus a rim brightening toward the silhouette, scaled by _Intensity (0: nothing).
/// And "Bards/Inspiration Ring", the composer's unlit additive circle (a LineRenderer).</summary>
static class GlowChecks
{
    const int W = 320, H = 180;

    [Check("render-inspiration-glow", Order = 43)]
    static void Glow()
    {
        using var rr = RenderChecks.NewRenderer(W, H);
        rr.TemporalAntialiasing = false;
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        // Bards loads both shaders with Resources.Load<Shader>; the converter names them by the names they declare
        r.ReadFile = p => p == "resources.json"
            ? System.Text.Encoding.UTF8.GetBytes("""{"names":{"InspirationGlow":"shader:Bards/Inspiration Glow","InspirationRing":"shader:Bards/Inspiration Ring"}}""")
            : null;
        Expect.That(ReferenceEquals(r.Resource("InspirationGlow", typeof(Shader)), Shader.Find("Bards/Inspiration Glow"))
            && ReferenceEquals(r.Resource("InspirationRing", typeof(Shader)), Shader.Find("Bards/Inspiration Ring")), "Resources.Load<Shader> finds both by name");
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
        int logged = 0;
        void Count(string level, string line) { if (line.Contains("Inspiration")) logged++; }
        Log.Written += Count;
        try
        {
            byte[] Draw() => rr.RenderAndRead(scene);
            // a dark ball in front of the camera (at (0, 1.7, -10), looking down +Z)
            var ball = scene.Spawn("Muse");
            ball.transform.position = new Vector3(0, 1.7f, -6);
            ball.AddComponent<MeshFilter>().sharedMesh = FlatLitChecks.Ball();
            var mr = ball.AddComponent<MeshRenderer>();
            mr.sharedMaterial = new Material(Shader.Find("Universal Render Pipeline/Lit")) { color = new Color(0.15f, 0.15f, 0.2f) };
            var plain = Draw();

            // as MuseObject does: a glow material made from the shader, appended to the renderer's materials
            var glow = new Material(Shader.Find("Bards/Inspiration Glow")) { name = "Muse Glow (runtime)" };
            glow.SetColor("_Color", new Color(1, 0.85f, 0.45f));
            glow.SetFloat("_Power", 2.5f);
            glow.SetFloat("_Base", 0.15f);
            glow.SetFloat("_Intensity", 0);
            var mats = mr.sharedMaterials;
            Array.Resize(ref mats, mats.Length + 1);
            mats[^1] = glow;
            mr.sharedMaterials = mats;
            int off = Changed(plain, Draw());
            Expect.Equal(0, off, "at intensity 0 the glow adds nothing");

            glow.SetFloat("_Intensity", 1.5f);
            var lit = Draw();
            GpuDevice.WritePng(Paths.Of("docs/status/render/inspiration-glow.png"), lit, W, H);
            int glowing = Changed(plain, lit), darker = Darker(plain, lit);
            Expect.That(glowing > 1500 && darker == 0, $"the ball glows: {glowing} px brighter, {darker} darker");
            // brighter toward the silhouette than in the middle
            var (cx, cy, radius) = Extent(plain, lit);
            int middle = Gain(plain, lit, cx, cy), edge = Gain(plain, lit, cx + radius * 4 / 5, cy);
            Expect.That(edge > middle + 20, $"a rim: {edge} at the edge, {middle} in the middle");
            // warm: more red than blue added
            var (dr, db) = Added(plain, lit);
            Expect.That(dr > db * 1.5, $"in the glow's colour: red +{dr:F0}, blue +{db:F0}");

            // a converted model (its materials not saved): the glow is its only material and doesn't tint it
            var data = new ModelData { Name = "ball" };
            data.Meshes.Add(FlatLitChecks.Ball().Data);
            data.Materials.Add(new MaterialData { Name = "dark", BaseColor = new Vector4(0.15f, 0.15f, 0.2f, 1), Metallic = 0, Roughness = 0.6f });
            data.Nodes.Add(new ModelNode { Name = "ball", Parent = -1, Local = Matrix4x4.Identity, Mesh = 0 });
            rr.ModelLoader = _ => data;
            ball.SetActive(false);
            var asModel = scene.Spawn("Muse model");
            asModel.transform.position = new Vector3(0, 1.7f, -6);
            var model = asModel.AddComponent<Model>();
            model.model = "ball.kmodel";
            var modelPlain = Draw();
            var modelMats = model.sharedMaterials;
            Array.Resize(ref modelMats, modelMats.Length + 1);
            modelMats[^1] = glow;
            model.sharedMaterials = modelMats;
            var modelLit = Draw();
            int modelGlow = Changed(modelPlain, modelLit), modelDarker = Darker(modelPlain, modelLit);
            Expect.That(modelGlow > 1500 && modelDarker == 0, $"a model glows the same way: {modelGlow} px brighter, {modelDarker} darker");
            glow.SetFloat("_Intensity", 0);
            Expect.Equal(0, Changed(modelPlain, Draw()), "and its own colour is kept under the glow (at intensity 0, unchanged)");
            scene.Destroy(asModel);
            ball.SetActive(true);
            mr.sharedMaterials = [mats[0]];

            // the composer's ring: a loop of points on the ground, added in its colour by its alpha
            var bare = Draw();
            var ringObject = scene.Spawn("Inspiration Ring");
            ringObject.transform.position = new Vector3(0, 0.05f, -6);
            ringObject.transform.rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
            var ring = ringObject.AddComponent<LineRenderer>();
            ring.useWorldSpace = false;
            ring.loop = true;
            ring.alignment = LineAlignment.TransformZ;
            ring.positionCount = 48;
            for (int i = 0; i < 48; i++)
            {
                float a = i * MathF.PI * 2 / 48;
                ring.SetPosition(i, new Vector3(MathF.Cos(a), MathF.Sin(a), 0) * 2.5f);
            }
            ring.widthMultiplier = 0.15f;
            ring.sharedMaterial = new Material(Shader.Find("Bards/Inspiration Ring")) { name = "Inspiration Ring (runtime)" };
            ring.startColor = ring.endColor = new Color(1, 0.9f, 0.6f, 0.6f);
            var ringed = Draw();
            int ringPx = Changed(bare, ringed), ringDarker = Darker(bare, ringed);
            Expect.That(ringPx > 300 && ringDarker == 0, $"the ring adds light: {ringPx} px brighter, {ringDarker} darker");
            ring.startColor = ring.endColor = new Color(1, 0.9f, 0.6f, 0);
            Expect.Equal(0, Changed(bare, Draw()), "at alpha 0 the ring adds nothing");
            ring.startColor = ring.endColor = new Color(1, 0.9f, 0.6f, 0.6f);
            glow.SetFloat("_Intensity", 1.5f);
            mr.sharedMaterials = mats;

            // nothing allocated a frame
            var into = new byte[W * H * 4];
            long bytes = 0;
            var perFrame = new long[13];   // which frame allocated (an intermittent 6480 B once on Mac CI)
            for (int f = 0; f < 13; f++)
            {
                r.Step();
                long at = GC.GetAllocatedBytesForCurrentThread();
                rr.RenderAndRead(scene, into);
                perFrame[f] = GC.GetAllocatedBytesForCurrentThread() - at;
                if (f >= 3) bytes += perFrame[f];
            }
            Expect.That(bytes <= 1024, $"10 frames allocate {bytes} B (by frame, the first 3 not counted: {string.Join(" ", perFrame)}; {GC.CollectionCount(0)} gen-0 collections)");
            Note.Add($"glow {glowing} px, {radius} px round (rim {edge} vs middle {middle}, red +{dr:F0} blue +{db:F0}); model {modelGlow} px; ring {ringPx} px; {bytes} B over 10 frames");
        }
        finally { Log.Written -= Count; }
        Expect.Equal(0, logged, "no \"not yet\" for the Inspiration shaders");
    }

    static int Sum(byte[] p, int i) => p[i] + p[i + 1] + p[i + 2];

    static int Changed(byte[] a, byte[] b)
    {
        int k = 0;
        for (int i = 0; i < a.Length; i += 4) if (Math.Abs(Sum(a, i) - Sum(b, i)) >= 6) k++;
        return k;
    }

    static int Darker(byte[] before, byte[] after)
    {
        int k = 0;
        for (int i = 0; i < before.Length; i += 4) if (Sum(after, i) < Sum(before, i) - 6) k++;
        return k;
    }

    /// <summary>The middle and half the width of what changed.</summary>
    static (int x, int y, int radius) Extent(byte[] before, byte[] after)
    {
        int x0 = W, x1 = -1, y0 = H, y1 = -1;
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int i = (y * W + x) * 4;
                if (Math.Abs(Sum(after, i) - Sum(before, i)) < 6) continue;
                x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
            }
        return x1 < 0 ? (W / 2, H / 2, 0) : ((x0 + x1) / 2, (y0 + y1) / 2, (x1 - x0) / 2);
    }

    static int Gain(byte[] before, byte[] after, int x, int y) { int i = (y * W + x) * 4; return Sum(after, i) - Sum(before, i); }

    static (double r, double b) Added(byte[] before, byte[] after)
    {
        double r = 0, b = 0;
        for (int i = 0; i < before.Length; i += 4) { r += Math.Max(0, after[i] - before[i]); b += Math.Max(0, after[i + 2] - before[i + 2]); }
        return (r, b);
    }
}
