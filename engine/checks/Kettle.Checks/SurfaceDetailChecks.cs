using System.Numerics;
using Kettle.Pipeline;
using Kettle.Pipeline.Shaders;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>A game's own surface detail (docs/Shaders.md, "Surface details"): Meadow's tiles
/// (games/Meadow/shaders/details/Tiles) on "Kettle/Flat Lit", cooked into a variant of the foliage program and drawn
/// where a material switches it on.</summary>
static class SurfaceDetailChecks
{
    const int W = 480, H = 270;

    [Check("render-surface-detail", Order = 43, Errors = ["surface detail Wet"])]
    static void Tiles()
    {
        // the pipeline's side: the project's details, the program each extends, and its variant for every GPU
        var found = ShaderCompiler.Details(Paths.Of("games/Meadow"));
        Expect.That(found.TryGetValue("Tiles", out var tiles) && tiles.Program == "foliage" && tiles.Variant == "foliage+Tiles",
            $"Meadow's details: {string.Join(", ", found.Values.Select(d => d.Variant))}");
        var cache = new ContentCache(Paths.Scratch("detail-shader-cache"));
        string msl = System.Text.Encoding.UTF8.GetString(ShaderCompiler.Library(Paths.Engine, ShaderBytecode.Msl, cache, keptSpirv: true, projectRoot: Paths.Of("games/Meadow"))("foliage+Tiles", ShaderStage.Fragment));
        Expect.That(msl.Contains("fragment ") && msl.Contains("PSMain("), "the variant in MSL (from its kept SPIR-V, as a Mac reads it)");
        Expect.Throws<FileNotFoundException>(() => ShaderCompiler.Library(Paths.Engine, ShaderBytecode.Spirv, cache, keptSpirv: true)("foliage+Tiles", ShaderStage.Fragment),
            "without the project, no variant", "foliage+Tiles");
        Expect.Equal("foliage", ShaderCompiler.DetailProgram("Kettle/Flat Lit"), "Flat Lit's program");
        Expect.Equal("terrain", ShaderCompiler.DetailProgram("Kettle/Flat Terrain"), "Flat Terrain's program");
        Expect.Equal((string)null, ShaderCompiler.DetailProgram("Kettle/Water"), "Water takes no detail");

        // a detail that can't be read is named and left out; the others still load
        string bad = Paths.Scratch("bad-details");
        Directory.CreateDirectory(Path.Combine(bad, "shaders", "details"));
        File.WriteAllText(Path.Combine(bad, "shaders", "details", "Wet.json"), "{\"extends\": \"Kettle/Water\", \"on\": {\"float\": \"_Wet\"}}");
        File.WriteAllText(Path.Combine(bad, "shaders", "details", "Ok.json"), "{\"extends\": \"Kettle/Flat Lit\", \"on\": {\"float\": \"_Ok\"}}");
        File.WriteAllText(Path.Combine(bad, "shaders", "details", "Ok.hlsli"), "void Detail(inout DetailSurface s) { s.albedo *= 0.5; }");
        // a scratch project keeps no SPIR-V: where DXC doesn't run (a Mac) its Ok variant can't be compiled, only named
        if (!ShaderCompiler.DxcRuns) ExpectLog.Error("surface detail Ok: its program foliage+Ok can't be loaded");
        int errors = 0;
        void Count(string level, string line) { if (line.Contains("surface detail Wet") && line.Contains("Kettle/Water")) errors++; }
        Log.Written += Count;
        try
        {
            using var other = RenderChecks.NewRenderer(64, 64, bad);
            Expect.Equal("Ok", string.Join(",", other.SurfaceDetailNames), "the readable detail loads");
        }
        finally { Log.Written -= Count; }
        Expect.Equal(1, errors, "the one extending Water is named");

        // the renderer's side: a wall on Flat Lit, its material switching Meadow's tiles on
        using var rr = RenderChecks.NewRenderer(W, H, "games/Meadow");
        rr.TemporalAntialiasing = false;
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
        var eye = new Vector3(0.6f, 1.6f, -3.2f);
        rr.SetCamera(eye, RenderChecks.Look(eye, new Vector3(0, 1.2f, 0)), 50);
        Shader.SetGlobalVector("_Wind", Vector4.Zero);
        byte[] Draw() { r.Step(); return rr.RenderAndRead(scene); }
        var bare = Draw();
        var mat = new Material(Shader.Find("Kettle/Flat Lit")) { name = "floor" };
        mat.SetColor("_BaseColor", new Color(0.8f, 0.75f, 0.65f));
        mat.SetFloat("_Faceted", 0);
        var wall = scene.Spawn("Wall");
        wall.transform.position = new Vector3(0, 0, 0.5f);
        wall.AddComponent<MeshFilter>().sharedMesh = FlatLitChecks.Wall();
        wall.AddComponent<MeshRenderer>().sharedMaterial = mat;
        var plain = Draw();
        Expect.That(rr.SurfaceDetailNames.Contains("Tiles"), "Meadow's tiles read from its project");

        mat.SetFloat("_Tiles", 1);
        var tiled = Draw();
        GpuDevice.WritePng(Paths.Of("docs/status/render/surface-detail-tiles.png"), tiled, W, H);
        int changed = FlatTerrainChecks.Changed(plain, tiled);
        double spread = FlatLitChecks.Spread(tiled, bare), flatSpread = FlatLitChecks.Spread(plain, bare);
        Expect.That(changed > 2000, $"the tiles change the wall: {changed} px");
        Expect.That(spread > flatSpread + 3, $"tiles and grout vary it: spread {spread:F1} against {flatSpread:F1}");

        // its values come from the material: green grout shows in the joints
        mat.SetColor("_GroutColor", new Color(0.1f, 0.7f, 0.1f));
        var green = Draw();
        int grout = 0;
        for (int i = 0; i < green.Length; i += 4) if (green[i + 1] > green[i] + 25 && green[i + 1] > green[i + 2] + 25 && !(bare[i + 1] > bare[i] + 25)) grout++;
        Expect.That(grout > 300, $"the grout shows the material's colour: {grout} px");
        mat.SetColor("_GroutColor", new Color(0.35f, 0.33f, 0.3f));

        // switched off, the wall is as it was; the keyword switches it on as the float does
        mat.SetFloat("_Tiles", 0);
        Expect.Equal(0, FlatTerrainChecks.Changed(plain, Draw()), "off: the plain wall");
        mat.EnableKeyword("_TILES_ON");
        Expect.Equal(0, FlatTerrainChecks.Changed(tiled, Draw()), "the keyword: the same tiles");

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
        Note.Add($"tiles {changed} px, spread {spread:F1} vs {flatSpread:F1}, grout {grout} px; {bytes} B over 10 frames");
    }
}
