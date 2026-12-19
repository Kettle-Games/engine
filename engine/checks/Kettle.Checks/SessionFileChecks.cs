using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>Live sessions, the rest of 8c: file commands go through the shared order (everyone's disk ends the same,
/// late joiners included), and checkpoints, <c>back</c> and <c>revert</c> work in a session.</summary>
static class SessionFileChecks
{
    static string Disk(SessionChecks.Room room, string person, string path)
    {
        string dir = person == null ? room.ServerFolder : room.Folders[person];
        string abs = Path.Combine(dir, path);
        return File.Exists(abs) ? File.ReadAllText(abs) : null;
    }

    /// <summary>The file is (or isn't) on every disk and in every index, with one ID and the same bytes.</summary>
    static void Everywhere(SessionChecks.Room room, string path, string text, string when)
    {
        var truth = room.Server.Kernel.Workspace.Files.Get(path);
        Expect.Equal(text, Disk(room, null, path), $"{when}: {path} on the server's disk");
        Expect.Equal(text != null, truth != null, $"{when}: {path} in the server's index");
        foreach (var (p, c) in room.People)
        {
            Expect.Equal(text, Disk(room, p, path), $"{when}: {path} on {p}'s disk");
            var mine = c.Kernel.Workspace.Files.Get(path);
            Expect.Equal(truth?.Id.ToString(), mine?.Id.ToString(), $"{when}: {path}'s ID in {p}'s index");
            if (truth != null) Expect.Equal(string.Join(",", truth.Labels), string.Join(",", mine.Labels), $"{when}: {path}'s labels for {p}");
        }
        // the index on disk keeps up too (the server and clients save after a file command)
        string index = File.ReadAllText(Path.Combine(room.ServerFolder, FileIndex.FileName));
        Expect.Equal(text != null, index.Contains("\"" + path + "\""), $"{when}: {path} in the server's saved index");
    }

    static bool Said(SessionChecks.Room room, string person, string what) => room.People[person].Messages.Any(m => m.Contains(what));

    [Check("live-sessions-files", Order = 18)]
    static void Files()
    {
        using var room = new SessionChecks.Room("session-files");
        room.Join("ada", Role.Editor);
        room.Join("bo", Role.Editor);
        room.Join("bot", Role.Agent, "notes/bot");
        room.Join("vi", Role.Viewer);

        // a file command waits for its place in the order, then reaches every disk with one ID
        room.Ok("ada", "file create notes/todo.txt \"water the oak\"");
        Expect.Equal(null, Disk(room, "ada", "notes/todo.txt"), "ada's file waits for its place");
        room.Settle();
        Everywhere(room, "notes/todo.txt", "water the oak", "after a create");
        room.Ok("bo", "file move notes/todo.txt notes/done.txt");
        room.Ok("ada", "set World/Oak.Shape.color #00FF00");       // an ordinary edit around it
        room.Settle();                                             // (a file command on a file still waiting can't apply)
        room.Ok("bo", "file label notes/done.txt chores");
        room.Settle();
        Everywhere(room, "notes/todo.txt", null, "after a move");
        Everywhere(room, "notes/done.txt", "water the oak", "after a move");
        room.Same("after files and an edit");

        // the same path at once: the first in the order wins, the other is refused
        room.Ok("ada", "file create notes/plan.txt \"ada's\"");
        room.Ok("bo", "file create notes/plan.txt \"bo's\"");
        room.Settle();
        Everywhere(room, "notes/plan.txt", "ada's", "after a clash");
        Expect.That(Said(room, "bo", "notes/plan.txt already exists"), "bo's clashing create is refused: " + string.Join("; ", room.People["bo"].Messages));

        // a viewer can't; an agent only in its folders
        Expect.That(!room.People["vi"].Run("file create notes/vi.txt hi", Who.Check).Ok, "a viewer's file command is refused");
        room.Ok("bot", "file create notes/bot.txt hi");
        room.Ok("bot", "file create notes/bot/log.txt hi");
        room.Settle();
        Expect.That(Said(room, "bot", "may only change files in notes/bot/"), "an agent outside its folders is refused");
        Everywhere(room, "notes/bot.txt", null, "after the agent's refused create");
        Everywhere(room, "notes/bot/log.txt", "hi", "after the agent's create");

        // undo is per person, files too
        room.Ok("bo", "undo");     // bo's label
        room.Ok("bo", "undo");     // bo's move
        room.Settle();
        Everywhere(room, "notes/todo.txt", "water the oak", "after bo's undos");
        Everywhere(room, "notes/done.txt", null, "after bo's undos");
        room.Ok("ada", "file delete notes/plan.txt");
        room.Settle();
        Everywhere(room, "notes/plan.txt", null, "after a delete");

        // a late joiner gets the files as the session has them (made, moved back, deleted)
        var cy = room.Join("cy", Role.Editor);
        Everywhere(room, "notes/todo.txt", "water the oak", "for a late joiner");
        Everywhere(room, "notes/plan.txt", null, "for a late joiner");
        Everywhere(room, "notes/bot/log.txt", "hi", "for a late joiner");
        room.Same("after cy joined");

        // checkpoints are shared; back takes back only your edits since one, as one step that redo puts back
        room.Ok("ada", "checkpoint \"before lights\"");
        room.Settle();
        Expect.That(cy.Checkpoints.ContainsKey("before lights"), "everyone knows the checkpoint");
        room.Ok("ada", "set Sun.Light.intensity 3");
        room.Ok("ada", "file create notes/lights.txt on");
        room.Ok("bo", "set World/Oak.Transform.localPosition (4, 0, 1)");
        room.Ok("ada", "set Sun.Light.color #FF8800");
        room.Settle();
        long before = room.Server.Seq;
        room.Ok("ada", "back \"before lights\"");
        room.Settle();
        Expect.Equal(before + 1, room.Server.Seq, "back is one op");
        Expect.Equal("1.2", room.Get("bo", "Sun.Light.intensity"), "back takes back ada's intensity");
        Expect.That(room.Get("cy", "Sun.Light.color") != "\"#FF8800\"", "and her colour");
        Everywhere(room, "notes/lights.txt", null, "after back");
        Expect.Equal("[4, 0, 1]", room.Get("ada", "World/Oak.Transform.localPosition"), "and leaves bo's edit");
        room.Ok("ada", "redo");
        room.Settle();
        Expect.Equal("3", room.Get("vi", "Sun.Light.intensity"), "redo puts the whole back");
        Everywhere(room, "notes/lights.txt", "on", "after redoing back");
        room.Same("after back and redo");

        // back is refused when someone else changed the same thing since
        room.Ok("bo", "checkpoint oak");
        room.Settle();
        room.Ok("ada", "set World/Oak.Shape.color #123456");
        room.Ok("bo", "set World/Oak.Shape.color #654321");
        room.Settle();
        room.Ok("ada", "back oak");
        room.Settle();
        Expect.That(Said(room, "ada", "can't go back to \"oak\": bo changed the same thing since"), "back is refused over bo's colour: " + string.Join("; ", room.People["ada"].Messages));
        Expect.Equal("\"#654321\"", room.Get("ada", "World/Oak.Shape.color"), "bo's colour stays");
        room.Ok("bo", "back nowhere");
        room.Settle();
        Expect.That(Said(room, "bo", "no checkpoint \"nowhere\""), "back to an unknown checkpoint is refused");

        // revert one earlier op of yours, keeping the later ones
        room.Ok("bo", "set Camera.Transform.localPosition (0, 3, -9)");
        room.Settle();
        long camera = room.Server.Seq;
        room.Ok("bo", "set World/Oak.Transform.localScale (3, 3, 3)");
        room.Settle();
        room.Ok("bo", $"revert #{camera}");
        room.Settle();
        Expect.That(room.Get("cy", "Camera.Transform.localPosition") != "[0, 3, -9]", "bo's camera move is reverted");
        Expect.Equal("[3, 3, 3]", room.Get("cy", "World/Oak.Transform.localScale"), "and his later edit stays");
        // not someone else's (unless you own the session), and not when a later op changed the same thing
        long scale = room.Server.Ops.Last(o => o.Label.Contains("localScale")).Seq;
        room.Ok("cy", $"revert #{scale}");
        room.Settle();
        Expect.That(Said(room, "cy", "is bo's: only they or the owner revert it"), "an editor can't revert another's op");
        room.Ok("cy", "set World/Oak.Transform.localScale (1, 2, 1)");
        room.Settle();
        room.Ok("ada", $"revert #{scale}");
        room.Settle();
        Expect.That(Said(room, "ada", "can't be reverted alone"), "a revert under a later edit is refused");
        long cyScale = room.Server.Seq;
        room.Ok("ada", $"revert #{cyScale}");
        room.Settle();
        Expect.Equal("[3, 3, 3]", room.Get("bo", "World/Oak.Transform.localScale"), "the owner reverts cy's op");
        room.Ok("ada", "undo");
        room.Settle();
        Expect.Equal("[1, 2, 1]", room.Get("bo", "World/Oak.Transform.localScale"), "undo takes back the owner's revert");
        room.Same("after reverts");

        // everyone saves: identical files
        foreach (var p in room.People.Keys) room.Ok(p, "save");
        room.Settle();
        string truth = File.ReadAllText(Path.Combine(room.ServerFolder, "scenes/meadow.scene.json"));
        foreach (var (p, dir) in room.Folders)
            Expect.Equal(truth, File.ReadAllText(Path.Combine(dir, "scenes/meadow.scene.json")), $"{p}'s saved scene is the server's");
        Note.Add($"{room.Server.Seq} ops with file commands, a late joiner, checkpoints, back and revert; {room.Server.Refused} refused; disks identical");
    }
}
