using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Kettle.Checks;

/// <summary>A live-editing session on Bards' converted Overworld with the real programs, over TLS: <c>kettle serve
/// --secure</c>, two headless Studios (Ada and Bo) and an agent (<c>kettle do</c>) joining by invite, and a third
/// Studio (Cy) joining late. One person's Play runs everyone's game, with Save play mode edits off (the default): Ada
/// switches the Old Oak on (Ctrl L) and moves it, and everyone sees it, running and in the base; Bo tunes the Day
/// Cycle's start hour and places a flower, both his run's alone, and his Stop's "Keep them" shares them; Bo picks the
/// game's spawned bard from the hierarchy; the agent places three rocks and paints the terrain by command; Ada's undo
/// takes back only hers; Ada pauses everyone's game and steps it a frame, opens the Menu scene beside the Overworld and
/// moves a rock into it; Cy catches up while the game runs and switches a rock on to scale it. Then every copy's files
/// are the server's, byte for byte. The server's <c>--stats</c> give each person's bytes and what a pump costs. Pictures
/// in docs/status/bards/session-*.png. Needs the converted Bards (bards-convert), so it's skipped where Bards isn't (CI).</summary>
static class BardsSessionChecks
{
    const string Oak = "\"Generated World/Landmarks/The Old Oak\"";
    const string DayCycle = "Assets/Settings/Atmosphere/Day Cycle.asset";
    const string Bard = "live \"NetworkPlayer (Offline)\".Transform.localPosition";
    const string Rocks = "look at 150 41 -232 14 200 20";
    const string Ground = "\"Overworld Terrain\"";
    const string Menu = "scenes/Menu.scene.json";
    static readonly string[] People = { "server", "ada", "bo", "cy", "bot" };

    [Check("bards-session", Order = 66, Slow = true)]
    static void LiveSession()
    {
        string converted = Path.Combine(Path.GetTempPath(), "kettle-checks", "bards-converted");   // bards-convert's output
        if (!File.Exists(Path.Combine(converted, "kettle.project.json")) || !Directory.Exists(Path.Combine(converted, "scripts")))
            throw new SkipCheck("no converted Bards (run bards-convert first)");
        string dll = MeadowChecks.EditorPath();
        string dir = Paths.Scratch("bards-session");
        var copies = People.ToDictionary(p => p, p => Copy(converted, Path.Combine(dir, p)));

        // the scripts: Studio widgets for the edits, kernel lines to read what's running and what's saved
        var probes = new Dictionary<string, (string who, int line)>();
        Script ada = new("ada", probes), bo = new("bo", probes), cy = new("cy", probes);
        foreach (var s in new[] { ada, bo, cy }) { s.L("shell studio"); s.L("panels focus"); s.L("open scenes/Overworld.scene.json"); s.L("frames 2"); s.L("sync"); }

        // The run starts from the presser's preference, Save play mode edits off (the default): an edit while running is
        // the run's alone unless its object is switched on. Edits in the session's order: 1 Ada's oak; 2-7 the agent's rocks
        // and strokes; 8-9 Ada's undo and redo; 10 Ada's move of a rock into the Menu scene; 11 Cy's rock; 12 Bo's Keep.

        // Bo, in first, waits for Ada's oak (her Play comes before it, on the same link)
        bo.L("await 1 600");
        bo.L("frames 30"); bo.L("dump bo-played.json");
        bo.Probe("bo bard", Bard);
        bo.Probe("bo oak saved", $"get {Oak}.Transform.localPosition");
        bo.Probe("bo oak live", $"live {Oak}.Transform.localPosition");
        bo.L("click editor"); bo.L("frames 3");                                                        // Play showed the Game
        // the game's own bard, spawned by Play: picked from the hierarchy's runtime rows
        // (a search hides them, so down to the end of the hierarchy, where they follow the scene's rows)
        bo.L("hotkey h"); bo.L("frames 5");                                                            // the hierarchy
        for (int i = 0; i < 6; i++) { bo.L("wheel -20 at 140 400"); bo.L("frames 2"); }
        bo.Shot("bo-hierarchy");
        bo.L("click \"runtime NetworkPlayer (Offline)\""); bo.L("frames 5");
        bo.Probe("bo picked", "selection");
        bo.L("select none"); bo.L("hotkey h"); bo.L("frames 3");
        // the Day Cycle's start hour and a flower: Save play mode edits is off, so both are Bo's run's alone
        bo.Library("\"Day Cycle\""); bo.L($"click \"asset {DayCycle}\""); bo.L("frames 5");
        bo.TypeInto("pane startHour", "18");
        bo.Probe("bo hour", $"live file \"{DayCycle}\" startHour");
        bo.L("key escape"); bo.L("frames 10"); bo.L("select none");
        bo.L(Rocks); bo.L("frames 3");                                                                 // the ground in view to drop on
        bo.Library("Flower"); bo.L("drag \"asset prefabs/Prefabs/Flower.prefab.json\" by -150 250"); bo.L("frames 5");
        bo.Shot("bo-live-off");
        bo.Probe("bo flower", "live Flower");
        bo.Probe("bo placed", "count objects");                                                        // → the agent starts
        bo.L("await 11 900");                                                                          // Cy's rock
        bo.Probe("bo rock", "live \"Agent Rock 1\".Transform.localPosition");
        bo.Probe("bo rock 2 scale", "get \"Agent Rock 2\".Transform.localScale");
        bo.L("click stop"); bo.L("frames 10");
        bo.L("dump bo-stopped.json");
        bo.Shot("bo-stop-offer");
        bo.L("click \"toast action\""); bo.L("frames 5"); bo.L("sync");                               // Keep them: edit 12
        bo.Probe("bo flower kept", "get Flower");
        bo.L("await 12 600");

        // Ada stops and plays everyone's game, switches the oak's edits on and moves it, reads Bo's hour
        ada.L("click stop"); ada.L("frames 5");
        ada.L("dump ada-stopped.json");
        ada.L("click play"); ada.L("frames 30");
        ada.Probe("ada bard", Bard);
        ada.L("click editor"); ada.L("frames 3");
        ada.L($"select {Oak}"); ada.L("frames 3");
        ada.L("hotkey ctrl+l"); ada.L("frames 3"); ada.L("sync");                                      // Save play mode edits: on, for the oak
        ada.Probe("ada oak saves", $"save edits {Oak}");
        ada.TypeInto("field Transform.localPosition.x", "99");                                         // edit 1
        ada.L("sync"); ada.L("await 1 600");
        ada.Probe("ada oak saved", $"get {Oak}.Transform.localPosition");
        ada.Probe("ada oak live", $"live {Oak}.Transform.localPosition");
        ada.L("select none"); ada.L("look at 99 50 148 40 -135 20"); ada.L("frames 3"); ada.Shot("ada-live-on");
        ada.L("await 7 900");                                                                          // the agent's rocks and strokes
        ada.Probe("ada hour", $"live file \"{DayCycle}\" startHour");
        ada.Probe("ada diff", "diff");
        ada.Probe("ada rock", "live \"Agent Rock 1\".Transform.localPosition");
        ada.Probe("ada strokes", $"terrain strokes {Ground}");
        ada.L(Rocks); ada.L("frames 3"); ada.Shot("ada-rocks");
        ada.L("look at 148 41 -236 30 160 35"); ada.L("frames 3"); ada.Shot("ada-terrain");                // from above: the strokes
        ada.L("undo mine"); ada.L("sync");                                                             // edit 8
        ada.Probe("ada oak undone", $"get {Oak}.Transform.localPosition");
        ada.Probe("ada oak undone live", $"live {Oak}.Transform.localPosition");
        ada.Probe("ada rock after undo", "get \"Agent Rock 1\"");
        ada.L("redo mine"); ada.L("sync");                                                             // edit 9
        // Pause holds everyone's game; Step moves it one frame
        ada.L("click pause"); ada.L("frames 3");
        ada.Probe("ada step 1", "step");
        ada.L("frames 20");
        ada.Probe("ada step 2", "step");
        ada.L("click pause"); ada.L("frames 3");                                                       // again: resume
        // the Menu scene opened beside the Overworld (Ada's alone), a rock moved into it (everyone's), undone and redone
        ada.L($"open \"{Menu}\" additive"); ada.L("frames 3");
        ada.Probe("ada scenes", "scenes");
        ada.Probe("ada count before move", "count objects");
        ada.L($"move \"Agent Rock 3\" to scene \"{Menu}\""); ada.L("sync");                          // edit 10
        ada.Probe("ada count after move", "count objects");                                            // the Overworld's: one fewer
        ada.Probe("ada oak redone", $"get {Oak}.Transform.localPosition");                             // → Cy starts
        ada.L("await 12 900");
        ada.Probe("ada flower kept", "get Flower");

        // Cy, late: the game already running
        cy.L("frames 30"); cy.L("dump cy-joined.json");
        cy.Probe("cy bard", Bard);
        cy.Probe("cy oak saved", $"get {Oak}.Transform.localPosition");
        cy.Probe("cy oak live", $"live {Oak}.Transform.localPosition");
        cy.Probe("cy hour", $"live file \"{DayCycle}\" startHour");
        cy.Probe("cy rock", "live \"Agent Rock 2\".Transform.localPosition");
        cy.Probe("cy strokes", $"terrain strokes {Ground}");
        cy.Probe("cy oak saves", $"save edits {Oak}");
        cy.Probe("cy diff", "diff");
        cy.L(Rocks); cy.L("frames 3"); cy.Shot("cy-joined");
        cy.L("save edits \"Agent Rock 2\" on"); cy.L("sync");                                          // for the run: its edits are saved
        cy.L("set \"Agent Rock 2\".Transform.localScale (2.5, 2.5, 2.5)"); cy.L("sync");              // edit 11
        cy.L("await 12 600");
        cy.Probe("cy flower kept", "get Flower");
        foreach (var s in new[] { ada, bo, cy }) File.WriteAllLines(Path.Combine(dir, s.Who + ".kcmd"), s.Lines);

        var procs = new List<Proc>();
        Proc server = null;
        var clock = Stopwatch.StartNew();
        try
        {
            server = new Proc(dll, "server", "serve", "--project", copies["server"], "--secure", "--port", "0", "--until-empty", "--stats");
            procs.Add(server);
            var port = server.WaitFor(@"on port (\d+) \(TLS", 60).Groups[1].Value;
            string address = "127.0.0.1:" + port;
            string Invite(string name, string role)
            {
                var (code, text) = MeadowChecks.Kettle("invite", "--project", copies["server"], "--role", role, "--name", name);
                var m = Regex.Match(text, @"kettle join \S+ (\S+)");
                if (code != 0 || !m.Success) throw new CheckFailed($"no invite for {name}:\n{text}");
                return m.Groups[1].Value;
            }
            Proc Studio(string name) => new(dll, name, "join", address, Invite(name, "editor"), "--project", copies[name], "--headless",
                "--script", Path.Combine(dir, name + ".kcmd"), "--out", Path.Combine(dir, "out-" + name), "--name", name);

            var pBo = Studio("bo"); procs.Add(pBo);
            pBo.WaitFor(@"joined \S+ as bo", 300);
            var pAda = Studio("ada"); procs.Add(pAda);
            pBo.WaitFor(bo.Echo("bo placed"), 600);
            string Rock(int i, float x, float z) => string.Create(CultureInfo.InvariantCulture,
                $"create \"Agent Rock {i}\" with Transform localPosition=({x}, 40.6, {z}) localScale=(1.5, 1.5, 1.5) Model model=models/boulder-lod0-419feaad.kmodel m_Materials=[\"Assets/World/Generated/Materials/Boulder Stone.mat\"]");
            var pBot = new Proc(dll, "bot", "do", "--project", copies["bot"], "--join", address, "--token", Invite("bot", "agent"), "--name", "bot", "--role", "agent",
                "open scenes/Overworld.scene.json", "await 1 600", Rock(1, 146, -230), Rock(2, 150, -228), Rock(3, 154, -230),
                // the terrain brushes: a mound beyond the rocks, a paint layer, and a stripe of it behind them (edits 6-8)
                $"terrain raise {Ground} at (138, -246) radius 5 strength 2",
                $"terrain paint-layer {Ground} \"Trodden\" color #7A5A3A",
                $"terrain paint {Ground} along (140, -235) (160, -235) every 1 radius 1.5 layer \"Trodden\"",
                "sync", "await 12 900");
            procs.Add(pBot);
            pAda.WaitFor(ada.Echo("ada oak redone"), 900);
            var pCy = Studio("cy"); procs.Add(pCy);
            foreach (var p in new[] { pAda, pBo, pCy, pBot }) p.Finish(1200);
            server.Finish(120);
        }
        finally
        {
            foreach (var p in procs) p.Kill();
            foreach (var p in procs) File.WriteAllText(Path.Combine(dir, p.Name + ".out"), p.Text);
        }

        var problems = new List<string>();
        void Want(bool ok, string what) { if (!ok) problems.Add(what); }
        var answers = procs.ToDictionary(p => p.Name, p => Answers(p.Text));
        string A(string probe) { var (who, line) = probes[probe]; return answers[who].TryGetValue(line, out var a) ? a : null; }
        string All(string probe) { var (who, line) = probes[probe]; return Block(procs.First(p => p.Name == who).Text, line); }
        float X(string json) => json != null && Value.ParseJson(json).TryVector3(out var v) ? v.X : float.NaN;
        const float Was = 148.49242f;

        // running or not: whether the game's own player (spawned by Play) is in the running world's dump
        bool? Spawned(string who, string dump) => File.Exists(Path.Combine(dir, "out-" + who, dump + ".json"))
            ? File.ReadAllText(Path.Combine(dir, "out-" + who, dump + ".json")).Contains("\"NetworkPlayer (Offline)\"") : null;
        Want(Spawned("ada", "ada-stopped") == false, $"Ada's Stop: the game still ran for Ada ({Spawned("ada", "ada-stopped")?.ToString() ?? "no dump"})");
        Want(Spawned("bo", "bo-played") == true && A("ada bard") != null && A("bo bard") != null, "one Play: the bard isn't running for both");
        Want(A("ada oak saves") == "on" && A("cy oak saves") == "on", $"Save play mode edits: the oak is {A("ada oak saves")} for Ada, {A("cy oak saves")} for Cy, who came later (want on)");
        Want(X(A("bo oak saved")) == 99 && X(A("bo oak live")) == 99, $"the oak saving its edits: Bo sees Ada's oak at x {A("bo oak saved")} saved, {A("bo oak live")} running (want 99)");
        Want(X(A("ada oak saved")) == 99 && X(A("ada oak live")) == 99, $"the oak saving its edits: Ada's oak at x {A("ada oak saved")} saved, {A("ada oak live")} running (want 99)");
        Want(A("bo picked") is { } picked && picked.StartsWith('#'), $"Bo picked the game's spawned bard from its runtime row: the selection is \"{A("bo picked")}\"");
        Want(A("bo hour") == "18" && A("ada hour") is { } ah && ah != "18" && A("cy hour") is { } ch && ch != "18",
            $"saving off: Bo's start hour runs {A("bo hour")} for Bo alone ({A("ada hour")} for Ada, {A("cy hour")} for Cy)");
        Want(A("bo flower") != null, "saving off: Bo's flower isn't running for Bo");
        Want(All("ada diff") is { } ad && !ad.Contains("Flower") && All("cy diff") is { } cd && !cd.Contains("Flower"), "saving off: Bo's flower reached another's game");
        Want(A("ada rock") != null && A("bo rock") != null && A("cy rock") != null, "the agent's rocks aren't running for everyone");
        Want(X(A("ada oak undone")) == Was && X(A("ada oak undone live")) == Was && A("ada rock after undo") != null,
            $"Ada's undo: the oak at {A("ada oak undone")} ({A("ada oak undone live")} running), the rock {(A("ada rock after undo") != null ? "kept" : "gone")} (want {Was}, kept)");
        Want(A("ada strokes") is { } st && st.Contains("1 raise") && st.Contains("paint") && A("cy strokes") is { } cs && cs.Contains("1 raise"),
            $"the agent's terrain strokes: Ada has \"{A("ada strokes")}\", Cy \"{A("cy strokes")}\"");
        int Frame(string probe) => A(probe) is { } f && f.StartsWith("frame ") ? int.Parse(f[6..], CultureInfo.InvariantCulture) : -1;
        Want(Frame("ada step 1") > 0 && Frame("ada step 2") == Frame("ada step 1") + 1, $"Pause and Step: \"{A("ada step 1")}\", then 20 frames later \"{A("ada step 2")}\" (want the next frame)");
        Want(All("ada scenes") is { } sc && sc.Contains("Overworld") && sc.Contains("Menu"), $"open additive: Ada's scenes are \"{All("ada scenes")}\"");
        Want(int.TryParse(A("ada count before move"), out int before) && int.TryParse(A("ada count after move"), out int after) && after == before - 1,
            $"move to scene: the Overworld had {A("ada count before move")} objects, then {A("ada count after move")} (want one fewer)");
        Want(X(A("ada oak redone")) == 99, $"Ada's redo: the oak at {A("ada oak redone")}");
        Want(Spawned("cy", "cy-joined") == true && A("cy bard") != null, "Cy, joining late, isn't running the game");
        Want(X(A("cy oak saved")) == 99 && X(A("cy oak live")) == 99, $"Cy caught up: the oak at {A("cy oak saved")} ({A("cy oak live")} running)");
        Want(A("bo rock 2 scale") is { } rs && rs.Contains("2.5"), $"Cy switched Agent Rock 2 on and scaled it: Bo's saved scale is {A("bo rock 2 scale")}");
        Want(Spawned("bo", "bo-stopped") == false, "Bo's Stop: the game still ran");
        Want(A("bo flower kept") != null && A("ada flower kept") != null && A("cy flower kept") != null, "Keep them: the flower isn't in everyone's scene");

        // every copy's files are the server's
        foreach (var who in People.Skip(1))
        {
            var differ = Differ(copies["server"], copies[who]);
            Want(differ.Count == 0, $"{who}'s files differ from the server's: {string.Join(", ", differ.Take(5))}");
        }
        string saved = File.ReadAllText(Path.Combine(copies["server"], "scenes/Overworld.scene.json"));
        Want(saved.Contains("\"Agent Rock 2\"") && !saved.Contains("\"Agent Rock 3\"") && saved.Contains("\"name\": \"Flower\""), "the saved Overworld lacks a rock or the flower, or still has the moved rock");
        Want(File.ReadAllText(Path.Combine(copies["server"], Menu)).Contains("\"Agent Rock 3\""), "the saved Menu scene lacks the moved rock");
        string terrain = File.ReadAllText(Path.Combine(copies["server"], "terrains/overworld-terrain.terrain.json"));
        Want(terrain.Contains("\"Raise\"") && terrain.Contains("\"Trodden\""), "the saved terrain lacks the agent's strokes");
        Want(Regex.IsMatch(File.ReadAllText(Path.Combine(copies["server"], DayCycle)), "\"startHour\": 18\\b"), "the saved Day Cycle's start hour isn't 18");

        string serverText = File.ReadAllText(Path.Combine(dir, "server.out"));
        Want(serverText.Contains("12 edits in order") && serverText.Contains(", 0 refused"), "the server's summary: " + Regex.Match(serverText, "session over: .*").Value);
        foreach (Match m in Regex.Matches(serverText, @"stats: (.*)")) Note.Add(m.Groups[1].Value.Trim());
        Want(Regex.IsMatch(serverText, @"quiet pumps \d+: [\d.]+ µs each, 0 B allocated"), "a quiet server pump allocated");
        Want(serverText.Contains("; 0 sent everything"), "someone was sent every scene in full, not the ops since the start: " + Regex.Match(serverText, @"\d+ sent everything").Value);

        foreach (var (shot, name) in new[] { ("out-ada/ada-live-on.png", "session-live-on.png"), ("out-bo/bo-live-off.png", "session-live-off.png"),
                     ("out-ada/ada-rocks.png", "session-agent.png"), ("out-ada/ada-terrain.png", "session-terrain.png"), ("out-cy/cy-joined.png", "session-late.png"), ("out-bo/bo-stop-offer.png", "session-keep.png") })
            if (File.Exists(Path.Combine(dir, shot))) File.Copy(Path.Combine(dir, shot), Paths.Of("docs/status/bards/" + name), overwrite: true);
        if (problems.Count > 0) throw new CheckFailed($"{problems.Count} problem{(problems.Count == 1 ? "" : "s")} (output in {dir}):\n  " + string.Join("\n  ", problems));
        Note.Add($"Bards' Overworld over TLS: serve, two Studios, an agent and a late joiner; 12 edits (three rocks and three terrain edits by the agent), per-person undo, a rock moved to the Menu scene, save edits per object, Pause and Step, a spawned bard picked, Keep them shared; {People.Length} identical copies in {clock.Elapsed.TotalSeconds:0} s");
    }

    sealed class Script(string who, Dictionary<string, (string who, int line)> probes)
    {
        public readonly string Who = who;
        public readonly List<string> Lines = new();
        public void L(string line) => Lines.Add(line);
        public void Probe(string name, string line) { Lines.Add(line); probes[name] = (Who, Lines.Count); }
        public void Shot(string name) => L($"shot {name}.png");
        public void TypeInto(string widget, string text) { L($"click \"{widget}\""); L("key ctrl+a"); L("type " + text); L("key enter"); L("frames 3"); }
        public void Library(string search)
        {
            L("click library"); L("frames 10"); L("click \"library Everything\""); L("click \"library search\"");
            L("key ctrl+a"); L("type " + search); L("frames 5");
        }
        /// <summary>The pattern of a probe's echo (the runner prints a line once it's done).</summary>
        public string Echo(string probe) => $@"(?m)^\s*{probes[probe].line}  ";
    }

    /// <summary>A program run with its output gathered as it comes, to wait on.</summary>
    sealed class Proc
    {
        readonly Process p;
        readonly StringBuilder text = new();
        public readonly string Name;
        public string Text { get { lock (text) return text.ToString(); } }

        public Proc(string dll, string name, params string[] args)
        {
            Name = name;
            var psi = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
            psi.ArgumentList.Add(dll);
            foreach (var a in args) psi.ArgumentList.Add(a);
            p = new Process { StartInfo = psi };
            p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (text) text.Append(e.Data).Append('\n'); };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (text) text.Append(e.Data).Append('\n'); };
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
        }

        public Match WaitFor(string pattern, int seconds)
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < seconds)
            {
                var m = Regex.Match(Text, pattern);
                if (m.Success) return m;
                if (p.HasExited) break;
                Thread.Sleep(100);
            }
            throw new CheckFailed($"{Name}: no \"{pattern}\" in {seconds} s{(p.HasExited ? " (it ended)" : "")}:\n{string.Join("\n", Text.Split('\n').TakeLast(12))}");
        }

        public void Finish(int seconds)
        {
            if (!p.WaitForExit(seconds * 1000)) throw new CheckFailed($"{Name} didn't finish in {seconds} s:\n{string.Join("\n", Text.Split('\n').TakeLast(12))}");
            p.WaitForExit();   // the output's last lines
            if (p.ExitCode != 0) throw new CheckFailed($"{Name} ended with {p.ExitCode}:\n{string.Join("\n", Text.Split('\n').TakeLast(12))}");
        }

        public void Kill() { try { if (!p.HasExited) p.Kill(true); } catch (InvalidOperationException) { } }
    }

    /// <summary>A copy of the converted project to work in: the big folders that nobody here writes linked, the script
    /// cache shared (each Studio starts after the one before has compiled), its own session log.</summary>
    static string Copy(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var d in Directory.GetDirectories(from))
        {
            string name = Path.GetFileName(d), at = Path.Combine(to, name);
            if (name is "models" or "StreamingAssets" or "collision" or "shots") Directory.CreateSymbolicLink(at, d);   // terrains: the agent's strokes
            else if (name == ".kettle")
            {
                Directory.CreateDirectory(at);
                if (Directory.Exists(Path.Combine(d, "cache"))) Directory.CreateSymbolicLink(Path.Combine(at, "cache"), Path.Combine(d, "cache"));
            }
            else CopyTree(d, at);
        }
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
        return to;
    }

    static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
        foreach (var d in Directory.GetDirectories(from)) CopyTree(d, Path.Combine(to, Path.GetFileName(d)));
    }

    /// <summary>Files that differ between two copies (the folders each copy keeps for itself left out).</summary>
    static List<string> Differ(string a, string b)
    {
        var differ = new List<string>();
        void Walk(string rel)
        {
            string da = Path.Combine(a, rel), db = Path.Combine(b, rel);
            foreach (var f in Directory.GetFiles(da))
            {
                string name = Path.GetFileName(f), other = Path.Combine(db, name);
                if (!File.Exists(other) || !File.ReadAllBytes(f).AsSpan().SequenceEqual(File.ReadAllBytes(other))) differ.Add(Path.Combine(rel, name));
            }
            foreach (var f in Directory.GetFiles(db)) if (!File.Exists(Path.Combine(da, Path.GetFileName(f)))) differ.Add(Path.Combine(rel, Path.GetFileName(f)));
            foreach (var d in Directory.GetDirectories(da))
            {
                string name = Path.GetFileName(d);
                if (rel.Length == 0 && name is ".kettle" or "build" or "models" or "StreamingAssets" or "collision" or "shots") continue;
                if (Directory.Exists(Path.Combine(db, name))) Walk(Path.Combine(rel, name)); else differ.Add(Path.Combine(rel, name) + "/");
            }
        }
        Walk("");
        return differ;
    }

    /// <summary>All a line printed, from its echo to the next line's echo (a diff's many lines).</summary>
    static string Block(string output, int line)
    {
        var m = Regex.Match(output.Replace("\r", ""), $@"(?ms)^\s{{1,4}}{line}  .*?(?=^\s{{1,4}}\d+  \S|\z)");
        return m.Success ? m.Value : null;
    }

    /// <summary>Each line's answer by its number (the runner prints "  N  line", then the answer indented).</summary>
    static Dictionary<int, string> Answers(string output)
    {
        var map = new Dictionary<int, string>();
        var rows = output.Replace("\r", "").Split('\n');
        for (int i = 0; i + 1 < rows.Length; i++)
        {
            var m = Regex.Match(rows[i], @"^\s{1,4}(\d+)  \S");
            if (!m.Success || !rows[i + 1].StartsWith("      ")) continue;
            string answer = rows[i + 1].Trim();
            if (answer.StartsWith("no: ")) continue;
            map[int.Parse(m.Groups[1].Value)] = answer;
        }
        return map;
    }
}
