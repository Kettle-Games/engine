using System.Diagnostics;
using System.Globalization;
using System.Net;
using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>Goal 7's speed: an edit from an attached tool (an agent in the session) shows in the person's editor on its
/// next frame. The real pieces, each on its own thread as in use: the TLS listener and a server loop as `kettle serve`
/// runs it, the person's editor pumping the session once a 60 Hz frame, and the agent's copy sending edits.</summary>
static class SessionAgentLatencyChecks
{
    [Check("agent-latency", Order = 96)]
    static void Latency()
    {
        string dir = KernelChecks.Meadow("agent-latency-server");
        using var cert = SessionCertificate.LoadOrMake(dir);
        using var server = new SessionServer(Kernel.Kernel.Open(dir)) { Invites = new SessionInvites(dir, SessionCertificate.Pin(cert)) };
        using var listener = new SessionListener(new IPEndPoint(IPAddress.Loopback, 0), cert);
        string address = "127.0.0.1:" + listener.Port.ToString(CultureInfo.InvariantCulture);
        string youToken = server.Invites.Make(Role.Owner, "you"), toolToken = server.Invites.Make(Role.Agent, "voice");

        bool stop = false;
        var serving = new Thread(() =>
        {
            // as `kettle serve`: take in whoever dials, pump, and when there was nothing wait for a line to land
            while (!Volatile.Read(ref stop))
            {
                IWire w;
                while ((w = listener.Accept()) != null) server.Connect(w);
                if (server.Pump() == 0) StreamWire.Arrived.WaitOne(5);
            }
        }) { IsBackground = true, Name = "serve" };
        serving.Start();

        using var you = new SessionClient(Kernel.Kernel.Open(KernelChecks.Meadow("agent-latency-you")), SessionDial.Connect(address, youToken), "you", Role.Owner, null, youToken);
        using var tool = new SessionClient(Kernel.Kernel.Open(KernelChecks.Meadow("agent-latency-tool")), SessionDial.Connect(address, toolToken), "voice", Role.Agent, null, toolToken);
        var clock = Stopwatch.StartNew();
        while (!(you.Welcomed && tool.Welcomed) && clock.Elapsed.TotalSeconds < 20) { you.Pump(); tool.Pump(); Thread.Sleep(2); }
        Expect.That(you.Welcomed && tool.Welcomed, "both welcomed");

        string probeToken = server.Invites.Make(Role.Viewer, "probe");
        using var probe = new SessionClient(Kernel.Kernel.Open(KernelChecks.Meadow("agent-latency-probe")), SessionDial.Connect(address, probeToken), "probe", Role.Viewer, null, probeToken);
        while (!probe.Welcomed && clock.Elapsed.TotalSeconds < 30) { probe.Pump(); Thread.Sleep(2); }
        Expect.That(probe.Welcomed, "the probe welcomed");

        // warm up (the first edit through each piece compiles its code): five edits before the measured ones
        var oak = you.Kernel.Scene.FindPath("World/Oak").Id;
        static float X(SessionClient c, ObjectId id) => c.Kernel.Scene.Get(id).Components.First(c => c.Type == "Transform").Get("localPosition") is { } p && p.TryVector3(out var v) ? v.X : float.NaN;
        for (int w = 0; w < 5; w++)
        {
            Expect.That(tool.Run($"set World/Oak.Transform.localPosition ({-100 - w}, 0, 0)", Who.Agent).Ok, "a warm-up edit");
            tool.Pump();
            var t0 = Stopwatch.StartNew();
            while ((X(you, oak) != -100 - w || X(probe, oak) != -100 - w) && t0.Elapsed.TotalSeconds < 10) { you.Pump(); probe.Pump(); tool.Pump(); Thread.Sleep(1); }
        }

        // what earlier checks left in this process is collected now, not in the middle of the measured edits
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();

        // the person's editor: one session pump a frame, at 60 Hz; it notes the frame each of the tool's edits showed in.
        // A probe pumps without rest beside it: when each edit reached a copy at all (the transport alone).
        const double FrameMs = 1000.0 / 60;
        const int Edits = 60;
        var sentAt = new long[Edits];
        var arrivedAt = new long[Edits];
        var seenFrame = new long[Edits];
        var sentFrame = new long[Edits];
        long frame = 0;
        int sent = -1;
        var frames = new Thread(() =>
        {
            var t = Stopwatch.StartNew();
            int seen = -1;
            while (seen < Edits - 1 && t.Elapsed.TotalSeconds < 60)
            {
                long f = Interlocked.Increment(ref frame);
                you.Pump();
                // the Oak's x is the number of the last edit that reached this copy
                float x = X(you, oak);
                for (int i = seen + 1; x >= 0 && i <= Math.Min((int)x, Volatile.Read(ref sent)); i++) { seenFrame[i] = f; seen = i; }
                double next = f * FrameMs;
                while (t.Elapsed.TotalMilliseconds < next) Thread.Sleep(Math.Max(0, (int)(next - t.Elapsed.TotalMilliseconds) - 1));
            }
        }) { IsBackground = true, Name = "your frames" };
        var probing = new Thread(() =>
        {
            var t = Stopwatch.StartNew();
            int seen = -1;
            while (seen < Edits - 1 && t.Elapsed.TotalSeconds < 60)
            {
                probe.Pump();
                float x = X(probe, oak);
                long now = Stopwatch.GetTimestamp();
                for (int i = seen + 1; x >= 0 && i <= Math.Min((int)x, Volatile.Read(ref sent)); i++) { arrivedAt[i] = now; seen = i; }
                Thread.SpinWait(50);
            }
        }) { IsBackground = true, Name = "probe" };
        frames.Start(); probing.Start();

        // the tool: an edit at an odd moment every few frames, as a voice tool's would come
        var rng = new Random(7);
        for (int i = 0; i < Edits; i++)
        {
            Thread.Sleep(20 + rng.Next(30));
            sentFrame[i] = Volatile.Read(ref frame);
            sentAt[i] = Stopwatch.GetTimestamp();
            var a = tool.Run($"set World/Oak.Transform.localPosition ({i}, 0, 0)", Who.Agent);
            Expect.That(a.Ok, "the tool's edit: " + a.Text);
            Volatile.Write(ref sent, i);
            tool.Pump();
        }
        frames.Join(); probing.Join();
        Volatile.Write(ref stop, true);
        serving.Join();

        Expect.That(seenFrame.All(f => f > 0) && arrivedAt.All(t => t > 0), "every edit reached the person's editor and the probe");
        // frames after the one it was sent in: 1 is "on the person's next frame"; 2 when it reached the copy just after
        // that frame's pump (the transport below says how long that window is)
        var late = Enumerable.Range(0, Edits).Select(i => seenFrame[i] - sentFrame[i]).OrderBy(x => x).ToList();
        var ms = Enumerable.Range(0, Edits).Select(i => (arrivedAt[i] - sentAt[i]) * 1000.0 / Stopwatch.Frequency).OrderBy(x => x).ToList();
        long median = late[Edits / 2], worst = late[^1];
        int next = late.Count(x => x <= 1);
        double msMedian = ms[Edits / 2], ms95 = ms[(int)(Edits * 0.95)], msWorst = ms[^1];
        Expect.That(median <= 1, $"most of the tool's edits show on the person's next frame (median {median} frames)");
        // the budget: the next frame, or the one after when it lands just after a pump; CI stalls get one frame more
        // one stall of the whole process (a full suite's collection) may hold one edit longer, never past 10 frames
        string byEdit = string.Join(" ", Enumerable.Range(0, Edits).Select(i => seenFrame[i] - sentFrame[i]));
        Expect.That(late[^2] <= 3, $"every edit but at most one within three frames (by edit: {byEdit})");
        Expect.That(worst <= 10, $"and none past ten (the worst {worst}; by edit: {byEdit})");
        Expect.That(ms95 < FrameMs / 2, $"the transport takes well under a frame (95% within {ms95:0.0} ms; median {msMedian:0.0}, worst {msWorst:0.0})");
        Note.Add(FormattableString.Invariant($"{Edits} edits from an attached tool over TLS: {next} on the person's next 60 Hz frame, the worst {worst} frames; ") +
                 FormattableString.Invariant($"tool to another copy {msMedian:0.0} ms median, {ms95:0.0} ms at 95%, {msWorst:0.0} ms worst (a `kettle serve` loop)"));
    }
}
