using System.Numerics;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Bards' flat look ("Kettle/Flat Lit"): matte, faceted from per-pixel face normals, the baked vertex shades,
/// a property block's tint, emission, wind sway and Bards' fog, through the foliage shader's flat mode.</summary>
static class FlatLitChecks
{
    const int W = 480, H = 270;

    /// <summary>A coarse ball with smooth normals and a dark band of vertex colours round its middle.</summary>
    internal static Mesh Ball()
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
        Shader.SetGlobalVector("_Wind", Vector4.Zero);
        int logged = 0;
        void Count(string level, string line) { if (line.Contains("\"Kettle/Flat Lit\"")) logged++; }
        Log.Written += Count;
        try
        {
            byte[] Draw() { r.Step(); return rr.RenderAndRead(scene); }
            var bare = Draw();
            var mat = new Material(Shader.Find("Kettle/Flat Lit")) { name = "flat" };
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
            Shader.SetGlobalVector("_Wind", new Vector4(0.4f, 0, 0, 0.3f));
            var leaning = Draw();
            Shader.SetGlobalVector("_Wind", Vector4.Zero);
            int moved = Changed(still, leaning);
            Expect.That(moved > 100, $"the wind leans it: {moved} px");
            mat.SetFloat("_WindSway", 0);

            // skinned: the lit shader's flat mode (the foliage shader can't move bones), looking the same as the rigid one
            var skinMesh = Ball();
            skinMesh.bindposes = [Matrix4x4.Identity];
            skinMesh.boneWeights = Enumerable.Range(0, skinMesh.vertexCount).Select(_ => new BoneWeight { weight0 = 1 }).ToArray();
            var skinned = scene.Spawn("Skinned ball");
            skinned.transform.position = new Vector3(0, 1, 0);
            var smr = skinned.AddComponent<SkinnedMeshRenderer>();
            smr.sharedMesh = skinMesh;
            smr.bones = [skinned.transform];
            smr.sharedMaterial = mat;
            mr.enabled = false;
            var skin = Draw();
            var (sr, sg, sb) = Mean(skin, bare);
            int skinDiff = Changed(faceted, skin);
            Expect.That(rr.FoliageCopies == 0 && Math.Abs(sr - fr) < 12 && Math.Abs(sg - fg) < 12 && Math.Abs(sb - fb) < 12,
                $"skinned, as the rigid one: ({sr:F0}, {sg:F0}, {sb:F0}) against ({fr:F0}, {fg:F0}, {fb:F0}), {skinDiff} px differ");
            mat.SetFloat("_Faceted", 0);
            int skinFacets = Changed(skin, Draw());
            mat.SetFloat("_Faceted", 1);
            Expect.That(skinFacets > 300, $"skinned faceted differs from smooth: {skinFacets} px");
            scene.Destroy(skinned);
            mr.enabled = true;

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
            Note.Add($"({fr:F0}, {fg:F0}, {fb:F0}); faceted vs smooth {facets} px, vertex shades {band} px, tint ({br:F0}, {bg:F0}, {bb:F0}), wind {moved} px; skinned ({sr:F0}, {sg:F0}, {sb:F0}), {skinDiff} px off the rigid, faceted {skinFacets} px; {bytes} B over 10 frames");
        }
        finally { Log.Written -= Count; }
        Expect.Equal(0, logged, "no \"not yet\" for the flat look");
    }

    /// <summary>A wall 4 m wide and 2.5 m high facing -z, its uv0 in metres (as Bards' masonry wants).</summary>
    internal static Mesh Wall()
    {
        var m = new Mesh { name = "wall" };
        m.SetVertices(new List<Vector3> { new(-2, 0, 0), new(2, 0, 0), new(-2, 2.5f, 0), new(2, 2.5f, 0) });
        m.SetNormals(new List<Vector3> { -Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitZ });
        m.SetUVs(0, new List<Vector2> { new(0, 0), new(4, 0), new(0, 2.5f), new(4, 2.5f) });
        m.SetTriangles(new List<int> { 0, 2, 1, 2, 3, 1 }, 0);
        m.RecalculateBounds();
        return m;
    }

    /// <summary>The spread of brightness over the pixels the wall changed.</summary>
    internal static double Spread(byte[] px, byte[] bare)
    {
        double sum = 0, sq = 0; int k = 0;
        for (int i = 0; i < px.Length; i += 4)
        {
            if (Math.Abs(px[i] - bare[i]) + Math.Abs(px[i + 1] - bare[i + 1]) + Math.Abs(px[i + 2] - bare[i + 2]) < 12) continue;
            double l = 0.3 * px[i] + 0.6 * px[i + 1] + 0.1 * px[i + 2];
            sum += l; sq += l * l; k++;
        }
        if (k == 0) return 0;
        double mean = sum / k;
        return Math.Sqrt(Math.Max(sq / k - mean * mean, 0));
    }

    /// <summary>Bards' masonry (engine/ports/bards/shaders/details/Masonry): a surface detail on Flat Lit, switched
    /// on by the material's _Masonry or _MASONRY_ON.</summary>
    [Check("port-bards-masonry", Order = 43)]
    static void Masonry()
    {
        using var rr = RenderChecks.NewRenderer(W, H, "ports/bards");
        rr.TemporalAntialiasing = false;
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
        var eye = new Vector3(0.6f, 1.6f, -3.2f);
        rr.SetCamera(eye, RenderChecks.Look(eye, new Vector3(0, 1.2f, 0)), 50);
        Shader.SetGlobalVector("_Wind", Vector4.Zero);
        byte[] Draw() { r.Step(); return rr.RenderAndRead(scene); }
        var bare = Draw();
        var mat = new Material(Shader.Find("Kettle/Flat Lit")) { name = "stone" };
        mat.SetColor("_BaseColor", new Color(0.72f, 0.68f, 0.6f));
        mat.SetFloat("_Faceted", 0);
        var wall = scene.Spawn("Wall");
        wall.transform.position = new Vector3(0, 0, 0.5f);
        wall.AddComponent<MeshFilter>().sharedMesh = Wall();
        wall.AddComponent<MeshRenderer>().sharedMaterial = mat;

        var plain = Draw();
        Expect.That(rr.FoliageCopies == 1, $"drawn with the flat look: {rr.FoliageCopies} copies");
        double flatSpread = Spread(plain, bare);
        mat.SetFloat("_Masonry", 1);
        var stone = Draw();
        GpuDevice.WritePng(Paths.Of("docs/status/render/flat-lit-masonry.png"), stone, W, H);
        int blocks = Changed(plain, stone);
        double stoneSpread = Spread(stone, bare);
        Expect.That(blocks > 2000, $"the masonry changes the wall: {blocks} px");
        Expect.That(stoneSpread > flatSpread + 4, $"blocks and joints vary it: spread {stoneSpread:F1} against {flatSpread:F1}");

        // the joints take the mortar's colour
        mat.SetColor("_MortarColor", new Color(0.1f, 0.6f, 0.1f));
        var green = Draw();
        int joints = 0;
        for (int i = 0; i < green.Length; i += 4) if (green[i + 1] > green[i] + 25 && green[i + 1] > green[i + 2] + 25 && !(bare[i + 1] > bare[i] + 25)) joints++;
        Expect.That(joints > 300, $"the joints show the mortar: {joints} px");
        mat.SetColor("_MortarColor", new Color(0.5f, 0.48f, 0.45f));

        // relief off (no normal, parallax or joint shadow): still blocks, but less shaded
        mat.SetFloat("_BlockNormal", 0); mat.SetFloat("_BlockParallax", 0); mat.SetFloat("_JointShadow", 0);
        var flatStones = Draw();
        int relief = Changed(stone, flatStones);
        Expect.That(relief > 200, $"the relief shades it: {relief} px");
        mat.SetFloat("_BlockNormal", 1); mat.SetFloat("_BlockParallax", 1); mat.SetFloat("_JointShadow", 0.65f);

        // a converted model (a .kmodel with its own plain material) keeping Unity's material: drawn with the flat look
        var wallMesh = wall.GetComponent<MeshFilter>().sharedMesh;
        var data = new ModelData { Name = "wall" };
        data.Meshes.Add(wallMesh.Data);
        data.Materials.Add(new MaterialData { Name = "plain", BaseColor = new Vector4(0.5f, 0.5f, 0.5f, 1), Metallic = 0, Roughness = 0.8f });
        data.Nodes.Add(new ModelNode { Name = "wall", Parent = -1, Local = Matrix4x4.Identity, Mesh = 0 });
        rr.ModelLoader = _ => data;
        wall.GetComponent<MeshRenderer>().enabled = false;
        var asModel = scene.Spawn("Wall model");
        asModel.transform.position = new Vector3(0, 0, 0.5f);
        var model = asModel.AddComponent<Model>();
        model.model = "wall.kmodel";
        var pbr = Draw();
        Expect.That(rr.FoliageCopies == 0 && Changed(pbr, bare) > 2000, $"without Unity's material, the model's own: {rr.FoliageCopies} flat copies");
        model.sharedMaterial = mat;
        var modelStone = Draw();
        int same = Changed(stone, modelStone);
        Expect.That(rr.FoliageCopies == 1 && same < 50, $"with it, the same masonry as the mesh's: {rr.FoliageCopies} flat copies, {same} px differ");
        scene.Destroy(asModel);
        wall.GetComponent<MeshRenderer>().enabled = true;

        // far off, a block a few pixels: it fades to the flat average, no joints flickering
        var far = new Vector3(0.6f, 1.6f, -160f);
        rr.SetCamera(far, RenderChecks.Look(far, new Vector3(0, 1.2f, 0)), 50);
        var farStone = Draw();
        mat.SetFloat("_Masonry", 0);
        var farPlain = Draw();
        mat.SetFloat("_Masonry", 1);
        int farChanged = Changed(farStone, farPlain);
        Expect.That(farChanged < 40, $"far off it reads as one colour: {farChanged} px differ");
        rr.SetCamera(eye, RenderChecks.Look(eye, new Vector3(0, 1.2f, 0)), 50);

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
        Note.Add($"blocks {blocks} px, spread {stoneSpread:F1} vs {flatSpread:F1}, mortar {joints} px, relief {relief} px, model {same} px, far {farChanged} px; {bytes} B over 10 frames");
    }
}
