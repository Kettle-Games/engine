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
    sealed record Shots(Dictionary<string, Texture2D> Pics, string Output, Dictionary<int, string> Answers);

    static Shots Run(string root, string dir, List<string> lines)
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
    static double Differ(Texture2D a, Texture2D b)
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

    static void Keep(string dir, string folder, string prefix, params string[] names)
    {
        foreach (var n in names)
            if (File.Exists(Path.Combine(dir, n + ".png"))) File.Copy(Path.Combine(dir, n + ".png"), Paths.Of($"docs/status/{folder}/{prefix}{n}.png"), overwrite: true);
    }

    [Check("terrain-road-meadow", Order = 83, Slow = true)]
    static void Meadow()
    {
        string root = Paths.Scratch("terrain-road-meadow-project");
        KernelChecks.CopyMeadow(root);
        // a terrain with a ground picture over it once (a road's paint goes on a picture), grass green with a little variation
        var ground = new TerrainData { Resolution = 129, Size = new Vector3(128, 32, 128), BaseHeight = 0 };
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
        L("terrain raise Hills at (-18, 6) radius 22 strength 5 falloff 1 in \"Land\"");
        L("terrain raise Hills at (22, -14) radius 18 strength 3.5 falloff 1 in \"Land\"");
        L("terrain lower Hills at (4, -2) radius 9 strength 1.5 falloff 1 in \"Land\"");
        L("look at -2 2 -2 52 35 38"); L("frames 20"); L("shot before.png");
        P("road", "terrain road Hills along (-50, 30) (-20, 6) (4, -2) (24, -16) (52, -40) width 4");
        L("frames 20"); L("shot after.png");
        P("hide", "terrain layer Hills \"Road\" hide"); L("frames 20"); L("shot hidden.png");
        P("show", "terrain layer Hills \"Road\" show"); L("frames 2");
        L("look at -20 6 6 26 20 30"); L("frames 20"); L("shot close.png");
        P("layers", "terrain layers Hills");
        for (int i = 0; i < 6; i++) L("undo");   // show, hide, the road, the three hills
        P("undone", "terrain layers Hills");
        var s = Run(root, dir, lines);
        string A(string n) => s.Answers.TryGetValue(at[n], out var a) ? a : null;
        Expect.That(A("road") is { } r && r.StartsWith('#') && r.Contains("in layer \"Road\""), "the road: " + A("road"));
        Expect.That(s.Output.Contains("0 \"Land\", opacity 1") && s.Output.Contains("1 \"Road\", opacity 1: 0 set"), "its own layer over the hills");
        Expect.That(A("undone") is { } u && u.Contains("no edit layers"), "undone, no layers: " + A("undone"));
        Expect.Equal(before, File.ReadAllText(Path.Combine(root, "ground.terrain.json")), "undone, the terrain file byte for byte as before");
        double made = Differ(s.Pics["before"], s.Pics["after"]), hidden = Differ(s.Pics["before"], s.Pics["hidden"]);
        Expect.That(made > 0.01, $"the road shows: {made:P1} of the view changed");
        Expect.That(hidden < made / 4, $"its layer hidden, the ground as it was: {hidden:P2} differs (the road {made:P1})");
        Keep(dir, "render", "terrain-road-meadow-", "before", "after", "hidden", "close");
        Note.Add($"a road over Meadow's hills: {made:P1} of the view, its layer hidden {hidden:P2}; undone, the file as before");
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
        P("road", $"terrain road {terrain} along (62, -238) (96, -214) (126, -202) (172, -176) width 4 color #9C8058");
        L("frames 20"); L("shot after.png");
        P("hide", $"terrain layer {terrain} \"Road\" hide"); L("frames 20"); L("shot hidden.png");
        P("show", $"terrain layer {terrain} \"Road\" show"); L("frames 2");
        L("look at 122 40 -212 95 130 75"); L("frames 20"); L("shot above.png");
        L("undo"); L("undo"); L("undo");
        L("frames 2");
        var s = Run(root, dir, lines);
        string A(string n) => s.Answers.TryGetValue(at[n], out var a) ? a : null;
        Expect.That(A("road") is { } r && r.StartsWith('#'), "the road: " + A("road"));
        Expect.Equal(before, File.ReadAllText(Path.Combine(root, file)), "undone, the terrain file byte for byte as before");
        double made = Differ(s.Pics["before"], s.Pics["after"]), hidden = Differ(s.Pics["before"], s.Pics["hidden"]);
        Expect.That(made > 0.005, $"the road shows: {made:P1} of the view changed");
        Expect.That(hidden < made / 3, $"its layer hidden, the ground as it was: {hidden:P2} differs (the road {made:P1})");
        Keep(dir, "bards", "terrain-road-", "before", "after", "hidden", "above");
        Note.Add($"a road across the Overworld: {made:P1} of the view, its layer hidden {hidden:P2}; undone, the file as before");
    }
}
