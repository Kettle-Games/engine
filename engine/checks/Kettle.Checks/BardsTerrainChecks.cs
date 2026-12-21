using System.Text.RegularExpressions;

namespace Kettle.Checks;

/// <summary>Terrain brushes on Bards' converted Overworld, in the editor (headless, stopped then running): a hill
/// raised, a dirt path painted along it in a new paint layer, grass mown in a clearing and grown on the hill, oaks
/// scattered on the hill and the trees in the clearing erased. Each stroke is one line of the terrain's file and one
/// History entry; undoing them all gives back the world as it was; Play shows them. Pictures in
/// docs/status/bards/terrain-*.png.</summary>
static class BardsTerrainChecks
{
    const string Terrain = "\"Overworld Terrain\"", TerrainPath = "terrains/overworld-terrain.terrain.json";
    // the meadow north-west of the spawn: the hill, the path over it, the clearing beside it
    const string View = "look at 118 40 -206 85 130 26", Above = "look at 122 40 -212 95 130 75";

    [Check("bards-terrain-brush", Order = 66, Slow = true)]
    static void Brush()
    {
        string converted = Path.Combine(Path.GetTempPath(), "kettle-checks", "bards-converted");   // bards-convert's output
        if (!File.Exists(Path.Combine(converted, "kettle.project.json")) || !Directory.Exists(Path.Combine(converted, "scripts")))
            throw new SkipCheck("no converted Bards (run bards-convert first)");
        string root = Paths.Scratch("bards-terrain-project");
        foreach (var d in Directory.GetDirectories(converted))
        {
            string name = Path.GetFileName(d), to = Path.Combine(root, name);
            if (name is "models" or "StreamingAssets" or "collision" or ".kettle") Directory.CreateSymbolicLink(to, d);   // nothing here writes them
            else BardsStudioChecks.CopyTree(d, to);
        }
        foreach (var f in Directory.GetFiles(converted)) File.Copy(f, Path.Combine(root, Path.GetFileName(f)));
        string dir = Paths.Scratch("bards-terrain-brush");

        var lines = new List<string>();
        var probes = new Dictionary<string, int>();
        void L(string line) => lines.Add(line);
        void Probe(string name, string line) { lines.Add(line); probes[name] = lines.Count; }
        L("shell studio"); L("panels focus");
        L("open scenes/Overworld.scene.json"); L("frames 2");
        L("stop"); L("select none");
        L(Above); L("frames 20"); L("shot before-above.png");
        L(View); L("frames 20"); L("shot before.png");
        // the strokes (stopped: the file and what shows)
        int strokes = 0;
        void Stroke(string line) { Probe("stroke " + ++strokes, "terrain " + line); L("frames 2"); }
        Stroke($"raise {Terrain} at (112, -200) (112, -200) (112, -200) (112, -200) radius 26 strength 2.5 falloff 0.9");
        Probe("layer", $"terrain paint-layer {Terrain} \"Dirt\" color #8C6A48");
        Stroke($"paint {Terrain} along (70, -235) (100, -210) (125, -195) (160, -180) radius 2.5 layer \"Dirt\" strength 0.9 falloff 0.4");
        Probe("map", $"terrain detail-map {Terrain} \"Grass\" \"Assets/World/Generated/Grass.png\"");
        Stroke($"detail {Terrain} at (140, -228) radius 11 density 0 falloff 0.3");
        // two oaks east of the hill (Bards' ScatterField at (139.3, -214) and (146.4, -201.3)), seen close before and after
        L("look at 142.5 41 -207.5 34 130 50"); L("frames 20"); L("shot erase-before.png");
        Stroke($"erase {Terrain} at (142.5, -207.5) radius 9 falloff 0");
        L("frames 20"); L("shot erase-after.png"); L(View);
        Stroke($"scatter {Terrain} at (104, -205) (118, -196) (110, -214) radius 9 kind oak density 4 falloff 0.5");
        L("frames 20"); L("shot after.png");
        L(Above); L("frames 20"); L("shot after-above.png"); L(View);
        Probe("strokes", $"terrain strokes {Terrain}");
        Probe("history", "history");
        // Play shows them
        L("play"); L("frames 40"); L("shot running.png");
        L("stop"); L("frames 5");
        // undo every stroke and both lists' additions: the world as it was
        for (int i = 0; i < strokes + 2; i++) L("undo");
        L("frames 20"); L("shot undone.png");
        Probe("strokes undone", $"terrain strokes {Terrain}");
        string script = Path.Combine(dir, "terrain.kcmd");
        File.WriteAllLines(script, lines);

        var (code, text) = MeadowChecks.Kettle("--headless", "--project", root, "--script", script, "--out", dir);
        File.WriteAllText(Path.Combine(dir, "output.txt"), text);
        var answers = BardsStudioChecks.Answers(text);
        string A(string probe) => answers.TryGetValue(probes[probe], out var a) ? a : null;
        var problems = new List<string>();
        void Want(bool ok, string what) { if (!ok) problems.Add(what); }

        for (int i = 1; i <= strokes; i++) Want(A("stroke " + i) is { } a && a.StartsWith('#'), $"stroke {i} ({lines[probes["stroke " + i] - 1]}): {A("stroke " + i) ?? "refused"}");
        Want(A("layer") != null && A("map") != null, $"the paint layer ({A("layer")}) and the detail map ({A("map")})");
        Want(A("strokes") is { } s && s.Contains("1 raise") && s.Contains("1 paint") && s.Contains("1 detail") && s.Contains("1 erase") && s.Contains("1 scatter") && s.Contains("2 paint layers") && s.Contains("1 detail map"),
            "the file lists the strokes: " + A("strokes"));
        Want(A("strokes undone") is { } u && u.Contains("1 paint layer,") && u.Contains("0 detail maps") && !u.Contains("raise"), "undone: the file as it was: " + A("strokes undone"));
        string after = File.ReadAllText(Path.Combine(root, TerrainPath));
        Want(after == File.ReadAllText(Path.Combine(converted, TerrainPath)), "undone, the terrain file is byte for byte as it was");
        Want(code == 0, "the script stopped early:\n" + string.Join("\n", text.Split('\n').TakeLast(6)));

        // the pictures: the strokes change the view; undone, it is as before; running shows them as stopped did
        Texture2D Shot(string name) { string p = Path.Combine(dir, name); return File.Exists(p) ? Texture2D.Decode(File.ReadAllBytes(p), p) : null; }
        var (before, afterShot, running, undone) = (Shot("before.png"), Shot("after.png"), Shot("running.png"), Shot("undone.png"));
        var (keptOaks, erasedOaks) = (Shot("erase-before.png"), Shot("erase-after.png"));
        if (before == null || afterShot == null || running == null || undone == null || keptOaks == null || erasedOaks == null) problems.Add("missing pictures");
        else
        {
            var (erased, _) = Differ(keptOaks, erasedOaks);
            Note.Add($"erasing two oaks changed {erased:P1} of a close view");
            Want(erased > 0.08, $"erase: the close view changed only {erased:P1} (the oaks still there? 4 % is the ground alone, 12 % with them gone)");
            var (changed, _) = Differ(before, afterShot);
            var (back, backMean) = Differ(before, undone);
            var (play, _) = Differ(afterShot, running);
            Note.Add($"the strokes changed {changed:P1} of the view; undone it differs from before in {back:P2}; running from stopped in {play:P1}");
            Want(changed > 0.05, $"the strokes changed only {changed:P1} of the view");
            Want(back < 0.02 && backMean < 2, $"undone, the view differs from before in {back:P2} (mean {backMean:0.00})");
            Want(play < 0.25, $"running, the view differs from stopped in {play:P1}");
        }
        foreach (var (from, to) in new[] { ("before.png", "terrain-before.png"), ("after.png", "terrain-after.png"), ("running.png", "terrain-running.png"), ("before-above.png", "terrain-before-above.png"), ("after-above.png", "terrain-after-above.png"), ("erase-before.png", "terrain-erase-before.png"), ("erase-after.png", "terrain-erase-after.png") })
            if (File.Exists(Path.Combine(dir, from))) File.Copy(Path.Combine(dir, from), Paths.Of("docs/status/bards/" + to), overwrite: true);
        if (problems.Count > 0) throw new CheckFailed($"{problems.Count} problem{(problems.Count == 1 ? "" : "s")} (output in {dir}/output.txt):\n  " + string.Join("\n  ", problems));
        Note.Add($"{strokes} strokes on the Overworld (hill, dirt path, mown clearing, trees erased, oaks scattered): one line and one entry each, all undone back to the file as it was");
    }

    /// <summary>How much two pictures of the same view differ, between the Studio's top bar and the toasts.</summary>
    static (double share, double mean) Differ(Texture2D a, Texture2D b)
    {
        var pa = a.GetPixels32(); var pb = b.GetPixels32();
        // rows are bottom first: the view between the toasts (the lower third) and the top bar
        int y0 = a.height * 260 / 720, y1 = a.height * 650 / 720, differ = 0, all = 0;
        double sum = 0;
        for (int y = y0; y < y1; y++)
            for (int x = 0; x < a.width; x++)
            {
                var p = pa[y * a.width + x]; var q = pb[y * a.width + x];
                int d = Math.Max(Math.Abs(p.r - q.r), Math.Max(Math.Abs(p.g - q.g), Math.Abs(p.b - q.b)));
                if (d > 16) differ++;
                sum += d;
                all++;
            }
        return ((double)differ / all, sum / all);
    }
}
