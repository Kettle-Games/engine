using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Kettle.Net;
using Kettle.Pipeline;

namespace Kettle.Checks;

/// <summary>Built Bards played by two for over ten minutes, as two friends would: one hosts from the menu, the other
/// joins by the room code; each plays bards-soak's cycle (walking, sprinting, the caravan and the lute, a song sung
/// while riding the horse, the map and the journal). Each reads its live heap and census every 30 game seconds and its
/// bytes sent and received every cycle. Once warmed up, neither memory nor bandwidth may keep growing.</summary>
static class NetBardsSoakChecks
{
    const int Cycles = 7;   // 7 × 100 game seconds: just under 12 minutes at the game's pace

    [Check("net-bards-soak", Order = 53, Slow = true)]
    static void TwoPlayerSoak()
    {
        string root = Path.Combine(Path.GetTempPath(), "kettle-checks", "bards-converted");
        if (!File.Exists(Path.Combine(root, "kettle.project.json")) || !Directory.Exists(Path.Combine(root, "scripts")))
            throw new SkipCheck("no converted Bards (run bards-convert first)");
        string output = Path.Combine(Path.GetTempPath(), "kettle-checks", "bards-build", Targets.HostOs);   // shared with net-bards-room
        string exe = Builder.Build(Kettle.Project.Load(root), Targets.HostOs, output).Player;
        try { using var probe = new UdpClient(new IPEndPoint(IPAddress.Any, RoomCode.DefaultPort)); }
        catch (SocketException e) { throw new CheckFailed($"port {RoomCode.DefaultPort} is taken (another player still running?): {e.Message}"); }

        string dir = Paths.Scratch("net-bards-soak");
        int cycle = BardsSoakChecks.Cycle, every = BardsSoakChecks.Every;
        var here = new Dictionary<string, string> { ["KETTLE_ROOM_ADDRESS"] = "127.0.0.1" };
        var hostArgs = BardsSoakChecks.Session(Cycles, ["--click", "Host Game@30"], 200);
        hostArgs.AddRange(["--soak", every.ToString(CultureInfo.InvariantCulture), "--net-stats", cycle.ToString(CultureInfo.InvariantCulture), "--until-alone"]);
        using var host = NetChecks.Start(exe, dir, "host", here, [.. hostArgs]);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        string code = null;
        while (code == null && sw.Elapsed.TotalSeconds < 60 && !host.Exited)
        {
            code = Regex.Match(host.Text, @"room open on port \d+, code (\S+)").Groups[1].Value is { Length: > 0 } c ? c : null;
            Thread.Sleep(20);
        }
        Expect.That(code != null, "the host's menu opened a room\n" + Tail(host.Text));
        var joinArgs = BardsSoakChecks.Session(Cycles, ["--click", "Join Game@30", "--type", code + "@45", "--click", "Join@60"], 300);
        joinArgs.AddRange(["--soak", every.ToString(CultureInfo.InvariantCulture), "--net-stats", cycle.ToString(CultureInfo.InvariantCulture)]);
        using var joiner = NetChecks.Start(exe, dir, "joiner", new Dictionary<string, string>(), [.. joinArgs]);
        foreach (var m in new[] { joiner, host }) Expect.That(m.Wait(2400), $"{m.Name} finished\n{Tail(m.Text)}");
        foreach (var m in new[] { joiner, host }) Expect.Equal(0, m.Code, $"{m.Name} exit code\n{Tail(m.Text)}");
        File.WriteAllText(Path.Combine(dir, "host.out"), host.Text);
        File.WriteAllText(Path.Combine(dir, "joiner.out"), joiner.Text);
        Expect.That(joiner.Text.Contains("net: joined as player 1") && host.Text.Contains("net: player 1 joined"), "the joiner got in by the code\n" + Tail(joiner.Text));
        Expect.That(!joiner.Text.Contains("playing on alone"), "the host stayed until the joiner was done\n" + Tail(joiner.Text));

        var problems = new List<string>();
        var notes = new List<string>();
        foreach (var m in new[] { host, joiner })
        {
            string text = m.Text;
            var threw = text.Split('\n').Where(l => l.Contains(" threw in ")).Distinct().Take(3).ToList();
            if (threw.Count > 0) problems.Add($"{m.Name}: a script threw: {string.Join(" / ", threw)}");
            int lutes = Regex.Matches(text, "clicked \"Lute\"").Count, horses = Regex.Matches(text, "the local player by Horse").Count;
            if (lutes < Cycles || horses < Cycles) problems.Add($"{m.Name}: the cycle wasn't played every time (lute {lutes}, horse {horses} of {Cycles})");

            // memory: the live heap's slope over the last half (least squares, per game minute) and census counts that climb
            var readings = Regex.Matches(text, @"soak: frame (\d+) \((\d+) s[^)]*\)((?:; [^;\n]+ -?\d+)+)").Select(r =>
            {
                var counts = new Dictionary<string, long>();
                foreach (Match c in Regex.Matches(r.Groups[3].Value, @"; ([^;]+?) (-?\d+)")) counts[c.Groups[1].Value] = long.Parse(c.Groups[2].Value, CultureInfo.InvariantCulture);
                return (seconds: double.Parse(r.Groups[2].Value, CultureInfo.InvariantCulture), counts);
            }).ToList();
            if (readings.Count < Cycles * cycle / every - 2) { problems.Add($"{m.Name}: only {readings.Count} memory readings"); continue; }
            var late = readings.Skip(readings.Count / 2).ToList();
            double mx = late.Average(r => r.seconds), my = late.Average(r => (double)r.counts["live heap KB"]);
            double slope = late.Sum(r => (r.seconds - mx) * (r.counts["live heap KB"] - my)) / Math.Max(1e-9, late.Sum(r => (r.seconds - mx) * (r.seconds - mx))) * 60;
            if (slope > 100) problems.Add($"{m.Name}: the live heap grows {slope:F0} KB a game minute");
            foreach (var name in late[0].counts.Keys.Where(k => k is not ("live heap KB" or "working set MB" or "gc committed MB" or "allocated MB")))
            {
                int climbs = 0;
                for (int i = 1; i < late.Count; i++) climbs += Math.Sign(late[i].counts.GetValueOrDefault(name) - late[i - 1].counts.GetValueOrDefault(name));
                if (climbs >= 4) problems.Add($"{m.Name}: {name} climbs: {string.Join(" → ", late.Select(r => r.counts.GetValueOrDefault(name)))}");
            }

            // bandwidth: bytes each cycle, sent and received; the late cycles no more than the early ones (+25%)
            var stats = Regex.Matches(text, @"net: frame (\d+), (\d+) B sent, (\d+) B received").Select(r =>
                (frame: int.Parse(r.Groups[1].Value), sent: long.Parse(r.Groups[2].Value), got: long.Parse(r.Groups[3].Value))).ToList();
            if (stats.Count < Cycles - 1) { problems.Add($"{m.Name}: only {stats.Count} bandwidth readings"); continue; }
            var sent = stats.Zip(stats.Skip(1), (a, b) => (b.sent - a.sent) / (double)(b.frame - a.frame) * 60 / 1024).ToList();   // KB a game second
            var got = stats.Zip(stats.Skip(1), (a, b) => (b.got - a.got) / (double)(b.frame - a.frame) * 60 / 1024).ToList();
            foreach (var (what, rates) in new[] { ("sent", sent), ("received", got) })
            {
                double early = rates.Take(3).Average(), last = rates.TakeLast(3).Average();
                if (last > early * 1.25 + 0.5) problems.Add($"{m.Name}: {what} grows: {string.Join(" → ", rates.Select(r => r.ToString("F1", CultureInfo.InvariantCulture)))} KB/s");
            }
            notes.Add($"{m.Name}: heap {slope:+0;-0} KB/min late, working set {late[0].counts["working set MB"]} → {late[^1].counts["working set MB"]} MB, " +
                      $"up {sent.Average():F1} KB/s ({sent.Min():F1}–{sent.Max():F1}), down {got.Average():F1} KB/s ({got.Min():F1}–{got.Max():F1}), {readings[^1].seconds / 60:F1} game min");
        }
        Expect.That(problems.Count == 0, $"{problems.Count} problem(s) (output in {dir}):\n  " + string.Join("\n  ", problems) + "\n" + string.Join("\n", notes));
        foreach (var n in notes) Note.Add(n);
        Note.Add($"built Bards for two, room {code}: {Cycles} cycles each of walking, the caravan and lute, a song on horseback, the map and journal; memory and bandwidth flat once warm");
    }

    static string Tail(string text) => text.Length > 4000 ? text[^4000..] : text;
}
