using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using Kettle.Platform;
using Kettle.Render;
using Kettle.Render.Import;

namespace Kettle.Checks;

/// <summary>Milestone 4: glTF models, materials and textures. The checks' own test model is written by hand
/// (<see cref="GltfFixture"/>); Bards' models are read from a clone of Bards when there is one (never written).</summary>
static class ModelChecks
{
    /// <summary>Bards' models, if a clone is beside the engine or named by KETTLE_BARDS.</summary>
    internal static string[] BardsModels()
    {
        foreach (var root in new[] { Environment.GetEnvironmentVariable("KETTLE_BARDS"), Path.Combine(Paths.Engine, "..", "..", "bards"), @"C:\Projects\bards" })
        {
            if (string.IsNullOrEmpty(root)) continue;
            string dir = Path.Combine(root, "Assets", "Models");
            if (Directory.Exists(dir)) return Directory.GetFiles(dir, "*.glb").Order(StringComparer.Ordinal).ToArray();
        }
        return Array.Empty<string>();
    }

    [Check("model-import", Order = 36)]
    static void Import()
    {
        var glb = GltfFixture.TestModel();
        var m = GltfImport.Import(glb, "test");
        Expect.Equal(3, m.Meshes.Count, "meshes");
        Expect.Equal(3, m.Materials.Count, "materials");
        Expect.Equal(3, m.Nodes.Count, "nodes");
        Expect.Equal(1, m.Textures.Count, "textures");
        var tex = m.Textures[0];
        Expect.That(tex.Srgb && tex.Width == 64 && tex.Levels.Count == 7, $"base colour texture: sRGB 64×64 with 7 mips, got {tex.Width}×{tex.Height}, {tex.Levels.Count} levels");
        Expect.Equal(AlphaMode.Blend, m.Materials[2].Alpha, "glass blends");
        Expect.That(m.Materials[2].DoubleSided && !m.Materials[0].DoubleSided, "double-sided flags");
        Expect.That(Math.Abs(m.Materials[1].Metallic - 1) < 1e-6 && Math.Abs(m.Materials[1].Roughness - 0.35f) < 1e-6, "brass factors");
        foreach (var mesh in m.Meshes)
        {
            Expect.Equal(0, mesh.BadTriangles(), $"{mesh.Name}: triangles wound against their normals after the mirror");
            Expect.That(mesh.Vertices.All(v => v.Tangent != default), $"{mesh.Name}: every vertex has a tangent");
        }
        // the box went in at x = 0 (mirrored there and back); the spire at +1.3 in Kettle's space
        var world = m.WorldMatrices();
        Expect.That(Math.Abs(world[1].Translation.X - 1.3f) < 1e-5f, $"spire position mirrored back: {world[1].Translation}");
        Expect.Equal(m.Meshes[1].Indices.Count, m.Meshes[1].Vertices.Count, "flat normals made (no shared corners) for the spire, which has none in the file");

        // the cooked forms read back exactly
        var cooked = ModelFormat.Write(m);
        var back = ModelFormat.Read(cooked, "test");
        Expect.That(ModelFormat.Write(back).AsSpan().SequenceEqual(cooked), ".kmodel round trip");
        var ktx = Ktx2.Write(tex);
        var t2 = Ktx2.Read(ktx);
        Expect.That(t2.Width == 64 && t2.Srgb && t2.Levels.Count == 7 && t2.Levels.Zip(tex.Levels).All(p => p.First.AsSpan().SequenceEqual(p.Second)), "KTX2 round trip");
        Expect.That(Ktx2.Is(ktx) && BitConverter.ToUInt32(ktx, 12) == 43, "KTX2: VK_FORMAT_R8G8B8A8_SRGB");

        // what a build does with them
        Expect.That(ModelFormat.Is(Kettle.Pipeline.Cookers.Cook("models/test.glb", glb, null)), "a .glb cooks to .kmodel");
        Expect.That(Ktx2.Is(Kettle.Pipeline.Cookers.Cook("textures/checker.png", GltfFixture.Checker(16, 2, (0, 0, 0), (255, 255, 255)), null)), "a .png cooks to KTX2");
        Expect.Equal("copy", Kettle.Pipeline.Cookers.Settings("scenes/a.scene.json", null), "other files are copied");

        // Bards' models: each imports, wound the right way round
        int imported = 0, triangles = 0, textures = 0;
        foreach (var f in BardsModels())
        {
            var bm = GltfImport.Import(File.ReadAllBytes(f), Path.GetFileNameWithoutExtension(f));
            foreach (var mesh in bm.Meshes)
            {
                int bad = mesh.BadTriangles();
                Expect.That(bad <= mesh.Indices.Count / 3 / 100, $"{Path.GetFileName(f)} {mesh.Name}: {bad} of {mesh.Indices.Count / 3} triangles wound against their normals");
                triangles += mesh.Indices.Count / 3;
            }
            textures += bm.Textures.Count;
            ModelFormat.Read(ModelFormat.Write(bm), f);
            imported++;
        }
        Note.Add(imported > 0 ? $"test model and {imported} of Bards' models ({triangles} triangles, {textures} textures) imported and cooked"
                              : "test model imported and cooked (no Bards clone here)");
    }

    // ---- on the GPU ----

    static string Id(int n) => (0x4d6f64656c000000L + n).ToString("x16");

    /// <summary>A scene of a ground, a low sun, a camera and models (path, position, uniform scale, yaw).</summary>
    internal static string Scene(IEnumerable<(string path, Vector3 pos, float scale, float yaw)> models, Vector3 camera, Vector3 cameraEuler, float fov)
    {
        static string V(Vector3 v) => string.Create(CultureInfo.InvariantCulture, $"[{v.X}, {v.Y}, {v.Z}]");
        int n = 1;
        var sb = new StringBuilder("{\"kettle\": \"scene\", \"version\": 2, \"name\": \"Models\", \"objects\": [\n");
        sb.Append($"{{\"$id\": \"{Id(n++)}\", \"name\": \"Sun\", \"components\": [{{\"$type\": \"Transform\", \"$id\": \"{Id(n++)}\", \"localRotation\": [38, -35, 0]}}, ");
        sb.Append($"{{\"$type\": \"Light\", \"$id\": \"{Id(n++)}\", \"kind\": \"directional\", \"color\": \"#FFF2DC\", \"intensity\": 1.3}}]}},\n");
        sb.Append($"{{\"$id\": \"{Id(n++)}\", \"name\": \"Camera\", \"components\": [{{\"$type\": \"Transform\", \"$id\": \"{Id(n++)}\", \"localPosition\": {V(camera)}, \"localRotation\": {V(cameraEuler)}}}, ");
        sb.Append($"{{\"$type\": \"Camera\", \"$id\": \"{Id(n++)}\", \"fov\": {fov.ToString(CultureInfo.InvariantCulture)}, \"background\": \"#A9C8E8\"}}]}},\n");
        sb.Append($"{{\"$id\": \"{Id(n++)}\", \"name\": \"Ground\", \"components\": [{{\"$type\": \"Transform\", \"$id\": \"{Id(n++)}\", \"localScale\": [40, 1, 40]}}, ");
        sb.Append($"{{\"$type\": \"Shape\", \"$id\": \"{Id(n++)}\", \"mesh\": \"plane\", \"color\": \"#8DBB6A\"}}]}}");
        int k = 0;
        foreach (var (path, pos, scale, yaw) in models)
        {
            sb.Append($",\n{{\"$id\": \"{Id(n++)}\", \"name\": \"Model{k++}\", \"components\": [{{\"$type\": \"Transform\", \"$id\": \"{Id(n++)}\", \"localPosition\": {V(pos)}, ");
            sb.Append($"\"localRotation\": [0, {yaw.ToString(CultureInfo.InvariantCulture)}, 0], \"localScale\": {V(new Vector3(scale))}}}, ");
            sb.Append($"{{\"$type\": \"Model\", \"$id\": \"{Id(n++)}\", \"model\": {System.Text.Json.JsonSerializer.Serialize(path)}}}]}}");
        }
        sb.Append("\n]}");
        return sb.ToString();
    }

    internal static LiveScene Load(string json)
    {
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        return r.Load(SceneFormat.Read(json, "models"), "models");
    }

    /// <summary>A model's size and the height of its lowest point, to stand it on the ground at a chosen size.</summary>
    static (float size, float bottom, Vector3 centre) Bounds(ModelData m)
    {
        var w = m.WorldMatrices();
        var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
        for (int i = 0; i < m.Nodes.Count; i++)
            if (m.Nodes[i].Mesh >= 0)
                foreach (var v in m.Meshes[m.Nodes[i].Mesh].Vertices) { var p = Vector3.Transform(v.Position, w[i]); min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
        var size = max - min;
        return (MathF.Max(size.X, MathF.Max(size.Y, size.Z)), min.Y, (min + max) / 2);
    }

    [Check("render-models", Order = 37)]
    static void Render()
    {
        string dir = Paths.Scratch("models");
        File.WriteAllBytes(Path.Combine(dir, "test.glb"), GltfFixture.TestModel());
        int warnings = Log.Warnings;

        // close up on the test model: the checker texture, the brass spire and the see-through pane
        using (var rr = RenderChecks.NewRenderer(640, 360))
        {
            rr.ModelLoader = RenderCookers.EditorLoader(dir);
            var scene = Load(Scene(new[] { ("test.glb", Vector3.Zero, 1f, 0f) }, new Vector3(0.3f, 2.2f, -3.6f), new Vector3(28, 0, 0), 50));
            // a host uploads a scene's models as it comes in: the frame then loads nothing more
            Expect.That(rr.Preload("test.glb") && rr.ModelsLoaded == 1 && rr.Preload("test.glb") && rr.ModelsLoaded == 1, $"Preload uploads once: {rr.ModelsLoaded}");
            var px = rr.RenderAndRead(scene);
            GpuDevice.WritePng(Path.Combine(dir, "close.png"), px, 640, 360);
            Expect.Equal(1, rr.ModelsLoaded, "models loaded");
            // its box, from the loaded parts (the editor frames and outlines a Model by it)
            var drawn = scene.roots.Select(e => e.GetComponent<Model>()).First(c => c != null);
            var box = drawn.localBounds;
            Expect.That(box.size.X > 0.5f && box.size.Y > 0.5f && box.size.Z > 0.2f, $"a loaded Model's localBounds: {box}");
            Expect.Equal(4, rr.Draws, "draws: ground, box, spire, pane");
            int red = 0, cream = 0, blue = 0;
            for (int i = 0; i < px.Length; i += 4)
            {
                int r = px[i], g = px[i + 1], b = px[i + 2];
                if (r > g + 70 && r > b + 70) red++;
                if (r > 200 && g > 190 && b > 160) cream++;
                if (b > r + 40 && b > g + 10 && b < 250) blue++;
            }
            Expect.That(red > 2000 && cream > 2000, $"checker texture: {red} red and {cream} cream pixels");
            Expect.That(blue > 2000, $"blue glass over the scene: {blue} pixels");
        }

        // a gallery of Bards' models, each stood on the ground at about the same size
        var bards = BardsModels();
        var items = new List<(string, Vector3, float, float)> { ("test.glb", new Vector3(0, 0, -1.6f), 0.8f, 0) };
        float spacing = 1.55f, x0 = -(bards.Length - 1) * spacing / 2;
        for (int i = 0; i < bards.Length; i++)
        {
            var b = Bounds(GltfImport.Import(File.ReadAllBytes(bards[i]), "bounds"));
            float s = 1.2f / MathF.Max(b.size, 1e-3f);
            items.Add((bards[i], new Vector3(x0 + i * spacing - b.centre.X * s, -b.bottom * s, 1.2f - b.centre.Z * s), s, 0));
        }
        using (var rr = RenderChecks.NewRenderer(960, 540))
        {
            rr.ModelLoader = RenderCookers.EditorLoader(dir);
            var scene = Load(Scene(items, new Vector3(0, 3.4f, -7.6f), new Vector3(22, 0, 0), 55));
            var px = rr.RenderAndRead(scene);
            GpuDevice.WritePng(Paths.Of("docs/status/m4-models.png"), px, 960, 540);
            Expect.Equal(items.Count, rr.ModelsLoaded, "every model loaded");
            Expect.Equal(warnings, Log.Warnings, "no warnings loading models");

            // drawing models allocates nothing once they're loaded
            for (int i = 0; i < 60; i++) rr.Render(scene);
            var sw = Stopwatch.StartNew();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 30; i++) rr.Render(scene);
            rr.Device.WaitIdle();
            Expect.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before, "bytes allocated drawing 30 frames of models");
            Note.Add($"{items.Count} models, {rr.Draws} draws, {sw.Elapsed.TotalMilliseconds / 30:F1} ms a frame at 960x540; {(bards.Length > 0 ? $"{bards.Length} from Bards" : "no Bards clone here")}");
        }
    }
}
