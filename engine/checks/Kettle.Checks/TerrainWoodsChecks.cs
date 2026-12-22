using System.Numerics;
using Kettle.Kernel;
using Kettle.Render;
using Kettle.Terrain;

namespace Kettle.Checks;

/// <summary>The woods generator (<c>terrain woods</c>), without a screen: on Meadow's prefabs (no prop field of its own,
/// so Kettle's <see cref="Props"/>) over a terrain with a road, a river and a steep hump.</summary>
static class TerrainWoodsChecks
{
    static string Ok(Kernel.Kernel k, string line)
    {
        var a = k.Run(line, Who.Check);
        Expect.That(a.Ok, $"`{line}` was refused: {a.Text}");
        return a.Text;
    }

    [Check("terrain-woods", Order = 81)]
    static void Woods()
    {
        string dir = Paths.Scratch("terrain-woods");
        KernelChecks.CopyMeadow(dir);
        // a second tree: Meadow's pine, pale (a birch)
        File.WriteAllText(Path.Combine(dir, "prefabs", "birch.prefab.json"),
            File.ReadAllText(Path.Combine(dir, "prefabs", "pine.prefab.json")).Replace("\"Pine\"", "\"Birch\"").Replace("#2F6B3A", "#8DB255").Replace("\"cone\"", "\"sphere\"").Replace("50726566", "42697263"));   // its own ids
        new TerrainData { Resolution = 129, Size = new Vector3(128, 32, 128), BaseHeight = 4 }.Save(Path.Combine(dir, "ground.terrain.json"));
        using var k = Kernel.Kernel.Open(dir);
        var r = new Runtime { Deterministic = true, Editing = true };
        r.ReadFile = path => File.Exists(Path.Combine(dir, path)) ? File.ReadAllBytes(Path.Combine(dir, path)) : null;
        r.FindPrefab = path => File.Exists(Path.Combine(dir, path)) ? SceneFormat.Load(Path.Combine(dir, path)) : null;
        RenderModule.Register(r.Types);
        TerrainModule.Register(r, dir);
        var live = new LiveBridge(k, r).Start();
        Ok(k, "create Ground with Transform localPosition=(-64, 0, -64) Terrain data=\"ground.terrain.json\" collide=false");
        var terrain = live.Find("Ground").GetComponent<Kettle.Terrain.Terrain>();
        string file = Path.Combine(dir, "ground.terrain.json");
        float H(float x, float z) => terrain.SampleHeight(new Vector3(x, 0, z));
        // a steep hump in one corner, a road across the north, a river across the south
        Ok(k, "terrain raise Ground at (40, -40) radius 9 strength 14 falloff 1 in \"Land\"");
        Ok(k, "terrain road Ground along (-64, 30) (0, 32) (64, 30) width 4");
        Ok(k, "terrain river Ground along (-64, -20) (0, -24) (64, -20) width 4 depth 1");
        r.Step();
        string before = File.ReadAllText(file);
        int entries = k.History.UndoStack.Count;
        // drawn: the frame's time, draws and allocations, before the woods and with them
        using var rr = RenderChecks.NewRenderer(320, 180);
        rr.TemporalAntialiasing = false;
        var eye = new Vector3(0, 70, -110);
        rr.SetCamera(eye, RenderChecks.Look(eye, Vector3.Zero), 60);
        (double ms, long bytes, int draws, int instanced) Frames()
        {
            for (int i = 0; i < 5; i++) { r.Step(); rr.Render(live); }
            rr.Device.WaitIdle();
            const int n = 20;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            long a0 = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < n; i++) { r.Step(); rr.Render(live); }
            long a1 = GC.GetAllocatedBytesForCurrentThread();
            rr.Device.WaitIdle();
            return (watch.Elapsed.TotalMilliseconds / n, (a1 - a0) / n, rr.Draws, rr.InstancedDraws);
        }
        var bare = Frames();

        string said = Ok(k, "terrain woods Ground in (-60, -60) (60, -60) (60, 60) (-60, 60) under \"prefabs/rock.prefab.json\" spacing 5 edge 15");
        r.Step();
        Expect.Equal(entries + 1, k.History.UndoStack.Count, "one History entry");
        Expect.That(said.Contains("in layer \"Woods\"") && said.Contains("into Woods"), "its own layer and Kettle's prop field: " + said);
        Expect.That(said.Contains(" pine") && said.Contains(" birch"), "both tree prefabs picked by their names: " + said);
        var props = live.Find("Woods")?.GetComponent<Props>();
        Expect.That(props != null && props.kinds.Count == 3, $"a Woods object with Props of three kinds ({props?.kinds.Count})");
        var f = TerrainFile.Parse(File.ReadAllText(file));
        var layer = f.Layers.Find(l => l.Name == "Woods");
        int dabs = layer.Strokes.Where(x => x.Tool == TerrainTool.Scatter).Sum(x => x.Dabs.Count);
        Expect.Equal(dabs, props.instances.Count, "a prop for every dab of its scatter strokes");
        int rocks = props.kinds.FindIndex(x => x.name == "rock");
        var trees = props.instances.Where(p => p.kind != rocks).Select(p => p.position).ToList();
        Expect.That(trees.Count > 120, $"woods of many trees ({trees.Count}) and undergrowth ({props.instances.Count - trees.Count})");
        var grown = Frames();
        Expect.That(grown.instanced >= 5 && grown.instanced <= 12, $"drawn by instancing (5 parts): {grown.instanced} instanced draws ({grown.draws} in all, {bare.draws} before)");
        Expect.Equal(0L, grown.bytes, "0 B a frame with the woods drawn");
        int undergrowth = props.instances.Count - trees.Count;
        Expect.That(undergrowth > 20 && undergrowth < trees.Count, $"and undergrowth, less of it than trees ({undergrowth} rocks)");

        // spacing: no two trees closer than 0.65 of the spacing (5 m), groves where they stand closer than it, the edge thinner
        float closest = float.MaxValue;
        for (int i = 0; i < trees.Count; i++)
            for (int j = i + 1; j < trees.Count; j++)
                closest = Math.Min(closest, Vector2.Distance(new(trees[i].X, trees[i].Z), new(trees[j].X, trees[j].Z)));
        int close = trees.Count(p => trees.Any(q => q != p && Vector2.Distance(new(p.X, p.Z), new(q.X, q.Z)) < 5));
        Expect.That(close > trees.Count / 5, $"groves: {close} of {trees.Count} trees closer than the spacing to another");
        Expect.That(closest >= 0.64f * 5, $"no two trees closer than 0.65 of the spacing, in a grove ({closest:F2} m)");
        // the west half (away from the hump, the road and the river): the core's band against the edge's
        static bool In(Vector3 p, float lo, float hi) => p.X >= lo && p.X <= hi;
        float edgeDensity = trees.Count(p => In(p, -60, -50) && p.Z > -10 && p.Z < 20) / (10f * 30);
        float coreDensity = trees.Count(p => In(p, -40, -20) && p.Z > -10 && p.Z < 20) / (20f * 30);
        Expect.That(coreDensity > edgeDensity * 1.3f, $"denser in the core ({coreDensity * 1000:F1} trees a 1000 m²) than at the edge ({edgeDensity * 1000:F1})");
        // off the road's surface and the river's water by their clearing (4 m; undergrowth 3 m), off the hump
        var roadPaint = f.Layers.Find(l => l.Name == "Road").Strokes.First(x => x.Tool == TerrainTool.Paint);
        var water = live.Find("River").GetComponent<River>();
        float Near(Vector3 p, IEnumerable<Vector2> line) => line.Min(q => Vector2.Distance(q, new Vector2(p.X, p.Z)));
        var roadLine = roadPaint.Dabs.Select(d => new Vector2(d.X - 64, d.Z - 64)).ToList();
        var riverLine = water.points.Select(q => new Vector2(q.X, q.Z)).ToList();
        float roadGap = props.instances.Min(p => Near(p.position, roadLine)) - roadPaint.Radius;
        float riverGap = props.instances.Min(p => Near(p.position, riverLine)) - water.widths.Max() / 2;
        Expect.That(roadGap >= 2.9f, $"nothing on the road or its verge ({roadGap:F1} m from its edge at the closest)");
        Expect.That(riverGap >= 2.9f, $"nothing in the river or on its banks ({riverGap:F1} m from its water at the closest)");
        int steep = 0;
        foreach (var p in trees)
        {
            float gx = H(p.X + 1, p.Z) - H(p.X - 1, p.Z), gz = H(p.X, p.Z + 1) - H(p.X, p.Z - 1);
            if (MathF.Sqrt(gx * gx + gz * gz) / 2 > MathF.Tan(40 * MathF.PI / 180)) steep++;
        }
        Expect.Equal(0, steep, "no tree on the hump's steep sides");
        // each on the ground, sizes and turns varied, both species in patches
        float off = props.instances.Max(p => MathF.Abs(p.position.Y - H(p.position.X, p.position.Z)));
        Expect.That(off < 0.05f, $"each on the ground ({off:F3} m off at worst)");
        var scales = props.instances.Where(p => p.kind != rocks).Select(p => p.scale).ToList();
        Expect.That(scales.Max() > scales.Min() * 1.3f, $"sizes varied ({scales.Min():F2} to {scales.Max():F2})");
        int turns = props.instances.Select(p => (int)(2 * MathF.Atan2(p.rotation.Y, p.rotation.W) * 180 / MathF.PI)).Distinct().Count();
        Expect.That(turns > 180, $"each turned its own way ({turns} of 360 whole degrees)");
        Expect.That(layer.Strokes.Any(x => x.Tool == TerrainTool.Paint), "a forest floor painted");

        // the same again: the file names each prop, so a reload places the same
        var first = props.instances.Select(p => p.position).ToList();
        Ok(k, "terrain layer Ground \"Woods\" hide");
        r.Step();
        Expect.Equal(0, props.instances.Count, "its layer hidden, no props");
        Ok(k, "terrain layer Ground \"Woods\" show");
        r.Step();
        Expect.That(props.instances.Select(p => p.position).SequenceEqual(first), "shown again, the same props in the same places");

        Ok(k, "undo"); Ok(k, "undo"); Ok(k, "undo");
        r.Step();
        Expect.Equal(before, File.ReadAllText(file), "undone, the terrain file byte for byte as before");
        Expect.That(live.Find("Woods") == null, "and the Woods object gone");
        Note.Add($"woods over Meadow's ground: {trees.Count} trees (pine and birch from Meadow's prefabs) and {undergrowth} rocks in Kettle's Props, none closer than {closest:F1} m, " +
            $"{coreDensity * 1000:F1} a 1000 m² in the core against {edgeDensity * 1000:F1} at the edge; off the road, the river and the steep hump; " +
            $"drawn in {grown.instanced} instanced draws, a frame {bare.ms:F1} ms before and {grown.ms:F1} ms with them (software GPU), 0 B; one entry, undone as before");
    }

    static readonly System.Text.RegularExpressions.Regex Measured = new(@"measure (\w+): editor ([\d.]+) ms a frame \(worst [\d.]+\), (\d+) B a frame; game (\d+) B a frame");

    /// <summary>A script's <c>measure</c> lines: label → (ms a frame, editor bytes a frame, game bytes a frame).</summary>
    static Dictionary<string, (double ms, long ui, long game)> Measures(string output)
    {
        var m = new Dictionary<string, (double, long, long)>();
        foreach (System.Text.RegularExpressions.Match x in Measured.Matches(output))
            m[x.Groups[1].Value] = (double.Parse(x.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture), long.Parse(x.Groups[3].Value), long.Parse(x.Groups[4].Value));
        return m;
    }

    static readonly System.Text.RegularExpressions.Regex Rendered = new(@"measure render (\w+): ([\d.]+) ms a frame, (\d+) draws \((\d+) instanced\), (\d+) B a frame");

    /// <summary>A script's <c>measure render</c> lines: label → (ms a frame, draws, instanced draws, bytes a frame).</summary>
    static Dictionary<string, (double ms, int draws, int instanced, long bytes)> Renders(string output)
    {
        var m = new Dictionary<string, (double, int, int, long)>();
        foreach (System.Text.RegularExpressions.Match x in Rendered.Matches(output))
            m[x.Groups[1].Value] = (double.Parse(x.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture), int.Parse(x.Groups[3].Value), int.Parse(x.Groups[4].Value), long.Parse(x.Groups[5].Value));
        return m;
    }

    /// <summary>The woods' frame time against the bare one's: at most half again and 12 ms more (a software GPU's
    /// frame is mostly triangles; a real one's barely moves).</summary>
    static void Budget(string output, string what, out string said)
    {
        var r = Renders(output);
        Expect.That(r.ContainsKey("before") && r.ContainsKey("after"), "both frames timed:\n" + output[^Math.Min(600, output.Length)..]);
        var (b, a) = (r["before"], r["after"]);
        said = $"drawn {b.ms:F1} ms a frame before, {a.ms:F1} ms with the woods ({b.draws} → {a.draws} draws, {a.instanced} instanced; {b.bytes} → {a.bytes} B a frame)";
        Expect.That(a.ms <= b.ms * 1.5 + 12, $"{what}: {said}");
        // nothing more allocated a frame for them (Bards' stopped Overworld allocates in its own render callbacks already)
        Expect.That(a.bytes <= b.bytes, $"{what}: nothing more allocated a frame drawing them ({b.bytes} → {a.bytes} B)");
    }

    [Check("terrain-woods-meadow", Order = 84, Slow = true)]
    static void WoodsMeadow()
    {
        string root = Paths.Scratch("terrain-woods-meadow-project");
        TerrainRoadChecks.MeadowProject(root, 4);
        string dir = Paths.Scratch("terrain-woods-meadow");
        string before = File.ReadAllText(Path.Combine(root, "ground.terrain.json"));
        var lines = new List<string>();
        var at = new Dictionary<string, int>();
        void L(string l) => lines.Add(l);
        void P(string name, string l) { lines.Add(l); at[name] = lines.Count; }
        L("shell studio"); L("panels focus"); L("open scenes/meadow.scene.json"); L("frames 2"); L("select none");
        L("active World/Ground off"); L("active Player off"); L("active World/Oak off");
        P("hills", "create Hills with Transform localPosition=(-64, 0, -64) Terrain data=\"ground.terrain.json\" material=\"ground.material.json\"");
        P("road", "terrain road Hills along (-62, 22) (-20, 12) (20, 24) (62, 16) width 4");
        P("river", "terrain river Hills along (-45, -40) (0, -28) (55, -44) width 4 depth 1 water \"water.material.json\"");
        L("look at 0 4 0 95 35 38"); L("frames 20"); L("shot before.png"); L("measure 30 before"); L("measure render 20 before");
        P("woods", "terrain woods Hills in (-60, -60) (60, -60) (60, 60) (-60, 60) trees \"prefabs/pine.prefab.json\" under \"prefabs/rock.prefab.json\" spacing 3");
        L("frames 20"); L("shot after.png"); L("measure 30 after"); L("measure render 20 after"); L("measure 30 again");
        L("look at -10 6 -6 30 200 22"); L("frames 20"); L("shot close.png");
        L("undo"); L("undo"); L("undo");
        L("frames 2");
        var s = TerrainRoadChecks.Run(root, dir, lines);
        string A(string n) => s.Answers.TryGetValue(at[n], out var a) ? a : null;
        Expect.That(A("woods") is { } w && w.StartsWith('#') && w.Contains("in layer \"Woods\"") && w.Contains("into Woods"), "the woods: " + A("woods"));
        Expect.Equal(before, File.ReadAllText(Path.Combine(root, "ground.terrain.json")), "undone, the terrain file byte for byte as before");
        Expect.That(!File.ReadAllText(Path.Combine(root, "scenes", "meadow.scene.json")).Contains("\"Props\""), "and the scene without its Woods");
        double made = TerrainRoadChecks.Differ(s.Pics["before"], s.Pics["after"]);
        Expect.That(made > 0.05, $"the woods show: {made:P1} of the view changed");
        var m = Measures(s.Output);
        Expect.That(m.ContainsKey("before") && m.ContainsKey("after"), "both measured:\n" + s.Output[^Math.Min(600, s.Output.Length)..]);
        var (b, a) = (m["before"], m["after"]);
        // the game's frame allocates nothing with the woods; the drawing's bytes are Budget's. The editor's own UI isn't
        // the woods' (editor-loop and studio checks own it). Measured twice: what allocates every frame shows in both,
        // a one-off doesn't (CI saw 256 B a frame, averaged over 30, once in the UI and once in the game)
        var again = m.TryGetValue("again", out var g) ? g : a;
        long game = Math.Min(a.game, again.game);
        Expect.That(game == 0, $"0 B a frame in the game with the woods ({a.game} B, then {again.game} B; the editor's UI {b.ui} → {a.ui} B)");
        Budget(s.Output, "Meadow's woods", out string drawn);
        TerrainRoadChecks.Keep(dir, "render", "terrain-woods-meadow-", "before", "after", "close");
        Note.Add($"woods over Meadow's hills (its pine and rocks, in Kettle's Props): {made:P1} of the view; {drawn}; " + A("woods")[(A("woods").IndexOf(':') + 2)..]);
    }

    [Check("bards-terrain-woods", Order = 67, Slow = true)]
    static void WoodsBards()
    {
        string converted = Path.Combine(Path.GetTempPath(), "kettle-checks", "bards-converted");
        if (!File.Exists(Path.Combine(converted, "kettle.project.json")) || !Directory.Exists(Path.Combine(converted, "scripts")))
            throw new SkipCheck("no converted Bards (run bards-convert first)");
        string root = Paths.Scratch("bards-terrain-woods-project");
        foreach (var d in Directory.GetDirectories(converted))
        {
            string name = Path.GetFileName(d), to = Path.Combine(root, name);
            if (name is "models" or "StreamingAssets" or "collision" or ".kettle") Directory.CreateSymbolicLink(to, d);
            else BardsStudioChecks.CopyTree(d, to);
        }
        foreach (var f in Directory.GetFiles(converted)) File.Copy(f, Path.Combine(root, Path.GetFileName(f)));
        const string terrain = "\"Overworld Terrain\"", file = "terrains/overworld-terrain.terrain.json";
        string before = File.ReadAllText(Path.Combine(root, file));
        string dir = Paths.Scratch("bards-terrain-woods");
        var lines = new List<string>();
        var at = new Dictionary<string, int>();
        void L(string l) => lines.Add(l);
        void P(string name, string l) { lines.Add(l); at[name] = lines.Count; }
        L("shell studio"); L("panels focus"); L("open scenes/Overworld.scene.json"); L("frames 2"); L("stop"); L("select none");
        L("look at 118 40 -206 85 130 26"); L("frames 20"); L("shot before.png"); L("measure 30 before"); L("measure render 20 before");
        P("grass", $"terrain detail-map {terrain} \"Grass\" \"Assets/World/Generated/Grass.png\"");
        P("woods", $"terrain woods {terrain} in (70, -262) (178, -250) (172, -150) (60, -160) avoid \"Assets/World/Generated/Road Mask.png\" spacing 5");
        L("frames 20"); L("shot after.png"); L("measure 30 after"); L("measure render 20 after"); L("measure 30 again");
        L("look at 112 34 -208 40 160 18"); L("frames 20"); L("shot close.png");
        L("undo"); L("undo");
        L("frames 2");
        var s = TerrainRoadChecks.Run(root, dir, lines);
        string A(string n) => s.Answers.TryGetValue(at[n], out var a) ? a : null;
        Expect.That(A("woods") is { } w && w.StartsWith('#') && w.Contains("in layer \"Woods\"") && !w.Contains("into Woods"), "the woods, in Bards' own prop field: " + A("woods"));
        Expect.Equal(before, File.ReadAllText(Path.Combine(root, file)), "undone, the terrain file byte for byte as before");
        double made = TerrainRoadChecks.Differ(s.Pics["before"], s.Pics["after"]);
        Expect.That(made > 0.03, $"the woods show: {made:P1} of the view changed");
        var m = Measures(s.Output);
        Expect.That(m.ContainsKey("before") && m.ContainsKey("after"), "both measured");
        var (b, a) = (m["before"], m["after"]);
        // the game's frame allocates nothing with the woods; the drawing's bytes are Budget's. The editor's own UI isn't
        // the woods' (editor-loop and studio checks own it). Measured twice: what allocates every frame shows in both,
        // a one-off doesn't (CI saw 256 B a frame, averaged over 30, once in the UI and once in the game)
        var again = m.TryGetValue("again", out var g) ? g : a;
        long game = Math.Min(a.game, again.game);
        Expect.That(game == 0, $"0 B a frame in the game with the woods ({a.game} B, then {again.game} B; the editor's UI {b.ui} → {a.ui} B)");
        Budget(s.Output, "the Overworld's woods", out string drawn);
        TerrainRoadChecks.Keep(dir, "bards", "terrain-woods-", "before", "after", "close");
        Note.Add($"woods on the Overworld from Bards' own kinds: {made:P1} of the view; {drawn}; " + A("woods")[(A("woods").IndexOf(':') + 2)..]);
    }
}
