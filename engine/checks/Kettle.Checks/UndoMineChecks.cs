using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>Undo your own changes: <c>undo mine</c> takes back the newest change made at this machine, skipping
/// the agent's and scripts' later ones; over a later change to the same thing it puts yours back and says who had
/// changed it; <c>redo mine</c> brings it back.</summary>
static class UndoMineChecks
{
    static string Run(Kernel.Kernel k, string line, Who who)
    {
        var a = k.Run(line, who);
        Expect.That(a.Ok, $"`{line}` was refused: {a.Text}");
        return a.Text;
    }

    static string Get(Kernel.Kernel k, string address) => Run(k, "get " + address, Who.Check);

    [Check("undo-mine", Order = 27)]
    static void UndoMine()
    {
        string dir = Paths.Scratch("undo-mine");
        KernelChecks.CopyMeadow(dir);
        using var k = Kernel.Kernel.Open(dir);
        // yours, then the agent's on something else: Ctrl Z takes back yours, the agent's stays
        Run(k, "set Player.Walker.speed 6", Who.Mouse);
        Run(k, "set World/Oak.Transform.localPosition [9, 0, 9]", Who.Agent);
        string a = Run(k, "undo mine", Who.Mouse);
        Expect.Equal("4", Get(k, "Player.Walker.speed"), "undo mine took back your change under the agent's");
        Expect.Equal("[9, 0, 9]", Get(k, "World/Oak.Transform.localPosition"), "the agent's later change stays");
        Expect.That(!a.Contains("since"), "nobody had changed the speed since: " + a);
        Expect.That(!k.Run("undo mine", Who.Mouse).Ok, "nothing more of yours to undo");
        Run(k, "redo mine", Who.Mouse);
        Expect.Equal("6", Get(k, "Player.Walker.speed"), "redo mine brings it back");
        Expect.Equal("[9, 0, 9]", Get(k, "World/Oak.Transform.localPosition"), "and the agent's still stands");

        // newest first: two of yours, a script's between
        Run(k, "set Player.Walker.speed 7", Who.Mouse);
        Run(k, "set World/Oak.Transform.localPosition [1, 0, 1]", Who.Script);
        Run(k, "set Player.Walker.speed 8", Who.Bar);
        Run(k, "undo mine", Who.Mouse);
        Expect.Equal("7", Get(k, "Player.Walker.speed"), "the newest of yours first (a plain undo: it's on top)");
        Run(k, "undo mine", Who.Mouse);
        Expect.Equal("6", Get(k, "Player.Walker.speed"), "then the one before, under the script's");
        Expect.Equal("[1, 0, 1]", Get(k, "World/Oak.Transform.localPosition"), "the script's change stays");

        // someone changed the same thing after you: yours is put back all the same, and the answer says who
        Run(k, "set Player.Walker.speed 10", Who.Mouse);
        Run(k, "set Player.Walker.speed 12", Who.Agent);
        a = Run(k, "undo mine", Who.Mouse);
        Expect.Equal("6", Get(k, "Player.Walker.speed"), "undo put back the value from before your change");
        Expect.That(a.Contains("the agent had changed it since"), "and says the agent had changed it since: " + a);
        Run(k, "redo mine", Who.Mouse);
        Expect.Equal("12", Get(k, "Player.Walker.speed"), "redo mine puts theirs back");

        // a new change of yours ends redo
        Run(k, "undo mine", Who.Mouse);
        Run(k, "set Player.Walker.speed 3", Who.Mouse);
        Expect.That(!k.Run("redo mine", Who.Mouse).Ok, "after a new change of yours there is nothing to redo");
        Expect.That(Kernel.Kernel.Yours(Who.Bar) && !Kernel.Kernel.Yours(Who.Agent) && !Kernel.Kernel.Yours(Who.Script), "yours: the mouse and the bar, not an agent or a script");
        Note.Add("undo mine: newest of yours first, others' later changes kept, \"the agent had changed it since\", redo mine");
    }
}
