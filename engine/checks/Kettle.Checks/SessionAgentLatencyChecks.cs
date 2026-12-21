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
        using var serverKernel = Kernel.Kernel.Open(dir);
        using var server = new SessionServer(serverKernel) { Invites = new SessionInvites(dir, SessionCertificate.Pin(cert)) };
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

        using var youKernel = Kernel.Kernel.Open(KernelChecks.Meadow("agent-latency-you"));
        using var you = new SessionClient(youKernel, SessionDial.Connect(address, youToken), "you", Role.Owner, null, youToken);
        using var toolKernel = Kernel.Kernel.Open(KernelChecks.Meadow("agent-latency-tool"));
        using var tool = new SessionClient(toolKernel, SessionDial.Connect(address, toolToken), "voice", Role.Agent, null, toolToken);
        var clock = Stopwatch.StartNew();
        while (!(you.Welcomed && tool.Welcomed) && clock.Elapsed.TotalSeconds < 20) { you.Pump(); tool.Pump(); Thread.Sleep(2); }
        Expect.That(you.Welcomed && tool.Welcomed, "both welcomed");

        string probeToken = server.Invites.Make(Role.Viewer, "probe");
        using var probeKernel = Kernel.Kernel.Open(KernelChecks.Meadow("agent-latency-probe"));
        using var probe = new SessionClient(probeKernel, SessionDial.Connect(address, probeToken), "probe", Role.Viewer, null, probeToken);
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
        double frameGap = 0;
        var frameAt = new long[1 << 14];   // when each of the person's frames began (Stopwatch ticks)   // the longest wait between two of the person's frames (a stall of that thread, not the transport)
        var frames = new Thread(() =>
        {
            var t = Stopwatch.StartNew();
            int seen = -1;
            double last = 0;
            while (seen < Edits - 1 && t.Elapsed.TotalSeconds < 60)
            {
                double began = t.Elapsed.TotalMilliseconds;
                if (last > 0) frameGap = Math.Max(frameGap, began - last);
                last = began;
                long f = Interlocked.Increment(ref frame);
                if (f < frameAt.Length) frameAt[f] = Stopwatch.GetTimestamp();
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
                Thread.Yield();   // ready at once, but a core the pieces it measures need is theirs first
            }
        }) { IsBackground = true, Name = "probe" };
        // the machine's own delay, measured beside the edits: a plain TLS stream over loopback between two threads, none
        // of the session's code on it, carrying a timestamped line every 4 ms. Idle, a fraction of a millisecond; on a
        // loaded CI runner, the CPU the socket and TLS work wait for. An edit takes two such hops (tool to server, server
        // to the person), and the budget allows what they cost here beyond what they cost idle (none on an idle machine)
        var wakes = new List<double>();
        var pipeListener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        pipeListener.Start();
        var pipeClient = new System.Net.Sockets.TcpClient();
        var connecting = pipeClient.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)pipeListener.LocalEndpoint).Port);
        var pipeServer = pipeListener.AcceptTcpClient();
        connecting.Wait();
        pipeClient.NoDelay = pipeServer.NoDelay = true;
        var serverSsl = new System.Net.Security.SslStream(pipeServer.GetStream());
        var clientSsl = new System.Net.Security.SslStream(pipeClient.GetStream(), false, (_, _, _, _) => true);
        var handshake = serverSsl.AuthenticateAsServerAsync(cert);
        clientSsl.AuthenticateAsClient("kettle");
        handshake.Wait();
        var waker = new Thread(() =>
        {
            using var reader = new StreamReader(serverSsl);
            try
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                    lock (wakes) wakes.Add((Stopwatch.GetTimestamp() - long.Parse(line, CultureInfo.InvariantCulture)) * 1000.0 / Stopwatch.Frequency);
            }
            catch (IOException) { }
        }) { IsBackground = true, Name = "pipe baseline" };
        var ringer = new Thread(() =>
        {
            try
            {
                while (!Volatile.Read(ref stop) && Volatile.Read(ref sent) < Edits - 1)
                {
                    Thread.Sleep(4);
                    var bytes = System.Text.Encoding.ASCII.GetBytes(Stopwatch.GetTimestamp().ToString(CultureInfo.InvariantCulture) + "\n");
                    clientSsl.Write(bytes); clientSsl.Flush();
                }
            }
            catch (IOException) { }
            clientSsl.Dispose(); pipeClient.Dispose();
        }) { IsBackground = true, Name = "pipe writer" };
        frames.Start(); probing.Start(); waker.Start(); ringer.Start();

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
        frames.Join(); probing.Join(); ringer.Join(); waker.Join();
        serverSsl.Dispose(); pipeServer.Dispose(); pipeListener.Stop();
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
        List<double> wk; lock (wakes) wk = wakes.OrderBy(x => x).ToList();
        Expect.That(wk.Count >= 20, $"the TLS baseline ran ({wk.Count} samples)");
        double wakeMedian = wk[wk.Count / 2], wake95 = wk[(int)(wk.Count * 0.95)];
        // the machine's share: an edit waits for the CPU at four hand-offs (the tool's write, the server's reader, its
        // loop, the copy's reader), twice a bare hop's two; beyond the 2 ms that takes on an idle machine
        double slackMs = Math.Max(0, 4 * wake95 - 2), slackMedianMs = Math.Max(0, 4 * wakeMedian - 2);
        long slack = (long)Math.Round(slackMs / FrameMs), slackMedian = (long)Math.Round(slackMedianMs / FrameMs);   // whole frames: a fraction of one is none
        // by edit, frames late; a late one also says when the probe had it (the transport) in ms
        string byEdit = string.Join(" ", Enumerable.Range(0, Edits).Select(i => seenFrame[i] - sentFrame[i] is var n && n > 3
            ? FormattableString.Invariant($"{n}(probe {(arrivedAt[i] - sentAt[i]) * 1000.0 / Stopwatch.Frequency:0.0} ms)") : n.ToString(CultureInfo.InvariantCulture)));
        string load = FormattableString.Invariant($"a bare TLS hop here takes {wakeMedian:0.00} ms (median), {wake95:0.00} ms at 95%: {slack} frame(s), {slackMs:0.0} ms of slack; the person's longest frame gap {frameGap:0.0} ms");
        Expect.That(median <= 1 + slackMedian, $"most of the tool's edits show on the person's next frame (median {median} frames; {load})");
        // the next frame, or the one after when it lands just after a pump; one stall of the whole process may hold one
        // edit longer, never past ten
        // judged from when the edit had arrived (the probe's time), by the person's own frames: how many began before
        // the one that showed it, and how long after arriving that one began, in 60 Hz frames; the smaller of the two
        // (at least 1: the next frame). A loaded runner upsets either count alone, never both: on macOS CI the frame
        // thread's sleep overran by up to 130 ms (few frames, a long time), then it ran frames back to back to catch up
        // while the session's reader thread was a moment behind (many frames, no time). Kettle's own delay raises both
        long FirstFrameAfter(long at)
        {
            long n = Math.Min(Volatile.Read(ref frame), frameAt.Length - 1);
            for (long f = 1; f <= n; f++) if (frameAt[f] >= at) return f;
            return n;
        }
        long Waited(int i)
        {
            long f = Math.Min(seenFrame[i], frameAt.Length - 1);
            long byCount = f - FirstFrameAfter(arrivedAt[i]) + 1;
            long byTime = (long)Math.Ceiling((frameAt[f] - arrivedAt[i]) * 1000.0 / Stopwatch.Frequency / FrameMs);
            return Math.Max(1, Math.Min(byCount, byTime));
        }
        var afterArrival = Enumerable.Range(0, Edits).Select(Waited).OrderBy(x => x).ToList();
        string byArrival = string.Join(" ", Enumerable.Range(0, Edits).Select(Waited));
        Expect.That(afterArrival[^2] <= 2 + slack, $"every edit but at most one shows within {2 + slack} of the person's frames once it has arrived ({load}; by edit: {byArrival}; from sending: {byEdit})");
        Expect.That(afterArrival[^1] <= 4 + slack, $"and none past {4 + slack} (the worst {afterArrival[^1]}; {load}; by edit: {byArrival}; from sending: {byEdit})");
        Expect.That(ms95 < FrameMs / 2 + slackMs, FormattableString.Invariant($"the transport takes well under a frame (95% within {ms95:0.0} ms, budget {FrameMs / 2 + slackMs:0.0}; median {msMedian:0.0}, worst {msWorst:0.0}; {load})"));
        Note.Add(FormattableString.Invariant($"{Edits} edits from an attached tool over TLS: {next} on the person's next 60 Hz frame, the worst {worst} frames ({afterArrival[^1]} after arriving); ") +
                 FormattableString.Invariant($"tool to another copy {msMedian:0.0} ms median, {ms95:0.0} ms at 95%, {msWorst:0.0} ms worst (a `kettle serve` loop); ") + load);
    }
}
