using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>Play and Stop in a shared session are everyone's: one person presses Play and every member's game starts
/// from the scene's base; Stop holds everyone's at its start. A late joiner follows the state; viewers can't press
/// them; while stopped there is nothing to pause or restart; Stop lets go of the player's input.</summary>
static class SessionPlayStopChecks
{
    static (LiveBridge live, Runtime r) Game(Kernel.Kernel k)
    {
        var r = new Runtime { Deterministic = true };
        r.Types.Register(typeof(LiveChecks).Assembly);
        var live = new LiveBridge(k, r);
        live.Start();
        return (live, r);
    }

    static string Where(Kernel.Kernel k) => k.Run("live Player.Transform.localPosition", Who.Check).Text;

    static bool Heard(SessionClient c, string text) => c.Messages.Any(m => m.Contains(text, StringComparison.Ordinal));

    [Check("session-play-stop", Order = 57)]
    static void PlayStop()
    {
        using var room = new SessionChecks.Room("session-play-stop");
        var games = new Dictionary<string, (LiveBridge live, Runtime r)>();
        void Ready(string who, Kernel.Kernel k) => games[who] = Game(k);
        var bo = room.Join("Bo", Role.Editor, k => Ready("Bo", k));
        var mira = room.Join("Mira", Role.Editor, k => Ready("Mira", k));
        var vic = room.Join("Vic", Role.Viewer, k => Ready("Vic", k));
        var miraToasts = new List<string>(); var boToasts = new List<string>();
        mira.PlayChanged += (action, by, _) => miraToasts.Add($"{by} {action}");
        bo.PlayChanged += (action, by, _) => boToasts.Add($"{by} {action}");
        void Step(int frames) { for (int i = 0; i < frames; i++) foreach (var g in games.Values) g.r.Tick(1 / 60.0); room.Settle(); }   // as a host does: nothing happens while paused
        string start = Where(bo.Kernel);

        // before anyone presses anything each copy runs as it opened (a kernel on its own runs from the start)
        Expect.Equal(null, bo.Running, "the session's Play/Stop is unknown until someone presses one");
        Step(30);
        Expect.That(Where(bo.Kernel) != start, "a kernel on its own runs from the start (the Walker walked)");
        mira.Restart(); room.Settle();
        Expect.That(!Heard(mira, "play first"), "a session nobody has stopped still restarts as before");

        // Bo stops: everyone's game is held at its start, and Mira's input is let go
        mira.TakeInput(); room.Settle();
        Expect.Equal("Mira", bo.InputOwner, "Mira drives the player");
        bo.Run("stop", Who.Bar).Let(a => Expect.That(a.Ok, "stop is sent: " + a.Text));
        room.Settle();
        foreach (var (who, g) in games)
        {
            Expect.That(!g.live.Running, $"{who}'s game stopped with Bo's Stop");
            Expect.Equal(start, Where(g.live.Kernel), $"{who}'s game is back as it starts");
        }
        Expect.Equal(false, mira.Running, "Mira's session says stopped");
        Expect.Equal("Bo", mira.RunBy, "… by Bo");
        Expect.Equal(null, mira.InputOwner, "a stopped game has nobody driving it");
        Expect.That(miraToasts.Contains("Bo halt"), "Mira's editor hears Bo stopped (for the toast): " + string.Join(" | ", miraToasts));
        Step(30);
        foreach (var (who, g) in games) Expect.Equal(start, Where(g.live.Kernel), $"{who}'s stopped game holds still");

        // stopped: nothing to pause or restart, and stopping again is refused
        mira.Pause(); mira.Restart(); room.Settle();
        Expect.That(Heard(mira, "stopped: play first"), "pause and restart are refused while stopped: " + string.Join(" | ", mira.Messages));
        Expect.That(!mira.Paused, "nothing paused");
        mira.StopGame(); room.Settle();
        Expect.That(Heard(mira, "already stopped"), "a second Stop is refused");

        // viewers watch
        var vr = vic.Run("play", Who.Bar);
        Expect.That(!vr.Ok, "a viewer can't press Play: " + vr.Text);
        vic.PlayGame(); room.Settle();
        Expect.That(!games["Vic"].live.Running && room.Server.Running == false, "the viewer's Play went nowhere");

        // a late joiner opens to the session's state: stopped
        var jo = room.Join("Jo", Role.Editor, k => Ready("Jo", k));
        Expect.That(!games["Jo"].live.Running, "Jo joined a stopped session: Jo's game is held too");
        Expect.Equal(start, Where(jo.Kernel), "… at its start");

        // Mira plays: everyone's game starts from the base and runs, alike
        mira.PlayGame(); room.Settle();
        foreach (var (who, g) in games) Expect.That(g.live.Running, $"{who}'s game runs with Mira's Play");
        Expect.That(boToasts.Contains("Mira run"), "Bo's editor hears Mira played (for the toast): " + string.Join(" | ", boToasts));
        Step(30);
        string bos = Where(bo.Kernel);
        Expect.That(bos != start, "the game runs after Play");
        foreach (var (who, g) in games) Expect.Equal(bos, Where(g.live.Kernel), $"{who}'s game ran alike");
        mira.PlayGame(); room.Settle();
        Expect.That(Heard(mira, "already running"), "a second Play is refused (stop first)");

        // a late joiner opens to it running too, and a shared edit reaches every running game
        var al = room.Join("Al", Role.Editor, k => Ready("Al", k));
        Expect.That(games["Al"].live.Running && al.Running == true, "Al joined a running session: Al's game runs");
        bo.Run("set Player.Walker.speed 8", Who.Bar).Let(a => Expect.That(a.Ok, "the shared set: " + a.Text));
        room.Settle();
        foreach (var (who, g) in games)
            { Expect.Equal("8", g.live.Kernel.Run("get Player.Walker.speed", Who.Check).Text, $"{who} has the shared set"); Expect.Equal("8", g.live.Kernel.Run("live Player.Walker.speed", Who.Check).Text, $"{who}'s running game has it too (Live edit on: an ordinary set)"); }

        // pausing works again while running
        bo.Pause(); room.Settle();
        Expect.That(mira.Paused && mira.PausedBy == "Bo", "running, Bo can pause the session");
        Note.Add("Play and Stop are the session's: everyone's game starts from its base together and stops together; late joiners follow");
    }

    static void Let<T>(this T x, Action<T> f) => f(x);
}
