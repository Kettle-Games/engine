using System.Diagnostics;
using Kettle.Net;

namespace Kettle.Checks;

/// <summary>A burst of unreliable messages to one player in one frame (a slow frame, or a simulated network letting a
/// backlog go at once) allocates nothing: LiteNetLib's per-peer queue is made big up front.</summary>
static class NetBurstChecks
{
    [Check("net-burst", Order = 77)]
    static void Burst()
    {
        var host = new UdpTransport();
        var player = new UdpTransport();
        int got = 0;
        player.Received += (_, _, _) => got++;
        int joined = -1;
        host.Connected += c => joined = c;
        try
        {
            Expect.That(host.StartServer("127.0.0.1", 0, 4, "burst"), "the host listens");
            Expect.That(player.StartClient("127.0.0.1", host.LocalPort, "burst"), "the player dials");
            var clock = Stopwatch.StartNew();
            while (joined < 0 && clock.Elapsed.TotalSeconds < 10) { host.Poll(); player.Poll(); Thread.Sleep(5); }
            Expect.That(joined >= 0, "the player is in");

            var data = new byte[40];
            // the send path's first use (one message: the queue doesn't grow)
            host.Send(joined, data, data.Length, NetDelivery.Unreliable);
            for (int f = 0; f < 10; f++) { host.Poll(); player.Poll(); Thread.Sleep(5); }
            got = 0;
            long worst = 0;
            for (int round = 0; round < 5; round++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 100; i++) host.Send(joined, data, data.Length, NetDelivery.Unreliable);
                host.Poll();
                worst = Math.Max(worst, GC.GetAllocatedBytesForCurrentThread() - before);
                for (int f = 0; f < 10; f++) { host.Poll(); player.Poll(); Thread.Sleep(5); }
            }
            Note.Add($"100 unreliable sends to one player in a frame, 5 times: {worst} B at most on the sending thread; {got} of 500 arrived");
            Expect.Equal(0L, worst, "a burst of unreliable sends allocates nothing");
            Expect.That(got > 400, $"they arrive ({got} of 500, loopback)");
        }
        finally
        {
            player.Shutdown();
            host.Shutdown();
        }
    }
}
