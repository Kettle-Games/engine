using System.Numerics;
using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>Running or stopped in the kernel (LiveRun.cs): <c>stop</c> holds the scene as it starts (built from the
/// base, not ticking, base edits reach it); <c>play</c> runs it from the base; a run's live-only changes go at Stop.</summary>
static class LiveRunChecks
{
    static string Ok(Kernel.Kernel k, string line)
    {
        var a = k.Run(line, Who.Check);
        Expect.That(a.Ok, $"`{line}` was refused: {a.Text}");
        return a.Text;
    }

    [Check("run-and-stop", Order = 27)]
    static void RunAndStop()
    {
        string dir = Paths.Scratch("run-and-stop");
        KernelChecks.CopyMeadow(dir);
        using var k = Kernel.Kernel.Open(dir);
        var r = new Runtime { Deterministic = true };
        r.Types.Register(typeof(LiveChecks).Assembly);
        var live = new LiveBridge(k, r);
        live.Start();
        Expect.That(live.Running, "a kernel on its own runs from the start");
        Vector3 Where() { Expect.That(Value.ParseJson(Ok(k, "live Player.Transform.localPosition")).TryVector3(out var v), "a place"); return v; }
        var start = Where();
        var said = new List<(EntryKind kind, string label)>();
        k.Feed.Changed += e => said.Add((e.Kind, e.Label));

        // stopped: the scene as it starts, held (the Walker doesn't walk), and base edits reach it
        Ok(k, "now Player.Walker.speed 10");
        Ok(k, "stop");
        Expect.That(!live.Running && !r.Playing && live.RunSeconds == 0, "stop holds it");
        Expect.Equal("4", Ok(k, "live Player.Walker.speed"), "a run's live-only change is gone at Stop");
        for (int i = 0; i < 30; i++) r.Tick(1 / 60f);
        Expect.That(Vector3.Distance(Where(), start) < 1e-4f, $"stopped, nothing moves ({Where()} from {start})");
        Ok(k, "resume");
        r.Tick(1 / 60f);
        Expect.That(!r.Playing && Vector3.Distance(Where(), start) < 1e-4f, "resume doesn't run a stopped scene (Play does)");
        Ok(k, "set Player.Walker.speed 6");
        Expect.Equal("6", Ok(k, "live Player.Walker.speed"), "stopped, an edit to the base reaches the held scene");

        // play: from the base, running
        Ok(k, "play");
        Expect.That(live.Running && r.Playing && !r.Paused, "play runs it");
        Expect.Equal("6", Ok(k, "live Player.Walker.speed"), "from the base as it is now");
        for (int i = 0; i < 30; i++) r.Tick(1 / 60f);
        Expect.That(Vector3.Distance(Where(), start) > 0.1f, "running, the Walker walks");
        Expect.That(Math.Abs(live.RunSeconds - 0.5) < 0.05, $"the run's time: {live.RunSeconds:0.00} s");
        Ok(k, "pause");
        for (int i = 0; i < 30; i++) r.Tick(1 / 60f);
        Expect.That(Math.Abs(live.RunSeconds - 0.5) < 0.05, "a pause doesn't count");
        Ok(k, "stop");
        Expect.That(Vector3.Distance(Where(), start) < 1e-4f, "Stop puts it back where it starts");
        Expect.That(said.Contains((EntryKind.Playback, "play")) && said.Contains((EntryKind.Playback, "stop")),
            "play and stop are told as playback, not undoable edits");
        Note.Add("stop holds the scene at its start; play runs it from the base; live-only changes end at Stop");
    }
}
