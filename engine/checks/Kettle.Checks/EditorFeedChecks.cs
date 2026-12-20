using Kettle.Kernel;
using Kettle.Shells;

namespace Kettle.Checks;

/// <summary>The feed in a shared session: a file edit waiting for its place in the session's order, and coming back in
/// it, shows once (net's bards-session: Bo's one Day Cycle edit showed 10 → 18, 18 → 10, 10 → 18).</summary>
static partial class EditorChecks
{
    [Check("editor-feed-session", Order = 56)]
    static void FeedSession()
    {
        string dir = Paths.Scratch("editor-feed-session");
        KernelChecks.CopyMeadow(dir);
        using var k = Kernel.Kernel.Open(dir);
        var toasts = new Toasts(k);
        var player = k.Scene.FindPath("Player");
        var t = player.GetComponent("Transform");
        Expect.That(k.Run("set Player.Transform.localPosition (1, 0, 0)", Who.Mouse).Ok, "an edit");
        int shown = toasts.Count;
        Expect.That(shown == 1 && toasts.Latest.Contains("Player"), $"your edit: one toast ({toasts.Latest})");

        // the session client's bookkeeping: taken back while it waits, off and on again under another's edit
        var back = new SetField(k.ActiveScene, player.Id, t.Id, "localPosition", Value.ParseJson("[0, 0, 0]"));
        var again = new SetField(k.ActiveScene, player.Id, t.Id, "localPosition", Value.ParseJson("[1, 0, 0]"));
        k.ApplyShared(back, Who.Peer, "(waits) set Player.Transform.localPosition", timeline: false);
        k.ApplyShared(again, Who.Peer, "(over) set Player.Transform.localPosition", timeline: false);
        k.ApplyShared(back, Who.Peer, "(under) set Player.Transform.localPosition", timeline: false);
        k.ApplyShared(again, Who.Peer, "(over) set Player.Transform.localPosition", timeline: false);
        Expect.Equal(shown, toasts.Count, "waiting for its place and being put back adds no toast");

        // yours coming back in its place ("Bo: …") is no news to you; another's is
        var mine = k.ApplyShared(back, Who.Peer, "Bo: set Player.Transform.localPosition");
        Expect.That(Toasts.SessionEcho(mine, "Bo") && !Toasts.SessionEcho(mine, "Ada") && !Toasts.SessionEcho(mine, null),
            "Bo's own edit in its place is an echo for Bo, news for Ada");
        Expect.Equal(shown + 1, toasts.Count, "with no session here, a peer's edit toasts");
        toasts.Dispose();
    }
}
