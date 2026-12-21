using System.Globalization;
using System.Text.RegularExpressions;
using Kettle.Pipeline;

namespace Kettle.Checks;

/// <summary>A long session of built Bards, as only a person playing for a while would find its leaks: ten cycles of
/// about 100 game seconds each (walking and sprinting, the caravan screen and the lute, the note wheel, a song from the
/// Songs tab sung while riding the horse, the song stopped, getting off, the map and the journal), with the live heap
/// and the runtime's census read every 30 game seconds (<c>--soak</c>). After the first cycles (caches filling, places
/// found for the first time) nothing may keep growing. No picture is asked for, so the player makes no renderer: this
/// is the game, the runtime and its systems (a renderer's caches grow and trim on their own clock, and a software GPU
/// would take most of the run to draw).</summary>
static class BardsSoakChecks
{
    internal const int Cycle = 6000, Cycles = 10, Every = 1800;

    [Check("bards-soak", Order = 52, Slow = true)]
    static void Soak()
    {
        string root = Path.Combine(Path.GetTempPath(), "kettle-checks", "bards-converted");   // bards-convert's output, kept
        if (!File.Exists(Path.Combine(root, "kettle.project.json")) || !Directory.Exists(Path.Combine(root, "scripts")))
            throw new SkipCheck("no converted Bards (run bards-convert first)");
        string output = Path.Combine(Path.GetTempPath(), "kettle-checks", "bards-build", Targets.HostOs);   // shared with net-bards-room
        string exe = Builder.Build(Kettle.Project.Load(root), Targets.HostOs, output).Player;
        Expect.That(File.Exists(exe), "Bards built: " + exe);

        string dir = Paths.Scratch("bards-soak");
        using var run = NetChecks.Start(exe, dir, "soak", null, [.. Session(Cycles), "--soak", Every.ToString()]);
        Expect.That(run.Wait(1800), "the session finished\n" + Tail(run.Text));
        Expect.Equal(0, run.Code, "exit code\n" + Tail(run.Text));
        string text = run.Text;
        Expect.That(text.Contains("0 problem(s)"), "no problems in a long session\n" + Tail(text));
        // every cycle did what it says: the caravan screen opened (the lute and BACK were there to click) and the horse was found
        foreach (var label in new[] { "Lute", "Back" })
            Expect.Equal(Cycles, Regex.Matches(text, $"clicked \"{label}\"").Count, $"\"{label}\" clicked in every cycle (the caravan screen opened)\n{Tail(text)}");
        Expect.Equal(Cycles, Regex.Matches(text, "the local player by Horse").Count, "the horse found in every cycle");

        var readings = Regex.Matches(text, @"soak: frame (\d+) \((\d+) s[^)]*\)((?:; [^;\n]+ -?\d+)+)").Select(m =>
        {
            var counts = new Dictionary<string, long>();
            foreach (Match c in Regex.Matches(m.Groups[3].Value, @"; ([^;]+?) (-?\d+)")) counts[c.Groups[1].Value] = long.Parse(c.Groups[2].Value, CultureInfo.InvariantCulture);
            return (frame: int.Parse(m.Groups[1].Value), seconds: double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), counts);
        }).ToList();
        Expect.That(readings.Count >= Cycles * Cycle / Every - 1, $"a reading every {Every} frames ({readings.Count})\n{Tail(text)}");

        // the last third: warmed up, the same things done again
        var late = readings.Skip(readings.Count * 2 / 3).ToList();
        var problems = new List<string>();
        // the live heap after a full collection: its slope over the late readings (a least-squares line, so the ±1–2 MB
        // it swings by from one reading to the next doesn't count)
        double mx = late.Average(r => r.seconds), my = late.Average(r => (double)r.counts["live heap KB"]);
        double slope = late.Sum(r => (r.seconds - mx) * (r.counts["live heap KB"] - my)) / Math.Max(1e-9, late.Sum(r => (r.seconds - mx) * (r.seconds - mx))) * 60;
        if (slope > 100) problems.Add($"the live heap grows {slope:F0} KB a game minute");
        // a census count that climbs again and again is a leak; a one-off (something met for the first time) isn't, nor
        // one that goes up and down (voices playing)
        foreach (var name in late[0].counts.Keys.Where(k => k is not ("live heap KB" or "working set MB" or "gc committed MB" or "allocated MB")))
        {
            int climbs = 0;
            for (int i = 1; i < late.Count; i++) climbs += Math.Sign(late[i].counts.GetValueOrDefault(name) - late[i - 1].counts.GetValueOrDefault(name));
            if (climbs >= 3) problems.Add($"{name} climbs: {string.Join(" → ", late.Select(r => r.counts.GetValueOrDefault(name)))}");
        }
        double minutes = (late[^1].seconds - late[0].seconds) / 60;
        double allocated = (late[^1].counts["allocated MB"] - late[0].counts["allocated MB"]) / Math.Max(1e-9, minutes);
        string summary = text.Split('\n').LastOrDefault(l => l.StartsWith("soak: frames", StringComparison.Ordinal)) ?? "";
        Expect.That(problems.Count == 0, "nothing keeps growing in the last third: " + string.Join("; ", problems) + "\n" + summary);
        Note.Add($"{readings[^1].seconds / 60:F0} game minutes in {Cycles} cycles; late heap {slope:+0;-0} KB a minute, " +
                   $"{allocated:F1} MB allocated a minute, working set {late[0].counts["working set MB"]} → {late[^1].counts["working set MB"]} MB; " +
                   $"{late[^1].counts.GetValueOrDefault("objects")} objects, {late[^1].counts.GetValueOrDefault("voices playing")} voices playing");
    }

    /// <summary>The player's arguments for <paramref name="cycles"/> cycles of play, Bards' own keys and clicks.</summary>
    internal static List<string> Session(int cycles, string[] start = null, int from = 200)
    {
        var a = new List<string> { "--headless", "--deterministic", "--shot-only", "--player", "PlayerController" };
        a.AddRange(start ?? ["--click", "Play Offline@40"]);   // the menu: offline, or (net-bards-soak) hosting or joining a room
        void Hold(string key, int from, int to) { a.Add("--hold"); a.Add($"{key}@{from}-{to}"); }
        void Tap(string key, int at) => Hold(key, at, at + 2);
        void Aim(int dx, int from, int to) { a.Add("--aim"); a.Add($"{dx},0@{from}-{to}"); }
        for (int c = 0; c < cycles; c++)
        {
            int b = from + c * Cycle;
            Hold("w", b, b + 1200); Aim(2, b + 300, b + 500); Hold("shift", b + 700, b + 1000); Tap("space", b + 800);
            // the caravan: E at its door, the lute (a click equips it), BACK; then the note wheel on the left button
            a.AddRange(["--stand", $"Caravan:-z:1.6@{b + 1400}"]); Tap("e", b + 1430);
            a.AddRange(["--click", $"Lute@{b + 1670}", "--click", $"Back@{b + 1720}"]);
            Hold("mouse1", b + 1800, b + 2400); Aim(6, b + 1820, b + 2400);
            // a song from the Songs tab (M, E, E, Enter on the song, Enter on its first loop), the menu closed with one Esc
            foreach (var (k, t) in new[] { ("m", 2500), ("e", 2530), ("e", 2560), ("enter", 2590), ("enter", 2620), ("esc", 2900) }) Tap(k, b + t);
            // riding while it plays: landing on the horse mounts it
            a.AddRange(["--place", $"Horse+0,1.8,0@{b + 3000}"]); Hold("w", b + 3050, b + 4200); Aim(-3, b + 3300, b + 3600);
            // the song stopped the same way (its loop's button reads STOP), then E with nothing in front gets off
            foreach (var (k, t) in new[] { ("m", 4300), ("e", 4330), ("e", 4360), ("enter", 4390), ("enter", 4420), ("esc", 4500), ("e", 4600) }) Tap(k, b + t);
            Hold("w", b + 4700, b + 5400); Aim(4, b + 4800, b + 5000);
            foreach (var (k, t) in new[] { ("m", 5500), ("m", 5600), ("j", 5700), ("esc", 5850) }) Tap(k, b + t);
        }
        a.AddRange(["--frames", (from + cycles * Cycle + 100).ToString(CultureInfo.InvariantCulture)]);
        return a;
    }

    static string Tail(string text) => text.Length > 4000 ? text[^4000..] : text;
}
