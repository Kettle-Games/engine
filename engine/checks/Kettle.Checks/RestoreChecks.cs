using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>History with nothing to save: the scene as it was at an earlier entry (read-only), and restoring it as one
/// forward change that undo takes back in one step, alone and in a live session where others edited in between.</summary>
static class RestoreChecks
{
    const string Scene = "scenes/meadow.scene.json";

    static string Text(Kernel.Kernel k) => SceneFormat.Write(k.Scene, k.Workspace.Files.PathOf);

    static string Ok(Kernel.Kernel k, string line)
    {
        var a = k.Run(line, Who.Check);
        Expect.That(a.Ok, $"`{line}` was refused: {a.Text}");
        return a.Text;
    }

    [Check("restore", Order = 9)]
    static void Alone()
    {
        using var k = Kernel.Kernel.Open(KernelChecks.Meadow("restore"));
        string start = Text(k);
        Ok(k, "checkpoint \"Before\"");
        long named = k.History.Timeline[^1].Seq;
        Ok(k, "set World/Oak.Transform.localPosition (5, 0, 2)");
        string afterMove = Text(k);
        long moved = k.History.Timeline[^1].Seq;
        Ok(k, "create Rock in World with Shape mesh=sphere");
        Ok(k, "delete Camera");
        Ok(k, "set World/Oak.Shape.color #FF0000");
        Ok(k, "undo");
        Ok(k, "rename World/Oak Elm");
        string now = Text(k);

        // the view: the past as a copy, the workspace untouched
        var past = TimeTravel.ViewAt(k, named);
        Expect.Equal(start, SceneFormat.Write(past, k.Workspace.Files.PathOf), "the view at the checkpoint is the scene as it was");
        Expect.Equal(now, Text(k), "and looking changed nothing");
        Expect.Equal(afterMove, SceneFormat.Write(TimeTravel.ViewAt(k, moved), k.Workspace.Files.PathOf), "the view just after the move");
        Expect.That(TimeTravel.Since(k, moved).Count == 5, $"five entries since the move ({TimeTravel.Since(k, moved).Count})");
        Expect.That(TimeTravel.ViewAt(k, k.History.Timeline[^1].Seq) == null, "nothing since the last entry: no view");

        // restore: one entry, labelled, back to the checkpoint; the deleted camera keeps its id
        int entries = k.History.Timeline.Count;
        string answer = Ok(k, "restore \"Before\"");
        Expect.Equal(start, Text(k), "restore \"Before\" puts everything back");
        Expect.Equal(entries + 1, k.History.Timeline.Count, "as one entry: " + answer);
        Expect.That(k.History.Timeline[^1].Label == "restored to \"Before\"" && k.History.Timeline[^1].Kind == EntryKind.Do, k.History.Timeline[^1].Label);
        Ok(k, "undo");
        Expect.Equal(now, Text(k), "undo takes the restore back in one step");
        Ok(k, "redo");
        Expect.Equal(start, Text(k), "and redo puts it back");
        Ok(k, "undo");

        // by number, then to a point before a restore
        Ok(k, $"restore #{moved}");
        Expect.Equal(afterMove, Text(k), "restore #seq: just after that entry");
        Ok(k, $"restore \"Before\"");
        Expect.Equal(start, Text(k), "a restore past a restore");
        Expect.That(!k.Run("restore #99999", Who.Check).Ok && !k.Run("restore \"Nope\"", Who.Check).Ok, "unknown points are refused");
        Note.Add("view at #seq leaves the workspace as it was; restore is one undoable entry (back to a checkpoint, to #seq, past a restore)");
    }

    [Check("restore-live", Order = 19)]
    static void Live()
    {
        using var room = new SessionChecks.Room("restore");
        var ana = room.Join("ana", Role.Editor);
        room.Join("ben", Role.Editor);
        room.Ok("ana", "set World/Oak.Transform.localPosition (4, 0, 2)");
        room.Settle();
        long mine = ana.Kernel.History.Timeline.Last(e => e.Kind == EntryKind.Do).Seq;
        string then = SceneFormat.Write(ana.Kernel.Scene, ana.Kernel.Workspace.Files.PathOf);
        room.Ok("ben", "set World/Oak.Shape.color #FF0000");
        room.Ok("ben", "create Bush in World with Shape mesh=sphere");
        room.Ok("ana", "set World/Oak.Transform.localPosition (6, 0, 2)");
        room.Settle();
        string before = SceneFormat.Write(ana.Kernel.Scene, ana.Kernel.Workspace.Files.PathOf);

        // ana restores to just after her first move: ben's changes go too, as one edit by her
        room.Ok("ana", $"restore #{mine}");
        room.Settle();
        room.Same("after the restore");
        Expect.Equal(then, SceneFormat.Write(ana.Kernel.Scene, ana.Kernel.Workspace.Files.PathOf), "everyone is back to just after ana's move");
        Expect.That(room.Get("ben", "World/Bush").Length == 0 || !room.People["ben"].Run("get World/Bush", Who.Check).Ok, "ben's bush is gone for him too");
        var last = room.People["ben"].Kernel.History.Timeline[^1];
        Expect.That(last.Who == Who.Peer && last.Label.StartsWith("ana: restored to #", StringComparison.Ordinal), $"ben's history: ana restored ({last.Label})");

        // her undo takes the restore back in one step, for everyone
        room.Ok("ana", "undo");
        room.Settle();
        room.Same("after undoing the restore");
        Expect.Equal(before, SceneFormat.Write(ana.Kernel.Scene, ana.Kernel.Workspace.Files.PathOf), "undo brings back everything the restore took");
        Note.Add("in a session of two: a restore past someone else's edits is one edit for everyone, and one undo");
    }
}
