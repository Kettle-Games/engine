using System.Numerics;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Bards' masonry on Kettle's "Kettle/Flat Lit" (FlatLitChecks has the flat look itself).</summary>
static class BardsMasonryChecks
{
    const int W = 480, H = 270;

    /// <summary>Bards' masonry (shaders/details/Masonry in this repository): a surface detail on Flat Lit, switched
    /// on by the material's _Masonry or _MASONRY_ON.</summary>
    [Check("port-bards-masonry", Order = 43)]
    static void Masonry()
    {
        using var rr = RenderChecks.NewRenderer(W, H, BardsPort.Dir);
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
        wall.AddComponent<MeshFilter>().sharedMesh = FlatLitChecks.Wall();
        wall.AddComponent<MeshRenderer>().sharedMaterial = mat;

        var plain = Draw();
        Expect.That(rr.FoliageCopies == 1, $"drawn with the flat look: {rr.FoliageCopies} copies");
        double flatSpread = FlatLitChecks.Spread(plain, bare);
        mat.SetFloat("_Masonry", 1);
        var stone = Draw();
        GpuDevice.WritePng(BardsPort.Of("docs/status/masonry.png"), stone, W, H);
        int blocks = FlatLitChecks.Changed(plain, stone);
        double stoneSpread = FlatLitChecks.Spread(stone, bare);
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
        int relief = FlatLitChecks.Changed(stone, flatStones);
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
        Expect.That(rr.FoliageCopies == 0 && FlatLitChecks.Changed(pbr, bare) > 2000, $"without Unity's material, the model's own: {rr.FoliageCopies} flat copies");
        model.sharedMaterial = mat;
        var modelStone = Draw();
        int same = FlatLitChecks.Changed(stone, modelStone);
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
        int farChanged = FlatLitChecks.Changed(farStone, farPlain);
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
