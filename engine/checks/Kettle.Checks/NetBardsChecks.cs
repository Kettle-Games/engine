using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Kettle.Net;
using Kettle.Pipeline;

namespace Kettle.Checks;

/// <summary>Bards multiplayer end to end, as two people play it: the converted Bards (bards-convert's output) built
/// for this desktop, one copy hosting from its menu ("Host Game"), a second typing the host's room code into the menu's
/// Join screen, both in the Overworld with each other's bard, a picture from each side (docs/status/net/).</summary>
static class NetBardsChecks
{
    [Check("net-bards-room", Order = 50, Slow = true)]
    static void BardsRoom()
    {
        string root = Path.Combine(Path.GetTempPath(), "kettle-checks", "bards-converted");   // bards-convert's output, kept
        if (!File.Exists(Path.Combine(root, "kettle.project.json")) || !Directory.Exists(Path.Combine(root, "scripts")))
            throw new SkipCheck("no converted Bards (run bards-convert first)");
        // built where a later run finds its cache (not a scratch folder, which starts empty)
        string output = Path.Combine(Path.GetTempPath(), "kettle-checks", "bards-build", Targets.HostOs);
        var built = Builder.Build(Kettle.Project.Load(root), Targets.HostOs, output);
        string exe = built.Player;
        Expect.That(File.Exists(exe), "Bards built: " + exe);

        // Bards' rooms are on the default port
        try { using var probe = new UdpClient(new IPEndPoint(IPAddress.Any, RoomCode.DefaultPort)); }
        catch (SocketException e) { throw new CheckFailed($"port {RoomCode.DefaultPort} is taken (another player still running?): {e.Message}"); }

        string dir = Paths.Scratch("net-bards-room");
        string shots = Paths.Of("docs/status/net");
        Directory.CreateDirectory(shots);
        string hostShot = Path.Combine(shots, "bards-host.png"), joinerShot = Path.Combine(shots, "bards-joiner.png");
        foreach (var f in new[] { hostShot, joinerShot }) File.Delete(f);

        // the host's codes name this machine (127.0.0.1), so the two find each other on any network, a CI runner's too.
        // --shot-only: a software GPU takes most of a second to draw the Overworld; only the picture is drawn.
        // --after-players 1: the host's picture is four seconds after the joiner is in, however long it took
        var here = new Dictionary<string, string> { ["KETTLE_ROOM_ADDRESS"] = "127.0.0.1" };
        // a different outfit for each (Bards picks a palette per person, kept in its prefs): each must see the other's
        foreach (var (who, palette) in new[] { ("host", 10), ("joiner", 0) })
        {
            string data = Path.Combine(dir, "user-data-" + who);
            string home = OperatingSystem.IsMacOS() ? Path.Combine(data, "Library", "Application Support", "Bards") : Path.Combine(data, "Bards");
            Directory.CreateDirectory(home);
            File.WriteAllText(Path.Combine(home, "prefs.json"), $"{{\"Bards.Outfit.Palette\": {palette}}}");
        }
        string hostState = Path.Combine(dir, "host-state.json"), joinerState = Path.Combine(dir, "joiner-state.json");
        using var host = NetChecks.Start(exe, dir, "host", here, "--headless", "--deterministic", "--frames", "240", "--after-players", "1", "--shot-only",
            "--click", "Host Game@30", "--shot", hostShot, "--size", "640x360", "--until-alone", "--dump", hostState);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        string code = null;
        while (code == null && sw.Elapsed.TotalSeconds < 60 && !host.Exited)
        {
            code = Regex.Match(host.Text, @"room open on port \d+, code (\S+)").Groups[1].Value is { Length: > 0 } c ? c : null;
            Thread.Sleep(20);
        }
        Expect.That(code != null, "the host's menu opened a room\n" + host.Text);
        Expect.Equal(6, code.Length, $"the code fits Bards' 6-letter Join field: {code}");
        Expect.That(RoomCode.TryDecode(code, out string address, out int port) && address == "127.0.0.1" && port == RoomCode.DefaultPort, $"{code} is this machine's room ({address}:{port})");

        // typed as people read it out ("ABC DEF"): the field keeps the letters and digits
        string typed = code[..3] + " " + code[3..];
        using var joiner = NetChecks.Start(exe, dir, "joiner", new Dictionary<string, string>(), "--headless", "--deterministic", "--frames", "420", "--shot-only",
            "--click", "Join Game@30", "--type", typed + "@45", "--click", "Join@60", "--shot", joinerShot, "--size", "640x360", "--dump", joinerState);
        foreach (var m in new[] { joiner, host }) Expect.That(m.Wait(240), $"{m.Name} finished\n{m.Text}");
        foreach (var m in new[] { joiner, host }) Expect.Equal(0, m.Code, $"{m.Name} exit code\n{m.Text}");

        Expect.That(host.Text.Contains("clicked \"Host Game\""), "the host pressed Host Game\n" + host.Text);
        // fixed steps and no --realtime: each copy keeps the game's pace once its menu takes it online (a joiner once
        // ran all its frames before its connection formed, and a waiting host ran flat out until its audio filled memory)
        foreach (var m in new[] { host, joiner })
        {
            var pace = Regex.Match(m.Text, @"(\d+) frames in ([\d.]+) ms");
            double fps = pace.Success ? double.Parse(pace.Groups[1].Value) / (double.Parse(pace.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) / 1000) : 0;
            Expect.That(pace.Success && fps < 80, $"{m.Name} kept the game's pace online: {fps:F0} frames a second\n{m.Text}");
        }
        Expect.That(joiner.Text.Contains($"typed \"{typed}\"") && joiner.Text.Contains("clicked \"Join\""), "the joiner typed the code on the Join screen and pressed Join\n" + joiner.Text);
        Expect.That(joiner.Text.Contains("net: joined as player 1"), "the joiner got in by the code\n" + joiner.Text);
        Expect.That(host.Text.Contains("net: player 1 joined"), "the host saw it arrive\n" + host.Text);
        foreach (var m in new[] { host, joiner }) Expect.That(m.Text.Contains("in scene Overworld"), $"{m.Name} is in the Overworld\n{m.Text}");
        Expect.That(Regex.IsMatch(joiner.Text, @"player 1 sees \d+ object\(s\):.*NetworkPlayer of player 0 at .*NetworkPlayer of player 1 at "),
            "the joiner has the host's bard and its own\n" + joiner.Text);
        Expect.That(host.Text.Contains("net: player 1 left; its NetworkPlayer"), "the host had the joiner's bard, until it left\n" + host.Text);
        // the game's scripts ran on both: none was switched off for throwing (a joiner's controller once was, its body's
        // collider missing from the copy the network made)
        foreach (var m in new[] { host, joiner })
        {
            var threw = m.Text.Split('\n').Where(l => l.Contains(" threw in ")).ToList();
            Expect.That(threw.Count == 0, $"{m.Name}: no script threw\n{string.Join("\n", threw)}");
        }
        // outfits: the joiner wears its own and sees the host's bard in the host's (an owner-written variable the
        // script sets as it spawns, from a behaviour whose Awake doesn't call base.Awake())
        var hostOwn = Outfits(hostState);
        var onJoiner = Outfits(joinerState);
        Expect.Equal(1, hostOwn.Count, "the host has its own bard (the joiner's left): " + string.Join(", ", hostOwn));
        Expect.Equal(2, onJoiner.Count, "the joiner has two bards: " + string.Join(", ", onJoiner));
        Expect.That(onJoiner.Contains(hostOwn[0]) && onJoiner.Distinct().Count() == 2,
            $"on the joiner, the host's bard wears the host's outfit ({hostOwn[0]}) and its own another: {string.Join(", ", onJoiner)}");
        foreach (var f in new[] { hostShot, joinerShot })
            Expect.That(File.Exists(f) && new FileInfo(f).Length > 10_000, $"a picture from each side: {f}");
        Note.Add("each sees the other's outfit");
        Note.Add($"built Bards ({built.Target.Name}): the host's menu opened room {code}, the joiner typed \"{typed}\" on its Join screen; both in the Overworld with both bards; docs/status/net/bards-host.png, bards-joiner.png");
    }

    /// <summary>The body colour each bard (a PlayerOutfit) wears in a player's --dump.</summary>
    static List<string> Outfits(string state)
    {
        Expect.That(File.Exists(state), "the state was written: " + state);
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(state));
        var found = new List<string>();
        foreach (var o in doc.RootElement.GetProperty("objects").EnumerateArray())
            foreach (var c in o.GetProperty("components").EnumerateArray())
                if (c.TryGetProperty("$type", out var t) && t.GetString() == "PlayerOutfit" && c.TryGetProperty("colors", out var colors) && colors.TryGetProperty("body", out var body))
                    found.Add(body.GetString());
        return found;
    }
}
