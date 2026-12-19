using System.Net.Sockets;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Milestone 4: Tracy. Off, zones cost a branch; on, a frame of game and renderer zones, plots and a frame
/// mark allocates nothing, and the client listens for Tracy's viewer.</summary>
static class ProfilerChecks
{
    static readonly Zone checkZone = Profiler.Zone("check zone");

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
