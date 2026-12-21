using System.Text.RegularExpressions;

namespace Kettle.Checks;

/// <summary>The editor's Studio on the converted Bards Overworld, end to end through its own widgets (headless, the
/// Focus panels): stopped it draws the world as Play does; Play spawns the bard; Live edit on, an asset field (the
/// horse's back speed) and a tree's place reach the scene and the files; Live edit off, a tree's place, a placed prefab
/// and an asset field (the Day Cycle's start hour) last until Stop, Stop's "Keep them" keeps them as one undo step;
/// nothing is allocated a frame while it runs. Pictures in docs/status/bards/studio-*.png.</summary>
static class BardsStudioChecks
{
    const string Oak = "\"Generated World/Landmarks/The Old Oak\"";
    const string HorseAsset = "Assets/Tuning/World/Horse.asset", DayCycle = "Assets/Settings/Atmosphere/Day Cycle.asset";
    const string Flower = "prefabs/Prefabs/Flower.prefab.json";

    [Check("bards-studio-run", Order = 65, Slow = true)]
    static void StudioRun()
    {
        string converted = Path.Combine(Path.GetTempPath(), "kettle-checks", "bards-converted");   // bards-convert's output
        if (!File.Exists(Path.Combine(converted, "kettle.project.json")) || !Directory.Exists(Path.Combine(converted, "scripts")))
            throw new SkipCheck("no converted Bards (run bards-convert first)");
        // a copy to edit (the big folders linked, not copied: nothing here writes them)
        string root = Paths.Scratch("bards-studio-project");
        foreach (var d in Directory.GetDirectories(converted))
        {
            string name = Path.GetFileName(d), to = Path.Combine(root, name);
            if (name is "models" or "StreamingAssets" or "terrains" or "collision" or ".kettle") Directory.CreateSymbolicLink(to, d);
            else CopyTree(d, to);
        }
        foreach (var f in Directory.GetFiles(converted)) File.Copy(f, Path.Combine(root, Path.GetFileName(f)));
        string dir = Paths.Scratch("bards-studio-run");

        // the script: the Studio's own widgets for edits, kernel lines to read what's running and what's kept
        var lines = new List<string>();
        var probes = new Dictionary<string, int>();
        void L(string line) => lines.Add(line);
        void Probe(string name, string line) { lines.Add(line); probes[name] = lines.Count; }
        void TypeInto(string widget, string text) { L($"click \"{widget}\""); L("key ctrl+a"); L("type " + text); L("key enter"); L("frames 3"); }
        void Library(string search)
        {
            L("click library"); L("frames 10"); L("click \"library Everything\""); L("click \"library search\"");
            L("key ctrl+a"); L("type " + search); L("frames 5");
        }
        L("shell studio"); L("panels focus");
        L("save edits default on");   // Preferences › Save play mode edits: Live edit on, as this run expects
        L("open scenes/Overworld.scene.json"); L("frames 2");
        L("stop"); L("select none");
        L("look at 40 45 -40 90 30 25"); L("frames 3"); L("shot town-stopped.png");
        L("look at 158 41 -238 16 150 18"); L("frames 2"); L("shot spawn-stopped.png");
        Probe("objects", "count objects");
        L("play"); L("frames 2");
        L("look at 40 45 -40 90 30 25"); L("frames 3"); L("shot town-running.png");
        L("look at 158 41 -238 16 150 18"); L("frames 30"); L("shot studio-running.png");
        Probe("bard", "live \"NetworkPlayer (Offline)\".Transform.localPosition");
        // what a frame allocates while it runs, once settled: the game's frame (its zone, timed a second time so the
        // zones' own first entries aren't counted), and the whole editor's main thread over 601 frames less 1
        // (the second timing runs past 30 s of the session: the sound kept for `wav` doubled its buffer there when
        // the editor kept every sample of a session with no `wav` line)
        L("frames 60"); L("memory zones"); L("frames 1900"); L("memory zones?");
        L("memory zones"); Probe("mem0", "memory"); L("frames 1"); Probe("mem1", "memory"); L("frames 601"); Probe("mem2", "memory");
        Probe("zones", "memory zones?");

        // Live edit on (the default): the scene and the file change with the running game
        Library("Horse"); L($"click \"asset {HorseAsset}\""); L("frames 10");
        TypeInto("pane backSpeed", "2.5");
        Probe("horse live", $"live file \"{HorseAsset}\" backSpeed");
        L("key escape"); L("frames 10");
        L($"select {Oak}"); L("frames 3");
        TypeInto("field Transform.localPosition.x", "99");
        Probe("oak on saved", $"get {Oak}.Transform.localPosition");
        Probe("oak on live", $"live {Oak}.Transform.localPosition");

        // Live edit off: a new run with Save play mode edits off (the preference is taken at Play): the running game only, until Stop
        L("stop"); L("frames 3"); L("save edits default off"); L("play"); L("frames 30");
        L($"select {Oak}"); L("frames 3");
        TypeInto("field Transform.localPosition.x", "50");
        Probe("oak off saved", $"get {Oak}.Transform.localPosition");
        Probe("oak off live", $"live {Oak}.Transform.localPosition");
        L("select none");
        Library("Flower"); L($"drag \"asset {Flower}\" by -150 250"); L("frames 5");
        Probe("objects off", "count objects");
        Probe("flower off live", "live Flower");
        Probe("flower at", "live Flower.Transform.localPosition");
        Library("\"Day Cycle\""); L($"click \"asset {DayCycle}\""); L("frames 5");
        TypeInto("pane startHour", "18");
        Probe("hour off live", $"live file \"{DayCycle}\" startHour");
        L("key escape"); L("frames 10");
        L("look at 120 45 -225 30 150 25"); L("frames 3"); L("shot studio-live-off.png");
        L("click stop"); L("frames 10");
        Probe("oak stopped", $"live {Oak}.Transform.localPosition");
        Probe("hour stopped", $"live file \"{DayCycle}\" startHour");
        Probe("objects stopped", "count objects");
        L("shot studio-stopped-offer.png");
        L("click \"toast action\""); L("frames 5");
        Probe("oak kept", $"get {Oak}.Transform.localPosition");
        Probe("objects kept", "count objects");
        Probe("history kept", "history");
        L("undo");
        Probe("oak undone", $"get {Oak}.Transform.localPosition");
        Probe("objects undone", "count objects");
        string script = Path.Combine(dir, "studio.kcmd");
        File.WriteAllLines(script, lines);

        var (code, text) = MeadowChecks.Kettle("--headless", "--project", root, "--script", script, "--out", dir);
        File.WriteAllText(Path.Combine(dir, "output.txt"), text);
        var answers = Answers(text);
        string A(string probe) => answers.TryGetValue(probes[probe], out var a) ? a : null;
        var problems = new List<string>();
        void Want(bool ok, string what) { if (!ok) problems.Add(what); }
        string AssetFile(string path, string field) => Regex.Match(File.ReadAllText(Path.Combine(root, path)), $"\"{field}\": ([^,\\n]+)").Groups[1].Value;
        float X(string json) => json != null && Value.ParseJson(json).TryVector3(out var v) ? v.X : float.NaN;

        // stopped looks as the first frames of Play do (the world drawn: terrain, trees, grass, the caravan)
        foreach (var view in new[] { "town" })
        {
            string a = Path.Combine(dir, view + "-stopped.png"), b = Path.Combine(dir, view + "-running.png");
            if (!File.Exists(a) || !File.Exists(b)) { problems.Add(view + ": no pictures"); continue; }
            var (share, mean) = Differ(Texture2D.Decode(File.ReadAllBytes(a), a), Texture2D.Decode(File.ReadAllBytes(b), b));
            Want(share < 0.04 && mean < 3, $"{view}: stopped differs from Play's first frames ({share:P2} of the view by more than 16, mean {mean:0.00})");
            Note.Add($"{view}: stopped and running differ in {share:P2}");
        }
        Want(A("bard") != null, "Play: no bard (NetworkPlayer (Offline)) running");
        // allocations a frame while running
        var game = Regex.Matches(text, @"\n\s*game frame\s+[\d.]+\s+[\d.]+\s+([\d.]+)\s+(\d+)\s*\n").LastOrDefault() ?? Match.Empty;   // the second timing
        if (game.Success && Bytes(A("mem0")) is var (m0, _) && Bytes(A("mem1")) is var (m1, all1) && Bytes(A("mem2")) is var (m2, all2))
        {
            // the game's frame: under a byte a frame (Bards' own scan, FindObjectsByType every 5 s, is the rest)
            double frames = double.Parse(game.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            long gameBytes = long.Parse(game.Groups[2].Value), reading = m1 - m0;
            double editor = (m2 - m1 - reading) / 600.0, editorAll = (all2 - all1 - reading) / 600.0;
            Note.Add($"running: the game's frame allocates {gameBytes} B in {frames:0} frames; the whole editor {editor:0.#} B a frame on its main thread, {editorAll:0.#} B on all");
            Want(gameBytes < frames, $"running: the game's frame allocates {gameBytes} B in {frames:0} frames");
        }
        else problems.Add("no memory readings");

        Want(A("horse live") == "2.5" && AssetFile(HorseAsset, "backSpeed") == "2.5", $"Live edit on: the horse's back speed runs {A("horse live")} and is {AssetFile(HorseAsset, "backSpeed")} in its file (want 2.5 both)");
        Want(X(A("oak on saved")) == 99 && X(A("oak on live")) == 99, $"Live edit on: the oak's x is {A("oak on saved")} in the scene, {A("oak on live")} running (want 99 both)");
        Want(X(A("oak off saved")) == 99 && X(A("oak off live")) == 50, $"Live edit off: the oak's x is {A("oak off saved")} in the scene, {A("oak off live")} running (want 99, 50)");
        Want(A("objects off") == A("objects"), $"Live edit off: placing the flower changed the scene ({A("objects")} objects before, {A("objects off")} after)");
        Want(A("flower off live") != null, "Live edit off: the placed flower isn't running");
        Want(A("flower at") is { } fa && Value.ParseJson(fa).TryVector3(out var fv) && fv.Y > 5, $"the flower lands on the terrain, not at y 0 under it ({A("flower at")})");
        Want(A("hour off live") == "18" && AssetFile(DayCycle, "startHour") == "10", $"Live edit off: the Day Cycle's start hour runs {A("hour off live")}, file {AssetFile(DayCycle, "startHour")} (want 18, 10)");
        Want(X(A("oak stopped")) == 99 && A("hour stopped") == "10" && A("objects stopped") == A("objects"),
            $"Stop: the oak's x {A("oak stopped")}, the start hour {A("hour stopped")}, {A("objects stopped")} objects (want 99, 10, {A("objects")})");
        Want(X(A("oak kept")) == 50 && A("objects kept") != A("objects"), $"Keep them: the oak's x {A("oak kept")}, {A("objects kept")} objects (want 50 and the flower)");
        Want(X(A("oak undone")) == 99 && A("objects undone") == A("objects"), $"one undo: the oak's x {A("oak undone")}, {A("objects undone")} objects (want 99, {A("objects")})");
        Want(code == 0, "the script stopped early:\n" + string.Join("\n", text.Split('\n').TakeLast(6)));

        // the pictures for STATUS
        foreach (var shot in new[] { "studio-running.png", "studio-live-off.png", "studio-stopped-offer.png" })
            if (File.Exists(Path.Combine(dir, shot))) File.Copy(Path.Combine(dir, shot), Paths.Of("docs/status/bards/" + shot), overwrite: true);
        if (File.Exists(Path.Combine(dir, "town-stopped.png"))) File.Copy(Path.Combine(dir, "town-stopped.png"), Paths.Of("docs/status/bards/studio-stopped.png"), overwrite: true);
        if (problems.Count > 0) throw new CheckFailed($"{problems.Count} problem{(problems.Count == 1 ? "" : "s")} (output in {dir}/output.txt):\n  " + string.Join("\n  ", problems));
        Note.Add("Studio on the Overworld: stopped as Play, the bard spawns, Live edit on reaches the scene and files, off lasts until Stop and Keep them keeps it as one step");
    }

    /// <summary>Each kernel line's answer by its line number (the script runner prints "  N  line" then the answer).</summary>
    internal static Dictionary<int, string> Answers(string output)
    {
        var map = new Dictionary<int, string>();
        var rows = output.Replace("\r", "").Split('\n');
        for (int i = 0; i + 1 < rows.Length; i++)
        {
            var m = Regex.Match(rows[i], @"^\s{1,4}(\d+)  \S");
            if (!m.Success || !rows[i + 1].StartsWith("      ")) continue;
            string answer = rows[i + 1].Trim();
            if (answer.StartsWith("no: ")) continue;   // refused: no answer
            map[int.Parse(m.Groups[1].Value)] = answer;
        }
        return map;
    }

    /// <summary>"main thread N B · all threads M B" from a <c>memory</c> answer.</summary>
    static (long main, long all)? Bytes(string answer)
    {
        if (answer == null) return null;
        var m = Regex.Match(answer, @"main thread (\d+) B · all threads (\d+) B");
        return m.Success ? (long.Parse(m.Groups[1].Value), long.Parse(m.Groups[2].Value)) : null;
    }

    /// <summary>How much two pictures of the same view differ, between the Studio's top and bottom bars.</summary>
    internal static (double share, double mean) Differ(Texture2D a, Texture2D b)
    {
        Expect.Equal((a.width, a.height), (b.width, b.height), "the pictures' size");
        var pa = a.GetPixels32(); var pb = b.GetPixels32();
        int y0 = a.height * 70 / 720, y1 = a.height * 650 / 720, differ = 0, all = 0;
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

    internal static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
        foreach (var d in Directory.GetDirectories(from)) CopyTree(d, Path.Combine(to, Path.GetFileName(d)));
    }
}
