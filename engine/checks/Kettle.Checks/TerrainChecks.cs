using System.Numerics;
using Kettle.Physics;
using Kettle.Platform;
using Phys = Kettle.Physics.Physics;
using Kettle.Render;
using Kettle.Terrain;

namespace Kettle.Checks;

/// <summary>Milestone 12b's terrain module: the file, the sculpt tools and height sampling on their own
/// (terrain-data), then a terrain in a live scene, solid and drawn, and sculpted while it runs (terrain-scene).</summary>
static class TerrainChecks
{
    static bool Near(float a, float b, float e = 1e-3f) => MathF.Abs(a - b) < e;

    static TerrainStroke Stroke(TerrainTool tool, float radius, float strength, float hardness, params (float x, float z)[] dabs)
    {
        var s = new TerrainStroke { Tool = tool, Radius = radius, Strength = strength, Hardness = hardness };
        foreach (var (x, z) in dabs) s.Dabs.Add(new TerrainDab { X = x, Z = z, P = 1 });
        return s;
    }

    [Check("terrain-data", Order = 79)]
    static void Data()
    {
        var d = new TerrainData { Resolution = 65, Size = new Vector3(64, 32, 64), BaseHeight = 2 };
        d.Rebuild();
        Expect.That(Near(d.Height(10, 10), 2), "a flat base is at its height");
        int v0 = d.Version;
        d.AddStroke(Stroke(TerrainTool.Raise, 10, 1, 0.5f, (32, 32), (32, 32), (32, 32), (32, 32), (32, 32)));
        Expect.That(d.Version > v0, "a stroke bumps the version");
        Expect.That(Near(d.Height(32, 32), 7), $"five full raises of 1 m in the hard core make 7 m, got {d.Height(32, 32)}");
        Expect.That(Near(d.Height(0, 0), 2) && Near(d.Height(50, 32), 2), "outside the brush is untouched");
        float side = d.Height(38, 32);
        Expect.That(side > 2 && side < 7, $"the soft edge falls off, got {side}");

        d.AddStroke(Stroke(TerrainTool.Flatten, 3, 1, 1, (10, 10)), "paths");
        d.Layers[1].Strokes[0].Target = 4;
        d.Rebuild();
        Expect.That(Near(d.Height(10, 10), 4), $"flatten brings the ground to its target, got {d.Height(10, 10)}");
        var spike = new TerrainData { Resolution = 33, Size = new Vector3(32, 32, 32) };
        spike.AddStroke(Stroke(TerrainTool.Raise, 2, 5, 1, (16, 16)));
        float peak = spike.Height(16, 16);
        spike.AddStroke(Stroke(TerrainTool.Smooth, 6, 1, 0, (16, 16), (16, 16)));
        Expect.That(Near(peak, 5) && spike.Height(16, 16) < peak - 0.5f, $"smoothing lowers a spike ({peak} → {spike.Height(16, 16)})");

        // the file: one line per stroke, and reading it back gives the same heights (and the same paint)
        d.Paint.Add(new TerrainPaint { Name = "Ground", Diffuse = "Assets/Ground.png", TileSize = new Vector2(2400, 2400), TileOffset = new Vector2(1, 2) });
        string text = d.ToJson();
        var again = TerrainData.Parse(text);
        var painted = again.Paint.SingleOrDefault();
        Expect.That(painted is { Name: "Ground", Diffuse: "Assets/Ground.png" } && painted.TileSize == new Vector2(2400, 2400) && painted.TileOffset == new Vector2(1, 2),
            "the paint (a picture tiled over the terrain) read back");
        again.LoadPicture = path => path == "Assets/Ground.png" ? new Texture2D(4, 4) : null;
        Expect.That(again.terrainLayers is [{ diffuseTexture.width: 4 } layer] && layer.tileSize.X == 2400, "terrainLayers loads the paint's picture when asked");
        again.Rebuild();
        Expect.Equal(text, again.ToJson(), "the file reads back to the same text");
        Expect.That(d.Heights.AsSpan().SequenceEqual(again.Heights), "and to the same heights");
        int strokeLines = text.Split('\n').Count(l => l.TrimStart().StartsWith("{\"tool\""));
        Expect.Equal(2, strokeLines, "each stroke is a line of its own");
        d.Layers[1].Visible = false;
        d.Rebuild();
        Expect.That(!Near(d.Height(10, 10), 4), "a hidden layer's strokes don't apply");

        // a raw 16-bit base: a ramp up along x, and heights between samples on the mesh's triangles
        string dir = Paths.Scratch("terrain-data");
        var raw = new byte[65 * 65 * 2];
        for (int z = 0; z < 65; z++)
            for (int x = 0; x < 65; x++) { int v = x * 65535 / 64; raw[(z * 65 + x) * 2] = (byte)v; raw[(z * 65 + x) * 2 + 1] = (byte)(v >> 8); }
        File.WriteAllBytes(Path.Combine(dir, "ramp.r16"), raw);
        File.WriteAllText(Path.Combine(dir, "ramp.terrain.json"), "{\"kettle\": \"terrain\", \"version\": 1, \"size\": [64, 32, 64], \"resolution\": 65, \"base\": {\"heights\": \"ramp.r16\"}, \"layers\": []}");
        var ramp = TerrainData.Load(Path.Combine(dir, "ramp.terrain.json"));
        Expect.That(Near(ramp.Height(16, 5), 8, 1e-2f) && Near(ramp.Height(16.5f, 7.25f), 8.25f, 1e-2f), $"a raw base reads as metres, got {ramp.Height(16.5f, 7.25f)}");
        var n = ramp.Normal(20, 20);
        Expect.That(Vector3.Distance(n, Vector3.Normalize(new Vector3(-0.5f, 1, 0))) < 1e-3f, $"the ramp's normal leans back, got {n}");
        try { TerrainData.Parse("{\"kettle\": \"terrain\", \"version\": 2}"); Expect.That(false, "a newer version is refused"); }
        catch (InvalidDataException) { }

        // sampling allocates nothing
        float sink = 0;
        void Sample() { for (int i = 0; i < 10000; i++) { sink += d.Height(i % 64, i * 0.37f % 64); sink += ramp.Normal(i % 64, 3).Y; } }
        Sample();   // once untimed: the JIT recompiling the hot loop part-way (now and then) isn't the sampling's own
        long before = GC.GetAllocatedBytesForCurrentThread();
        Sample();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Expect.Equal(0L, bytes, "bytes allocated sampling 10000 heights and normals");
        Note.Add($"terrain file: strokes on their own lines, read back exactly; raise, flatten, smooth, hidden layers, raw base; sampling allocates {bytes} B");
    }

    const string Scene = """
    {"kettle": "scene", "version": 2, "name": "hills", "objects": [
      {"$id": "7465727200000001", "name": "Sun", "components": [
        {"$type": "Transform", "$id": "7465727201000001", "localRotation": [50, -30, 0]},
        {"$type": "Light", "$id": "7465727201000002", "kind": "directional", "color": "#FFF4E0", "intensity": 1.2}
      ]},
      {"$id": "7465727200000002", "name": "Camera", "components": [
        {"$type": "Transform", "$id": "7465727201000003", "localPosition": [0, 28, -52], "localRotation": [25, 0, 0]},
        {"$type": "Camera", "$id": "7465727201000004", "fov": 60}
      ]},
      {"$id": "7465727200000003", "name": "Hills", "components": [
        {"$type": "Transform", "$id": "7465727201000005", "localPosition": [-32, 0, -32]},
        {"$type": "Terrain", "$id": "7465727201000006", "data": "hills.terrain.json"}
      ]},
      {"$id": "7465727200000004", "name": "Ball", "components": [
        {"$type": "Transform", "$id": "7465727201000007", "localPosition": [5, 20, 2]},
        {"$type": "Shape", "$id": "7465727201000008", "mesh": "sphere", "color": "#D04030"},
        {"$type": "Collider", "$id": "7465727201000009", "shape": "sphere"},
        {"$type": "Rigidbody", "$id": "746572720100000a", "continuous": true}
      ]}
    ]}
    """;

    [Check("terrain-scene", Order = 80)]
    static void InScene()
    {
        if (!PhysicsModule.Available) throw new SkipCheck("no Jolt here");
        string dir = Paths.Scratch("terrain-scene");
        var hills = new TerrainData { Resolution = 65, Size = new Vector3(64, 32, 64) };
        hills.Layers.Add(new TerrainEditLayer { Name = "hill" });
        hills.Layers[0].Strokes.Add(Stroke(TerrainTool.Raise, 20, 2, 0.2f, (32, 32), (32, 32), (32, 32), (32, 32), (32, 32), (32, 32)));
        hills.Layers[0].Strokes.Add(Stroke(TerrainTool.Raise, 9, 1.5f, 0.3f, (14, 46), (14, 46), (14, 46)));
        hills.Save(Path.Combine(dir, "hills.terrain.json"));

        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        using var physics = PhysicsModule.Register(r);
        TerrainModule.Register(r, dir);
        var scene = r.Load(SceneFormat.Read(Scene, "hills"), "hills");
        var terrain = scene.Find("Hills").GetComponent<Kettle.Terrain.Terrain>();
        Expect.That(terrain?.terrainData != null, "the Terrain read its file");
        Expect.That(Near(terrain.SampleHeight(Vector3.Zero), 12, 1e-2f), $"the hill's top is 12 m, got {terrain.SampleHeight(Vector3.Zero)}");
        Expect.That(Kettle.Terrain.Terrain.activeTerrain == terrain, "it is the active terrain");
        r.Step();

        // raycasts land on the same triangles the terrain samples
        float worst = 0;
        for (int i = 0; i < 40; i++)
        {
            var at = new Vector3(-30 + i * 1.53f, 60, -28 + i * 1.41f);
            Expect.That(Phys.Raycast(at, -Vector3.UnitY, out var hit, 100), $"a ray down at {at} hits the terrain");
            worst = MathF.Max(worst, MathF.Abs(hit.point.Y - terrain.SampleHeight(at)));
        }
        Expect.That(worst < 0.02f, $"rays hit within 2 cm of the sampled height (worst {worst:F3} m)");

        // a ball dropped on the hill's side lands, never sinks in, and rolls down away from the top
        var ball = scene.Find("Ball").transform;
        float deepest = 0;
        bool foot = false;
        for (int i = 0; i < 300; i++)
        {
            r.Step();
            var p = ball.position;
            if (MathF.Abs(p.X) > 31 || MathF.Abs(p.Z) > 31) break;   // rolled off the terrain's edge
            deepest = MathF.Min(deepest, p.Y - 0.5f - terrain.SampleHeight(p));
            foot |= p.Y < 1 && new Vector2(p.X, p.Z).Length() > 12;
        }
        // Jolt lets a ball landing at 12 m/s dip into the ground for one step, and rest about 5 cm in
        Expect.That(deepest > -0.2f, $"the ball never sank into the ground (deepest {deepest:F3} m)");
        Expect.That(foot, $"it rolled down to the foot of the hill (at {ball.position})");

        // sculpting while it runs: the ground under a ray rises from the next frame
        var probe = new Vector3(-20, 60, 20);
        Phys.Raycast(probe, -Vector3.UnitY, out var before, 100);
        terrain.terrainData.AddStroke(Stroke(TerrainTool.Raise, 6, 3, 1, (12, 52)));
        r.Step();
        Phys.Raycast(probe, -Vector3.UnitY, out var after, 100);
        Expect.That(Near(after.point.Y, before.point.Y + 3, 0.02f), $"a raise of 3 m shows to rays next frame ({before.point.Y:F2} → {after.point.Y:F2})");

        // the picture: ground green, the hill's steep sides rock, the ball red
        SceneRenderer rr;
        try { rr = RenderChecks.NewRenderer(640, 360); }
        catch (SkipCheck e) { Note.Add("no picture: " + e.Message); return; }
        using (rr)
        {
            var px = rr.RenderAndRead(scene);
            string shot = Paths.Of("docs/status/12b-terrain.png");
            GpuDevice.WritePng(shot, px, 640, 360);
            int green = 0, rock = 0;
            for (int i = 0; i < px.Length; i += 4)
            {
                int R = px[i], G = px[i + 1], B = px[i + 2];
                if (G > R + 15 && G > B + 15) green++;
                else if (Math.Abs(R - G) < 20 && Math.Abs(G - B) < 25 && R > 50 && R < 200 && !(B > R + 10)) rock++;
            }
            Expect.That(green > 640 * 360 / 10, $"plenty of green ground ({green} px)");
            Expect.That(rock > 640 * 360 / 200, $"steep slopes drawn as rock ({rock} px)");
            for (int i = 0; i < 5; i++) { r.Step(); rr.Render(scene); }
            long b0 = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 30; i++) { r.Step(); rr.Render(scene); }
            rr.Device.WaitIdle();
            long bytes = GC.GetAllocatedBytesForCurrentThread() - b0;
            Expect.Equal(0L, bytes, "bytes allocated over 30 frames with a terrain");
            Note.Add($"terrain in a scene: solid (rays within {worst * 100:F1} cm), a ball rolls off the hill, sculpting shows next frame; {green} green and {rock} rock pixels; 0 B a frame");
        }
    }
}
