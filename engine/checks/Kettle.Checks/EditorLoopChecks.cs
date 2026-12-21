using System.Globalization;
using System.Text.RegularExpressions;

namespace Kettle.Checks;

/// <summary>Goal 1, fast iteration: the editor's loop timed as someone waits for it, headless, in budgets. Open (the
/// process starting to the first frame drawn; the first time, compiling the scripts, and again, with them compiled), a script saved to its new code running (the reload and the game's next
/// frame, plus the editor's 250 ms wait for a burst of saves to settle): a method edited (patched in place) and a new
/// script (the full reload), and Play (Stop, then Play to its first frame run). The budgets leave drawing out: on this
/// software GPU a Bards frame can wait seconds for its picture, which a real one draws in milliseconds (the notes give
/// it). Meadow every push; Bards' Overworld in the slow suite.</summary>
static class EditorLoopChecks
{
    /// <summary>The file watcher's wait before it reloads (Session's debounce): part of what someone waits after a save.</summary>
    const double Debounce = 250;

    /// <summary>The targets (goal 1) and, where a target isn't met yet, the ceiling a change mustn't cross.</summary>
    record Budget(double OpenTarget, double ColdCeiling, double OpenCeiling, double ScriptTarget, double PatchCeiling, double FullCeiling, double PlayTarget, double PlayCeiling);

    [Check("editor-loop", Order = 58)]
    static void Meadow()
    {
        string root = KernelChecks.Meadow("editor-loop-project");
        Loop(root, "editor-loop", "World/Oak", new Budget(3000, 8000, 8000, 1000, 1000, 1000, 500, 500));
    }

    [Check("bards-editor-loop", Order = 66, Slow = true)]
    static void Bards()
    {
        string converted = Path.Combine(Path.GetTempPath(), "kettle-checks", "bards-converted");   // bards-convert's output
        if (!File.Exists(Path.Combine(converted, "kettle.project.json")) || !Directory.Exists(Path.Combine(converted, "scripts")))
            throw new SkipCheck("no converted Bards (run bards-convert first)");
        string root = Paths.Scratch("bards-editor-loop-project");
        foreach (var d in Directory.GetDirectories(converted))
        {
            string name = Path.GetFileName(d), to = Path.Combine(root, name);
            if (name is "models" or "StreamingAssets" or "terrains" or "collision") Directory.CreateSymbolicLink(to, d);
            else if (name != ".kettle") BardsStudioChecks.CopyTree(d, to);
        }
        foreach (var f in Directory.GetFiles(converted)) File.Copy(f, Path.Combine(root, Path.GetFileName(f)));
        // opened on the Overworld, where Bards is worked on
        string projectFile = Path.Combine(root, "kettle.project.json");
        File.WriteAllText(projectFile, File.ReadAllText(projectFile).Replace("\"start\": \"scenes/Menu.scene.json\"", "\"start\": \"scenes/Overworld.scene.json\""));
        // edits still aim at 1 s; the ceiling allows half a second more, because on this machine's software GPU the
        // Overworld's frame in flight (0.5 to 1 s of drawing) comes before the new code's first frame can run
        Loop(root, "bards-editor-loop", "\"Generated World/Landmarks/The Old Oak\"", new Budget(3000, 30000, 15000, 1000, 1500, 16000, 500, 3000));
    }

    /// <summary>A behaviour whose Update says which version of it runs.</summary>
    const string Probe = """
        using Kettle;
        public sealed class LoopProbe : Behaviour
        {
            public float version;
            EXTRA
            protected override void Update() { version = VERSION; }
        }
        """;

    /// <summary>Opens <paramref name="root"/> in the headless editor and runs the loop: a new script, put on
    /// <paramref name="target"/>; an edit to its Update; a method added; a field added (each in place, the field at its
    /// initializer on the live object); a field removed (the full reload); an edit that doesn't compile; Stop and Play. Fails over a ceiling or when the code running isn't the code saved; notes the numbers against the targets.</summary>
    static void Loop(string root, string name, string target, Budget budget)
    {
        string dir = Paths.Scratch(name);
        // the first open compiles the scripts (and keeps them); the loop's open finds them compiled
        string first = Path.Combine(dir, "open.kcmd");
        File.WriteAllLines(first, ["wait 1"]);
        var (coldCode, coldText) = MeadowChecks.Kettle("--headless", "--project", root, "--script", first, "--out", dir);
        File.WriteAllText(Path.Combine(dir, "cold.txt"), coldText);
        Expect.Equal(0, coldCode, "the editor's first open\n" + coldText);
        var cold = Regex.Match(coldText, @"editor: first frame (\d+) ms after the process started \(([^)]*)\)");
        Expect.That(cold.Success && coldText.Contains("compiled "), "the first open: no open time or no compile\n" + coldText);

        // the game runs a few frames before the first edit, as it has by the time anyone edits: the first ticks' JIT
        // (Bards' second tick took 0.46 s) is the game warming up, not the reload
        var lines = new List<string> { "wait 1", "settle", "wait 5" };
        var probes = new Dictionary<string, int>();
        void Write(string version, string extra = "")
        {
            lines.Add("write scripts/LoopProbe.cs <<END");
            lines.AddRange(Probe.Replace("VERSION", version).Replace("EXTRA", extra).Split('\n'));
            lines.Add("END");
        }
        void Read(string probe, string field = "version") { lines.Add($"live {target}.LoopProbe.{field}"); probes[probe] = lines.Count; }
        void Reload() { lines.Add("time reload"); }
        Write("1");                                  // a new script: its type added in place
        Reload();
        lines.Add($"add {target} LoopProbe");
        lines.Add("wait 2");
        Read("new");
        Write("2");                                  // a method edited: patched in place
        Reload();
        lines.Add("wait 2");
        Read("edit");
        Write("Four()", "static float Four() => 4;");   // a method added: in place
        Reload();
        lines.Add("wait 2");
        Read("method");
        Write("Four() + extra", "static float Four() => 4; public float extra = 1;");   // a field added: in place, at its initializer
        Reload();
        lines.Add("wait 2");
        Read("field");
        Read("extra", "extra");                       // the inspector's fields have it too
        Write("Four() + 2", "static float Four() => 4;");   // a field removed: the full reload
        Reload();
        lines.Add("wait 2");
        Read("full");
        Write("missingName");                        // an edit that doesn't compile: the running code stays
        lines.Add("reload");
        lines.Add("wait 1");
        Read("broken");
        lines.Add("stop");
        lines.Add("time play");
        lines.Add("wait 2");
        Read("played");
        string kcmd = Path.Combine(dir, "loop.kcmd");
        File.WriteAllLines(kcmd, lines);

        var (code, text) = MeadowChecks.Kettle("--headless", "--project", root, "--script", kcmd, "--out", dir);
        File.WriteAllText(Path.Combine(dir, "output.txt"), text);
        Expect.Equal(0, code, "the editor's run\n" + text);

        var open = Regex.Match(text, @"editor: first frame (\d+) ms after the process started \(([^)]*)\)");
        var reloads = Regex.Matches(text, @"time reload: ([\d.]+) ms to the game's next frame run \(the line [\d.]+ ms\), ([\d.]+) ms to it drawn");
        var done = Regex.Matches(text, @"\n\s*reload: (generation \d+, [^\n]*)");
        var play = Regex.Match(text, @"time play: ([\d.]+) ms to the game's next frame run \(the line [\d.]+ ms\), ([\d.]+) ms to it drawn");
        Expect.That(open.Success, "no open time in the output\n" + text);
        Expect.That(text.Contains("(compiled before, from the cache)"), "the second open compiled the scripts again\n" + text);
        Expect.That(reloads.Count == 5 && done.Count == 5, $"{reloads.Count} timed reloads, {done.Count} reloads done (want 5 each)\n" + text);
        Expect.That(play.Success, "no Play time in the output\n" + text);
        var answers = BardsStudioChecks.Answers(text);
        string A(string probe) => answers.TryGetValue(probes[probe], out var a) ? a : null;
        Expect.That(A("new") == "1" && A("edit") == "2" && A("method") == "4" && A("field") == "5" && A("full") == "6" && A("broken") == "6" && A("played") == "6",
            $"the code running: {A("new")} after the new script, {A("edit")} after the edit, {A("method")} after a method added, {A("field")} after a field added (its initializer on the live object), {A("full")} after a field removed, {A("broken")} after an edit that doesn't compile, {A("played")} after Stop and Play (want 1, 2, 4, 5, 6, 6, 6)\n" + text);
        Expect.Equal("1", A("extra"), "the added field, read as the inspector reads it, holds its initializer's value\n" + text);
        Expect.That(text.Contains("reload: compile errors, old code kept: LoopProbe.cs"), "the edit that doesn't compile wasn't reported\n" + text);
        string How(int i) => done[i].Groups[1].Value;
        Expect.That(How(0).Contains("1 type added"), "the new script wasn't added in place: " + How(0));
        Expect.That(How(1).Contains("1 method patched in place"), "the edit to Update wasn't patched in place: " + How(1));
        Expect.That(How(2).Contains("1 method patched in place, 1 method added"), "the method added wasn't added in place: " + How(2));
        Expect.That(How(3).Contains("1 field added") && How(3).Contains("every object kept"), "the field added wasn't added in place: " + How(3));
        Expect.That(How(4).Contains("swapped"), "the field removed didn't take the full reload: " + How(4));

        static double Ms(Group g) => double.Parse(g.Value, CultureInfo.InvariantCulture);
        double opened = Ms(open.Groups[1]), coldOpen = Ms(cold.Groups[1]);
        double added = Ms(reloads[0].Groups[1]) + Debounce, patch = Ms(reloads[1].Groups[1]) + Debounce;
        double method = Ms(reloads[2].Groups[1]) + Debounce, field = Ms(reloads[3].Groups[1]) + Debounce, full = Ms(reloads[4].Groups[1]) + Debounce;
        double played = Ms(play.Groups[1]);
        double patchDrawn = Ms(reloads[1].Groups[2]) + Debounce, playDrawn = Ms(play.Groups[2]);
        string Mark(double v, double target) => v <= target ? "" : FormattableString.Invariant($" (target {target / 1000:0.#} s)");
        Note.Add(FormattableString.Invariant(
            $"open {opened / 1000:0.00} s{Mark(opened, budget.OpenTarget)} [{open.Groups[2].Value}], the first {coldOpen / 1000:0.00} s{Mark(coldOpen, budget.OpenTarget)} [{cold.Groups[2].Value}]; with the 250 ms save wait, to the new code running: a method edited {patch / 1000:0.00} s{Mark(patch, budget.ScriptTarget)}, a script added {added / 1000:0.00} s{Mark(added, budget.ScriptTarget)}, a method added {method / 1000:0.00} s{Mark(method, budget.ScriptTarget)}, a field added {field / 1000:0.00} s{Mark(field, budget.ScriptTarget)}, a field removed (full reload) {full / 1000:0.00} s{Mark(full, budget.ScriptTarget)}; Play {played / 1000:0.00} s{Mark(played, budget.PlayTarget)}; drawn: the edit {patchDrawn / 1000:0.00} s, Play {playDrawn / 1000:0.00} s"));
        Expect.That(coldOpen < budget.ColdCeiling, FormattableString.Invariant($"first open: {coldOpen:0} ms to the first frame (ceiling {budget.ColdCeiling:0}, target {budget.OpenTarget:0}) [{cold.Groups[2].Value}]"));
        Expect.That(opened < budget.OpenCeiling, FormattableString.Invariant($"open: {opened:0} ms to the first frame (ceiling {budget.OpenCeiling:0}, target {budget.OpenTarget:0}) [{open.Groups[2].Value}]"));
        foreach (var (what, ms) in new[] { ("a method edited", patch), ("a script added", added), ("a method added", method), ("a field added", field) })
            Expect.That(ms < budget.PatchCeiling, FormattableString.Invariant($"{what}: {ms:0} ms to the new code's first frame, with the save wait (ceiling {budget.PatchCeiling:0}, target {budget.ScriptTarget:0})"));
        Expect.That(full < budget.FullCeiling, FormattableString.Invariant($"a field removed (the full reload): {full:0} ms to the new code's first frame, with the save wait (ceiling {budget.FullCeiling:0}, target {budget.ScriptTarget:0})"));
        Expect.That(played < budget.PlayCeiling, FormattableString.Invariant($"Play: {played:0} ms to its first frame (ceiling {budget.PlayCeiling:0}, target {budget.PlayTarget:0})"));
    }
}
