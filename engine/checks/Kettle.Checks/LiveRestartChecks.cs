using System.Numerics;
using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>Restart can be undone: a restart remembers the running world, and <c>back to before</c> returns to it
/// (with saved edits made since on top).</summary>
static class LiveRestartChecks
{
    static string Ok(Kernel.Kernel k, string line)
    {
        var a = k.Run(line, Who.Check);
        Expect.That(a.Ok, $"`{line}` was refused: {a.Text}");
        return a.Text;
    }

    static Vector3 V(string json) { Expect.That(Value.ParseJson(json).TryVector3(out var v), json + " isn't a vector"); return v; }

    [Check("restart-back-to-before", Order = 27)]
    static void BackToBefore()
    {
        string dir = Paths.Scratch("restart-back");
        KernelChecks.CopyMeadow(dir);
        using var k = Kernel.Kernel.Open(dir);
        var r = new Runtime { Deterministic = true };
        r.Types.Register(typeof(LiveChecks).Assembly);
        var live = new LiveBridge(k, r);
        live.Start();
        Expect.That(!live.CanGoBack && !k.Run("back to before", Who.Check).Ok, "nothing to go back to before a restart");

        var start = V(Ok(k, "live Player.Transform.localPosition"));
        r.Step(40);
        var played = V(Ok(k, "live Player.Transform.localPosition"));
        Expect.That(Vector3.Distance(start, played) > 0.1f, $"the Walker walks ({start} → {played})");

        Ok(k, "restart scene");
        Expect.That(live.CanGoBack, "the restart remembered the world before it");
        Expect.That(Vector3.Distance(start, V(Ok(k, "live Player.Transform.localPosition"))) < 0.001f, "restart: back at the Start");
        r.Step(5);

        // a saved edit made after the restart stays when going back
        Ok(k, "set Player.Walker.speed 9");
        string a = Ok(k, "back to before");
        var back = V(Ok(k, "live Player.Transform.localPosition"));
        Expect.That(Vector3.Distance(played, back) < 0.001f, $"back to before: where the run was ({played}, now {back})");
        Expect.Equal("9", Ok(k, "live Player.Walker.speed"), "with the saved edit made since on top");
        Expect.That(a.Contains("1 saved edit"), "and says so: " + a);
        Expect.That(!live.CanGoBack && !k.Run("back to before", Who.Check).Ok, "going back uses it up");
        r.Step(1);
        Ok(k, "restart game");
        Expect.That(live.CanGoBack, "restart game can be undone too");
        Note.Add("restart remembers the world; back to before returns to it, saved edits since on top");
    }
}
