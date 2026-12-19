using System.Diagnostics;
using System.Numerics;
using Kettle.Net;
using Kettle.Net.Steam;

namespace Kettle.Checks;

/// <summary>Online play over Steam, against <see cref="LoopbackSteam"/> (Steam isn't on CI machines): a host opens a
/// room, two players find it by its code and join through the "relay", play, and leave. What it can't prove is in
/// STATUS: Steam's real lobbies, relay and sign-in need a Steam account and two machines.</summary>
static class NetSteamChecks
{
    [Check("net-steam", Order = 73)]
    static void Steam()
    {
        var cloud = new LoopbackSteam.Cloud();
        var steams = new[] { new LoopbackSteam(cloud, "ada"), new LoopbackSteam(cloud, "bo"), new LoopbackSteam(cloud, "cy"), new LoopbackSteam(cloud, "mallory") };
        var (a, host) = NetChecks.Machine();
        var (b, bo) = NetChecks.Machine();
        var (c, cy) = NetChecks.Machine();
        var lost = NetChecks.Machine();
        var stray = new SteamTransport(steams[3]);
        void All() { a.Step(); b.Step(); c.Step(); lost.r.Step(); stray.Poll(); }
        bool Until(Func<bool> done, int frames = 300)
        {
            for (int i = 0; i < frames && !done(); i++) All();
            return done();
        }
        try
        {
            // hosting opens a lobby holding the room's code
            Expect.That(host.Host(0, maxPlayers: 4, via: new SteamTransport(steams[0])), "hosts through Steam: " + host.Ended);
            Expect.That(Until(() => host.RoomCode != null), "the room gets a code once its lobby opens");
            string code = host.RoomCode;
            Expect.That(code.Length == 6 && SteamTransport.Normalize(code) == code, "a six-character code: " + code);
            Expect.Equal(1, cloud.LobbyCount, "one lobby");
            Expect.Equal("0AB1CV", SteamTransport.Normalize(" oab-lcu "), "typed codes forgive O/0, I/L/1, U/V, case, spaces and dashes");
            Expect.Equal(null, SteamTransport.Normalize("ABCDEFG"), "seven characters isn't a code");

            // players find it by code (typed loosely by one of them) and join through Steam
            Expect.That(bo.Join(code, 0, via: new SteamTransport(steams[1])), "bo looks for the room");
            string typed = (code[..3] + "-" + code[3..]).ToLowerInvariant().Replace('0', 'o').Replace('1', 'l');
            Expect.That(cy.Join(typed, 0, via: new SteamTransport(steams[2])), "cy types " + typed);
            Expect.That(Until(() => bo.IsConnected && cy.IsConnected && cy.Objects.Count == 4 && bo.Objects.Count == 4),
                $"both joined with the room's objects: {bo.Describe()} / {cy.Describe()}");
            Expect.Equal("1,2", string.Join(",", host.Clients.OrderBy(x => x)), "the host lists both");
            Expect.Equal(((SteamTransport)bo.Transport).HostSteamId, steams[0].MySteamId, "bo connected to ada's Steam id");

            // a code nobody hosts, and the wrong connection key
            Expect.That(lost.net.Join("ZZZZZZ", 0, via: new SteamTransport(steams[3])), "mallory looks for a room that isn't there");
            Expect.That(Until(() => lost.net.Ended != null), "and is told");
            Expect.That(lost.net.Ended.Contains("no room ZZZZZZ"), "no such room: " + lost.net.Ended);
            Expect.That(stray.StartClient(steams[0].MySteamId.ToString(System.Globalization.CultureInfo.InvariantCulture), 0, "not-kettle"), "a client with the wrong key connects to ada's Steam id");
            bool strayLeft = false;
            stray.Disconnected += (_, _) => strayLeft = true;
            Expect.That(Until(() => strayLeft), "the host drops it");
            Expect.Equal(2, host.Clients.Count, "and it never became a player");

            // play: moves both ways (unreliable), an RPC and a variable (reliable)
            var mine = NetChecks.Own(bo);
            mine.transform.position = new Vector3(5, 0, 2);
            var onHost = host.Objects[mine.netId];
            var onCy = cy.Objects[mine.netId];
            Expect.That(Until(() => Vector3.Distance(onCy.transform.position, new Vector3(5, 0, 2)) < 1e-4f), $"cy sees bo's move through the host: {onCy.transform.position}");
            var hostPawn = NetChecks.Own(host);
            hostPawn.transform.position = new Vector3(-3, 0, 1);
            Expect.That(Until(() => Vector3.Distance(bo.Objects[hostPawn.netId].transform.position, new Vector3(-3, 0, 1)) < 1e-4f), "bo sees the host's move");
            var scorer = mine.entity.GetComponent<NetChecks.Scorer>();
            scorer.AskScore();
            Expect.That(Until(() => onCy.entity.GetComponent<NetChecks.Scorer>().score.Value == 1), "bo's RPC reached the host and its variable reached cy");

            // steady moves allocate nothing
            for (int i = 0; i < 60; i++) { mine.transform.position = new Vector3(i * 0.01f, 0, 0); All(); }
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 120; i++) { mine.transform.position = new Vector3(1 + i * 0.01f, 0, 0); a.Step(); b.Step(); c.Step(); }
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Expect.That(bytes / 120 <= 16, $"moving over Steam costs {bytes / 120} bytes a frame (budget 16)");

            // leaving: bo goes, the host takes its pawn away; the host goes, cy is told and the lobby closes
            bo.Shutdown();
            Expect.That(Until(() => host.Clients.Count == 1 && !host.Objects.ContainsKey(mine.netId) && !cy.Objects.ContainsKey(mine.netId)), "bo left and its pawn went everywhere");
            host.Shutdown();
            Expect.That(Until(() => cy.Ended != null), "cy hears the host left");
            Expect.That(cy.Ended.Contains("host went away"), cy.Ended);
            Expect.Equal(0, cloud.LobbyCount, "the room's lobby closed");
            Note.Add($"room {code} over a loopback Steam: two players found it by code (one typed \"{typed}\"), a missing room and a wrong key refused, moves, an RPC and a variable, {bytes / 120} bytes a frame, leaving and the host leaving");
        }
        finally
        {
            foreach (var s in new[] { host, bo, cy, lost.net }) s.Shutdown();
            stray.Shutdown();
            foreach (var s in steams) s.Dispose();
        }
    }
}
