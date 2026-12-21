using System.Numerics;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Bards' water: a mesh on "Kettle/Water" draws in its own pass after the opaque scene, looking through it:
/// turquoise over the shallow bed, foam and a pale rim along the shore, and what stands in front of it untouched.
/// Rivers carry their downstream direction in uv1.</summary>
static class WaterChecks
{
    const int W = 320, H = 180;

    static (double r, double g, double b) At(byte[] px, int x0, int y0, int x1, int y1)
    {
        double r = 0, g = 0, b = 0; int n = 0;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++) { int i = (y * W + x) * 4; r += px[i]; g += px[i + 1]; b += px[i + 2]; n++; }
        return (r / n, g / n, b / n);
    }

    static int Changed(byte[] a, byte[] b, int x0 = 0, int y0 = 0, int x1 = W, int y1 = H)
    {
        int k = 0;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                int i = (y * W + x) * 4;
                if (Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]) >= 12) k++;
            }
        return k;
    }

    /// <summary>A river ribbon 6 m wide from z = -4 to 36 at y = 0.35, flowing along +z (uv1), as Generate Open World
    /// builds its rivers.</summary>
    internal static Mesh River(Vector2 flow, float halfWidth = 3)
    {
        var vertices = new List<Vector3>();
        var flows = new List<Vector2>();
        var triangles = new List<int>();
        for (int k = 0; k <= 20; k++)
        {
            float z = -4 + k * 2;
            vertices.Add(new Vector3(-halfWidth, 0.35f, z)); vertices.Add(new Vector3(halfWidth, 0.35f, z));
            flows.Add(flow); flows.Add(flow);
            if (k == 20) continue;
            int v = k * 2;
            triangles.AddRange([v, v + 2, v + 1, v + 1, v + 2, v + 3]);
        }
        var m = new Mesh { name = "river" };
        m.SetVertices(vertices);
        m.SetUVs(1, flows);
        m.triangles = triangles.ToArray();
        m.RecalculateNormals();
        return m;
    }

    /// <summary>A winding river 10 m wide starting at <paramref name="start"/>, 60 rows 1.5 m apart, its flow (uv1)
    /// turning a little each row as Generate Open World's rivers do round a bend.</summary>
    static Mesh Winding(Vector3 start)
    {
        var vertices = new List<Vector3>();
        var flows = new List<Vector2>();
        var triangles = new List<int>();
        var at = new Vector2(start.X, start.Z);
        for (int k = 0; k < 60; k++)
        {
            float angle = 0.3f * MathF.Sin(k * 0.25f);
            var flow = new Vector2(MathF.Sin(angle), MathF.Cos(angle));
            var across = new Vector2(flow.Y, -flow.X) * 5;
            vertices.Add(new Vector3(at.X - across.X, start.Y, at.Y - across.Y)); vertices.Add(new Vector3(at.X + across.X, start.Y, at.Y + across.Y));
            flows.Add(flow); flows.Add(flow);
            at += flow * 1.5f;
            if (k == 59) continue;
            int v = k * 2;
            triangles.AddRange([v, v + 2, v + 1, v + 1, v + 2, v + 3]);
        }
        var m = new Mesh { name = "winding" };
        m.SetVertices(vertices);
        m.SetUVs(1, flows);
        m.triangles = triangles.ToArray();
        m.RecalculateNormals();
        return m;
    }

    /// <summary>How much the picture changes down the screen against across it, over the water's part: thin lines
    /// running across the screen make it large.</summary>
    static double Streakiness(byte[] px, int w, int x0, int y0, int x1, int y1)
    {
        double down = 0, side = 0;
        for (int y = y0; y < y1 - 1; y++)
            for (int x = x0; x < x1 - 1; x++)
            {
                int i = (y * w + x) * 4;
                down += Math.Abs(px[i + 4 * w] - px[i]) + Math.Abs(px[i + 4 * w + 2] - px[i + 2]);
                side += Math.Abs(px[i + 4] - px[i]) + Math.Abs(px[i + 6] - px[i + 2]);
            }
        return down / Math.Max(side, 1);
    }

    /// <summary>Rivers far from the world's origin, round a bend: their streaks look as they do near it (Bards' shader
    /// takes the flow's frame about the origin, which squeezes them into thin lines across the river out there).</summary>
    /// <summary>A lake over a bumpy shallow shelf that slopes away, seen low: no rim or foam across the open water.
    /// Bards' shader took "how fast it deepens" per metre of *surface* on screen, which drew a jagged white band across
    /// the lake "Rest" in the built game; Kettle takes the bed's own slope. This synthetic bed doesn't bring the band
    /// out under either (447 vs 496 pale px, mostly sparkles): it guards against rim and foam spreading over open
    /// water; the built game's before/after is docs/status/render/water-rest-before.png / -after.png.</summary>
    [Check("render-water-shelf", Order = 43)]
    static void Shelf()
    {
        const int w = 480, h = 270;
        using var rr = RenderChecks.NewRenderer(w, h);
        rr.TemporalAntialiasing = false;
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
        foreach (var e in scene.roots.ToList()) if (e.name is not ("Camera" or "Sun")) scene.Destroy(e);
        // the bed: a shelf 0.25 m under the surface out to z = 25, sloping gently (1 in 9) down to 3 m by z = 50; the
        // water at y = 0
        var bedMesh = new Mesh { name = "shelf" };
        // a terrain-like bed: 2.3 m cells (Bards' Overworld), a gentle shelf 0.25..0.4 m under with small bumps, then
        // sloping (1 in 9) down to 3 m
        var verts = new List<Vector3>(); var tris = new List<int>();
        const int nx = 36, nz = 70; const float cell = 2.3f;
        var rng = new Random(5);
        for (int z = 0; z <= nz; z++)
            for (int x = 0; x <= nx; x++)
            {
                float wz = -12 + z * cell, wx = -nx * cell / 2 + x * cell;
                float y = wz < 25 ? -0.25f - 0.15f * wz / 25 : MathF.Max(-0.4f - (wz - 25) / 9, -3);
                verts.Add(new Vector3(wx, y + (rng.NextSingle() - 0.5f) * 0.16f, wz));
            }
        for (int z = 0; z < nz; z++)
            for (int x = 0; x < nx; x++) { int v = z * (nx + 1) + x; tris.AddRange([v, v + nx + 1, v + 1, v + 1, v + nx + 1, v + nx + 2]); }
        bedMesh.SetVertices(verts); bedMesh.triangles = tris.ToArray(); bedMesh.RecalculateNormals();
        var bedObject = scene.Spawn("Bed");
        bedObject.AddComponent<MeshFilter>().sharedMesh = bedMesh;
        bedObject.AddComponent<MeshRenderer>().sharedMaterial = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "bed", color = new Color(0.5f, 0.45f, 0.35f) };
        var lake = scene.Spawn("Lake");
        lake.transform.position = new Vector3(0, 0, 30);
        lake.transform.localScale = new Vector3(80, 1, 160);
        var shape = lake.AddComponent<Shape>(); shape.mesh = "plane";
        shape.sharedMaterial = new Material(Shader.Find("Kettle/Water")) { name = "Water Lake" };
        foreach (var e in scene.roots)
            if (e.name == "Camera") { e.transform.position = new Vector3(0, 4.5f, -8); e.transform.LookAt(new Vector3(0, 0, 45)); }
        rr.RenderAndRead(scene);
        var px = rr.RenderAndRead(scene);
        GpuDevice.WritePng(Paths.Of("docs/status/render/water-shelf.png"), px, w, h);
        // pale rim/foam pixels over the water, below the horizon
        int pale = 0, water = 0;
        for (int y = h / 2 + 8; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                water++;
                if (px[i] > 215 && px[i + 1] > 225 && px[i + 2] > 225) pale++;
            }
        Expect.That(pale < water / 100, $"no white band across the water where the shelf drops: {pale} pale px of {water}");
        Note.Add($"{pale} pale px of {water} over a shelf dropping 2.75 m, seen from 4.5 m up");
    }

    [Check("render-water-far", Order = 43)]
    static void Far()
    {
        const int w = 480, h = 270;
        using var rr = RenderChecks.NewRenderer(w, h);
        rr.TemporalAntialiasing = false;
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
        foreach (var e in scene.roots.ToList()) if (e.name is "Ground" or "Glow" or "Ball") scene.Destroy(e);
        var material = new Material(Shader.Find("Kettle/Water")) { name = "Water River" };
        material.SetColor("_BodyColor", new Color(0.3f, 0.56f, 0.69f));
        double Look(Vector3 origin, string png)
        {
            var bed = scene.Spawn("Bed");
            bed.transform.position = origin + new Vector3(0, -1.5f, 40);
            bed.transform.localScale = new Vector3(80, 1, 120);
            var bs = bed.AddComponent<Shape>(); bs.mesh = "cube"; bs.color = new Color(0.5f, 0.45f, 0.35f);
            var river = scene.Spawn("River");
            river.AddComponent<MeshFilter>().sharedMesh = Winding(origin);
            river.AddComponent<MeshRenderer>().sharedMaterial = material;
            foreach (var e in scene.roots)
                if (e.name == "Camera") { e.transform.position = origin + new Vector3(0, 4.4f, -6); e.transform.LookAt(origin + new Vector3(0, 0, 30)); }
            rr.RenderAndRead(scene);
            var px = rr.RenderAndRead(scene);
            GpuDevice.WritePng(Paths.Of(png), px, w, h);
            scene.Destroy(bed); scene.Destroy(river);
            return Streakiness(px, w, w / 4, h * 3 / 5, w * 3 / 4, h);
        }
        double near = Look(new Vector3(0, 0.35f, 0), "docs/status/render/water-bend-near.png");
        double far = Look(new Vector3(-180, 38.5f, -190), "docs/status/render/water-bend-far.png");
        Expect.That(far < near * 1.4, $"the streaks far out look as they do near the origin: {far:F2} down/across vs {near:F2}");
        Note.Add($"down/across change {near:F2} near the origin, {far:F2} 260 m out");
    }

    [Check("render-water", Order = 43)]
    static void Water()
    {
        using var rr = RenderChecks.NewRenderer(W, H);
        rr.TemporalAntialiasing = false;
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
        // looking down on the river from above its near end
        foreach (var e in scene.roots)
            if (e.name == "Camera") { e.transform.position = new Vector3(0, 6, -9); e.transform.localEulerAngles = new Vector3(32, 0, 0); }
        // a bank standing out of the water on the right (its top 0.15 m over the surface) and a post in front of the water
        var bank = scene.Spawn("Bank");
        bank.transform.position = new Vector3(2.6f, 0.25f, 16);
        bank.transform.localScale = new Vector3(2, 0.5f, 40);
        var bankShape = bank.AddComponent<Shape>(); bankShape.mesh = "cube"; bankShape.color = new Color(0.55f, 0.42f, 0.3f);
        var post = scene.Spawn("Post");
        post.transform.position = new Vector3(-1, 1.2f, 2);
        post.transform.localScale = new Vector3(0.6f, 1.2f, 0.6f);
        var postShape = post.AddComponent<Shape>(); postShape.mesh = "cube"; postShape.color = new Color(0.85f, 0.2f, 0.2f);
        var plain = rr.RenderAndRead(scene);
        Expect.That(!rr.Graph.Contains("water"), "no water: no water passes\n" + rr.Graph);

        var river = scene.Spawn("River");
        river.AddComponent<MeshFilter>().sharedMesh = River(new Vector2(0, 1));
        var material = new Material(Shader.Find("Kettle/Water")) { name = "Water River" };
        material.SetColor("_BodyColor", new Color(0.3f, 0.56f, 0.69f));
        river.AddComponent<MeshRenderer>().sharedMaterial = material;
        var wet = rr.RenderAndRead(scene);
        GpuDevice.WritePng(Paths.Of("docs/status/render/water.png"), wet, W, H);
        Expect.That(rr.Graph.Contains("water-copy") && rr.Graph.Contains("water:") && rr.WaterDraws == 1, $"the water's passes ({rr.WaterDraws} drawn)\n" + rr.Graph);
        var middle = At(wet, 130, 95, 170, 115);
        var grass = At(plain, 130, 95, 170, 115);
        Expect.That(middle.b > middle.r + 25 && middle.g > middle.r + 25, $"turquoise over the bed: {middle} (the grass under it {grass})");
        int changed = Changed(plain, wet);
        Expect.That(changed > W * H / 12, $"the river covers its part of the picture: {changed} px");
        // the post in front of the water keeps its pixels (the water reads the depth; it has no depth test of its own)
        Expect.Equal(0, Changed(plain, wet, 144, 59, 151, 70), "the post in front of the water is untouched");
        Log.Info("water: middle " + middle + ", changed " + changed);

        // a river in a channel cut into a terrain, seen low along it as Bards' are: the bed shelves to 1.2 m in the
        // middle; the shore bands follow both banks and nothing else draws foam across the water
        scene.Destroy(bank); scene.Destroy(post); scene.Destroy(river);
        foreach (var e in scene.roots.ToList()) if (e.name is "Ground" or "Glow" or "Ball") scene.Destroy(e);
        var data = new Kettle.Terrain.TerrainData { Resolution = 65, Size = new Vector3(64, 10, 96), BaseHeight = 0.6f };
        data.Rebuild();
        for (int z = 0; z < 65; z++)
            for (int x = 0; x < 65; x++)
            {
                float across = MathF.Abs(x - 32) * 1f;   // metres from the middle
                data.Heights[z * 65 + x] = across < 2.5f ? -0.6f : across < 5 ? -0.6f + (across - 2.5f) / 2.5f * 1.2f : 0.6f;
            }
        var land = scene.Spawn("Land");
        land.transform.position = new Vector3(-32, 0, -20);
        land.AddComponent<Kettle.Terrain.Terrain>().terrainData = data;
        var channel = scene.Spawn("Channel");
        channel.transform.position = new Vector3(0, -0.35f, 0);
        channel.AddComponent<MeshFilter>().sharedMesh = River(new Vector2(0, 1), 5);
        channel.AddComponent<MeshRenderer>().sharedMaterial = material;
        foreach (var e in scene.roots)
            if (e.name == "Camera") { e.transform.position = new Vector3(1.5f, 2.2f, -8); e.transform.localEulerAngles = new Vector3(8, -3, 0); }
        rr.TemporalAntialiasing = true;
        for (int i = 0; i < 8; i++) rr.RenderAndRead(scene);
        var low = rr.RenderAndRead(scene);
        GpuDevice.WritePng(Paths.Of("docs/status/render/water-channel.png"), low, W, H);
    }
}
