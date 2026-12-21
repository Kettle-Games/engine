using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>"Save play mode edits", per object (it replaced the single Live edit): while running, each scene object's
/// setting picks <c>set</c> (scene and run) or <c>now</c> (the run only); every object starts each run from the
/// preference (off unless set); what the game spawned is run-only and can't be saved or kept; Stop's offer covers the
/// edits to objects that were off; in a session the settings are the session's.</summary>
static class SaveEditsChecks
{
    static string Ok(Kernel.Kernel k, string line)
    {
        var a = k.Run(line, Who.Check);
        Expect.That(a.Ok, $"{line}: {a.Text}");
        return a.Text;
    }

    [Check("save-edits", Order = 27)]
    static void SaveEdits()
    {
        string dir = Paths.Scratch("save-edits");
        KernelChecks.CopyMeadow(dir);
        using var k = Kernel.Kernel.Open(dir);
        var r = new Runtime { Deterministic = true };
        r.Types.Register(typeof(LiveChecks).Assembly);
        var live = new LiveBridge(k, r);
        live.Start();
        var player = k.Scene.FindPath("Player").Id;
        var camera = k.Scene.FindPath("Camera").Id;

        // stopped: every edit is to the scene
        live.Stop(Who.Check);
        Expect.That(live.SavesEdits(player) && live.EditVerb(player) == "set", "stopped, edits go to the scene");
        Expect.That(!k.Run("save edits Player on", Who.Check).Ok, "the setting is for a run: refused while stopped");

        // Play: every object starts from the preference, off unless set
        live.Play(Who.Check);
        Expect.Equal("off", Ok(k, "save edits Player"), "the Player starts the run off");
        Expect.Equal("now", live.EditVerb(camera), "so an edit to the Camera is for the run only");

        // one object on: its edits reach the scene; the others' don't
        int version = live.SaveEditsVersion;
        Ok(k, "save edits Player on");
        Expect.That(live.SavesEdits(player) && !live.SavesEdits(camera) && live.SaveEditsVersion > version, "the Player is on, the Camera still off");
        Ok(k, $"{live.EditVerb(player)} Player.Walker.speed 7");
        Ok(k, $"{live.EditVerb(camera)} Camera.Camera.fieldOfView 50");
        Expect.Equal("7", Ok(k, "get Player.Walker.speed"), "the Player's edit is in the scene");
        Expect.Equal("7", Ok(k, "live Player.Walker.speed"), "and the run");
        Ok(k, "now Player.Walker.speed 8");   // a drag's companion: the run's own value, on an object that saves
        Expect.Equal(0, live.NowEdits.Count(live.Active, player), "a now on an object that saves its edits isn't offered at Stop");
        string fovBefore = Ok(k, "get Camera.Camera.fieldOfView");
        Expect.Equal("50", Ok(k, "live Camera.Camera.fieldOfView"), "the Camera's edit is in the run");
        Expect.That(fovBefore != "50", "and not in the scene");

        // what the game spawned is the run's alone
        Ok(k, "add Camera Spawner");
        r.Step(1);
        var spark = live.Active.Find("Camera/Spark");
        Expect.That(spark is { spawned: true }, "the game spawned a spark");
        var refused = k.Run($"save edits #{spark.id} on", Who.Check);
        Expect.That(!refused.Ok && !live.SavesEdits(spark.id) && !live.CanSaveEdits(spark.id), "a spawned object can't save its edits: " + refused.Text);
        Expect.Equal("now", live.EditVerb(spark.id), "its edits are always for the run");
        Expect.That(!k.Run("keep #" + spark.id, Who.Check).Ok, "nor be kept");

        // Stop's offer: the Camera's change, with its value now, by id
        var lines = live.UnkeptLines();
        Expect.That(lines.Count == 1 && lines[0] == $"set #{camera}.Camera.fieldOfView 50", "Stop would offer the Camera's change only: " + string.Join(" | ", lines));
        live.Stop(Who.Check);
        Expect.That(k.Scene.Get(spark.id) == null && live.Active.Find("Camera/Spark") == null, "the spark went at Stop");
        Expect.Equal(fovBefore, Ok(k, "get Camera.Camera.fieldOfView"), "Stop: the Camera's change wasn't kept");
        Ok(k, "begin \"keep 1 change from the run\"");
        foreach (var line in lines) Ok(k, line);
        Ok(k, "end");
        Expect.Equal("50", Ok(k, "get Camera.Camera.fieldOfView"), "Keep them: now it is (one step)");

        // the next run starts from the preference again; with it on, every object starts on
        live.Play(Who.Check);
        Expect.Equal("off", Ok(k, "save edits Player"), "a new run: the Player is back to the preference");
        live.SaveEditsByDefault = true;
        Expect.Equal("off", Ok(k, "save edits Camera"), "changing the preference mid-run leaves the run as it is");
        live.Play(Who.Check);
        Expect.That(live.SavesEdits(camera) && live.SavesEdits(player), "with the preference on, every object starts on");
        Ok(k, "save edits Camera off");
        Expect.That(!live.SavesEdits(camera) && live.SavesEdits(player), "and one can be switched off");
        Note.Add("off by default, per object, spawned never, Stop offers the off objects' edits, the preference at Play");
    }

    [Check("spawned-inspect", Order = 28)]
    static void SpawnedInspect()
    {
        string dir = Paths.Scratch("spawned-inspect");
        KernelChecks.CopyMeadow(dir);
        using var k = Kernel.Kernel.Open(dir);
        var r = new Runtime { Deterministic = true };
        r.Types.Register(typeof(LiveChecks).Assembly);
        var live = new LiveBridge(k, r);
        live.Start();
        live.Play(Who.Check);
        Ok(k, "add Camera Spawner");
        r.Step(1);
        var spark = live.Active.Find("Camera/Spark");
        Expect.That(spark is { spawned: true }, "the game spawned a spark");

        // the spark as scene data: its parent, its components, its fields' values now
        var o = live.LiveObject(spark.id);
        Expect.That(o != null && o.Name == "Spark" && o.Parent == k.Scene.FindPath("Camera").Id, "the spark reads as an object under the Camera");
        var walker = o.GetComponent("Walker");
        Expect.That(walker != null && !walker.Id.IsNone && o.GetComponent("Transform") != null, "with its Transform and Walker, each with an id");
        Expect.Equal("5", walker.Get("speed")?.ToJson(), "the Walker's speed, as the game set it");
        Expect.That(walker.Get("fieldChanges") == null, "live-only fields aren't authorable");
        Expect.That(live.LiveObjectSpawnedAt == spark.spawnedAt && spark.spawnedAt > 0 && spark.spawnedAt <= r.PlaySeconds, $"spawned at {spark.spawnedAt:0.###} s of play");
        Expect.That(live.LiveObjectSpawnedBy is Spawner { entity.name: "Camera" }, "by the Camera's Spawner: " + live.LiveObjectSpawnedBy);
        var camera = live.LiveObject(k.Scene.FindPath("Camera").Id);
        Expect.That(camera != null && live.LiveObjectSpawnedAt == -1 && live.LiveObjectSpawnedBy == null, "a scene object: not spawned");
        o = live.LiveObject(spark.id);
        walker = o.GetComponent("Walker");

        // every frame, nothing new: the record is kept; the game moving on reads it again only every quarter second
        int version = live.LiveObjectVersion;
        live.LiveObject(spark.id);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) o = live.LiveObject(spark.id);
        long made = GC.GetAllocatedBytesForCurrentThread() - before;
        Expect.Equal(0L, made, "asked again and again: nothing is made");
        Expect.That(ReferenceEquals(o, live.LiveObject(spark.id)) && live.LiveObjectVersion == version, "the same record, not read again");
        r.Step(1);
        live.LiveObjectEvery = 3600;
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) live.LiveObject(spark.id);
        Expect.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before, "the game moved on, but not a quarter second: nothing is made");
        var z = o.GetComponent("Transform").Get("localPosition");
        r.Step(10);
        live.LiveObjectEvery = 0;
        live.LiveObject(spark.id);
        Expect.That(live.LiveObjectVersion > version && ReferenceEquals(walker, o.GetComponent("Walker")), "read again after its time, into the same records");
        Expect.That(!Value.Same(z, o.GetComponent("Transform").Get("localPosition")), "and the spark has walked on");

        // its edits are for the run
        Expect.Equal("now", live.EditVerb(spark.id), "a spawned object's edits are `now`");
        live.LiveObjectEvery = 3600;
        Ok(k, $"now #{spark.id}.Walker.speed 9");
        Expect.Equal("9", live.LiveObject(spark.id).GetComponent("Walker").Get("speed")?.ToJson(), "a now edit shows at once");
        Expect.That(!k.Run($"set #{spark.id}.Walker.speed 2", Who.Check).Ok, "set: refused (not in the scene)");
        Ok(k, "select \"Camera/Spark\"");
        Expect.That(k.Selection.Selected.Count == 1 && k.Selection.Selected[0] == spark.id, "selected by its path while it runs");
        Ok(k, "now \"Camera/Spark\".Walker.speed 4");
        Expect.Equal("4", live.LiveObject(spark.id).GetComponent("Walker").Get("speed")?.ToJson(), "and edited by its path, for now");

        // gone: null
        live.Stop(Who.Check);
        Expect.That(live.LiveObject(spark.id) == null, "stopped, it's gone");
        Note.Add("a spawned object as ObjectData: components, fields now, kept record (0 B a call), re-read 4×/s or on a now edit");
    }

    [Check("session-save-edits", Order = 57)]
    static void SessionSaveEdits()
    {
        using var room = new SessionChecks.Room("session-save-edits");
        var games = new Dictionary<string, LiveBridge>();
        LiveBridge Game(Kernel.Kernel k)
        {
            var r = new Runtime { Deterministic = true };
            r.Types.Register(typeof(LiveChecks).Assembly);
            var live = new LiveBridge(k, r);
            live.Start();
            return live;
        }
        var bo = room.Join("Bo", Role.Editor, k => games["Bo"] = Game(k));
        var mira = room.Join("Mira", Role.Editor, k => games["Mira"] = Game(k));
        var vic = room.Join("Vic", Role.Viewer, k => games["Vic"] = Game(k));
        var player = bo.Kernel.Scene.FindPath("Player").Id;
        var camera = bo.Kernel.Scene.FindPath("Camera").Id;

        // Bo's preference is on, Mira's off: the run starts from Bo's, who pressed Play
        games["Bo"].SaveEditsByDefault = true;
        bo.Run("stop", Who.Bar); room.Settle();
        bo.Run("play", Who.Bar); room.Settle();
        foreach (var (who, live) in games)
            Expect.That(live.Running && live.SavesEdits(player) && live.SavesEdits(camera), $"{who}: the run started from Bo's preference (on)");

        // Mira switches the Camera off: everyone's copy has it
        Expect.That(mira.Run("save edits Camera off", Who.Bar).Ok, "Mira switches the Camera off");
        room.Settle();
        foreach (var (who, live) in games)
            Expect.That(!live.SavesEdits(camera) && live.SavesEdits(player), $"{who}: the Camera is off for the session's run");
        Expect.That(!vic.Run("save edits Player off", Who.Bar).Ok, "a viewer can't");
        room.Settle();
        Expect.That(games["Bo"].SavesEdits(player), "and nothing changed");

        // a late joiner gets the run's settings
        var lu = room.Join("Lu", Role.Editor, k => games["Lu"] = Game(k));
        room.Settle();
        Expect.That(games["Lu"].Running && !games["Lu"].SavesEdits(camera) && games["Lu"].SavesEdits(player), "Lu joins with the run's settings");

        // Stop ends the run's settings; the next Play starts from whoever presses it (Mira: off)
        mira.Run("stop", Who.Bar); room.Settle();
        mira.Run("play", Who.Bar); room.Settle();
        foreach (var (who, live) in games)
            Expect.That(!live.SavesEdits(player) && !live.SavesEdits(camera), $"{who}: Mira's run starts every object off");
        Expect.That(!room.Server.SavesByDefault, "the server says so too");
        Note.Add("the session's run: Play's preference, each switch shared, late joiners follow, viewers can't");
    }
}
