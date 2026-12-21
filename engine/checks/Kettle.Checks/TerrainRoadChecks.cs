using System.Numerics;
using Kettle.Terrain;

namespace Kettle.Checks;

/// <summary>
/// The road generator seen: in a headless editor (the studio shell), a road drawn with one command over Meadow's ground
/// (a terrain put in for it) and over Bards' Overworld; its layer hidden shows the ground as it was, and undone the
/// terrain file is byte for byte as before. Pictures: docs/status/render/terrain-road-*.png, docs/status/bards/terrain-road-*.png.
/// </summary>
static class TerrainRoadChecks
{
    internal sealed record Shots(Dictionary<string, Texture2D> Pics, string Output, Dictionary<int, string> Answers);

    internal static Shots Run(string root, string dir, List<string> lines)
    {
        string script = Path.Combine(dir, "road.kcmd");
        File.WriteAllLines(script, lines);
        var (code, text) = MeadowChecks.Kettle("--headless", "--project", root, "--script", script, "--out", dir, "--write");
        File.WriteAllText(Path.Combine(dir, "output.txt"), text);
        Expect.Equal(0, code, "the script ran to its end:\n" + string.Join("\n", text.Split('\n').TakeLast(8)));
        var pics = new Dictionary<string, Texture2D>();
        foreach (var p in Directory.GetFiles(dir, "*.png")) pics[Path.GetFileNameWithoutExtension(p)] = Texture2D.Decode(File.ReadAllBytes(p), p);
        return new Shots(pics, text, BardsStudioChecks.Answers(text));
    }

    /// <summary>The share of the view's pixels (between the shell's bars) more than 16 apart.</summary>
    internal static double Differ(Texture2D a, Texture2D b)
    {
        var pa = a.GetPixels32(); var pb = b.GetPixels32();
        int y0 = a.height * 120 / 720, y1 = a.height * 640 / 720, differ = 0, all = 0;
        for (int y = y0; y < y1; y++)
            for (int x = a.width / 5; x < a.width * 4 / 5; x++)
            {
                var p = pa[y * a.width + x]; var q = pb[y * a.width + x];
                if (Math.Max(Math.Abs(p.r - q.r), Math.Max(Math.Abs(p.g - q.g), Math.Abs(p.b - q.b))) > 16) differ++;
                all++;
            }
        return differ / (double)all;
    }

    internal static void Keep(string dir, string folder, string prefix, params string[] names)
    {
        foreach (var n in names)
            if (File.Exists(Path.Combine(dir, n + ".png"))) File.Copy(Path.Combine(dir, n + ".png"), Paths.Of($"docs/status/{folder}/{prefix}{n}.png"), overwrite: true);
    }

    /// <summary>Meadow with a 128 m terrain put in (ground.terrain.json: two hills and a dip in a layer "Land", a ground
    /// picture over it once, the flat terrain look) and a water material (water.material.json, "Kettle/Water").</summary>
    internal static void MeadowProject(string root, float baseHeight)
    {
        KernelChecks.CopyMeadow(root);
        // a terrain with a ground picture over it once (a road's paint goes on a picture), grass green with a little variation
        var ground = new TerrainData { Resolution = 129, Size = new Vector3(128, 32, 128), BaseHeight = baseHeight };
        // rough ground, in the file already (a layer "Land"): two hills and a dip the road crosses
        TerrainStroke Brush(TerrainTool tool, float x, float z, float radius, float strength)
        {
            var b = new TerrainStroke { Tool = tool, Radius = radius, Strength = strength, Hardness = 0 };
            b.Dabs.Add(new TerrainDab { X = x + 64, Z = z + 64, P = 1 });
            return b;
        }
        ground.Layers.Add(new TerrainEditLayer { Name = "Land", Strokes = { Brush(TerrainTool.Raise, -18, 6, 22, 5), Brush(TerrainTool.Raise, 22, -14, 18, 3.5f), Brush(TerrainTool.Lower, 4, -2, 9, 1.5f) } });
        ground.Paint.Add(new TerrainPaint { Name = "Ground", Diffuse = "ground.png", TileSize = new Vector2(128, 128) });
        ground.Save(Path.Combine(root, "ground.terrain.json"));
        var px = new byte[512 * 512 * 4];
        for (int i = 0; i < px.Length; i += 4)
        {
            int x = i / 4 % 512, y = i / 4 / 512;
            float g = 0.5f + 0.25f * MathF.Sin(x * 0.07f) * MathF.Cos(y * 0.05f) + 0.25f * MathF.Sin((x + y) * 0.013f);
            px[i] = (byte)(96 + 30 * g); px[i + 1] = (byte)(150 + 30 * g); px[i + 2] = (byte)(70 + 20 * g); px[i + 3] = 255;
        }
        Kettle.Platform.GpuDevice.WritePng(Path.Combine(root, "ground.png"), px, 512, 512);
        // drawn with the flat terrain look (its picture, lit), as a game sets it
        File.WriteAllText(Path.Combine(root, "ground.material.json"), """{"kettle": "material", "version": 1, "name": "Ground", "shader": "Kettle/Flat Terrain", "floats": {"_Faceted": 0}}""");
        File.WriteAllText(Path.Combine(root, "water.material.json"), """{"kettle": "material", "version": 1, "name": "Water", "shader": "Kettle/Water", "colors": {"_Foam": [0.4, 0.8, 0.12, 0.15]}}""");
    }

    [Check("terrain-road-meadow", Order = 83, Slow = true)]
    static void Meadow()
    {
        string root = Paths.Scratch("terrain-road-meadow-project");
        MeadowProject(root, 0);
        string dir = Paths.Scratch("terrain-road-meadow");
        string before = File.ReadAllText(Path.Combine(root, "ground.terrain.json"));
        var lines = new List<string>();
        var at = new Dictionary<string, int>();
        void L(string l) => lines.Add(l);
        void P(string name, string l) { lines.Add(l); at[name] = lines.Count; }
        L("shell studio"); L("panels focus"); L("open scenes/meadow.scene.json"); L("frames 2"); L("select none");
        // Meadow's flat ground makes way for a terrain with hills (a layer of its own)
        L("active World/Ground off");
        L("create Hills with Transform localPosition=(-64, 0, -64) Terrain data=\"ground.terrain.json\" material=\"ground.material.json\"");
        L("look at -2 2 -2 52 35 38"); L("frames 20"); L("shot before.png");
        P("road", "terrain road Hills along (-50, 30) (-20, 6) (4, -2) (24, -16) (52, -40) width 4");
        L("frames 20"); L("shot after.png");
        P("hide", "terrain layer Hills \"Road\" hide"); L("frames 20"); L("shot hidden.png");
        P("show", "terrain layer Hills \"Road\" show"); L("frames 2");
        L("look at -20 6 6 26 20 30"); L("frames 20"); L("shot close.png");
        P("layers", "terrain layers Hills");
        for (int i = 0; i < 3; i++) L("undo");   // show, hide, the road
        var s = Run(root, dir, lines);
        string A(string n) => s.Answers.TryGetValue(at[n], out var a) ? a : null;
        Expect.That(A("road") is { } r && r.StartsWith('#') && r.Contains("in layer \"Road\""), "the road: " + A("road"));
        Expect.That(s.Output.Contains("0 \"Land\", opacity 1") && s.Output.Contains("1 \"Road\", opacity 1: 0 set"), "its own layer over the hills");
        Expect.Equal(before, File.ReadAllText(Path.Combine(root, "ground.terrain.json")), "undone, the terrain file byte for byte as before");
        double made = Differ(s.Pics["before"], s.Pics["after"]), hidden = Differ(s.Pics["before"], s.Pics["hidden"]);
        Expect.That(made > 0.01, $"the road shows: {made:P1} of the view changed");
        Expect.That(hidden < made / 4, $"its layer hidden, the ground as it was: {hidden:P2} differs (the road {made:P1})");
        Keep(dir, "render", "terrain-road-meadow-", "before", "after", "hidden", "close");
        Note.Add($"a road over Meadow's hills: {made:P1} of the view, its layer hidden {hidden:P2}; undone, the file as before");
    }

    [Check("terrain-river-meadow", Order = 83, Slow = true)]
    static void RiverMeadow()
    {
        string root = Paths.Scratch("terrain-river-meadow-project");
        MeadowProject(root, 4);
        string dir = Paths.Scratch("terrain-river-meadow");
        string before = File.ReadAllText(Path.Combine(root, "ground.terrain.json"));
        string scene = File.ReadAllText(Path.Combine(root, "scenes", "meadow.scene.json"));
        var lines = new List<string>();
        var at = new Dictionary<string, int>();
        void L(string l) => lines.Add(l);
        void P(string name, string l) { lines.Add(l); at[name] = lines.Count; }
        L("shell studio"); L("panels focus"); L("open scenes/meadow.scene.json"); L("frames 2"); L("select none");
        L("active World/Ground off"); L("active Player off"); L("active World/Oak off");
        P("hills", "create Hills with Transform localPosition=(-64, 0, -64) Terrain data=\"ground.terrain.json\" material=\"ground.material.json\"");
        L("look at 2 5 -2 58 35 40"); L("frames 20"); L("shot before.png");
        P("river", "terrain river Hills along (-45, 25) (-20, -12) (4, -2) (30, 12) (55, 30) width 5 depth 1.2 water \"water.material.json\"");
        L("frames 20"); L("shot after.png");
        L("look at 2 4 -6 22 210 28"); L("frames 20"); L("shot close.png");
        L("undo");
        L("frames 2");
        var s = Run(root, dir, lines);
        string A(string n) => s.Answers.TryGetValue(at[n], out var a) ? a : null;
        Expect.That(A("river") is { } r && r.StartsWith('#') && r.Contains("in layer \"River\"") && r.Contains("its water River"), "the river: " + A("river"));
        Expect.Equal(before, File.ReadAllText(Path.Combine(root, "ground.terrain.json")), "undone, the terrain file byte for byte as before");
        Expect.That(!File.ReadAllText(Path.Combine(root, "scenes", "meadow.scene.json")).Contains("\"River\""), "and the scene without its water");
        double made = Differ(s.Pics["before"], s.Pics["after"]);
        Expect.That(made > 0.01, $"the river shows: {made:P1} of the view changed");
        Keep(dir, "render", "terrain-river-meadow-", "before", "after", "close");
        Note.Add($"a river down through Meadow's hills: {made:P1} of the view; undone, the file as before and its water gone");
    }

    [Check("bards-terrain-river", Order = 67, Slow = true)]
    static void BardsRiver()
    {
        string converted = Path.Combine(Path.GetTempPath(), "kettle-checks", "bards-converted");
        if (!File.Exists(Path.Combine(converted, "kettle.project.json")) || !Directory.Exists(Path.Combine(converted, "scripts")))
            throw new SkipCheck("no converted Bards (run bards-convert first)");
        string root = Paths.Scratch("bards-terrain-river-project");
        foreach (var d in Directory.GetDirectories(converted))
        {
            string name = Path.GetFileName(d), to = Path.Combine(root, name);
            if (name is "models" or "StreamingAssets" or "collision" or ".kettle") Directory.CreateSymbolicLink(to, d);
            else BardsStudioChecks.CopyTree(d, to);
        }
        foreach (var f in Directory.GetFiles(converted)) File.Copy(f, Path.Combine(root, Path.GetFileName(f)));
        const string terrain = "\"Overworld Terrain\"", file = "terrains/overworld-terrain.terrain.json";
        string before = File.ReadAllText(Path.Combine(root, file));
        string dir = Paths.Scratch("bards-terrain-river");
        var lines = new List<string>();
        var at = new Dictionary<string, int>();
        void L(string l) => lines.Add(l);
        void P(string name, string l) { lines.Add(l); at[name] = lines.Count; }
        L("shell studio"); L("panels focus"); L("open scenes/Overworld.scene.json"); L("frames 2"); L("stop"); L("select none");
        L("look at 118 40 -206 85 130 26"); L("frames 20"); L("shot before.png");
        P("grass", $"terrain detail-map {terrain} \"Grass\" \"Assets/World/Generated/Grass.png\"");
        P("river", $"terrain river {terrain} along (64, -236) (98, -214) (128, -200) (174, -174) width 6 depth 1.5 water \"Assets/World/Generated/Materials/Water River.mat\"");
        L("frames 20"); L("shot after.png");
        L("look at 112 40 -208 22 250 24"); L("frames 20"); L("shot close.png");
        L("undo"); L("undo");
        L("frames 2");
        var s = Run(root, dir, lines);
        string A(string n) => s.Answers.TryGetValue(at[n], out var a) ? a : null;
        Expect.That(A("river") is { } r && r.StartsWith('#') && r.Contains("grass mown") && r.Contains("its water"), "the river, its grass mown and its water: " + A("river"));
        Expect.Equal(before, File.ReadAllText(Path.Combine(root, file)), "undone, the terrain file byte for byte as before");
        double made = Differ(s.Pics["before"], s.Pics["after"]);
        Expect.That(made > 0.005, $"the river shows: {made:P1} of the view changed");
        Keep(dir, "bards", "terrain-river-", "before", "after", "close");
        Note.Add($"a river across the Overworld in Bards' own river water: {made:P1} of the view; undone, the file as before");
    }

    [Check("bards-terrain-road", Order = 67, Slow = true)]
    static void Bards()
    {
        string converted = Path.Combine(Path.GetTempPath(), "kettle-checks", "bards-converted");
        if (!File.Exists(Path.Combine(converted, "kettle.project.json")) || !Directory.Exists(Path.Combine(converted, "scripts")))
            throw new SkipCheck("no converted Bards (run bards-convert first)");
        string root = Paths.Scratch("bards-terrain-road-project");
        foreach (var d in Directory.GetDirectories(converted))
        {
            string name = Path.GetFileName(d), to = Path.Combine(root, name);
            if (name is "models" or "StreamingAssets" or "collision" or ".kettle") Directory.CreateSymbolicLink(to, d);
            else BardsStudioChecks.CopyTree(d, to);
        }
        foreach (var f in Directory.GetFiles(converted)) File.Copy(f, Path.Combine(root, Path.GetFileName(f)));
        const string terrain = "\"Overworld Terrain\"", file = "terrains/overworld-terrain.terrain.json";
        string before = File.ReadAllText(Path.Combine(root, file));
        string dir = Paths.Scratch("bards-terrain-road");
        var lines = new List<string>();
        var at = new Dictionary<string, int>();
        void L(string l) => lines.Add(l);
        void P(string name, string l) { lines.Add(l); at[name] = lines.Count; }
        L("shell studio"); L("panels focus"); L("open scenes/Overworld.scene.json"); L("frames 2"); L("stop"); L("select none");
        L("look at 118 40 -206 85 130 26"); L("frames 20"); L("shot before.png");
        // the terrain's grass map named in its file (as Bards' GrassField reads it), so the road mows it
        P("grass", $"terrain detail-map {terrain} \"Grass\" \"Assets/World/Generated/Grass.png\"");
        P("road", $"terrain road {terrain} along (62, -238) (96, -214) (126, -202) (172, -176) width 4 color #9C8058 mask \"Assets/World/Generated/Road Mask.png\"");
        L("frames 20"); L("shot after.png");
        P("hide", $"terrain layer {terrain} \"Road\" hide"); L("frames 20"); L("shot hidden.png");
        P("show", $"terrain layer {terrain} \"Road\" show"); L("frames 2");
        L("look at 122 40 -212 95 130 75"); L("frames 20"); L("shot above.png");
        L("look at 112 40 -208 18 250 24"); L("frames 20"); L("shot close.png");   // up close: the game's road surface
        L("undo"); L("undo"); L("undo"); L("undo");
        L("frames 2");
        var s = Run(root, dir, lines);
        string A(string n) => s.Answers.TryGetValue(at[n], out var a) ? a : null;
        Expect.That(A("road") is { } r && r.StartsWith('#') && r.Contains("grass mown") && r.Contains("its mask"), "the road, its grass mown and the game's road mask drawn: " + A("road"));
        Expect.Equal(before, File.ReadAllText(Path.Combine(root, file)), "undone, the terrain file byte for byte as before");
        double made = Differ(s.Pics["before"], s.Pics["after"]), hidden = Differ(s.Pics["before"], s.Pics["hidden"]);
        Expect.That(made > 0.005, $"the road shows: {made:P1} of the view changed");
        Expect.That(hidden < made / 3, $"its layer hidden, the ground as it was: {hidden:P2} differs (the road {made:P1})");
        Keep(dir, "bards", "terrain-road-", "before", "after", "hidden", "above", "close");
        Note.Add($"a road across the Overworld: {made:P1} of the view, its layer hidden {hidden:P2}; undone, the file as before");
    }
}
