using System.Text.Json;
using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>The kernel's set of open scenes (the hierarchy lists them all) and moving an object, with its children, from
/// one open scene to another: open/close are commands in the feed; a move is one undoable step that changes both files,
/// and in a session it reaches every copy.</summary>
static class OpenScenesChecks
{
    const string Cave = "scenes/cave.scene.json";
    static readonly string CaveBody = "{\"kettle\": \"scene\", \"version\": 2, \"name\": \"Cave\", \"objects\": [\n" +
        "  {\"$id\": \"4361766530000001\", \"name\": \"Rocks\", \"components\": [{\"$type\": \"Transform\", \"$id\": \"4361766531000001\"}]}\n]}\n";
    static string CreateCave => $"file create \"{Cave}\" {JsonSerializer.Serialize(CaveBody)}";

    [Check("open-scenes", Order = 87)]
    static void OpenScenes()
    {
        string dir = Paths.Scratch("open-scenes");
        KernelChecks.CopyMeadow(dir);
        using var k = Kernel.Kernel.Open(dir);
        string meadow = k.ActiveScene;
        KernelChecks.Ok(k, CreateCave);

        // open beside: the set grows, the active scene stays
        int version = k.Workspace.OpenVersion;
        long feed = k.Feed.Recent.Count();
        KernelChecks.Ok(k, $"open \"{Cave}\" additive");
        Expect.That(k.Workspace.OpenScenes.Count == 2 && k.Workspace.OpenScenes[1] == Cave && k.ActiveScene == meadow, "the cave opened beside the meadow");
        Expect.That(k.Workspace.OpenVersion > version, "the set's version moved");
        Expect.That(k.Feed.Recent.Any(e => e.Kind == EntryKind.Context && e.Label == "open " + Cave), "opening is in the feed");
        Expect.Equal($"{meadow} (active)\n{Cave}", KernelChecks.Ok(k, "scenes"), "scenes lists both, the active one marked");
        Expect.That(!k.Run($"close \"{meadow}\"", Who.Check).Ok, "the active scene can't be closed");

        // move World (Ground and Oak under it) into the cave, under Rocks
        var world = k.Scene.FindPath("World");
        var oak = k.Scene.FindPath("World/Oak").Id;
        var rocks = k.Workspace.Scene(Cave).Data.FindPath("Rocks").Id;
        int undo = k.History.UndoStack.Count;
        k.Workspace.Scene(meadow).Dirty = false; k.Workspace.Scene(Cave).Dirty = false;
        KernelChecks.Ok(k, $"move #{world.Id} to scene \"{Cave}\" under Rocks");
        var cave = k.Workspace.Scene(Cave).Data;
        Expect.That(k.Scene.Get(world.Id) == null && k.Scene.Get(oak) == null, "World and its children left the meadow");
        Expect.That(cave.Get(world.Id) is { } w && w.Parent == rocks && cave.Get(oak)?.Parent == world.Id, "and are in the cave, under Rocks, with the same IDs");
        Expect.That(k.Workspace.Scene(meadow).Dirty && k.Workspace.Scene(Cave).Dirty, "both scenes changed");
        Expect.Equal(undo + 1, k.History.UndoStack.Count, "one History entry");
        Expect.Equal("move World to cave", k.History.UndoStack[^1].Label, "named for what it did");

        // by id it's found in any open scene: move it back to the meadow's top level
        KernelChecks.Ok(k, "undo");
        Expect.That(k.Scene.Get(world.Id) != null && k.Scene.Get(oak)?.Parent == world.Id && cave.Get(world.Id) == null, "undo puts it back");
        KernelChecks.Ok(k, "redo");
        Expect.That(cave.Get(oak) != null && k.Scene.Get(world.Id) == null, "redo moves it again");
        KernelChecks.Ok(k, $"move #{oak} to scene \"{meadow}\" at 0");
        Expect.That(k.Scene.Get(oak) is { Parent.IsNone: true } && cave.Get(oak) == null && cave.Get(world.Id) != null, "an object in another open scene moves by id");
        Expect.That(!k.Run($"move #{oak} to scene \"{meadow}\"", Who.Check).Ok, "into the scene it's in: refused");
        Expect.That(!k.Run("move Player to scene \"scenes/nowhere.scene.json\"", Who.Check).Ok, "into a scene that isn't open: refused");

        // close: the changes are written first (no Save step), the set shrinks, the file has World
        KernelChecks.Ok(k, $"close \"{Cave}\"");
        Expect.That(k.Workspace.OpenScenes.Count == 1 && !k.Workspace.Scenes.ContainsKey(Cave), "the cave closed");
        Expect.That(File.ReadAllText(Path.Combine(dir, Cave)).Contains(world.Id.ToString()), "with World written to its file");
        Expect.That(k.Feed.Recent.Any(e => e.Kind == EntryKind.Context && e.Label == "close " + Cave), "closing is in the feed");
        KernelChecks.Ok(k, $"open \"{Cave}\"");
        Expect.That(k.ActiveScene == Cave && k.Scene.Get(world.Id) != null, "opening without additive makes it active, World and all");
        Expect.That(k.Workspace.OpenScenes.Count == 1 && !k.Workspace.Scenes.ContainsKey(meadow), "…and alone: the meadow closed (Unity's single-mode load)");

        // without additive, a scene that's open already only becomes the active one; one that isn't replaces the set,
        // the others' changes written first
        KernelChecks.Ok(k, $"open \"{meadow}\" additive");
        KernelChecks.Ok(k, $"open \"{meadow}\"");
        Expect.That(k.ActiveScene == meadow && k.Workspace.OpenScenes.Count == 2, "an open scene opened again is made active, the set kept");
        KernelChecks.Ok(k, $"open \"{Cave}\"");
        KernelChecks.Ok(k, "create Pebble");
        var pebble = k.Scene.FindPath("Pebble") ?? throw new CheckFailed("Pebble made in the cave");
        const string Den = "scenes/den.scene.json";
        KernelChecks.Ok(k, $"file create \"{Den}\" {JsonSerializer.Serialize(CaveBody.Replace("Cave", "Den").Replace("43617665", "44656e00"))}");
        string answer = KernelChecks.Ok(k, $"open \"{Den}\"");
        Expect.That(k.ActiveScene == Den && k.Workspace.OpenScenes.Count == 1, $"a scene not open replaces both ({answer})");
        Expect.That(File.ReadAllText(Path.Combine(dir, Cave)).Contains(pebble.Id.ToString()), "the cave's new Pebble written before it closed");
        Note.Add("open beside/close in the feed, open alone closes the rest, move between scenes: one step, both files, undo/redo, close writes first");
    }

    [Check("session-open-scenes", Order = 88)]
    static void SessionOpenScenes()
    {
        using var room = new SessionChecks.Room("session-open-scenes");
        var bo = room.Join("Bo", Role.Editor);
        var mira = room.Join("Mira", Role.Editor);
        var vic = room.Join("Vic", Role.Viewer);
        string meadow = bo.Kernel.ActiveScene;
        room.Ok("Bo", CreateCave);
        room.Settle();
        room.Ok("Mira", $"open \"{Cave}\" additive");
        Expect.That(bo.Kernel.Workspace.OpenScenes.Count == 1, "each person has their own set: Bo hasn't opened the cave");

        var world = mira.Kernel.Scene.FindPath("World").Id;
        vic.Run($"open \"{Cave}\" additive", Who.Check);
        Expect.That(!vic.Run($"move #{world} to scene \"{Cave}\"", Who.Check).Ok, "a viewer can open a scene but not move into it");
        room.Ok("Mira", $"move #{world} to scene \"{Cave}\"");
        room.Settle();
        foreach (var (who, k) in new[] { ("server", room.Server.Kernel), ("Bo", bo.Kernel), ("Mira", mira.Kernel), ("Vic", vic.Kernel) })
        {
            Expect.That(k.Workspace.Scene(meadow).Data.Get(world) == null, $"{who}: World left the meadow");
            Expect.That(k.Workspace.Scenes.TryGetValue(Cave, out var cave) && cave.Data.Get(world) != null && cave.Data.FindPath("World/Oak") != null,
                $"{who}: World and its children are in the cave");
        }
        room.Same("after the move");

        room.Ok("Mira", "undo");
        room.Settle();
        Expect.That(bo.Kernel.Scene.Get(world) != null && bo.Kernel.Workspace.Scene(Cave).Data.Get(world) == null, "Mira's undo reaches Bo");
        room.Same("after the undo");
        Note.Add("a move between scenes is shared: every copy opens the scene it names");
    }

    /// <summary>A killed session's changes come back in every scene they were made in, and renaming or moving the start
    /// scene's file doesn't stop the project opening; the active scene follows its file when that moves.</summary>
    [Check("open-scenes-recover", Order = 88)]
    static void Recover()
    {
        string dir = Paths.Scratch("open-scenes-recover");
        KernelChecks.CopyMeadow(dir);
        const string Field = "scenes/field.scene.json";
        ObjectId rocks;
        {
            var k = Kernel.Kernel.Open(dir);
            KernelChecks.Ok(k, CreateCave);
            KernelChecks.Ok(k, $"open \"{Cave}\" additive");
            rocks = k.Workspace.Scene(Cave).Data.FindPath("Rocks").Id;
            string meadow = k.ActiveScene;
            KernelChecks.Ok(k, "rename Player Hero");            // unsaved, in the scene about to move: the move writes it first
            KernelChecks.Ok(k, $"file move \"{meadow}\" \"{Field}\"");
            Expect.Equal(Field, k.ActiveScene, "the active scene follows its file");
            KernelChecks.Ok(k, $"open \"{Cave}\"");                // already open: it becomes active, the field stays
            KernelChecks.Ok(k, $"rename #{rocks} Boulders");    // an edit in the scene beside the start scene, after the move
            KernelChecks.Ok(k, $"open \"{Field}\"");
            KernelChecks.Ok(k, "rename World Land");             // still addressed by name: the active scene is the field
            k.Log.Dispose();                                     // killed: nothing saved but the files themselves
        }
        using var k2 = Kernel.Kernel.Open(dir);                  // the start scene's file is gone: opens anyway
        Expect.That(k2.Workspace.Scenes.TryGetValue(Cave, out var cave) && cave.Data.Get(rocks)?.Name == "Boulders", "the cave's change came back (recovery opened the cave)");
        Expect.That(k2.Workspace.Scenes.TryGetValue(Field, out var field) && field.Data.FindPath("Land") != null, "the field's change came back");
        Expect.That(field.Data.FindPath("Hero") != null && field.Data.FindPath("Player") == null, "and the edit made before its file moved (written at the move, not lost to the old path)");
        Expect.That(k2.ActiveScene != null, "and one of them is active");
        Note.Add($"recovered {k2.Recovered} line(s) into {string.Join(", ", k2.Workspace.OpenScenes)}; a project whose start scene moved still opens");
    }
}
