using Kettle.Kernel;
using Kettle.Shells;
using Kettle.Shells.Studio;
using Kettle.UI;

namespace Kettle.Checks;

using Rect = Kettle.UI.Rect;

/// <summary>Play and Stop in a shared session go through the session (SessionClient.PlayGame/StopGame): everyone's
/// world stops and plays together, and the others' toasts name who did it.</summary>
static partial class EditorChecks
{
    [Check("editor-session-play", Order = 56)]
    static void SessionPlayStop()
    {
        using var room = new SessionChecks.Room("editor-session-play");
        var me = room.Join("Andrew", Role.Editor);
        var mira = room.Join("Mira", Role.Editor);
        LiveBridge Live(SessionClient p)
        {
            var r = new Runtime { Deterministic = true };
            r.Types.Register(typeof(LiveChecks).Assembly);
            var live = new LiveBridge(p.Kernel, r);
            live.Start();
            return live;
        }
        var myLive = Live(me);
        var miraLive = Live(mira);
        var c = CanvasAt(1, out _);
        var c2 = CanvasAt(1, out _);
        var studio = new StudioShell(me.Kernel) { Panels = PanelMode.Focus };
        var hers = new StudioShell(mira.Kernel) { Panels = PanelMode.Focus };
        var d = new Driver(studio, c);
        var rest = new ShellInput { Pointer = new(640, 400), Dt = 1 / 60f };
        void Run(int frames) { for (int i = 0; i < frames; i++) { studio.Frame(rest, c, null); hers.Frame(rest, c2, null); room.Settle(); } }
        Rect At(string id) => studio.Find(id) ?? throw new CheckFailed($"no \"{id}\" on screen");
        void Click(string id) { d.Click(At(id).Center); room.Settle(); Run(20); }

        Run(10);
        Expect.That(myLive.Running && miraLive.Running, "both worlds run");
        Click("stop");
        Expect.That(!myLive.Running && !miraLive.Running, "Stop in a shared session stops everyone's world");
        Expect.That(hers.Toasts.Latest?.StartsWith("Andrew stopped", StringComparison.Ordinal) == true, $"Mira's toast names who (\"{hers.Toasts.Latest}\")");
        Expect.That(studio.Find("play") != null && hers.Find("play") != null, "both run controls show Play");
        Click("play");
        Expect.That(myLive.Running && miraLive.Running, "Play plays everyone's");
        Expect.That(hers.Toasts.Latest?.StartsWith("Andrew played", StringComparison.Ordinal) == true, $"and says so (\"{hers.Toasts.Latest}\")");
        studio.Dispose();
        hers.Dispose();
        Note.Add("in a shared session Play and Stop go through the session: everyone's world together, the others' toasts name who");
    }
}
