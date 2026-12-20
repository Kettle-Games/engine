using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary><c>now create|place|delete|rename|active|reparent|add|remove</c>: with Live edit off, structure changed
/// while running touches only the running copy, is listed as plain commands for Stop's "Keep them", and is gone at
/// Stop. Replaying the list keeps it all as one undoable step.</summary>
static class NowStructureChecks
{
    static string Ok(Kernel.Kernel k, string line)
    {
        var a = k.Run(line, Who.Check);
        Expect.That(a.Ok, $"`{line}` was refused: {a.Text}");
        return a.Text;
    }

    [Check("now-structure", Order = 27)]
    static void NowStructure()
    {
        string dir = Paths.Scratch("now-structure");
        KernelChecks.CopyMeadow(dir);
        using var k = Kernel.Kernel.Open(dir);
        var r = new Runtime { Deterministic = true, Editing = true };
        r.ReadFile = path => File.Exists(Path.Combine(dir, path)) ? File.ReadAllBytes(Path.Combine(dir, path)) : null;
        var bridge = new LiveBridge(k, r);
        var live = bridge.Start();
        string savedBefore = SceneFormat.Write(k.Scene);
        int undo = k.History.UndoStack.Count;

        // made for now: in the running scene (as the game's own, with Keep), not the scene, not History
        string said = Ok(k, "now create Box in World with Transform localPosition=(1, 2, 3)");
        Expect.That(said.Contains("for now"), "the answer says it's for now: " + said);
        var box = live.Find("World/Box");
        Expect.That(box is { spawned: true }, "Box runs under World, marked as the game's own");
        Expect.Equal(2f, box.transform.localPosition.Y, "with its fields");
        Expect.That(k.Scene.FindPath("World/Box") == null, "the scene hasn't got it");
        string id = "#" + box.id;

        // what was made for now can be changed for now, by #id
        Ok(k, $"now add {id} Marker size=2");
        Ok(k, $"now {id}.Transform.localPosition (4, 5, 6)");
        Expect.Equal(5f, box.transform.localPosition.Y, "a field of an object made for now");

        // it can be selected (the shell selects what it just placed), and `now this` reaches it
        Ok(k, $"select {id}");
        Expect.That(k.Selection.Selected.Count == 1 && k.Selection.Selected[0] == box.id, "an object made for now is selectable");
        Ok(k, "now this.Transform.localPosition (4, 5, 6)");
        Expect.That(!k.Run("this.Transform.localPosition (0, 0, 0)", Who.Check).Ok, "but not changed in the scene, where it isn't");

        // the scene's own objects, for now
        var oak = live.Find("World/Oak");
        Ok(k, "now rename World/Oak Elm");
        Expect.Equal("Elm", oak.name, "renamed for now");
        Ok(k, "now active Sun off");
        Expect.That(!live.Find("Sun").activeSelf, "switched off for now");
        Ok(k, "now reparent Player to World");
        Expect.That(live.Find("World/Player") != null, "moved under World for now");
        Ok(k, "now remove World/Elm.Collider[1]");
        Expect.Equal(1, oak.components.Count(b => !b.isDestroyed && b.TypeName == "Collider"), "a component taken off for now");
        Ok(k, "now place prefabs/rock.prefab.json in World at (0, 0, 5)");
        var rock = live.Find("World/Rock");
        Expect.That(rock != null && rock.children.Count == 1, "a prefab placed for now, with its child");
        Ok(k, "now create Temp");
        Ok(k, "now delete Temp");
        var groundId = live.Find("World/Ground").id;
        Ok(k, "now delete World/Ground");
        Expect.That(live.Find("World/Ground") == null, "deleted for now");

        Expect.Equal(savedBefore, SceneFormat.Write(k.Scene), "none of it reached the scene");
        Expect.Equal(undo, k.History.UndoStack.Count, "nor History");
        Expect.That(!k.Run("now delete World/Nope", Who.Check).Ok, "an object that isn't running is refused");
        Expect.That(!k.Run($"now create Again {id}", Who.Check).Ok, "an ID already running is refused");

        var lines = bridge.NowStructure.Lines(live);
        Expect.Equal(8, lines.Count, "one line per change, made-and-deleted Temp left out: " + string.Join(" | ", lines));
        Expect.That(lines[0].StartsWith("create \"Box\" " + id), "lines keep IDs: " + lines[0]);
        Expect.That(lines.Any(l => l.StartsWith("place \"prefabs/rock.prefab.json\" #" + rock.id)), "a placed prefab replays as place");
        Expect.That(!lines.Any(l => l.Contains("Temp")), "Temp, made and deleted, isn't kept");
        Expect.That(bridge.NowStructure.Deletes(live, groundId) && !bridge.NowStructure.Deletes(live, box.id), "Deletes says what a line deletes");

        // Stop: all of it gone
        Ok(k, "stop");
        var stopped = bridge.Active;
        Expect.That(stopped.Find("World/Box") == null && stopped.Find("World/Oak") != null && stopped.Find("World/Ground") != null
                    && stopped.Find("Sun").activeSelf && stopped.Find("Player") != null, "Stop builds the scene as it was");
        Expect.Equal(0, bridge.NowStructure.Lines(stopped).Count, "nothing listed for the new run");
        Expect.Equal(0, k.Selection.Selected.Count, "what only ran is no longer selected");
        Expect.That(!k.Run("now create Box", Who.Check).Ok, "stopped, there's nothing to change for now");

        // Keep them: the lines replayed as plain commands, one step
        Ok(k, "begin \"keep the run's changes\"");
        foreach (var line in lines) Ok(k, line);
        Ok(k, $"set {id}.Transform.localPosition (4, 5, 6)");
        Ok(k, "end");
        var kept = k.Scene.FindPath("World/Box");
        Expect.That(kept != null && "#" + kept.Id == id, "Box kept with its ID");
        Expect.That(kept.GetComponent("Marker")?.Get("size")?.AsNumber == 2, "and its added component");
        Expect.That(k.Scene.FindPath("World/Elm") != null && k.Scene.FindPath("World/Ground") == null && k.Scene.FindPath("World/Player") != null
                    && k.Scene.FindPath("World/Rock") != null, "rename, delete, reparent and place kept");
        Expect.Equal(1, k.Scene.FindPath("World/Elm").Components.Count(c => c.Type == "Collider"), "remove kept");
        Expect.Equal(undo + 1, k.History.UndoStack.Count, "as one step");
        Ok(k, "undo");
        Expect.Equal(savedBefore, SceneFormat.Write(k.Scene), "which undo takes back whole");

        // keep #id on an object made for now drops its lines (Keep them mustn't make it twice)
        Ok(k, "play");
        live = bridge.Active;
        Ok(k, "now create Crate");
        var crate = live.Find("Crate");
        Ok(k, $"now rename #{crate.id} Box2");
        Expect.Equal(2, bridge.NowStructure.Lines(live).Count, "two lines for Crate");
        Ok(k, $"keep #{crate.id}");
        Expect.That(k.Scene.FindPath("Box2") != null, "kept as it runs");
        Expect.Equal(0, bridge.NowStructure.Lines(live).Count, "its lines are dropped");
        Note.Add($"now structure: {lines.Count} changes to the running copy only, gone at Stop, kept as one step by replaying their lines");
    }
}
