using System.Diagnostics;
using System.Numerics;
using Kettle.Net;

namespace Kettle.Checks;

/// <summary>Predicted movement on a bad network (100 ms round trip, 5% loss, jitter): a host and two players, each with
/// a host-moved runner. The owner moves at once, the host follows its inputs, and everyone ends in the same place; a
/// shove only the host knows about is corrected on the owner; nothing allocates.</summary>
static class NetPredictChecks
{
    const string RunnerPrefab = """
    {"kettle": "scene", "version": 2, "name": "Runner", "objects": [
      {"$id": "72756e0000000001", "name": "Runner", "components": [
        {"$type": "Transform", "$id": "72756e0100000001"},
        {"$type": "NetworkObject", "$id": "72756e0100000002"},
        {"$type": "NetworkTransform", "$id": "72756e0100000003", "ownerAuthority": false},
        {"$type": "Runner", "$id": "72756e0100000004"}
      ]}
    ]}
    """;

    public struct RunInput { public Vector3 Move; public byte Jump; }

    /// <summary>Runs at 4 m/s on the ground (y = 0) and jumps.</summary>
    public sealed class Runner : PredictedMovement<RunInput>
    {
        internal RunInput want;     // the owner's stick, set by the check
        internal Vector3 shove;     // the host only: something the owner can't predict
        protected override RunInput ReadInput() => want;
        protected override void Simulate(in RunInput input, float dt)
        {
            var p = transform.position;
            var v = Velocity;
            v.X = input.Move.X * 4; v.Z = input.Move.Z * 4;
            if (input.Jump != 0 && p.Y <= 0) v.Y = 5;
            v.Y -= 9.8f * dt;
            p += v * dt + shove;
            shove = default;
            if (p.Y < 0) { p.Y = 0; v.Y = 0; }
            transform.position = p;
            Velocity = v;
        }
    }

    [Check("net-predict", Order = 75)]
    static void Predict()
    {
        var machines = Enumerable.Range(0, 3).Select(_ => NetChecks.Machine()).ToArray();
        var sessions = machines.Select(m => m.net).ToArray();
        var host = sessions[0];
        var transports = new SimulatedTransport[3];
        for (int i = 0; i < 3; i++)
        {
            machines[i].r.Types.Register<Runner>();
            machines[i].r.FixedStep = machines[i].r.FrameStep;   // a fixed step every frame (at 1/50 s, one frame in six has none)
            sessions[i].Prefabs = p => p == "runner" ? SceneFormat.Read(RunnerPrefab, "runner") : null;
            sessions[i].PlayerPrefab = "runner";
            sessions[i].PlayerSpacing = new Vector3(0, 0, 3);
            transports[i] = new SimulatedTransport(new UdpTransport(), new NetSimulation { LatencyMs = 50, Loss = 0.05, JitterMs = 10, Seed = 21 + i });
        }
        void Frame() { foreach (var m in machines) m.r.Step(); Thread.Sleep(15); }
        bool Until(Func<bool> done, double seconds = 10)
        {
            var sw = Stopwatch.StartNew();
            while (!done() && sw.Elapsed.TotalSeconds < seconds) Frame();
            return done();
        }
        Runner On(int m, Runner r) => sessions[m].Objects[r.NetworkObject.netId].entity.GetComponent<Runner>();
        bool Same(Runner r) => Enumerable.Range(0, 3).All(m => Vector3.Distance(On(m, r).transform.position, r.transform.position) < 1e-4f);
        string Where(Runner r) => string.Join(" / ", Enumerable.Range(0, 3).Select(m => $"{m}: {On(m, r).transform.position}"));
        try
        {
            Expect.That(host.Host(0, "127.0.0.1", via: transports[0]), "hosts: " + host.Ended);
            for (int i = 1; i < 3; i++)
            {
                Expect.That(sessions[i].Join("127.0.0.1", host.Port, transports[i]), "player joins");
                Expect.That(Until(() => sessions[i].IsConnected && sessions[i].Synced), $"player {i} joined: {sessions[i].Ended}");
            }
            Expect.That(Until(() => sessions.All(s => s.Objects.Values.Count(o => o.prefab == "runner") == 3)), "everyone sees three runners");
            var mine = NetChecks.Own(sessions[1]).entity.GetComponent<Runner>();
            Frame(); Frame();
            Expect.That(Same(mine), "everyone starts in one place: " + Where(mine));

            // the owner moves on the first frame; the host's copy waits for the input to arrive
            var start = mine.transform.position;
            mine.want = new RunInput { Move = new Vector3(1, 0, 0) };
            Frame();
            Expect.That(mine.transform.position.X > start.X + 0.03f, $"the owner moves at once ({mine.transform.position.X - start.X:F3} m)");
            Expect.Equal(start.X, On(0, mine).transform.position.X, "the host's copy hasn't heard yet");

            // a run, a jump and a turn, then a stop: everyone ends exactly where the owner did
            for (int f = 0; f < 90; f++)
            {
                if (f == 20) mine.want.Jump = 1;
                if (f == 21) mine.want.Jump = 0;
                if (f == 50) mine.want.Move = new Vector3(0, 0, 1);
                Frame();
            }
            Expect.That(mine.Acknowledged > 0 && mine.Tick - mine.Acknowledged < 30, $"the host confirms the owner's steps as they come ({mine.Acknowledged} of {mine.Tick})");
            mine.want = default;
            Expect.That(Until(() => Same(mine)), "every machine sees the runner where its owner stopped: " + Where(mine));
            var end = mine.transform.position;
            Expect.That(end.X > start.X + 2 && end.Z > start.Z + 1 && MathF.Abs(end.Y) < 1e-5f, $"it ran, turned and landed: {start} → {end}");
            int guessed = On(0, mine).Guessed, quiet = mine.Corrections;
            Expect.That(quiet <= guessed + 1, $"the owner corrected only for inputs lost for good ({quiet} corrections, {guessed} guessed)");

            // a shove only the host knows about: the owner takes the host's word for it
            On(0, mine).shove = new Vector3(0, 0, 1.5f);
            Expect.That(Until(() => mine.Corrections > quiet && Same(mine)), "the owner took the host's shove: " + Where(mine));
            Expect.That(MathF.Abs(mine.transform.position.Z - (end.Z + 1.5f)) < 1e-3f, $"and stands where the host put it ({mine.transform.position.Z:F3} m)");

            // the host's own runner needs no prediction: it moves at once and the players see it
            var hosts = NetChecks.Own(host).entity.GetComponent<Runner>();
            var hostStart = hosts.transform.position;
            hosts.want = new RunInput { Move = new Vector3(-1, 0, 0) };
            Frame();
            Expect.That(hosts.transform.position.X < hostStart.X - 0.03f, "the host's own runner moves at once");
            for (int f = 0; f < 20; f++) Frame();
            hosts.want = default;
            Expect.That(Until(() => Same(hosts)), "and the players see it stop: " + Where(hosts));

            // running over the simulated network allocates nothing
            mine.want = new RunInput { Move = new Vector3(1, 0, 0) };
            for (int f = 0; f < 60; f++) { foreach (var m in machines) m.r.Step(); Thread.Sleep(4); }   // warm, at the pace measured
            NetAllocations.Reset();
            NetAllocations.On = true;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int f = 0; f < 60; f++) { foreach (var m in machines) m.r.Step(); Thread.Sleep(4); }
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            NetAllocations.On = false;
            string where = $"{NetAllocations.Describe()}, the rest (prediction's own sends, the game) {bytes - NetAllocations.Total} B";
            // nothing: prediction, the simulated network (its buffers made up front) and LiteNetLib (its packet pool filled
            // up front, see UdpTransport.FillPacketPool); if anything does, the message says which part
            Expect.Equal(0L, bytes, $"predicted running allocates nothing over 60 frames for three machines ({where})");
            mine.want = default;
            Expect.That(Until(() => Same(mine)), "and ends in one place again: " + Where(mine));
            Note.Add($"owner moves on its first frame over a 100 ms round trip with 5% loss; {mine.Tick} steps, {mine.Corrections} corrections ({guessed} inputs lost for good, 1 shove); everyone ends within 0.1 mm; {bytes / 60} B a frame");
        }
        finally
        {
            NetAllocations.On = false;
            for (int i = 2; i >= 0; i--) sessions[i].Shutdown();
        }
    }
}
