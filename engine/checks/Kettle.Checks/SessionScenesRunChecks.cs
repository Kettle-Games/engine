using System.Text.Json;
using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>The kernel's scene commands and a run's save-edits switches, shared between two peers (and refused to a
/// viewer), across one peer dropping and coming back in the middle of a run.</summary>
static class SessionScenesRunChecks
{
    const string Cave = "scenes/cave.scene.json";
    static readonly string CaveBody = "{\"kettle\": \"scene\", \"version\": 2, \"name\": \"Cave\", \"objects\": [\n" +
        "  {\"$id\": \"4361766530000001\", \"name\": \"Rocks\", \"components\": [{\"$type\": \"Transform\", \"$id\": \"4361766531000001\"}]}\n]}\n";

    [Check("session-scenes-run", Order = 89)]
    static void ScenesAndRun()
    {
        using var room = new SessionChecks.Room("session-scenes-run");
        var games = new Dictionary<string, LiveBridge>();
        Action<Kernel.Kernel> Game(string who) => k =>
        {
            var r = new Runtime { Deterministic = true };
            r.Types.Register(typeof(LiveChecks).Assembly);
            games[who] = new LiveBridge(k, r);
            games[who].Start();
        };
        var bo = room.Join("Bo", Role.Editor, Game("Bo"));
        var vic = room.Join("Vic", Role.Viewer, Game("Vic"));

        // Mira joins on a link of her own, which the check can cut; her copy redials and the server takes her back
        MemoryWire miraWire = null;
        bool away = false;                           // while set, her redials find nothing
        IWire Dial() { if (away) return null; var (a, b) = MemoryWire.Pair(); room.Server.Connect(b); miraWire = a; return a; }
        string miraDir = KernelChecks.Meadow("session-scenes-run-Mira");
        var miraKernel = Kernel.Kernel.Open(miraDir);
        Game("Mira")(miraKernel);
        var mira = new SessionClient(miraKernel, Dial(), "Mira", Role.Editor, null) { Redial = Dial };
        room.People["Mira"] = mira; room.Folders["Mira"] = miraDir;
        room.Settle();

        var copies = new[] { ("server", (Func<Kernel.Kernel>)(() => room.Server.Kernel)), ("Bo", () => bo.Kernel), ("Mira", () => mira.Kernel), ("Vic", () => vic.Kernel) };
        string meadow = bo.Kernel.ActiveScene;
        string Text(Kernel.Kernel k, string path) => k.Workspace.Scenes.TryGetValue(path, out var s) ? SceneFormat.Write(s.Data, k.Workspace.Files.PathOf) : null;
        // every copy that has a scene open has it as the server has it
        void Same(string when)
        {
            Expect.Equal(0, bo.PendingCount + mira.PendingCount + vic.PendingCount, when + ": nothing pending");
            foreach (var path in new[] { meadow, Cave })
            {
                string truth = Text(room.Server.Kernel, path);
                foreach (var (who, k) in copies.Skip(1))
                    if (Text(k(), path) is { } mine && mine != truth)
                        throw new CheckFailed($"{when}: {who}'s {path} differs from the server's\n--- server\n{truth}\n--- {who}\n{mine}");
            }
        }
        void Refused(SessionClient c, string line, string what)
        {
            long before = room.Server.Seq;
            Expect.That(!c.Run(line, Who.Check).Ok, what + ": refused here");
            room.Settle();
            Expect.Equal(before, room.Server.Seq, what + ": nothing reached the session");
        }

        room.Ok("Bo", $"file create \"{Cave}\" {JsonSerializer.Serialize(CaveBody)}");
        room.Settle();

        // open beside: each person's own set (nothing is sent), a viewer may open one too
        long seq = room.Server.Seq;
        room.Ok("Bo", $"open \"{Cave}\" additive");
        room.Ok("Vic", $"open \"{Cave}\" additive");
        room.Settle();
        Expect.Equal(seq, room.Server.Seq, "opening a scene beside is nobody else's business");
        Expect.That(bo.Kernel.Workspace.OpenScenes.Count == 2 && bo.Kernel.ActiveScene == meadow, "Bo has the cave beside the meadow");
        Expect.Equal(1, mira.Kernel.Workspace.OpenScenes.Count, "Mira's set is her own");

        // a move between scenes: one edit, the same everywhere (every copy opens the scene it names), the viewer refused
        var world = bo.Kernel.Scene.FindPath("World").Id;
        var oak = bo.Kernel.Scene.FindPath("World/Oak").Id;
        var rocks = bo.Kernel.Workspace.Scene(Cave).Data.FindPath("Rocks").Id;
        Refused(vic, $"move #{world} to scene \"{Cave}\"", "a viewer's move");
        room.Ok("Bo", $"move #{world} to scene \"{Cave}\" under Rocks");
        room.Settle();
        foreach (var (who, k) in copies)
            Expect.That(k().Workspace.Scene(meadow).Data.Get(world) == null && k().Workspace.Scene(Cave).Data.Get(world)?.Parent == rocks
                && k().Workspace.Scene(Cave).Data.Get(oak)?.Parent == world, $"{who}: World and its children moved under Rocks");
        Same("after the move");
        room.Ok("Bo", "undo");
        room.Settle();
        foreach (var (who, k) in copies)
            Expect.That(k().Workspace.Scene(meadow).Data.Get(world) != null && k().Workspace.Scene(Cave).Data.Get(world) == null, $"{who}: the undo put World back");
        Same("after the undo");
        room.Ok("Bo", $"move #{oak} to scene \"{Cave}\" at 0");   // the oak alone, at the cave's top
        room.Settle();
        Same("after moving the oak");

        // a run: Bo plays with saving edits on; Mira switches the Camera off; the viewer can't switch
        var player = bo.Kernel.Scene.FindPath("Player").Id;
        var camera = bo.Kernel.Scene.FindPath("Camera").Id;
        games["Bo"].SaveEditsByDefault = true;
        bo.Run("stop", Who.Bar); room.Settle();
        bo.Run("play", Who.Bar); room.Settle();
        Expect.That(mira.Run("save edits Camera off", Who.Bar).Ok, "Mira switches the Camera off");
        room.Settle();
        Refused(vic, "save edits Player off", "a viewer's switch");
        foreach (var (who, live) in games)
            Expect.That(live.Running && live.SavesEdits(player) && !live.SavesEdits(camera), $"{who}: Player on, Camera off");

        // Mira's link drops mid-run; meanwhile Bo switches the Player off and moves the oak back
        away = true;                                // she can't get back in until Bo's done
        miraWire.Dispose();
        room.Settle();
        Expect.That(mira.Offline, "Mira saw her link go");
        Expect.That(bo.Run("save edits Player off", Who.Bar).Ok, "Bo switches the Player off");
        room.Ok("Bo", $"move #{oak} to scene \"{meadow}\" under World");
        room.Settle();
        Expect.That(games["Mira"].SavesEdits(player), "Mira hasn't heard yet");
        away = false;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while ((mira.Offline || !mira.Welcomed) && clock.ElapsedMilliseconds < 10000) { room.Settle(); Thread.Sleep(5); }
        Expect.That(!mira.Offline && mira.Welcomed, "Mira came back in (redial)");
        room.Settle();
        foreach (var (who, live) in games)
            Expect.That(live.Running && !live.SavesEdits(player) && !live.SavesEdits(camera), $"{who}: both off after Mira's return");
        Expect.That(mira.Kernel.Workspace.Scene(meadow).Data.Get(oak)?.Parent == world && mira.Kernel.Workspace.Scene(Cave).Data.Get(oak) == null,
            "Mira caught up with the oak's move back");
        Same("after Mira came back");

        // back in, Mira moves and undoes; then closes the cave (hers alone: the others keep it open)
        room.Ok("Mira", $"move #{player} to scene \"{Cave}\"");
        room.Settle();
        Expect.That(bo.Kernel.Workspace.Scene(Cave).Data.Get(player) != null, "Mira's move reaches Bo");
        Same("after Mira's move");
        room.Ok("Mira", "undo");
        room.Settle();
        Expect.That(bo.Kernel.Workspace.Scene(meadow).Data.Get(player) != null && vic.Kernel.Workspace.Scene(meadow).Data.Get(player) != null, "and her undo");
        Same("after Mira's undo");
        seq = room.Server.Seq;
        room.Ok("Mira", $"close \"{Cave}\"");
        room.Settle();
        Expect.Equal(seq, room.Server.Seq, "closing a scene is nobody else's business");
        Expect.That(!mira.Kernel.Workspace.Scenes.ContainsKey(Cave) && bo.Kernel.Workspace.Scenes.ContainsKey(Cave) && room.Server.Kernel.Workspace.Scenes.ContainsKey(Cave),
            "Mira closed the cave; Bo and the server still have it");
        Same("after Mira closed the cave");
        string told = mira.Messages.LastOrDefault(m => m.StartsWith(SessionClient.BackIn, StringComparison.Ordinal));
        Note.Add($"open beside and close are each person's own; moves (and undo) and a run's save-edits switches reach every copy, a viewer refused, a peer that dropped mid-run catches up: \"{told}\"");
    }
}
