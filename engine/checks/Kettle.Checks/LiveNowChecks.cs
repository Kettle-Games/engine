using System.Numerics;
using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>Start and Now in the kernel: <c>now</c> changes only the running game (gone at Restart, not in History);
/// <c>keep</c> makes what's running the Start, for a field, an object's fields or a spawned object.</summary>
static class LiveNowChecks
{
    static string Ok(Kernel.Kernel k, string line)
    {
        var a = k.Run(line, Who.Check);
        Expect.That(a.Ok, $"`{line}` was refused: {a.Text}");
        return a.Text;
    }

    static Vector3 V(string json) { Expect.That(Value.ParseJson(json).TryVector3(out var v), json + " isn't a vector"); return v; }

    [Check("start-and-now", Order = 27)]
    static void StartAndNow()
    {
        string dir = Paths.Scratch("start-and-now");
        KernelChecks.CopyMeadow(dir);
        using var k = Kernel.Kernel.Open(dir);
        var r = new Runtime { Deterministic = true };
        r.Types.Register(typeof(LiveChecks).Assembly);
        var live = new LiveBridge(k, r);
        live.Start();
        var player = k.Scene.FindPath("Player");
        var walker = player.GetComponent("Walker");

        // now: the running game only
        int undo = k.History.UndoStack.Count;
        Ok(k, "now Player.Walker.speed 10");
        Expect.Equal("10", Ok(k, "live Player.Walker.speed"), "now changes the running game");
        Expect.Equal("4", Ok(k, "get Player.Walker.speed"), "and not the Start");
        Expect.Equal(undo, k.History.UndoStack.Count, "nor History");
        Expect.That(live.NowEdits.Has(live.Active, player.Id, walker.Id, "speed") && live.NowEdits.Count(live.Active, player.Id) == 1, "it's counted as a change for now");
        Expect.That(!k.Run("now Player.Walker.nothing 1", Who.Check).Ok, "a field that isn't there is refused");

        // keep a field: the running value becomes the Start (one undoable step)
        Ok(k, "keep Player.Walker.speed");
        Expect.Equal("10", Ok(k, "get Player.Walker.speed"), "keep makes it the Start");
        Expect.Equal(undo + 1, k.History.UndoStack.Count, "as one step in History");
        Expect.Equal(0, live.NowEdits.Count(live.Active, player.Id), "and it's no longer a change for now");
        Ok(k, "undo");
        Expect.Equal("4", Ok(k, "get Player.Walker.speed"), "undo takes it back");

        // keep an object: every value the game moved, as one step
        r.Step(30);
        var now = V(Ok(k, "live Player.Transform.localPosition"));
        Expect.That(now.Z > 0.5f, $"the player walked ({now})");
        Ok(k, "keep Player");
        Expect.That(Vector3.Distance(V(Ok(k, "get Player.Transform.localPosition")), now) < 1e-3f, "keep Player: where it is now is where it starts");
        Expect.That(k.History.UndoStack[^1].Label.StartsWith("keep Player as start", StringComparison.Ordinal), "one step: " + k.History.UndoStack[^1].Label);
        Expect.That(Ok(k, "keep Player").Contains("as it starts"), "nothing left to keep");

        // Restart drops changes for now
        Ok(k, "now Player.Walker.speed 2");
        Ok(k, "restart scene");
        Expect.Equal(0, live.NowEdits.Count(live.Active, player.Id), "Restart: the changes for now are gone");
        Expect.Equal("4", Ok(k, "live Player.Walker.speed"), "and the game runs from the Start");

        // keep a spawned object: it joins the scene with its values now
        Ok(k, "add Camera Spawner");
        r.Step(1);
        var spark = live.Active.Find("Camera/Spark");
        Expect.That(spark is { spawned: true } && !k.Scene.Contains(spark.id), "the game spawned a spark");
        Ok(k, "keep #" + spark.id);
        var kept = k.Scene.Get(spark.id);
        Expect.That(kept != null && kept.Name == "Spark" && kept.Parent == k.Scene.FindPath("Camera").Id && kept.GetComponent("Walker") != null,
            "keep #id: the spark is a scene object under the camera, with its Walker");
        Expect.Equal("5", kept.GetComponent("Walker").Get("speed")?.ToJson(), "with its values now");
        Expect.That(live.Active.Find("Camera/Spark") == spark, "the running one carries on");
        Ok(k, "undo");
        Expect.That(!k.Scene.Contains(spark.id), "undo takes it out of the scene");
        Note.Add("now: live only, counted, gone at Restart; keep: a field, an object (one step), a spawned object");
    }
}
