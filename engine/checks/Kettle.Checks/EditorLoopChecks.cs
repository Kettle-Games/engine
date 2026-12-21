using System.Globalization;
using System.Text.RegularExpressions;

namespace Kettle.Checks;

/// <summary>Goal 1, fast iteration: the editor's loop timed as someone waits for it, headless, in budgets. Open (the
/// process starting to the first frame drawn), a script saved to its new code running (the reload and the next frame
/// drawn, plus the editor's 250 ms wait for a burst of saves to settle) and Play (Stop, then Play to its first frame
/// drawn). Meadow every push; Bards' Overworld in the slow suite.</summary>
static class EditorLoopChecks
{
    /// <summary>The file watcher's wait before it reloads (Session's debounce): part of what someone waits after a save.</summary>
    const double Debounce = 250;

    /// <summary>The targets (goal 1) and, where a target isn't met yet, the ceiling a change mustn't cross.</summary>
    record Budget(double OpenTarget, double OpenCeiling, double ScriptTarget, double ScriptCeiling, double PlayTarget, double PlayCeiling);

    [Check("editor-loop", Order = 58)]
    static void Meadow()
    {
        string root = KernelChecks.Meadow("editor-loop-project");
        const string spinner = """
            using Kettle;
            namespace Meadow;
            public sealed class Spinner : Behaviour
            {
                public float degreesPerSecond = 90;
                protected override void Update() => transform.Rotate(0, SPEED * degreesPerSecond * Time.deltaTime, 0);
            }
            """;
        Loop(root, "editor-loop", new Budget(3000, 8000, 1000, 1000, 500, 500),
            ("scripts/Spinner.cs", spinner.Replace("SPEED", "1"), spinner.Replace("SPEED", "2")),
            "add World/Oak Spinner");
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
        const string probe = "static class LoopProbe { public const int Version = VERSION; }\n";
        Loop(root, "bards-editor-loop", new Budget(3000, 30000, 1000, 16000, 500, 3000),
            ("scripts/LoopProbe.cs", probe.Replace("VERSION", "1"), probe.Replace("VERSION", "2")), null);
    }

    /// <summary>Opens <paramref name="root"/> in the headless editor and runs the loop: a new script, reload, an edit to
    /// it, reload, Stop, Play. Fails over a ceiling; notes the numbers against the targets.</summary>
    static void Loop(string root, string name, Budget budget, (string path, string first, string second) script, string use)
    {
        string dir = Paths.Scratch(name);
        var lines = new List<string> { "wait 1" };
        void Write(string text) { lines.Add($"write {script.path} <<END"); lines.AddRange(text.TrimEnd('\n').Split('\n')); lines.Add("END"); }
        Write(script.first);
        lines.Add("time reload");
        if (use != null) lines.Add(use);
        lines.Add("wait 2");
        Write(script.second);
        lines.Add("time reload");
        lines.Add("wait 2");
        lines.Add("stop");
        lines.Add("time play");
        lines.Add("wait 2");
        string kcmd = Path.Combine(dir, "loop.kcmd");
        File.WriteAllLines(kcmd, lines);

        var (code, text) = MeadowChecks.Kettle("--headless", "--project", root, "--script", kcmd, "--out", dir);
        File.WriteAllText(Path.Combine(dir, "output.txt"), text);
        Expect.Equal(0, code, "the editor's run\n" + text);

        var open = Regex.Match(text, @"editor: first frame (\d+) ms after the process started \(([^)]*)\)");
        var reloads = Regex.Matches(text, @"time reload: ([\d.]+) ms to the next frame drawn \(the line ([\d.]+) ms\)");
        var generations = Regex.Matches(text, @"reload: generation (\d+)");
        var play = Regex.Match(text, @"time play: ([\d.]+) ms to the next frame drawn");
        Expect.That(open.Success, "no open time in the output\n" + text);
        Expect.That(reloads.Count == 2 && generations.Count == 2, $"{reloads.Count} timed reloads, {generations.Count} reloaded generations (want 2 each)\n" + text);
        Expect.That(int.Parse(generations[1].Groups[1].Value, CultureInfo.InvariantCulture) == int.Parse(generations[0].Groups[1].Value, CultureInfo.InvariantCulture) + 1,
            "the second reload isn't the next generation\n" + text);
        Expect.That(play.Success, "no Play time in the output\n" + text);

        static double Ms(Group g) => double.Parse(g.Value, CultureInfo.InvariantCulture);
        double opened = Ms(open.Groups[1]);
        double script1 = Ms(reloads[0].Groups[1]) + Debounce, script2 = Ms(reloads[1].Groups[1]) + Debounce;
        double played = Ms(play.Groups[1]);
        string Mark(double v, double target) => v <= target ? "" : FormattableString.Invariant($" (target {target / 1000:0.#} s)");
        Note.Add(FormattableString.Invariant(
            $"open {opened / 1000:0.00} s{Mark(opened, budget.OpenTarget)} [{open.Groups[2].Value}]; script change {script1 / 1000:0.00} s, then {script2 / 1000:0.00} s{Mark(Math.Max(script1, script2), budget.ScriptTarget)} (with the 250 ms save wait); Play {played / 1000:0.00} s{Mark(played, budget.PlayTarget)}"));
        Expect.That(opened < budget.OpenCeiling, FormattableString.Invariant($"open: {opened:0} ms to the first frame (ceiling {budget.OpenCeiling:0}, target {budget.OpenTarget:0}) [{open.Groups[2].Value}]"));
        Expect.That(script2 < budget.ScriptCeiling, FormattableString.Invariant($"script change: {script2:0} ms to the new code's first frame, with the save wait (ceiling {budget.ScriptCeiling:0}, target {budget.ScriptTarget:0})"));
        Expect.That(played < budget.PlayCeiling, FormattableString.Invariant($"Play: {played:0} ms to its first frame (ceiling {budget.PlayCeiling:0}, target {budget.PlayTarget:0})"));
    }
}
