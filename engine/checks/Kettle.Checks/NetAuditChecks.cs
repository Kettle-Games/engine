using System.Diagnostics;
using System.Numerics;
using Kettle.Net;

namespace Kettle.Checks;

/// <summary>The net path's steady-state cost with four players (a host and three over plain UDP on loopback): every
/// pawn moving all the time and the host changing a variable on each one twice a second. Nothing allocates a frame —
/// on the main thread or LiteNetLib's — and the bytes each player sends and receives a second are written down.</summary>
static class NetAuditChecks
{
    const int Machines = 4, Fps = 60;

    [Check("net-audit", Slow = true, Order = 76)]
    static void Audit()
    {
        var machines = Enumerable.Range(0, Machines).Select(_ => NetChecks.Machine()).ToArray();
        var sessions = machines.Select(m => m.net).ToArray();
        var udp = Enumerable.Range(0, Machines).Select(_ => new UdpTransport()).ToArray();
        var host = sessions[0];
        foreach (var s in sessions) s.PlayerSpacing = new Vector3(0, 0, 3);
        void Frame() { foreach (var m in machines) m.r.Step(); }
        bool Until(Func<bool> done, double seconds = 10)
        {
            var sw = Stopwatch.StartNew();
            while (!done() && sw.Elapsed.TotalSeconds < seconds) { Frame(); Thread.Sleep(2); }
            return done();
        }
        try
        {
            Expect.That(host.Host(0, "127.0.0.1", via: udp[0]), "hosts: " + host.Ended);
            for (int i = 1; i < Machines; i++)
            {
                Expect.That(sessions[i].Join("127.0.0.1", host.Port, udp[i]), "player joins");
                Expect.That(Until(() => sessions[i].IsConnected && sessions[i].Synced), $"player {i} joined: {sessions[i].Ended}");
            }
            Expect.That(Until(() => sessions.All(s => s.Objects.Values.Count(o => o.prefab == "pawn") == Machines)), "everyone sees four pawns");
            var pawns = sessions.Select(NetChecks.Own).ToArray();
            var scorers = pawns.Select(p => host.Objects[p.netId].entity.GetComponent<NetChecks.Scorer>()).ToArray();
            var starts = pawns.Select(p => p.transform.position).ToArray();
            for (int i = 0; i < Machines; i++)   // each on its client number's spot, whatever order they loaded in
                Expect.That(Vector3.Distance(starts[i], host.PlayerStart + host.PlayerSpacing * pawns[i].ownerClientId) < 1e-4f, $"player {pawns[i].ownerClientId} starts on its own spot: {starts[i]}");

            // every pawn walks a circle, the host scores each twice a second; paced at 60 frames a second
            int frame = 0;
            long[] perFrame = null;   // while measuring: what the main thread allocated each frame
            void Play(int frames)
            {
                long first = Stopwatch.GetTimestamp();   // (a Stopwatch would be an allocation of its own)
                for (int f = 0; f < frames; f++, frame++)
                {
                    float a = frame * 0.05f;
                    for (int i = 0; i < Machines; i++)
                        pawns[i].transform.position = starts[i] + new Vector3(MathF.Cos(a + i), 0, MathF.Sin(a + i));
                    if (frame % (Fps / 2) == 0) foreach (var s in scorers) s.score.Value++;
                    long at = GC.GetAllocatedBytesForCurrentThread();
                    Frame();
                    if (perFrame != null) perFrame[f] = GC.GetAllocatedBytesForCurrentThread() - at;
                    long due = first + (long)((f + 1) * (double)Stopwatch.Frequency / Fps);
                    while (Stopwatch.GetTimestamp() < due) Thread.Sleep(1);
                }
            }
            // warm: our pools fill at once; LiteNetLib's packet pool grows as packets in flight outnumber it, and a pooled packet
            // first used for a small send gets a full-size buffer when it's next used to receive. That settles within a few
            // seconds (after 2 s the whole process still made ~500 B a second; after 10, none)
            Play(10 * Fps);

            long Payload(int i) => udp[i].PayloadBytesSent;
            var payload0 = Enumerable.Range(0, Machines).Select(Payload).ToArray();
            var wire0 = udp.Select(u => u.WireBytesSent).ToArray();
            var packets0 = udp.Select(u => u.WirePacketsSent).ToArray();
            var heard0 = udp.Select(u => u.WireBytesReceived).ToArray();
            int scoreBefore = scorers[1].score.Value;

            const int Measured = 5 * Fps;
            perFrame = new long[Measured];
            NetAllocations.Reset();
            NetAllocations.On = true;
            long thread0 = GC.GetAllocatedBytesForCurrentThread();
            long all0 = GC.GetTotalAllocatedBytes(precise: true);
            long began = Stopwatch.GetTimestamp();
            Play(Measured);
            double seconds = Stopwatch.GetElapsedTime(began).TotalSeconds;
            long threadBytes = GC.GetAllocatedBytesForCurrentThread() - thread0;
            NetAllocations.On = false;
            // where they went, if anywhere: the net path's parts, the rest of the frame, and on which frames
            var allocating = Enumerable.Range(0, Measured).Where(f => perFrame[f] != 0).ToList();
            string where = $"{NetAllocations.Describe()}, the rest of the frame {threadBytes - NetAllocations.Total} B; on {allocating.Count} frame(s): " +
                           string.Join(" ", allocating.Take(12).Select(f => $"{f}:{perFrame[f]}"));
            long allBytes = GC.GetTotalAllocatedBytes(precise: true) - all0;

            Expect.That(scorers[1].score.Value - scoreBefore >= 9, "the host scored as it went");
            var seen = sessions[2].Objects[pawns[1].netId];
            Expect.That(Until(() => Vector3.Distance(seen.transform.position, pawns[1].transform.position) < 1e-3f, 2), $"the players see each other walk: {seen.transform.position} vs {pawns[1].transform.position}");
            Expect.That(Until(() => seen.entity.GetComponent<NetChecks.Scorer>().score.Value == scorers[1].score.Value, 2), "and the scores");

            string Rate(long bytes) => $"{bytes / seconds / 1024:F1} KiB/s";
            var lines = new List<string>();
            for (int i = 0; i < Machines; i++)
            {
                long p = Payload(i) - payload0[i], w = udp[i].WireBytesSent - wire0[i], n = udp[i].WirePacketsSent - packets0[i];
                long r = udp[i].WireBytesReceived - heard0[i];
                lines.Add($"{(i == 0 ? "host" : "player " + i)}: sends {Rate(p)} payload, {Rate(w)} on the wire in {n / seconds:F0} packets/s " +
                          $"({Rate(w + n * 28)} with UDP/IPv4 headers); receives {Rate(r)}");
            }
            foreach (var l in lines) Note.Add(l);
            Note.Add($"{Measured} frames at {Fps} fps in {seconds:F2} s: {threadBytes} B on the main thread, {allBytes} B in the process");

            // nothing on the main thread. LiteNetLib's own threads (its logic and receive threads) may still make a little
            // in the first seconds on some systems (2.5 KB over these 5 s on Windows CI before its pools were filled up
            // front); a per-packet cost there would be tens of KB, so the whole process gets 16 KB
            Expect.Equal(0L, threadBytes, $"the main thread allocates nothing over {Measured} frames ({threadBytes / (double)Measured:F1} B a frame; {where})");
            // the whole process: a one-off on another thread (Windows CI once made 25 KB in a window, on a run whose next
            // windows were quiet) doesn't come back; a per-packet cost would be in every window. So up to two windows more
            // when the first is over, and the quietest is judged
            var windows = new List<long> { allBytes };
            while (windows.Min() > 16 * 1024 && windows.Count < 3)
            {
                long a0 = GC.GetTotalAllocatedBytes(precise: true);
                Play(Measured);
                windows.Add(GC.GetTotalAllocatedBytes(precise: true) - a0);
            }
            long quietest = windows.Min();
            Expect.That(quietest <= 16 * 1024, $"the whole process allocates next to nothing: {quietest} B over {Measured} frames ({quietest / (double)Measured:F1} B a frame; windows {string.Join(", ", windows)} B)");
        }
        finally
        {
            NetAllocations.On = false;
            for (int i = Machines - 1; i >= 0; i--) sessions[i].Shutdown();
        }
    }
}
