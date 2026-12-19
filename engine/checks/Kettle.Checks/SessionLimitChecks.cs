using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>Guessing invites doesn't pay: past a few wrong invites from one address, that address waits before it
/// may try again (even with a good invite), twice as long after each further wrong one; other addresses aren't held
/// up; a good invite clears the count; each refusal is logged.</summary>
static class SessionLimitChecks
{
    /// <summary>A wire that says it comes from <see cref="Remote"/> (as a TCP or TLS wire does).</summary>
    sealed class From : IWire, IRemoteWire
    {
        readonly IWire inner;
        public From(IWire inner, string remote) { this.inner = inner; Remote = remote; }
        public string Remote { get; }
        public void Send(Value message) => inner.Send(message);
        public bool TryReceive(out Value message) => inner.TryReceive(out message);
        public bool Open => inner.Open;
        public void Dispose() => inner.Dispose();
    }

    [Check("live-sessions-limit", Order = 18)]
    static void Limit()
    {
        string dir = KernelChecks.Meadow("limit-server");
        var server = new SessionServer(Kernel.Kernel.Open(dir)) { Invites = new SessionInvites(dir, "pin") };
        long now = 1_000_000;
        server.Clock = () => now;
        var said = new List<string>();
        server.Said += said.Add;
        string good = server.Invites.Make(Role.Editor);
        string wrong = "AAAAAAAAAAAAAAAAAAAAAA.pin";
        var clients = new List<SessionClient>();

        // one try from an address: the client's view of how it ended
        string Try(string address, string token, string name)
        {
            var (a, b) = MemoryWire.Pair();
            server.Connect(new From(b, address));
            var c = new SessionClient(Kernel.Kernel.Open(KernelChecks.Meadow($"limit-{name}-{clients.Count}")), a, name, Role.Editor, null, token);
            clients.Add(c);
            for (int i = 0; i < 20; i++) { server.Pump(); c.Pump(); }
            return c.Welcomed ? "in" : c.Ended ?? "(nothing)";
        }

        try
        {
            for (int i = 1; i <= 3; i++)
                Expect.That(Try("203.0.113.5", wrong, "eve").Contains("isn't valid"), $"wrong invite {i} is refused as wrong");
            Expect.That(said.Last().Contains("from 203.0.113.5 (3 in a row)"), "each is logged with its address: " + said.Last());
            Expect.That(Try("203.0.113.5", wrong, "eve").Contains("isn't valid"), "the fourth is refused too");
            Expect.That(said.Last().Contains("waits 1 s"), "and now the address waits: " + said.Last());
            Expect.That(Try("203.0.113.5", good, "eve").Contains("too many wrong invites"), "while it waits, even a good invite from there is turned away");
            Expect.That(Try("198.51.100.7", good, "bo") == "in", "another address isn't held up");

            now += 1000;
            Expect.That(Try("203.0.113.5", wrong, "eve").Contains("isn't valid"), "after the wait it may try again");
            Expect.That(said.Last().Contains("waits 2 s"), "a further wrong one doubles the wait: " + said.Last());
            now += 1500;
            Expect.That(Try("203.0.113.5", wrong, "eve").Contains("too many"), "still waiting at 1.5 s");
            now += 600;
            Expect.That(Try("203.0.113.5", good, "eve") == "in", "a good invite after the wait gets in");
            Expect.That(Try("203.0.113.5", wrong, "eve2").Contains("isn't valid") && said.Last().Contains("(1 in a row)"), "and the count starts afresh: " + said.Last());

            // the wait stops growing at five minutes
            for (int i = 0; i < 30; i++) { now += server.MaxWaitMs; Try("192.0.2.9", wrong, "mal"); }
            Expect.That(said.Last().Contains("waits 300 s"), "the longest wait is five minutes: " + said.Last());
            Note.Add($"3 free wrong invites per address, then 1 s, 2 s, … up to 5 min (even a good invite waits); {server.TurnedAway} turned away at hello, {server.Throttled} at once; other addresses unaffected");
        }
        finally
        {
            foreach (var c in clients) { c.Kernel.Dispose(); c.Dispose(); }
            server.Kernel.Dispose();
            server.Dispose();
        }
    }
}
