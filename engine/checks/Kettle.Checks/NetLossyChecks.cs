using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Numerics;
using Kettle.Net;

namespace Kettle.Checks;

/// <summary>Netcode on a bad network: a host and three players in one process over UDP, every end simulating half of
/// a 150 ms round trip with 5% loss and some jitter. Followers glide (interpolation), stopped players are seen exactly
/// where they stopped, RPCs and variables all arrive, nothing allocates, and when the host leaves every player is told
/// and carries on alone.</summary>
static class NetLossyChecks
{
    const string Glider = """
    {"kettle": "scene", "version": 2, "name": "Glider", "objects": [
      {"$id": "676c696400000001", "name": "Glider", "components": [
        {"$type": "Transform", "$id": "676c696401000001"},
        {"$type": "NetworkObject", "$id": "676c696401000002"},
        {"$type": "NetworkTransform", "$id": "676c696401000003"},
        {"$type": "Scorer", "$id": "676c696401000004"}
      ]}
    ]}
    """;

    [Check("net-lossy", Order = 74)]
    static void Lossy()
    {
        var sim = new NetSimulation { LatencyMs = 75, Loss = 0.05, JitterMs = 10 };
        var machines = Enumerable.Range(0, 4).Select(_ => NetChecks.Machine()).ToArray();
        var sessions = machines.Select(m => m.net).ToArray();
        var host = sessions[0];
        var transports = new SimulatedTransport[4];
        for (int i = 0; i < 4; i++)
        {
            sessions[i].Prefabs = p => p == "glider" ? SceneFormat.Read(Glider, "glider") : null;
            sessions[i].PlayerPrefab = "glider";
            sessions[i].PlayerSpacing = new Vector3(0, 0, 3);
            transports[i] = new SimulatedTransport(new UdpTransport(), new NetSimulation { LatencyMs = sim.LatencyMs, Loss = sim.Loss, JitterMs = sim.JitterMs, Seed = 11 + i });
        }
        var hostLeft = new string[4];
        for (int i = 1; i < 4; i++) { int k = i; sessions[i].HostLeft += why => hostLeft[k] = why; }
        // a frame on every machine, at about a game's pace (the network runs on the wall clock)
        void Frame() { foreach (var m in machines) m.r.Step(); Thread.Sleep(15); }
        bool Until(Func<bool> done, double seconds = 10)
        {
            var sw = Stopwatch.StartNew();
            while (!done() && sw.Elapsed.TotalSeconds < seconds) Frame();
            return done();
        }
        try
        {
            Expect.That(host.Host(0, "127.0.0.1", via: transports[0]), "hosts: " + host.Ended);
            for (int i = 1; i < 4; i++)
            {
                Expect.That(sessions[i].Join("127.0.0.1", host.Port, transports[i]), "player joins");
                Expect.That(Until(() => sessions[i].IsConnected), $"player {i} joined: {sessions[i].Ended}");
            }
            Expect.That(Until(() => sessions.All(s => s.Objects.Count == 5)), "everyone sees four gliders and the gate: " + string.Join(" / ", sessions.Select(s => s.Describe())));

            // a round trip: an RPC to the host, and its variable back, takes at least the simulated 150 ms
            var mine = sessions.Skip(1).Select(NetChecks.Own).ToArray();
            var sw = Stopwatch.StartNew();
            mine[0].entity.GetComponent<NetChecks.Scorer>().AskScore();
            Expect.That(Until(() => mine[0].entity.GetComponent<NetChecks.Scorer>().score.Value == 1), "the RPC's answer came back");
            double rtt = sw.Elapsed.TotalMilliseconds;
            Expect.That(rtt >= 140, $"a round trip takes the simulated time ({rtt:F0} ms)");

            // three players walk at 4 m/s for a second in different directions, calling an RPC now and then; on the host
            // and on player 1, everyone else's glider must glide: steps no bigger than a frame's walk allows, never back
            var dirs = new[] { new Vector3(1, 0, 0), new Vector3(0, 0, 1), new Vector3(-1, 0, 0) };
            var starts = mine.Select(o => o.transform.position).ToArray();
            var watchers = new[] { sessions[0], sessions[1] };
            var last = new Dictionary<(int, ulong), Vector3>();
            float worstStep = 0, worstBack = 0, worstSpeed = 0;
            double longestFrame = 0;
            int frames = 60;
            var wall = Stopwatch.StartNew();
            double readAt = 0;
            // each walker's first pose on the move is lost, and then more: the second (walker 1), the third (walker 2),
            // the second, third and fifth (walker 3). The others hold it where it stood until it set off, then glide:
            // never through the guess of when it set off (too fast), nor jumping on to where a better guess puts it
            for (int i = 1; i < 4; i++) transports[i].DropUnreliable = 1;
            transports[1].DropPattern = 0b1;
            transports[2].DropPattern = 0b10;
            transports[3].DropPattern = 0b1011;
            for (int f = 1; f <= frames + 45; f++)
            {
                if (f <= frames) for (int i = 0; i < 3; i++) mine[i].transform.position = starts[i] + dirs[i] * (4f * f / 60);
                if (f % 12 == 0 && f <= frames) foreach (var o in mine) o.entity.GetComponent<NetChecks.Scorer>().AskScore();
                Frame();
                // playback follows the wall clock: a slow frame (a busy CI runner) is a longer step, not a jump
                double now = wall.Elapsed.TotalSeconds, dt = now - readAt;
                readAt = now;
                if (f > 1) longestFrame = Math.Max(longestFrame, dt);
                for (int w = 0; w < watchers.Length; w++)
                    for (int i = 0; i < 3; i++)
                    {
                        if (w == 1 && i == 0) continue;   // player 1 moves its own
                        var seen = watchers[w].Objects[mine[i].netId].transform.position;
                        if (last.TryGetValue((w, mine[i].netId), out var before))
                        {
                            var step = seen - before;
                            worstStep = MathF.Max(worstStep, step.Length());
                            worstSpeed = MathF.Max(worstSpeed, step.Length() / (float)dt);
                            worstBack = MathF.Max(worstBack, -Vector3.Dot(step, dirs[i]));
                        }
                        last[(w, mine[i].netId)] = seen;
                    }
            }
            // a frame here is ~16-25 ms of wall time against the game's 1/60 s, so playback runs up to 20% fast to keep up:
            // followers move at about the walking pace in wall time, and never jump
            Expect.That(worstSpeed < 4f * 1.6f && worstStep < 0.5f,
                $"followers glide: fastest {worstSpeed:F2} m/s (walking is 4 m/s), biggest step {worstStep:F3} m in a frame (the longest frame {longestFrame * 1000:F0} ms)");
            Expect.That(worstBack < 1e-4f, $"and never step back ({worstBack:F4} m)");
            var ends = mine.Select(o => o.transform.position).ToArray();
            Expect.That(Until(() => sessions.All(s => Enumerable.Range(0, 3).All(i => Vector3.Distance(s.Objects[mine[i].netId].transform.position, ends[i]) < 1e-4f))),
                "every machine sees each player exactly where it stopped: " + string.Join(" / ", sessions.Select(s => s.Describe())));
            // one step whose only moving pose is lost, then a stop: the stop alone brings it there (nothing waits for a
            // pose after it to tell its speed)
            transports[1].DropUnreliable = 1;
            mine[0].transform.position += new Vector3(0.5f, 0, 0);
            var stepped = mine[0].transform.position;
            Expect.That(Until(() => sessions.All(s => Vector3.Distance(s.Objects[mine[0].netId].transform.position, stepped) < 1e-4f), 3),
                "a single step whose moving pose was lost still arrives: " + string.Join(" / ", sessions.Select(s => s.Describe())));
            Expect.That(Until(() => sessions.All(s => Enumerable.Range(0, 3).All(i => s.Objects[mine[i].netId].entity.GetComponent<NetChecks.Scorer>().score.Value == (i == 0 ? 6 : 5)))),
                "every RPC arrived and every machine has every score");
            int dropped = transports.Sum(t => t.Dropped), resent = transports.Sum(t => t.Resent), sent = transports.Sum(t => t.Sent);
            Expect.That(dropped > 0, "some poses were lost on the way");

            // steady movement over the simulated network allocates nothing
            for (int f = 0; f < 60; f++) { mine[1].transform.position += new Vector3(0.01f, 0, 0); Frame(); }
            long before0 = GC.GetAllocatedBytesForCurrentThread();
            for (int f = 0; f < 60; f++) { mine[1].transform.position += new Vector3(0.01f, 0, 0); foreach (var m in machines) m.r.Step(); Thread.Sleep(4); }
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before0;
            Expect.That(bytes / 60 <= 64, $"moving through the simulation costs {bytes / 60} bytes a frame for four machines (budget 64)");

            // the host leaves: each player is told, the room's gliders go (their despawn callbacks run), the scene's gate
            // stays, and the game carries on alone as its own host
            var gate = machines[2].r.Scenes[0].Find("Gate").GetComponent<NetworkObject>();
            var gliderOn2 = sessions[2].Objects[mine[1].netId].entity.GetComponent<NetChecks.Scorer>();
            host.Shutdown();
            Expect.That(Until(() => hostLeft.Skip(1).All(h => h != null)), "every player heard the host leave: " + string.Join(", ", hostLeft.Skip(1).Select(h => h ?? "(nothing)")));
            Expect.That(hostLeft[1].Contains("closed the room"), "a host that leaves on purpose says so: " + hostLeft[1]);
            for (int f = 0; f < 30; f++) Frame();
            for (int i = 1; i < 4; i++)
            {
                Expect.That(!sessions[i].IsConnected && sessions[i].Objects.Values.All(o => o.prefab == null), $"player {i} is offline with no gliders left: {sessions[i].Describe()}");
            }
            Expect.Equal(1, gliderOn2.despawned, "a glider's OnNetworkDespawn ran as it went");
            Expect.That(!gate.entity.destroyed && gate.IsServer && gate.IsOwner, "the scene's gate stays, and the player is its own host now");
            Note.Add($"host + 3 players, {sim}: an RPC round trip took {rtt:F0} ms; followers glide (fastest {worstSpeed:F2} m/s, biggest step {worstStep:F3} m in a frame, the longest frame {longestFrame * 1000:F0} ms, never back); stopped players seen exactly; every RPC and variable arrived ({dropped} of {sent} sends lost, {resent} reliable resends); {bytes / 60} bytes a frame; the host left and every player carried on alone");
        }
        finally
        {
            foreach (var s in sessions) s.Shutdown();
        }
    }

    /// <summary>Four built Meadow players as four processes (a host and three who join), each simulating half of a
    /// 150 ms round trip with 5% loss: all join, walk and jump, and every machine agrees on where each stopped and how
    /// often each jumped.</summary>
    [Check("net-meadow-4", Slow = true, Order = 13)]
    static void FourPlayersOnABadNetwork()
    {
        string exe = FoundationChecks.BuiltPlayer();
        if (exe == null) throw new SkipCheck("needs build-two-targets first");
        string dir = Paths.Scratch("net-meadow-4");
        const string names = "kettle-input 1\nnames Horizontal Vertical Jump Fire\n";
        // a walks right 1 s, b forward 2/3 s, c back 1/2 s; then they jump 1, 2 and 3 times
        File.WriteAllText(Path.Combine(dir, "a.input"), names + "10 Horizontal=1\n70 Horizontal=0\n80 Jump=down\n81 Jump=up\n");
        File.WriteAllText(Path.Combine(dir, "b.input"), names + "10 Vertical=1\n50 Vertical=0\n60 Jump=down\n61 Jump=up\n120 Jump=down\n121 Jump=up\n");
        File.WriteAllText(Path.Combine(dir, "c.input"), names + "10 Vertical=-1\n40 Vertical=0\n50 Jump=down\n51 Jump=up\n110 Jump=down\n111 Jump=up\n170 Jump=down\n171 Jump=up\n");
        string[] bad = { "--net-sim", "150,5,10" };

        using var host = NetChecks.Start(exe, dir, ["--frames", "60", "--host", "0", "--players", "3", "--until-alone", .. bad]);
        var sw = Stopwatch.StartNew();
        string port = null;
        while (port == null && sw.Elapsed.TotalSeconds < 30 && !host.Exited) { port = Regex.Match(host.Text, @"hosting on port (\d+)").Groups[1].Value is { Length: > 0 } p ? p : null; Thread.Sleep(20); }
        Expect.That(port != null, "the host opened a room\n" + host.Text);
        // player numbers go by join order: each starts once the one before has joined. Each plays its input, then until
        // nothing has moved for a while (not a frame count: on a slow machine the last to join starts seconds later):
        // player 1 for 1.5 s, the others 6 s, so player 1 leaves first and its last look sees everyone where they stopped
        // player 1 starts on its quiet only once players 2 and 3 have played their input (a file the check makes when
        // both say so): a quiet spell alone can come early on a busy machine, where a player starts seconds late
        string othersDone = Path.Combine(dir, "others-done");
        File.Delete(othersDone);
        var players = new List<NetChecks.Machine2>();
        foreach (var (input, quiet) in new[] { ("a", "1.5"), ("b", "6"), ("c", "6") })
        {
            string[] wait = input == "a" ? ["--wait-for", othersDone] : [];
            // the third comes 3 s late, as on a busy machine: the host, still waiting for it, runs no frames meanwhile,
            // and the second's jumps (RPCs that write a variable) must still reach everyone
            if (input == "c") Thread.Sleep(3000);
            var m = NetChecks.Start(exe, dir, ["--frames", "240", "--deterministic", "--join", "127.0.0.1:" + port, "--replay-input", Path.Combine(dir, input + ".input"), "--until-still", quiet, .. wait, .. bad]);
            players.Add(m);
            sw.Restart();
            while (!m.Text.Contains("joined as player") && sw.Elapsed.TotalSeconds < 30 && !m.Exited) Thread.Sleep(10);
        }
        try
        {
            sw.Restart();
            while (!players.Skip(1).All(m => m.Text.Contains("B received in all")) && sw.Elapsed.TotalSeconds < 120 && !players.Any(m => m.Exited)) Thread.Sleep(20);
            File.WriteAllText(othersDone, "");
            var all = players.Append(host).ToArray();
            foreach (var m in all) Expect.That(m.Wait(120), $"{m.Name} finished\n{m.Text}");
            foreach (var m in all) Expect.Equal(0, m.Code, $"{m.Name} exit code\n{m.Text}");
            for (int i = 0; i < 3; i++) Expect.That(players[i].Text.Contains($"joined as player {i + 1}"), $"{players[i].Name} joined as player {i + 1}\n{players[i].Text}");
            Expect.That(all.All(m => m.Text.Contains("simulating 150 ms round trip, 5% loss")), "every machine ran on the bad network");
            foreach (var m in players) Expect.That(m.Text.Contains("net: everyone has stopped"), $"{m.Name} played until everyone stopped\n{m.Text}");
            // heroes start 2 m apart along x from (2, 1, -3) and walk at 4 m/s
            string[] stops = { "(6.00, 1.00, -3.00)", "(4.00, 1.00, -0.33)", "(6.00, 1.00, -5.00)" };
            for (int i = 0; i < 3; i++)
            {
                Expect.That(players[i].Text.Contains($"Hero of player {i + 1} at {stops[i]}"), $"player {i + 1} walked to {stops[i]}\n{players[i].Text}");
                Expect.That(host.Text.Contains($"player {i + 1} left; its Hero was at {stops[i]}"), $"the host saw player {i + 1} stop exactly at {stops[i]}\n{host.Text}");
            }
            // the first to leave saw the others stop exactly where they did
            Expect.That(Regex.IsMatch(players[0].Text, @"player 1 sees 4 object\(s\):.*Hero of player 2 at \(4\.00, 1\.00, -0\.33\).*Hero of player 3 at \(6\.00, 1\.00, -5\.00\)"),
                "player 1 saw players 2 and 3 where they stopped\n" + players[0].Text);
            for (int i = 0; i < 3; i++)
                foreach (var m in all)
                    Expect.That(m.Text.Contains($"player {i + 1} has jumped {i + 1} time(s)"), $"{m.Name} heard player {i + 1}'s {i + 1} jump(s)\n{m.Text}");
            Note.Add("host + 3 players as four built players, each simulating 150 ms and 5% loss: all joined Meadow, walked and jumped; every machine agrees on where each stopped and every jump");
        }
        finally
        {
            foreach (var m in players) m.Dispose();
        }
    }
}
