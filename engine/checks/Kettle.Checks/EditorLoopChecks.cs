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
        Loop(root, "bards-editor-loop", "\"Generated World/Landmarks/The Old Oak\"", new Budget(3000, 30000, 30000, 1000, 1000, 16000, 500, 3000));
    }

    /// <summary>A behaviour whose Update says which version of it runs.</summary>
    const string Probe = """
        using Kettle;
        public sealed class LoopProbe : Behaviour
        {
            public float version;
            protected override void Update() { version = VERSION; }
        }
        """;

    /// <summary>Opens <paramref name="root"/> in the headless editor and runs the loop: a new script (a full reload),
    /// put on <paramref name="target"/>; an edit to its Update (patched in place); Stop and Play (the patched code
    /// again). Fails over a ceiling or when the code running isn't the code saved; notes the numbers against the targets.</summary>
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

        var lines = new List<string> { "wait 1", "settle" };
        var probes = new Dictionary<string, int>();
        void Write(string version) { lines.Add("write scripts/LoopProbe.cs <<END"); lines.AddRange(Probe.Replace("VERSION", version).Split('\n')); lines.Add("END"); }
        void Read(string probe) { lines.Add($"live {target}.LoopProbe.version"); probes[probe] = lines.Count; }
        Write("1");
        lines.Add("time reload");
        lines.Add($"add {target} LoopProbe");
        lines.Add("wait 2");
        Read("first");
        Write("2");
        lines.Add("time reload");
        lines.Add("wait 2");
        Read("patched");
        Write("missingName");   // an edit that doesn't compile: the running code stays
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
        Expect.That(reloads.Count == 2 && done.Count == 2, $"{reloads.Count} timed reloads, {done.Count} reloads done (want 2 each)\n" + text);
        Expect.That(play.Success, "no Play time in the output\n" + text);
        var answers = BardsStudioChecks.Answers(text);
        string A(string probe) => answers.TryGetValue(probes[probe], out var a) ? a : null;
        Expect.That(A("first") == "1" && A("patched") == "2" && A("broken") == "2" && A("played") == "2",
            $"the code running: {A("first")} after the new script, {A("patched")} after the edit, {A("broken")} after an edit that doesn't compile, {A("played")} after Stop and Play (want 1, 2, 2, 2)\n" + text);
        Expect.That(text.Contains("reload: compile errors, old code kept: LoopProbe.cs"), "the edit that doesn't compile wasn't reported\n" + text);
        Expect.That(done[1].Groups[1].Value.Contains("1 method patched in place"), "the edit to Update wasn't patched in place: " + done[1].Groups[1].Value);

        static double Ms(Group g) => double.Parse(g.Value, CultureInfo.InvariantCulture);
        double opened = Ms(open.Groups[1]), coldOpen = Ms(cold.Groups[1]);
        double full = Ms(reloads[0].Groups[1]) + Debounce, patch = Ms(reloads[1].Groups[1]) + Debounce;
        double played = Ms(play.Groups[1]);
        double patchDrawn = Ms(reloads[1].Groups[2]) + Debounce, playDrawn = Ms(play.Groups[2]);
        string Mark(double v, double target) => v <= target ? "" : FormattableString.Invariant($" (target {target / 1000:0.#} s)");
        Note.Add(FormattableString.Invariant(
            $"open {opened / 1000:0.00} s{Mark(opened, budget.OpenTarget)} [{open.Groups[2].Value}], the first {coldOpen / 1000:0.00} s{Mark(coldOpen, budget.OpenTarget)} [{cold.Groups[2].Value}]; script edit {patch / 1000:0.00} s{Mark(patch, budget.ScriptTarget)}, new script {full / 1000:0.00} s{Mark(full, budget.ScriptTarget)} (with the 250 ms save wait); Play {played / 1000:0.00} s{Mark(played, budget.PlayTarget)}; drawn: the edit {patchDrawn / 1000:0.00} s, Play {playDrawn / 1000:0.00} s"));
        Expect.That(coldOpen < budget.ColdCeiling, FormattableString.Invariant($"first open: {coldOpen:0} ms to the first frame (ceiling {budget.ColdCeiling:0}, target {budget.OpenTarget:0}) [{cold.Groups[2].Value}]"));
        Expect.That(opened < budget.OpenCeiling, FormattableString.Invariant($"open: {opened:0} ms to the first frame (ceiling {budget.OpenCeiling:0}, target {budget.OpenTarget:0}) [{open.Groups[2].Value}]"));
        Expect.That(patch < budget.PatchCeiling, FormattableString.Invariant($"script edit: {patch:0} ms to the new code's first frame, with the save wait (ceiling {budget.PatchCeiling:0}, target {budget.ScriptTarget:0})"));
        Expect.That(full < budget.FullCeiling, FormattableString.Invariant($"new script: {full:0} ms to the new code's first frame, with the save wait (ceiling {budget.FullCeiling:0}, target {budget.ScriptTarget:0})"));
        Expect.That(played < budget.PlayCeiling, FormattableString.Invariant($"Play: {played:0} ms to its first frame (ceiling {budget.PlayCeiling:0}, target {budget.PlayTarget:0})"));
    }
}
