using System.Net.Sockets;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Milestone 4: Tracy. Off, zones cost a branch; on, a frame of game and renderer zones, plots and a frame
/// mark allocates nothing, and the client listens for Tracy's viewer.</summary>
static class ProfilerChecks
{
    static readonly Zone checkZone = Profiler.Zone("check zone");

    /// <summary>A headless profile (the player's --stats): zones, systems and script types timed in the process, with
    /// the bytes they allocate, and nothing allocated a frame by the timing itself.</summary>
    [Check("profiler-stats", Order = 999)]
    static void Stats()
    {
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        r.Types.Register<Spinner>();
        r.Types.Register<StatsAllocator>();
        Kettle.Audio.AudioModule.Register(r, Paths.Scratch("profiler-stats"), offline: true);
        var data = SceneFormat.Read(PostChecks.Valley(true), "valley");
        var o = new ObjectData { Id = ObjectId.New(), Name = "Spinning" };
        o.Components.Add(new ComponentData { Id = ObjectId.New(), Type = "Transform" });
        o.Components.Add(new ComponentData { Id = ObjectId.New(), Type = "Spinner" });
        data.Insert(o, -1);
        for (int i = 0; i < 2; i++)
        {
            var a = new ObjectData { Id = ObjectId.New(), Name = "Allocating " + i };
            a.Components.Add(new ComponentData { Id = ObjectId.New(), Type = "Transform" });
            a.Components.Add(new ComponentData { Id = ObjectId.New(), Type = "StatsAllocator" });
            data.Insert(a, -1);
        }
        var scene = r.Load(data, "valley");
        using var rr = RenderChecks.NewRenderer(320, 180);
        void Frames(int n)
        {
            for (int i = 0; i < n; i++)
            {
                using (checkZone.Begin()) r.Tick(1 / 60.0);
                rr.Render(scene);
                Profiler.Frame();
            }
            rr.Device.WaitIdle();
        }
        try
        {
            Profiler.StartStats();
            Frames(5);
            Profiler.ResetStats();
            StatsAllocator.On = false;
            long before = GC.GetAllocatedBytesForCurrentThread();
            Frames(10);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            string report = Profiler.StatsReport("check");
            Expect.Equal(0L, bytes, "bytes over 10 frames with zones timed in the process");
            // a script type's bytes and calls: two objects, each allocating about 1 KB a frame, inside LateUpdate's
            StatsAllocator.On = true;
            Profiler.ResetStats();
            Frames(10);
            string allocating = Profiler.StatsReport("allocating");
            double Column(string zone, int column) =>
                double.Parse(allocating.Split('\n').First(l => l.StartsWith("  " + zone + " ")).Split(' ', StringSplitOptions.RemoveEmptyEntries)[^column],
                    System.Globalization.CultureInfo.InvariantCulture);
            double typeBytes = Column("script StatsAllocator.LateUpdate", 1), lateBytes = Column("LateUpdate", 1);
            Expect.Equal(2.0, Column("script StatsAllocator.LateUpdate", 2), "calls a frame of the two allocating objects\n" + allocating);
            Expect.That(typeBytes >= 2048 && typeBytes < 2400, $"the type's bytes a frame ({typeBytes}) are its two arrays\n{allocating}");
            Expect.That(lateBytes >= typeBytes, $"LateUpdate's bytes ({lateBytes}) hold its scripts' ({typeBytes})\n{allocating}");
            foreach (var zone in new[] { "check zone", "game frame", "Update", "AudioSystem frame end", "script Spinner.Update", "render prepare" })
                Expect.That(report.Contains("  " + zone + " "), $"the report times \"{zone}\":\n{report}");
            Expect.That(report.StartsWith("stats: check: 10 frames"), "the report counts the window's frames: " + report.Split('\n')[0]);
            Note.Add(report.Split('\n')[0]);
        }
        finally { Profiler.StopStats(); }
    }

    // last: Tracy's native client opens its listening socket (8086) without close-on-exec, so a process started after
    // it (an MSBuild node another check starts, which outlives the run) would keep the port and fail the next run's check
    [Check("profiler", Order = 1000)]
    static void Tracy()
    {
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(true), "valley"), "valley");
        using var rr = RenderChecks.NewRenderer(320, 180);
        rr.Quality = RenderQuality.High;

        void Frames(int n)
        {
            for (int i = 0; i < n; i++)
            {
                using (checkZone.Begin()) r.Tick(1 / 60.0);
                rr.Render(scene);
                Profiler.Frame();
            }
            rr.Device.WaitIdle();
        }
        Frames(5);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Frames(10);
        Expect.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before, "bytes over 10 frames with the profiler off");

        if (!Profiler.Start(out string why)) { Note.Add($"Tracy isn't available here ({why}); off costs nothing"); return; }
        Expect.That(Profiler.Enabled, "on after Start");
        Frames(5);
        before = GC.GetAllocatedBytesForCurrentThread();
        Frames(10);
        Expect.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before, "bytes over 10 frames with Tracy on");
        Expect.That(!Profiler.Connected, "no viewer connected in a check");
        bool listening;
        try
        {
            using var c = new TcpClient();
            listening = c.ConnectAsync("127.0.0.1", 8086).Wait(2000) && c.Connected;
        }
        catch (Exception) { listening = false; }
        Expect.That(listening, "Tracy's client listens on port 8086 for the viewer");
        Note.Add("off: 0 B; on: game, pass and frame zones, plots and frame marks with 0 B a frame; listening on 8086");
    }
}

/// <summary>Allocates a kilobyte each LateUpdate while <see cref="On"/>, for profiler-stats.</summary>
public sealed class StatsAllocator : Behaviour
{
    public static bool On;
    public static byte[] last;
    protected override void LateUpdate() { if (On) last = new byte[1000]; }
}
