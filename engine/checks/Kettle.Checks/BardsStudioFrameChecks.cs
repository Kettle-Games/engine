using System.Globalization;
using System.Text.RegularExpressions;

namespace Kettle.Checks;

/// <summary>The Studio's own frame on the converted Bards Overworld, as a person runs it (1600×900, the Focus
/// panels): what the editor's UI allocates and how long it takes a frame, measured by the script's <c>measure</c>
/// (the game's tick is counted apart). Nothing at all a frame idle in the Editor, running in the Editor view (nothing
/// selected, the hierarchy open, a filter typed), running in the Game view, idle with the horse selected and with
/// the terrain brush resting; while the running horse is selected its fields are read back four times a second, and
/// that read (boxed field values) is the only thing let through, under 1 KB a frame.</summary>
static class BardsStudioFrameChecks
{
    [Check("bards-studio-frame", Order = 66, Slow = true)]
    static void StudioFrame()
    {
        string converted = Path.Combine(Path.GetTempPath(), "kettle-checks", "bards-converted");   // bards-convert's output
        if (!File.Exists(Path.Combine(converted, "kettle.project.json")) || !Directory.Exists(Path.Combine(converted, "scripts")))
            throw new SkipCheck("no converted Bards (run bards-convert first)");
        string root = Paths.Scratch("bards-studio-frame-project");
        foreach (var d in Directory.GetDirectories(converted))
        {
            string name = Path.GetFileName(d), to = Path.Combine(root, name);
            if (name is "models" or "StreamingAssets" or "terrains" or "collision" or ".kettle") Directory.CreateSymbolicLink(to, d);
            else BardsStudioChecks.CopyTree(d, to);
        }
        foreach (var f in Directory.GetFiles(converted)) File.Copy(f, Path.Combine(root, Path.GetFileName(f)));
        string dir = Paths.Scratch("bards-studio-frame");

        // each state settles (and is seen once) before it's measured, so first-time caches aren't counted
        const int N = 300;
        string script = $"""
            shell studio
            panels focus
            open scenes/Overworld.scene.json
            frames 120
            measure {N} running, nothing selected
            select Horse
            frames 60
            measure {N} running, horse selected
            select none
            hotkey h
            frames 30
            measure {N} running, hierarchy open
            click "hierarchy search"
            type Ne
            frames 30
            measure {N} running, hierarchy filtered
            key escape
            frames 5
            hotkey h
            frames 10
            hotkey f4
            frames 30
            measure {N} running, game view
            hotkey f4
            frames 10
            hotkey ctrl+p
            frames 30
            measure {N} idle
            select Horse
            frames 30
            measure {N} idle, horse selected
            select none
            hotkey h
            frames 30
            measure {N} idle, hierarchy open
            hotkey h
            frames 10
            hotkey t
            hover at 700 600
            frames 30
            measure {N} idle, brush resting
            """;
        string path = Path.Combine(dir, "frame.kcmd");
        File.WriteAllText(path, script);
        var (code, text) = MeadowChecks.Kettle("--headless", "--size", "1600x900", "--project", root, "--script", path, "--out", dir);
        File.WriteAllText(Path.Combine(dir, "output.txt"), text);
        Expect.Equal(0, code, "the script\n" + Tail(text));

        var problems = new List<string>();
        var seen = new HashSet<string>();
        foreach (Match m in Regex.Matches(text, @"measure (.+?): editor ([\d.]+) ms a frame \(worst ([\d.]+)\), (\d+) B a frame; game (\d+) B"))
        {
            string state = m.Groups[1].Value;
            double ms = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), worst = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            long bytes = long.Parse(m.Groups[4].Value);
            seen.Add(state);
            Note.Add(FormattableString.Invariant($"{state}: the editor {ms:0.00} ms a frame (worst {worst:0.00}), {bytes} B a frame"));
            long allowed = state == "running, horse selected" ? 1024 : 0;
            if (bytes > allowed) problems.Add($"{state}: the editor allocates {bytes} B a frame (want {(allowed == 0 ? "none" : "under " + allowed)})");
            // generous: a slow shared machine, but a ring of terrain drops a frame (3 ms) or a tree rebuilt each frame shows
            if (ms > 2.5) problems.Add(FormattableString.Invariant($"{state}: the editor takes {ms:0.00} ms a frame (want under 2.5)"));
        }
        if (seen.Count != 9) problems.Add($"{seen.Count} of 9 states measured\n" + Tail(text));
        if (problems.Count > 0) throw new CheckFailed(string.Join("\n", problems));
    }

    static string Tail(string text) => text.Length > 3000 ? text[^3000..] : text;
}
