using System.Diagnostics;
using Kettle.Net;

namespace Kettle.Checks;

/// <summary>Unity's network clock: <c>NetworkManager.ServerTime</c> (a <see cref="NetworkTime"/>) and
/// <c>NetworkConfig.TickRate</c>. The host has run 3 s longer than the player; over a 100 ms round trip the player's
/// ServerTime still reads the host's clock, and ticks count at the configured rate.</summary>
static class NetTimeChecks
{
    [Check("netcode-time", Order = 73)]
    static void Time()
    {
        var (a, host) = NetChecks.Machine();
        var (b, player) = NetChecks.Machine();
        var sim = new NetSimulation { LatencyMs = 50, JitterMs = 5, Seed = 5 };
        void Frame() { a.Step(); b.Step(); Thread.Sleep(15); }
        try
        {
            // offline: the game's own time, at Unity's default 30 ticks a second
            for (int i = 0; i < 30; i++) a.Step();
            var offline = host.Manager.ServerTime;
            Expect.Equal(30u, host.Manager.NetworkConfig.TickRate, "Unity's default tick rate");
            Expect.That(Math.Abs(offline.Time - a.Seconds) < 1e-9, $"offline, server time is the game's ({offline} against {a.Seconds:F3} s)");
            Expect.Equal((int)Math.Floor(offline.Time * 30 + 1e-9), offline.Tick, "ticks at 30 a second");
            Expect.That(offline.FixedTime <= offline.Time && offline.Time - offline.FixedTime < 1.0 / 30 + 1e-9, "fixed time is the last whole tick");
            Expect.Equal((float)offline.Time, offline.TimeAsFloat, "as a float");

            // the host has run 3 s longer than the player
            for (int i = 0; i < 150; i++) a.Step();
            Expect.That(host.Host(0, "127.0.0.1", via: new SimulatedTransport(new UdpTransport(), sim)), "hosts: " + host.Ended);
            Expect.That(player.Join("127.0.0.1", host.Port, new SimulatedTransport(new UdpTransport(), new NetSimulation { LatencyMs = 50, JitterMs = 5, Seed = 6 })), "joins");
            var sw = Stopwatch.StartNew();
            while (!(player.IsConnected && player.Synced) && sw.Elapsed.TotalSeconds < 10) Frame();
            Expect.That(player.Synced, "joined: " + player.Ended);
            Expect.That(host.Manager.ServerTime.Time - b.Seconds > 2.5, $"the host is ahead ({host.Manager.ServerTime.Time:F2} s against the player's {b.Seconds:F2} s)");

            // a few clock readings in, the player's server time is the host's (within a frame or two of jitter)
            for (int i = 0; i < 150; i++) Frame();
            double worst = 0, back = 0, last = player.Manager.ServerTime.Time;
            for (int i = 0; i < 60; i++)
            {
                Frame();
                var t = player.Manager.ServerTime;
                worst = Math.Max(worst, Math.Abs(t.Time - host.Manager.ServerTime.Time));
                back = Math.Max(back, last - t.Time);
                last = t.Time;
            }
            Expect.That(worst < 0.08, $"the player's server time is the host's to {worst * 1000:F0} ms");
            Expect.That(back < 0.01, $"and doesn't run back ({back * 1000:F1} ms at most)");
            Expect.That(player.Manager.LocalTime.Time > player.Manager.ServerTime.Time, "a player's local time is ahead of server time");
            Expect.Equal(host.Manager.ServerTime.Time, host.Manager.LocalTime.Time, "the host's are the same");

            // another tick rate
            player.Manager.NetworkConfig.TickRate = 60;
            var sixty = player.Manager.ServerTime;
            Expect.Equal((int)Math.Floor(sixty.Time * 60 + 1e-9), sixty.Tick, "ticks at the configured rate");
            Note.Add($"player 3 s behind the host reads the host's clock to {worst * 1000:F0} ms over a 100 ms round trip; ticks at NetworkConfig.TickRate");
        }
        finally { player.Shutdown(); host.Shutdown(); }
    }
}
