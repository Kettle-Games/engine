using System.Numerics;
using Kettle.Kernel;
using Kettle.Platform;
using Kettle.Render;
using Kettle.Render.Import;
using Kettle.Terrain;

namespace Kettle.Checks;

/// <summary>
/// Goal 6 in the renderer: a picture, a material file and a model saved in another program show at once in the running
/// scene (Runtime.ChangedOnDisk). The picture and the material are read again into the same objects (what holds them
/// keeps them; their GPU copies go up again, the picture at its new size); the model is let go and loaded again. Drawn
/// frames allocate nothing while nothing changes.
/// </summary>
static class OutsideReloadChecks
{
    static byte[] Png(int size, byte r, byte g, byte b)
    {
        var px = new byte[size * size * 4];
        for (int i = 0; i < px.Length; i += 4) { px[i] = r; px[i + 1] = g; px[i + 2] = b; px[i + 3] = 255; }
        using var ms = new MemoryStream();
        new StbImageWriteSharp.ImageWriter().WritePng(px, size, size, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha, ms);
        return ms.ToArray();
    }

    static string Material(float r, float g, float b) =>
        "{\"kettle\": \"material\", \"version\": 1, \"shader\": \"Universal Render Pipeline/Lit\", \"colors\": {\"_BaseColor\": ["
        + string.Join(", ", new[] { r, g, b, 1f }.Select(v => v.ToString(System.Globalization.CultureInfo.InvariantCulture))) + "]}}";

    static byte[] Cube(float r, float g, float b) => GltfFixture.Write(
        [new GltfFixture.Part { Name = "Cube", Mesh = MeshData.Cube(), Material = 0, Position = new(0, 0.5f, 0) }],
        [$"{{\"name\":\"Paint\",\"pbrMetallicRoughness\":{{\"baseColorFactor\":[{r},{g},{b},1],\"metallicFactor\":0,\"roughnessFactor\":0.8}}}}"], []);

    // pixels of each strong hue: red, green, blue, yellow, magenta, cyan
    static int[] Hues(byte[] px)
    {
        var n = new int[6];
        for (int i = 0; i < px.Length; i += 4)
        {
            int r = px[i], g = px[i + 1], b = px[i + 2];
            if (r > g + 60 && r > b + 60) n[0]++;
            else if (g > r + 60 && g > b + 60) n[1]++;
            else if (b > r + 60 && b > g + 60) n[2]++;
            else if (r > b + 60 && g > b + 60) n[3]++;
            else if (r > g + 60 && b > g + 60) n[4]++;
            else if (g > r + 60 && b > r + 60) n[5]++;
        }
        return n;
    }

    [Check("render-outside-reload", Order = 38)]
    static void Reload()
    {
        string dir = Paths.Scratch("render-outside-reload");
        KernelChecks.CopyMeadow(dir);
        Directory.CreateDirectory(Path.Combine(dir, "Assets"));
        Directory.CreateDirectory(Path.Combine(dir, "terrains"));
        File.WriteAllBytes(Path.Combine(dir, "Assets", "ground.png"), Png(8, 210, 40, 40));          // red
        File.WriteAllText(Path.Combine(dir, "Assets", "box.material.json"), Material(0.1f, 0.8f, 0.1f));   // green
        File.WriteAllBytes(Path.Combine(dir, "Assets", "cube.glb"), Cube(0.9f, 0.85f, 0.1f));          // yellow
        File.WriteAllText(Path.Combine(dir, "terrains", "flat.terrain.json"), """
            {"kettle": "terrain", "version": 1, "size": [60, 10, 60], "resolution": 33, "base": {"height": 0},
             "paint": [{"name": "Ground", "diffuse": "Assets/ground.png", "tileSize": [60, 60], "tileOffset": [0, 0]}], "layers": []}
            """);
        using var k = Kernel.Kernel.Open(dir);
        var r = new Runtime { Deterministic = true, Editing = true };
        r.ReadFile = path => File.Exists(Path.Combine(dir, path)) ? File.ReadAllBytes(Path.Combine(dir, path)) : null;
        RenderModule.Register(r.Types);
        TerrainModule.Register(r, dir);
        var bridge = new LiveBridge(k, r);
        var live = bridge.Start();
        foreach (var line in new[]
        {
            "active World/Ground off", "active Player off",   // Meadow's own ground and its yellow player
            "create Ground with Transform localPosition=(-30, 0, -30) Terrain data=\"terrains/flat.terrain.json\" collide=false",
            "create Sun with Transform localRotation=(55, 20, 0) Light kind=Directional intensity=1.1",
            "create Box with Transform localPosition=(-2.5, 1, 0) localScale=(2, 2, 2) Shape mesh=cube m_Materials=[\"Assets/box.material.json\"]",
            "create Thing with Transform localPosition=(2.5, 0, 0) localScale=(2, 2, 2) Model model=Assets/cube.glb",
        })
        {
            var a = k.Run(line, Who.Check);
            Expect.That(a.Ok, $"`{line}`: {a.Text}");
        }
        var terrain = live.Find("Ground").GetComponent<Kettle.Terrain.Terrain>();
        terrain.materialTemplate = new Material(Shader.Find("Kettle/Flat Terrain")) { name = "ground" };
        var box = live.Find("Box").GetComponent<Shape>();
        var material = box.sharedMaterial;
        var picture = terrain.terrainData.terrainLayers[0].diffuseTexture;
        Expect.That(material != null && picture != null, "the box's material and the ground's picture load");

        using var rr = RenderChecks.NewRenderer(320, 180);
        rr.ModelLoader = RenderCookers.EditorLoader(dir);
        rr.TemporalAntialiasing = false;
        var eye = new Vector3(0, 9, -9);
        rr.SetCamera(eye, RenderChecks.Look(eye, new Vector3(0, 0, 0.5f)), 60);
        byte[] Shot(string name)
        {
            for (int i = 0; i < 3; i++) { r.Step(); rr.Render(bridge.Active); }
            var px = rr.RenderAndRead(bridge.Active);
            GpuDevice.WritePng(Path.Combine(dir, name + ".png"), px, 320, 180);
            return px;
        }
        var before = Hues(Shot("before"));
        Expect.That(before[0] > 5000 && before[1] > 300 && before[3] > 300, $"before: a red ground, a green box, a yellow model (red {before[0]}, green {before[1]}, yellow {before[3]})");

        // nothing changed: frames allocate nothing (after a few to settle)
        for (int i = 0; i < 10; i++) rr.Render(bridge.Active);
        rr.Device.WaitIdle();
        long b0 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++) rr.Render(bridge.Active);
        rr.Device.WaitIdle();
        long frameBytes = GC.GetAllocatedBytesForCurrentThread() - b0;
        Expect.Equal(0L, frameBytes, "bytes allocated over 20 frames, watching for changed files (a terrain's coarser chunks drawn too)");

        // saved in another program: the picture blue at twice the size, the material magenta, the model cyan
        File.WriteAllBytes(Path.Combine(dir, "Assets", "ground.png"), Png(16, 40, 40, 210));
        File.WriteAllText(Path.Combine(dir, "Assets", "box.material.json"), Material(0.8f, 0.1f, 0.8f));
        File.WriteAllBytes(Path.Combine(dir, "Assets", "cube.glb"), Cube(0.1f, 0.85f, 0.9f));
        foreach (var f in new[] { "Assets/ground.png", "Assets/box.material.json", "Assets/cube.glb" }) r.ChangedOnDisk(f);
        var after = Hues(Shot("after"));
        Expect.That(after[0] < before[0] / 20 && after[2] > 5000, $"the picture read again: the ground blue (red {after[0]}, blue {after[2]})");
        Expect.That(after[1] < before[1] / 10 && after[4] > 300, $"the material read again: the box magenta (green {after[1]}, magenta {after[4]})");
        Expect.That(after[3] < before[3] / 10 && after[5] > 300, $"the model loaded again: cyan (yellow {after[3]}, cyan {after[5]})");
        Expect.That(ReferenceEquals(box.sharedMaterial, material) && ReferenceEquals(terrain.terrainData.terrainLayers[0].diffuseTexture, picture),
            "the same Material and Texture2D, read again in place");
        Expect.That(picture.width == 16 && ReferenceEquals(r.Asset<Texture2D>("Assets/ground.png"), picture), $"the picture at its new size ({picture.width}), and still the project's asset");
        Expect.Equal(1, rr.ModelsLoaded, "one model loaded (the old one let go)");

        // a mesh asset (a converted mesh, as MeshFilter.sharedMesh holds it): read again into the same Mesh
        static byte[] Kmodel(MeshData mesh) { var m = new ModelData(); m.Meshes.Add(mesh); return ModelFormat.Write(m); }
        File.WriteAllBytes(Path.Combine(dir, "Assets", "rock.kmodel"), Kmodel(MeshData.Cube()));
        var rock = r.Asset<Mesh>("Assets/rock.kmodel");
        Expect.That(rock != null, "the mesh asset loads");
        int cubeVertices = rock.vertexCount, dataVersion = rock.Data.Version;
        File.WriteAllBytes(Path.Combine(dir, "Assets", "rock.kmodel"), Kmodel(MeshData.Sphere(12, 6)));
        r.ChangedOnDisk("Assets/rock.kmodel");
        Expect.That(ReferenceEquals(r.Asset<Mesh>("Assets/rock.kmodel"), rock) && rock.vertexCount != cubeVertices && rock.Data.Version != dataVersion
            && rock.Data.Vertices.Count == rock.vertexCount, $"the mesh asset read again in place: {cubeVertices} → {rock.vertexCount} vertices");

        // a file that loads nothing now (a broken save): said, and the old picture kept
        File.WriteAllBytes(Path.Combine(dir, "Assets", "ground.png"), [1, 2, 3]);
        int warnings = Log.Warnings;
        r.ChangedOnDisk("Assets/ground.png");
        Expect.That(Log.Warnings > warnings, "a picture that won't read is warned about");
        Shot("broken");
        Directory.CreateDirectory(Paths.Of("docs/status/render"));
        foreach (var n in new[] { "before", "after" }) File.Copy(Path.Combine(dir, n + ".png"), Paths.Of($"docs/status/render/outside-reload-{n}.png"), true);
        Note.Add($"a picture, a material and a model changed on disk: drawn anew at once (ground red {before[0]} → blue {after[2]} px, box green → magenta, model yellow → cyan), the same objects, 0 B a frame");
    }
}
