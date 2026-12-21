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
        Note.Add("open beside/close in the feed, move between scenes: one step, both files, undo/redo, close writes first");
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
}
