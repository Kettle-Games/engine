using System.Diagnostics;
using System.Numerics;
using System.Text.RegularExpressions;
using Kettle.Net;

namespace Kettle.Checks;

/// <summary>Milestone 12b's networking: a host and a player in one process over real UDP (net-messages), then
/// Meadow's built player as a host and two players in three processes (net-meadow: two players join Meadow).</summary>
static class NetChecks
{
    const string Field = """
    {"kettle": "scene", "version": 2, "name": "field", "objects": [
      {"$id": "6e65740000000001", "name": "Ground", "components": [
        {"$type": "Transform", "$id": "6e65740100000001"}
      ]},
      {"$id": "6e65740000000002", "name": "Gate", "components": [
        {"$type": "Transform", "$id": "6e65740100000002", "localPosition": [0, 0, 5]},
        {"$type": "NetworkObject", "$id": "6e65740100000003"},
        {"$type": "Scorer", "$id": "6e65740100000004"}
      ]}
    ]}
    """;

    const string Pawn = """
    {"kettle": "scene", "version": 2, "name": "Pawn", "objects": [
      {"$id": "7061776e00000001", "name": "Pawn", "components": [
        {"$type": "Transform", "$id": "7061776e01000001"},
        {"$type": "NetworkObject", "$id": "7061776e01000002"},
        {"$type": "NetworkTransform", "$id": "7061776e01000003", "smoothing": 0},
        {"$type": "Scorer", "$id": "7061776e01000004", "body": {"$ref": "7061776e00000002", "path": "Pawn/Body"}}
      ]},
      {"$id": "7061776e00000002", "name": "Body", "parent": {"$ref": "7061776e00000001", "path": "Pawn"}, "components": [
        {"$type": "Transform", "$id": "7061776e02000001"},
        {"$type": "NetworkTransform", "$id": "7061776e02000002", "smoothing": 0, "InLocalSpace": true}
      ]}
    ]}
    """;

    /// <summary>A test behaviour: a score the host keeps, an owner-only RPC, one anyone may call, and a cheer the
    /// host sends to all.</summary>
    public sealed class Scorer : NetworkBehaviour
    {
        public NetworkVariable<int> score = new();
        // Unity Netcode's form: written by the object's owner, checked and passed on by the host
        public NetworkVariable<int> mood = new(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
        public NetworkVariable<FixedString64Bytes> title = new("");
        public int heard, cheers, pings, spawned, despawned, startedAfterSpawn;
        public Transform body;   // the pawn's own child: each copy's names its own
        // Bards' outfit: the owner writes its own when spawned; the others apply it when spawned and when it changes
        public NetworkVariable<FixedString128Bytes> outfit = new(default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
        public string wearing = "";
        public override void OnNetworkSpawn()
        {
            spawned++;
            if (IsOwner) { outfit.Value = new FixedString128Bytes(("outfit of " + OwnerClientId).PadRight(116, '.')); wearing = outfit.Value.ToString(); return; }
            outfit.OnValueChanged += (_, now) => wearing = now.ToString();
            wearing = outfit.Value.ToString();
        }
        public override void OnNetworkDespawn() => despawned++;
        protected override void Start() { if (spawned == 1 && IsSpawned) startedAfterSpawn++; }

        // without base.Awake(), as Unity's scripts may (Bards' PlayerOutfitSync): its variables are found all the same
        public NetworkList<int> notes;   // made in Awake, as Unity's NetworkList is
        protected override void Awake()
        {
            notes = new NetworkList<int>();
            score.OnValueChanged += (_, _) => heard++;
        }

        public void AskScore() => ServerRpc(nameof(Score));
        public void AskPing() => ServerRpc(nameof(Ping), w => w.WriteInt(7));
        public void Cheer(int n) => ClientRpc(nameof(Cheered), w => w.WriteInt(n));

        void Score() => score.Value++;
        [AnyoneMayCall] void Ping(NetReader r, int sender) { if (r.ReadInt() == 7) pings++; }
        void Cheered(NetReader r) => cheers += r.ReadInt();
    }

    internal static (Runtime r, NetworkSession net) Machine()
    {
        var r = new Runtime { Deterministic = true };
        var net = NetModule.Register(r);
        r.Types.Register<Scorer>();
        r.Load(SceneFormat.Read(Field, "field"), "field");
        net.Prefabs = p => p == "pawn" ? SceneFormat.Read(Pawn, "pawn") : null;
        net.PlayerPrefab = "pawn";
        net.PlayerStart = new Vector3(0, 0, 0);
        return (r, net);
    }

    internal static NetworkObject Own(NetworkSession s) => s.Objects.Values.FirstOrDefault(o => o.prefab != null && o.ownerClientId == s.LocalClientId);

    [Check("net-messages", Order = 72)]
    static void Messages()
    {
        var (a, host) = Machine();
        var (b, player) = Machine();
        void Both() { a.Step(); b.Step(); Thread.Sleep(1); }
        bool Until(Func<bool> done, double seconds = 5)
        {
            var sw = Stopwatch.StartNew();
            while (!done() && sw.Elapsed.TotalSeconds < seconds) Both();
            return done();
        }
        try
        {
            Expect.That(host.Host(0, "127.0.0.1"), "hosts on a free port: " + host.Ended);
            Expect.Equal(1, host.Objects.Count(o => o.Value.prefab != null), "the host has its own player");
            Expect.That(player.Join("127.0.0.1", host.Port), "joins");
            Expect.That(Until(() => player.IsConnected && player.Objects.Count == 3), $"joined with the room's objects: {player.Describe()}");
            Expect.Equal(1, player.LocalClientId, "the first player is client 1");
            Expect.Equal("1", string.Join(",", host.Clients), "the host lists it");
            var gate = b.Scenes[0].Find("Gate").GetComponent<NetworkObject>();
            Expect.Equal(a.Scenes[0].Find("Gate").GetComponent<NetworkObject>().netId, gate.netId, "a scene's networked object has the same ID everywhere");
            Expect.That(!gate.IsOwner && gate.ownerClientId == 0, "the host owns the scene's objects");
            // an owner-written value set as it spawns reaches every copy (Bards' outfits)
            Expect.That(Until(() => host.Objects.Values.Concat(player.Objects.Values).Where(o => o.prefab != null).All(o => o.entity.GetComponent<Scorer>().wearing == ("outfit of " + o.ownerClientId).PadRight(116, '.'))),
                "every copy wears its owner's outfit: " + string.Join("; ", host.Objects.Values.Select(o => ("host", o)).Concat(player.Objects.Values.Select(o => ("player", o))).Where(x => x.o.prefab != null)
                    .Select(x => $"{x.Item1}'s copy of {x.o.ownerClientId}'s: \"{x.o.entity.GetComponent<Scorer>().wearing}\"")));
            // a list the script made in its own Awake: found, and the host's additions reach the player
            Own(host).entity.GetComponent<Scorer>().notes.Add(64);
            Expect.That(Until(() => player.Objects[Own(host).netId].entity.GetComponent<Scorer>().notes is { Count: 1 } l && l[0] == 64), "a NetworkList made in Awake syncs");
            // a field naming the prefab's own child names each copy's own (not the prefab's ID, which finds nothing)
            foreach (var (who, s) in new[] { ("host", host), ("player", player) })
                foreach (var o in s.Objects.Values.Where(o => o.prefab != null))
                {
                    var body = o.entity.GetComponent<Scorer>().body;
                    Expect.That(body != null && body.entity.parent == o.entity, $"on the {who}, player {o.ownerClientId}'s pawn names its own body ({body?.entity.parent?.name ?? "none"})");
                }

            // the player moves what it owns; the host (and nobody else) follows
            var mine = Own(player);
            Expect.That(mine != null && mine.IsOwner && mine.IsLocalPlayer, "the player has its own pawn");
            var mineOnHost = host.Objects[mine.netId];
            Expect.That(!mineOnHost.IsOwner, "on the host, the player's pawn isn't the host's");
            mine.transform.position = new Vector3(5, 0, 2);
            Expect.That(Until(() => Vector3.Distance(mineOnHost.transform.position, new Vector3(5, 0, 2)) < 1e-4f), $"the host sees the player's move: {mineOnHost.transform.position}");
            // and the host's pawn moved by the host reaches the player
            var hostPawn = Own(host);
            hostPawn.transform.position = new Vector3(-3, 0, 1);
            Expect.That(Until(() => Vector3.Distance(player.Objects[hostPawn.netId].transform.position, new Vector3(-3, 0, 1)) < 1e-4f), "the player sees the host's move");
            // a NetworkTransform on a child (Bards' player body is one): its owner moves it, the others see it
            var myBody = mine.entity.children.First(c => c.name == "Body");
            var myBodyOnHost = mineOnHost.entity.children.First(c => c.name == "Body");
            myBody.transform.localPosition = new Vector3(0, 1, 3);
            Expect.That(Until(() => Vector3.Distance(myBodyOnHost.transform.localPosition, new Vector3(0, 1, 3)) < 1e-4f),
                $"the host sees the player's pawn's body (a child with its own NetworkTransform) move: {myBodyOnHost.transform.localPosition}");
            Expect.That(Vector3.Distance(mineOnHost.transform.position, new Vector3(5, 0, 2)) < 1e-4f, "and its root stays where it was");
            // a player can't move what it doesn't own
            player.Objects[hostPawn.netId].transform.position = new Vector3(100, 0, 0);
            for (int i = 0; i < 20; i++) Both();
            Expect.That(hostPawn.transform.position.X < 0, "the host ignores a move of its pawn from a player");

            // RPCs and a network variable
            var myScorer = mine.entity.GetComponent<Scorer>();
            var hostsCopy = mineOnHost.entity.GetComponent<Scorer>();
            myScorer.AskScore();
            Expect.That(Until(() => myScorer.score.Value == 1), "the owner's RPC reached the host, whose new score reached the player");
            Expect.Equal(1, hostsCopy.score.Value, "the host counted it");
            var theirScorer = player.Objects[hostPawn.netId].entity.GetComponent<Scorer>();
            theirScorer.AskScore();
            for (int i = 0; i < 20; i++) Both();
            Expect.Equal(0, hostPawn.entity.GetComponent<Scorer>().score.Value, "an RPC on someone else's object is refused");
            theirScorer.AskPing();
            Expect.That(Until(() => hostPawn.entity.GetComponent<Scorer>().pings == 1), "one marked AnyoneMayCall is let through, with its argument");
            var gateOnHost = a.Scenes[0].Find("Gate").GetComponent<Scorer>();
            gateOnHost.Cheer(3);
            Expect.That(Until(() => gate.entity.GetComponent<Scorer>().cheers == 3), "the host's ClientRpc ran on the player");
            Expect.Equal(3, gateOnHost.cheers, "and on the host");
            myScorer.score.Value = 50;
            Expect.Equal(1, myScorer.score.Value, "a player can't write a network variable");

            // Netcode's spawn callbacks and owner-written variables
            Expect.That(myScorer.spawned == 1 && myScorer.startedAfterSpawn == 1 && myScorer.IsSpawned, "OnNetworkSpawn once, before Start");
            Expect.That(gateOnHost.spawned == 1 && gate.entity.GetComponent<Scorer>().spawned == 1, "a scene's networked objects spawn on both machines");
            myScorer.mood.Value = 4;
            Expect.That(Until(() => hostsCopy.mood.Value == 4), "an owner-written variable reaches the host");
            hostsCopy.mood.Value = 9;
            Expect.Equal(4, hostsCopy.mood.Value, "and only its owner writes it, not even the host");
            hostsCopy.title.Value = "bard of the hill";
            Expect.That(Until(() => myScorer.title.Value.ToString() == "bard of the hill"), "a fixed string in a network variable");

            // a steady stream of moves, at a game's pace (LiteNetLib's packet pool refills between frames; stepping flat
            // out it runs dry and allocates new packets), allocates next to nothing
            for (int i = 0; i < 300; i++) { mine.transform.position = new Vector3(i * 0.001f, 0, 0); Both(); }
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 120; i++) { mine.transform.position = new Vector3(1 + i * 0.01f, 0, 0); a.Step(); b.Step(); Thread.Sleep(4); }
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Expect.That(bytes / 120 <= 16, $"moving costs {bytes / 120} bytes a frame (budget 16)");
            // leaving: the host takes the player's pawn away
            player.Shutdown();
            Expect.That(Until(() => host.Clients.Count == 0 && !host.Objects.ContainsKey(mine.netId), 15), "the host saw the player leave and removed its pawn");
            Expect.Equal(1, hostsCopy.despawned, "its OnNetworkDespawn ran on the host");
            Note.Add($"host and player over UDP: join, moves both ways, owner checks, RPCs, variables (host- and owner-written, a fixed string), spawn and despawn callbacks, leave; {bytes / 120} bytes a frame while moving");
        }
        finally
        {
            player.Shutdown();
            host.Shutdown();
        }
    }

    [Check("net-meadow", Slow = true, Order = 12)]
    static void TwoPlayersJoinMeadow()
    {
        string exe = FoundationChecks.BuiltPlayer();
        if (exe == null) throw new SkipCheck("needs build-two-targets first");
        string dir = Paths.Scratch("net-meadow");
        File.WriteAllText(Path.Combine(dir, "a.input"), "kettle-input 1\nnames Horizontal Vertical Jump Fire\n10 Horizontal=1\n70 Horizontal=0\n80 Jump=down\n81 Jump=up\n");
        File.WriteAllText(Path.Combine(dir, "b.input"), "kettle-input 1\nnames Horizontal Vertical Jump Fire\n10 Vertical=1\n50 Vertical=0\n60 Jump=down\n61 Jump=up\n120 Jump=down\n121 Jump=up\n");

        using var host = Start(exe, dir, "--frames", "60", "--host", "0", "--players", "2", "--until-alone");
        var sw = Stopwatch.StartNew();
        string port = null;
        while (port == null && sw.Elapsed.TotalSeconds < 30 && !host.Exited) { port = Regex.Match(host.Text, @"hosting on port (\d+)").Groups[1].Value is { Length: > 0 } p ? p : null; Thread.Sleep(20); }
        Expect.That(port != null, "the host opened a room\n" + host.Text);
        using var a = Start(exe, dir, "--frames", "200", "--deterministic", "--join", "127.0.0.1:" + port, "--replay-input", Path.Combine(dir, "a.input"));
        // player numbers go by join order, so let a join first
        sw.Restart();
        while (!a.Text.Contains("joined as player") && sw.Elapsed.TotalSeconds < 30 && !a.Exited) Thread.Sleep(10);
        using var b = Start(exe, dir, "--frames", "240", "--deterministic", "--join", "127.0.0.1:" + port, "--replay-input", Path.Combine(dir, "b.input"));
        foreach (var m in new[] { a, b, host }) Expect.That(m.Wait(90), $"{m.Name} finished\n{m.Text}");
        foreach (var m in new[] { a, b, host }) Expect.Equal(0, m.Code, $"{m.Name} exit code\n{m.Text}");

        Expect.That(a.Text.Contains("joined as player 1") && b.Text.Contains("joined as player 2"), $"both joined\n{a.Text}\n{b.Text}");
        // each player walked its own hero (4 m/s): 1 from (2, 1, -3) right for 60 frames, 2 from (4, 1, -3) forward for 40
        Expect.That(Regex.IsMatch(a.Text, @"player 1 sees 3 object\(s\):.*Hero of player 0 at \(0\.00, 1\.00, -3\.00\).*Hero of player 1 at \(6\.00, 1\.00, -3\.00\).*Hero of player 2 at"),
            "player 1 sees the host's hero, its own where it walked, and player 2's\n" + a.Text);
        Expect.That(Regex.IsMatch(b.Text, @"Hero of player 2 at \(4\.00, 1\.00, -0\.33\)"), "player 2 walked forward\n" + b.Text);
        // the host saw where each one stopped
        Expect.That(host.Text.Contains("player 1 left; its Hero was at (6.00, 1.00, -3.00)"), "the host followed player 1 to where it stopped\n" + host.Text);
        Expect.That(host.Text.Contains("player 2 left; its Hero was at (4.00, 1.00, -0.33)"), "the host followed player 2\n" + host.Text);
        // jumps: an RPC to the host, a network variable back to everyone
        foreach (var m in new[] { host, a, b })
        {
            Expect.That(m.Text.Contains("player 1 has jumped 1 time(s)"), $"{m.Name} heard player 1's jump\n{m.Text}");
            Expect.That(m.Text.Contains("player 2 has jumped 2 time(s)"), $"{m.Name} heard player 2's two jumps\n{m.Text}");
        }
        Note.Add("host + 2 players over UDP as three built players: both joined Meadow, walked, jumped; every machine agrees");
    }

    /// <summary>Milestone 12b's bar as a player sees it: the built player hosts Meadow, a second joins with the room
    /// code the host printed, each walks and sees the other walk, a picture from each side (docs/status/net/), and the
    /// joiner leaves cleanly.</summary>
    [Check("net-meadow-room", Slow = true, Order = 12)]
    static void JoinMeadowByCode()
    {
        string exe = FoundationChecks.BuiltPlayer();
        if (exe == null) throw new SkipCheck("needs build-two-targets first");
        string dir = Paths.Scratch("net-meadow-room");
        string shots = Paths.Of("docs/status/net");
        Directory.CreateDirectory(shots);
        string hostShot = Path.Combine(shots, "meadow-host.png"), joinerShot = Path.Combine(shots, "meadow-joiner.png");
        foreach (var f in new[] { hostShot, joinerShot }) File.Delete(f);
        // the host walks left for half a second; the joiner right for a second
        File.WriteAllText(Path.Combine(dir, "host.input"), "kettle-input 1\nnames Horizontal Vertical Jump Fire\n10 Horizontal=-1\n40 Horizontal=0\n");
        File.WriteAllText(Path.Combine(dir, "a.input"), "kettle-input 1\nnames Horizontal Vertical Jump Fire\n10 Horizontal=1\n70 Horizontal=0\n");

        using var host = Start(exe, dir, "--frames", "150", "--deterministic", "--host", "0", "--players", "1", "--until-alone", "--replay-input", Path.Combine(dir, "host.input"),
            "--shot", hostShot, "--size", "640x360");
        var sw = Stopwatch.StartNew();
        string code = null;
        while (code == null && sw.Elapsed.TotalSeconds < 30 && !host.Exited) { code = Regex.Match(host.Text, @"room code (\S+)").Groups[1].Value is { Length: > 0 } c ? c : null; Thread.Sleep(20); }
        Expect.That(code != null, "the host printed its room code\n" + host.Text);
        Expect.That(RoomCode.TryDecode(code, out _, out _), "it's a room code: " + code);
        // the joiner looks last once the host has played its frames (the host starts them when the joiner is in, and a
        // slow machine's host can be seconds behind: a Mac runner starting its GPU), then once everything is still
        string hostDone = Path.Combine(dir, "host-done");
        File.Delete(hostDone);
        using var a = Start(exe, dir, "--frames", "240", "--deterministic", "--room", code, "--replay-input", Path.Combine(dir, "a.input"), "--shot", joinerShot, "--size", "640x360",
            "--wait-for", hostDone, "--until-still", "1");
        sw.Restart();
        while (!host.Text.Contains("B received in all") && sw.Elapsed.TotalSeconds < 120 && !host.Exited && !a.Exited) Thread.Sleep(20);
        File.WriteAllText(hostDone, "");
        foreach (var m in new[] { a, host }) Expect.That(m.Wait(120), $"{m.Name} finished\n{m.Text}");
        foreach (var m in new[] { a, host }) Expect.Equal(0, m.Code, $"{m.Name} exit code\n{m.Text}");

        Expect.That(a.Text.Contains("joined as player 1"), "the joiner got in by code\n" + a.Text);
        // each saw the other walk: the host's hero 2 m left of (0, 1, -3), the joiner's 4 m right of (2, 1, -3)
        Expect.That(Regex.IsMatch(a.Text, @"player 1 sees \d+ object\(s\):.*Hero of player 0 at \(-2\.00, 1\.00, -3\.00\).*Hero of player 1 at \(6\.00, 1\.00, -3\.00\)"),
            "the joiner saw the host's hero walk, and its own\n" + a.Text);
        Expect.That(host.Text.Contains("player 1 left; its Hero was at (6.00, 1.00, -3.00)"), "the host saw the joiner walk, and leave\n" + host.Text);
        Expect.That(!a.Text.Contains("the host went away"), "the joiner left; the host didn't leave it\n" + a.Text);
        foreach (var f in new[] { hostShot, joinerShot })
            Expect.That(File.Exists(f) && new FileInfo(f).Length > 10_000, $"a picture from each side: {f}");
        Note.Add($"built host + a joiner by room code {code}: each saw the other walk; the joiner left cleanly; docs/status/net/meadow-host.png, meadow-joiner.png");
    }

    internal sealed class Machine2 : IDisposable
    {
        public string Name;
        public Process P;
        readonly System.Text.StringBuilder text = new();
        public string Text { get { lock (text) return text.ToString(); } }
        public bool Exited => P.HasExited;
        public int Code => P.ExitCode;
        public void Add(string line) { if (line != null) lock (text) text.AppendLine(line); }
        public bool Wait(int seconds) { if (!P.WaitForExit(seconds * 1000)) return false; P.WaitForExit(); return true; }
        public void Dispose() { try { if (!P.HasExited) P.Kill(true); } catch (InvalidOperationException) { } P.Dispose(); }
    }

    /// <summary>A built player as its own process; it's named by its input file (a.input: "player a").</summary>
    internal static Machine2 Start(string exe, string dir, params string[] args)
        => Start(exe, dir, args.Contains("--host") ? "host" : Path.GetFileNameWithoutExtension(args[Array.IndexOf(args, "--replay-input") + 1]), null, args);

    /// <summary>A built player as its own process, named <paramref name="who"/> ("host" is "the host"), with
    /// <paramref name="env"/> added to its environment.</summary>
    internal static Machine2 Start(string exe, string dir, string who, IReadOnlyDictionary<string, string> env, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var x in args) psi.ArgumentList.Add(x);
        if (env != null) foreach (var (k, v) in env) psi.Environment[k] = v;
        string data = Path.Combine(dir, "user-data-" + who);
        psi.Environment["XDG_DATA_HOME"] = data;
        if (OperatingSystem.IsWindows()) psi.Environment["LOCALAPPDATA"] = data;
        if (OperatingSystem.IsMacOS()) psi.Environment["HOME"] = data;
        var m = new Machine2 { Name = who == "host" ? "the host" : "player " + who };
        m.P = Process.Start(psi)!;
        m.P.OutputDataReceived += (_, e) => m.Add(e.Data);
        m.P.ErrorDataReceived += (_, e) => m.Add(e.Data);
        m.P.BeginOutputReadLine();
        m.P.BeginErrorReadLine();
        return m;
    }
}
