using System.Diagnostics;
using System.Globalization;
using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>The session server's cost with a scene the size of Bards' Overworld running (21,000 objects): two
/// editors and an agent present every frame (camera and pointer), drag an object, set fields and place things, for
/// ten seconds at 60 frames a second. The server's frame (one pump) is timed and its allocations counted: a frame with
/// nothing to say allocates nothing; one with messages costs well under a frame. A late joiner's catch-up (the whole
/// scene) is timed and weighed too.</summary>
static class SessionScaleChecks
{
    const int Objects = 21_000, Fps = 60, Seconds = 10;

    [Check("live-sessions-scale", Order = 19)]
    static void Scale()
    {
        string serverDir = KernelChecks.Meadow("scale-server");
        const string scenePath = "scenes/meadow.scene.json";
        // 21 fields of 1,000 stones each, beside the meadow's own objects
        var scene = SceneFormat.Load(Path.Combine(serverDir, scenePath));
        var rnd = new Random(7);
        for (int f = 0; f < Objects / 1000; f++)
        {
            var field = new ObjectData { Id = ObjectId.New(), Name = "Field " + f };
            field.Components.Add(Transform(new(f * 40, 0, 0)));
            scene.Insert(field, -1);
            for (int i = 0; i < 1000; i++)
            {
                var o = new ObjectData { Id = ObjectId.New(), Name = "Stone " + i, Parent = field.Id };
                o.Components.Add(Transform(new(rnd.NextSingle() * 40, 0, rnd.NextSingle() * 40)));
                var shape = new ComponentData { Id = ObjectId.New(), Type = "Shape" };
                shape.Set("mesh", Value.Of("sphere"));
                o.Components.Add(shape);
                scene.Insert(o, -1);
            }
        }
        SceneFormat.Save(scene, Path.Combine(serverDir, scenePath));
        string sceneText = File.ReadAllText(Path.Combine(serverDir, scenePath));
        var server = new SessionServer(Kernel.Kernel.Open(serverDir));
        var people = new List<SessionClient>();
        var meters = new Dictionary<string, MeteredWire>();
        var clock = Stopwatch.StartNew();
        try
        {
            SessionClient Join(string name, Role role)
            {
                string dir = Paths.Scratch("scale-" + name);
                KernelChecks.CopyMeadow(dir);
                File.WriteAllText(Path.Combine(dir, scenePath), sceneText);
                var (a, b) = MemoryWire.Pair();
                server.Connect(b);
                var w = new MeteredWire(a);
                meters[name] = w;
                var c = new SessionClient(Kernel.Kernel.Open(dir), w, name, role, role == Role.Agent ? new[] { "scenes" } : null);
                people.Add(c);
                Settle();
                Expect.That(c.Welcomed, name + " is welcomed");
                return c;
            }
            void Settle()
            {
                for (int round = 0; round < 10_000; round++)
                {
                    int n = server.Pump();
                    foreach (var c in people) n += c.Pump();
                    if (n == 0) return;
                }
                throw new CheckFailed("the session never settled");
            }
            var ada = Join("ada", Role.Editor);
            var bo = Join("bo", Role.Editor);
            var bot = Join("bot", Role.Agent);
            Expect.Equal(Objects + 0, server.Kernel.Scene.Objects.Count(o => o.Name.StartsWith("Stone ", StringComparison.Ordinal)), "stones the server holds");
            foreach (var c in people) c.PresenceEveryMs = 0;   // every frame's presence goes: the most a person can send

            var stones = server.Kernel.Scene.Objects.Where(o => o.Name.StartsWith("Stone ", StringComparison.Ordinal)).Select(o => o.Id).ToArray();
            int frame = 0, placed = 0;
            long[] ticks = null, bytes = null;
            bool[] busy = null;
            void Frames(int count)
            {
                for (int f = 0; f < count; f++, frame++)
                {
                    float t = frame / (float)Fps;
                    // everyone's camera and pointer move every frame
                    foreach (var c in people)
                        c.Present(camera: Value.Array(Value.Of(MathF.Cos(t)), Value.Of(10), Value.Of(MathF.Sin(t))), pointer: Value.Array(Value.Of(t), Value.Of(0), Value.Of(-t)));
                    // ada drags a stone (an edit every 6 frames, as a drag sends), bo tunes a field twice a second,
                    // the agent places a stone each second
                    if (frame % 6 == 0) Run(ada, $"set #{stones[frame / 6 % stones.Length]}.Transform.localPosition ({t:0.###}, 0, 1)");
                    if (frame % 30 == 0) Run(bo, $"set #{stones[(frame * 7919) % stones.Length]}.Shape.color #{(frame * 2654435761u) & 0xFFFFFF:X6}");
                    if (frame % 60 == 0) Run(bot, $"create \"Placed {placed++}\" with Transform localPosition=({frame % 40}, 0, 2) Shape mesh=cube");
                    foreach (var c in people) c.Pump();
                    long t0 = Stopwatch.GetTimestamp(), b0 = GC.GetAllocatedBytesForCurrentThread();
                    int n = server.Pump();
                    long dt = Stopwatch.GetTimestamp() - t0, db = GC.GetAllocatedBytesForCurrentThread() - b0;
                    if (ticks != null) { ticks[f] = dt; bytes[f] = db; busy[f] = n > 0; }
                    foreach (var c in people) c.Pump();
                }
            }
            static void Run(SessionClient c, string line)
            {
                var a = c.Run(line, Who.Check);
                if (!a.Ok) throw new CheckFailed($"{c.Name}: `{line}` was refused: {a.Text}");
            }
            Frames(2 * Fps);   // warm
            Settle();
            const int Measured = Seconds * Fps;
            ticks = new long[Measured]; bytes = new long[Measured]; busy = new bool[Measured];
            frame = 0;
            // a frame with nothing to say, first: the server's frame with no messages
            long q0 = GC.GetAllocatedBytesForCurrentThread(), qt = Stopwatch.GetTimestamp();
            for (int i = 0; i < Measured; i++) server.Pump();
            long quietBytes = GC.GetAllocatedBytesForCurrentThread() - q0;
            double quietUs = (Stopwatch.GetTimestamp() - qt) * 1e6 / Stopwatch.Frequency / Measured;
            var before = meters.ToDictionary(m => m.Key, m => (m.Value.Sent, m.Value.Received));
            Frames(Measured);
            Settle();
            Note.Add("each person a second (their messages' text, sent / received): " + string.Join("; ", meters.Select(m =>
                string.Create(CultureInfo.InvariantCulture, $"{m.Key} {(m.Value.Sent - before[m.Key].Sent) / 1024.0 / Seconds:0.0} / {(m.Value.Received - before[m.Key].Received) / 1024.0 / Seconds:0.0} KB"))));

            double us(long t) => t * 1e6 / Stopwatch.Frequency;
            var busyIdx = Enumerable.Range(0, Measured).Where(i => busy[i]).ToArray();
            double busyMean = busyIdx.Average(i => us(ticks[i])), busyMax = busyIdx.Max(i => us(ticks[i]));
            var sorted = busyIdx.Select(i => us(ticks[i])).OrderBy(x => x).ToArray();
            double p99 = sorted[(int)(sorted.Length * 0.99)];
            double busyBytes = busyIdx.Average(i => (double)bytes[i]);
            Note.Add(string.Create(CultureInfo.InvariantCulture,
                $"{server.Kernel.Scene.Count:N0} objects, 3 people presenting every frame, {server.Seq} edits: a quiet server frame {quietUs:0.0} µs and {quietBytes} B over {Measured}; " +
                $"a frame with messages {busyMean:0} µs (99th {p99:0}, at most {busyMax / 1000:0.0} ms), {busyBytes / 1024:0.0} KB allocated"));
            Expect.Equal(0L, quietBytes, $"a quiet server frame allocates nothing ({quietBytes} B over {Measured} frames)");
            Expect.That(busyMean < 2000, $"a server frame with messages takes {busyMean:0} µs on average (want under 2 ms with {Objects:N0} objects)");

            // everyone ends the same
            Settle();
            string truth = SceneFormat.Write(server.Kernel.Scene, server.Kernel.Workspace.Files.PathOf);
            foreach (var c in people)
                Expect.That(SceneFormat.Write(c.Kernel.Scene, c.Kernel.Workspace.Files.PathOf) == truth, $"{c.Name}'s scene is the server's");

            // a late joiner with nothing from this session: the whole scene in its welcome
            string cyDir = Paths.Scratch("scale-cy");
            KernelChecks.CopyMeadow(cyDir);
            File.WriteAllText(Path.Combine(cyDir, scenePath), sceneText);
            var (wa, wb) = MemoryWire.Pair();
            var meter = new MeteredWire(wa);
            long j0 = Stopwatch.GetTimestamp();
            server.Connect(wb);
            var cy = new SessionClient(Kernel.Kernel.Open(cyDir), meter, "cy", Role.Editor);
            people.Add(cy);
            Settle();
            double joinMs = (Stopwatch.GetTimestamp() - j0) * 1000.0 / Stopwatch.Frequency;
            Expect.That(cy.Welcomed && SceneFormat.Write(cy.Kernel.Scene, cy.Kernel.Workspace.Files.PathOf) == truth, "the late joiner catches up to the same scene");
            Expect.That(!cy.StartedElsewhere && meter.Received < 1 << 20, $"a late joiner whose copy is as the session started is sent the ops, not the scenes ({meter.Received / 1024} KB)");
            Note.Add(string.Create(CultureInfo.InvariantCulture, $"a late joiner catches up in {joinMs:0} ms, {meter.Received / 1024.0:0} KB to it (the {server.Seq} ops since the start)"));

            // one whose copy differs from the session's start (a stone moved and not committed): it asks for everything
            string deeDir = Paths.Scratch("scale-dee");
            KernelChecks.CopyMeadow(deeDir);
            File.WriteAllText(Path.Combine(deeDir, scenePath), sceneText.Replace("\"name\": \"Stone 0\"", "\"name\": \"Stone zero\""));
            var (da, db) = MemoryWire.Pair();
            var deeMeter = new MeteredWire(da);
            long d0 = Stopwatch.GetTimestamp();
            server.Connect(db);
            var dee = new SessionClient(Kernel.Kernel.Open(deeDir), deeMeter, "dee", Role.Editor);
            people.Add(dee);
            Settle();
            double deeMs = (Stopwatch.GetTimestamp() - d0) * 1000.0 / Stopwatch.Frequency;
            Expect.That(dee.Welcomed && dee.StartedElsewhere && server.FullWelcomes == 1, "a joiner whose copy differs is sent everything");
            Expect.That(SceneFormat.Write(dee.Kernel.Scene, dee.Kernel.Workspace.Files.PathOf) == truth, "and ends with the session's scene");
            Note.Add(string.Create(CultureInfo.InvariantCulture, $"one whose copy differs gets everything: {deeMs:0} ms, {deeMeter.Received / 1024.0:0} KB"));
        }
        finally
        {
            foreach (var c in people) { c.Kernel.Dispose(); c.Dispose(); }
            server.Kernel.Dispose();
            server.Dispose();
        }
    }

    static ComponentData Transform(System.Numerics.Vector3 at)
    {
        var t = new ComponentData { Id = ObjectId.New(), Type = "Transform" };
        t.Set("localPosition", Value.Array(Value.Of(at.X), Value.Of(at.Y), Value.Of(at.Z)));
        return t;
    }

    /// <summary>A wire that weighs what goes through it (its messages' JSON text, a line each).</summary>
    sealed class MeteredWire(IWire inner) : IWire
    {
        public long Received, Sent;
        public void Send(Value message) { Sent += System.Text.Encoding.UTF8.GetByteCount(message.ToJson()) + 1; inner.Send(message); }
        public bool TryReceive(out Value message)
        {
            if (!inner.TryReceive(out message)) return false;
            Received += System.Text.Encoding.UTF8.GetByteCount(message.ToJson()) + 1;
            return true;
        }
        public bool Open => inner.Open;
        public void Dispose() => inner.Dispose();
    }
}
