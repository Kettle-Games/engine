using Kettle.Kernel;
using Kettle.Shells;
using Kettle.Shells.Studio;
using Kettle.UI;

namespace Kettle.Checks;

using Rect = Kettle.UI.Rect;

/// <summary>Restart and Back to before in a shared session go through the session (SessionClient.Restart and
/// BackToBeforeRestart): everyone's world restarts and comes back together, and nobody's forks.</summary>
static partial class EditorChecks
{
    [Check("editor-session-restart", Order = 56)]
    static void SessionRestart()
    {
        using var room = new SessionChecks.Room("session-restart");
        var me = room.Join("Andrew", Role.Editor);
        var mira = room.Join("Mira", Role.Editor);
        (LiveBridge live, Runtime r) Play(SessionClient p)
        {
            var r = new Runtime { Deterministic = true };
            r.Types.Register(typeof(LiveChecks).Assembly);
            var live = new LiveBridge(p.Kernel, r);
            live.Start();
            return (live, r);
        }
        var (myLive, myRun) = Play(me);
        var (miraLive, miraRun) = Play(mira);
        var k = me.Kernel;
        var c = CanvasAt(1, out _);
        var studio = new StudioShell(k) { Panels = PanelMode.Focus };
        var hersStudio = new StudioShell(mira.Kernel) { Panels = PanelMode.Focus };   // Mira's editor follows the session too
        var c2 = CanvasAt(1, out _);
        var d = new Driver(studio, c);
        var rest = new ShellInput { Pointer = new(640, 400), Dt = 1 / 60f };
        void Run(int frames) { for (int i = 0; i < frames; i++) { studio.Frame(rest, c, null); hersStudio.Frame(rest, c2, null); room.Settle(); } }
        Rect At(string id) => studio.Find(id) ?? throw new CheckFailed($"no \"{id}\" on screen");
        void Click(string id) { d.Click(At(id).Center); room.Settle(); Run(20); }
        string Where(Kernel.Kernel kk) => kk.Run("live Player.Transform.localPosition", Who.Check).Text;

        Run(10);
        myRun.Step(30); miraRun.Step(30);
        string mine = Where(k), hers = Where(mira.Kernel);
        Expect.That(mine == hers, $"both worlds ran alike ({mine}, {hers})");

        Click("restart");
        Expect.That(Where(k) != mine && Where(mira.Kernel) != hers, $"Restart in a shared session restarts everyone's world ({mine} -> {Where(k)}, {hers} -> {Where(mira.Kernel)}; {studio.Toasts.Latest}; {string.Join(" / ", me.Messages.TakeLast(3))})");
        Expect.That(myLive.CanGoBack && miraLive.CanGoBack, "each world kept what it was");
        Expect.That(studio.Toasts.Latest?.StartsWith("Restarted ", StringComparison.Ordinal) == true && studio.Find("toast action") != null,
            $"your toast offers Back to before (\"{studio.Toasts.Latest}\")");

        Click("toast action");
        Expect.Equal(mine, Where(k), "Back to before: your world as it was");
        Expect.Equal(hers, Where(mira.Kernel), "and Mira's, through the session");
        Expect.That(!myLive.CanGoBack && !miraLive.CanGoBack, "used up for everyone");

        // Mira restarts: your world follows, and your toast names her
        mira.Restart();
        room.Settle(); Run(5);
        Expect.That(studio.Toasts.Latest?.StartsWith("Mira restarted", StringComparison.Ordinal) == true, $"the toast says Mira restarted (\"{studio.Toasts.Latest}\")");
        studio.Dispose();
        hersStudio.Dispose();
        Note.Add("in a shared session Restart and Back to before go through the session: everyone's world together, toasts name who");
    }
}
