using Kettle.Kernel;
using Kettle.Shells;
using Kettle.Shells.Studio;
using Kettle.UI;

namespace Kettle.Checks;

using Rect = Kettle.UI.Rect;

/// <summary>A restart in a shared session goes through the session (SessionClient.Restart): everyone's world
/// restarts together and nobody's forks. The editor has no Restart button any more (Stop, then Play).</summary>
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
        var rest = new ShellInput { Pointer = new(640, 400), Dt = 1 / 60f };
        void Run(int frames) { for (int i = 0; i < frames; i++) { studio.Frame(rest, c, null); hersStudio.Frame(rest, c2, null); room.Settle(); } }
        string Where(Kernel.Kernel kk) => kk.Run("live Player.Transform.localPosition", Who.Check).Text;

        Run(10);
        myRun.Step(30); miraRun.Step(30);
        string mine = Where(k), hers = Where(mira.Kernel);
        Expect.That(mine == hers, $"both worlds ran alike ({mine}, {hers})");
        _ = myLive; _ = miraLive; _ = hers;

        Expect.That(studio.Find("restart") == null, "no Restart in the editor (fifth round: Stop, then Play)");

        // Mira restarts: your world follows, and your toast names her
        mira.Restart();
        room.Settle(); Run(5);
        Expect.That(Where(k) != mine, $"Mira's restart through the session restarts your world too ({mine} -> {Where(k)})");
        Expect.That(studio.Toasts.Latest?.StartsWith("Mira restarted", StringComparison.Ordinal) == true, $"the toast says Mira restarted (\"{studio.Toasts.Latest}\")");
        studio.Dispose();
        hersStudio.Dispose();
        Note.Add("in a shared session a restart goes through the session: everyone's world together, the toast names who");
    }
}
