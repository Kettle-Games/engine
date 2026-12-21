using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>Goal 6, one history with no seam: undo, redo, revert, checkpoints and the History panel's entries reach
/// back past closing the editor, a crash and an outside change to a scene (a pull made outside Kettle).</summary>
static class HistoryNoSeamChecks
{
    const string Scene = "scenes/meadow.scene.json";

    static string Ok(Kernel.Kernel k, string line)
    {
        var a = k.Run(line, Who.Check);
        Expect.That(a.Ok, $"`{line}` was refused: {a.Text}");
        return a.Text;
    }

    [Check("history-no-seam", Order = 30)]
    static void NoSeam()
    {
        string dir = KernelChecks.Meadow("history-no-seam");
        string Color(Kernel.Kernel k, string path) => Ok(k, $"get {path}.Shape.color");

        // 1: an edit, saved, closed
        using (var k = Kernel.Kernel.Open(dir))
        {
            Ok(k, "set World/Oak.Shape.color #FF0000");
            Ok(k, "checkpoint \"red oak\"");
            Ok(k, "save");
        }
        // 2: reopened; another edit, then the editor dies without saving (the command log has it)
        long rockSeq;
        using (var k = Kernel.Kernel.Open(dir))
        {
            Expect.That(k.History.CanUndo && k.History.UndoStack[^1].Label.Contains("Oak"), "the first session's edit is on the undo stack after reopening");
            Ok(k, "create Rock in World with Shape mesh=sphere");
            rockSeq = k.History.UndoStack[^1].Seq;
            Ok(k, "set World/Ground.Shape.color #00FF00");
        }
        // 3: reopened: recovered, saved, closed
        using (var k = Kernel.Kernel.Open(dir))
        {
            Expect.Equal(2, k.Recovered, "the killed session's two edits recovered");
            Ok(k, "save");
        }
        // 4: reopened a third time: every edit since the first is undoable, in order, and redo and revert work too
        using (var k = Kernel.Kernel.Open(dir))
        {
            Expect.That(k.History.Timeline.Where(e => e.Kind == EntryKind.Do).All(e => e.Deltas.Count > 0 && e.Keys.Count > 0),
                "entries read back keep what they changed (the History panel's rows, revert's dependencies)");
            Expect.That(k.History.Checkpoints.ContainsKey("red oak"), "the checkpoint is still there");
            Ok(k, "undo");
            Ok(k, "undo");
            Expect.That(!k.Run("get World/Rock", Who.Check).Ok, "the rock made two sessions ago is undone");
            Ok(k, "undo");
            Expect.Equal("\"#6B4A2B\"", Color(k, "World/Oak"), "and the very first edit, three reopenings back");
            Ok(k, "redo"); Ok(k, "redo"); Ok(k, "redo");
            Expect.Equal("\"#00FF00\"", Color(k, "World/Ground"), "redo brings them all back");
            Ok(k, "back \"red oak\"");
            Expect.Equal("\"#FF0000\"", Color(k, "World/Oak"), "back to a checkpoint made in the first session");
            Expect.That(!k.Run("get World/Rock", Who.Check).Ok, "with what came after it undone");
            Ok(k, "redo"); Ok(k, "redo");
            Ok(k, "save");
        }
        // 5: a pull made outside Kettle changes the scene file while the editor is closed
        string file = Path.Combine(dir, Scene);
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"#7DB35A\"", "\"#123456\"").Replace("#00FF00", "#ABCDEF"));
        using (var k = Kernel.Kernel.Open(dir))
        {
            var seam = k.History.UndoStack[^1];
            Expect.That(seam.Label.Contains("changed outside Kettle") && seam.Who == Who.Disk, "the outside change is one step: " + seam.Label);
            Expect.Equal("\"#ABCDEF\"", Color(k, "World/Ground"), "the file as it is now");
            Ok(k, "undo");
            Expect.Equal("\"#00FF00\"", Color(k, "World/Ground"), "undoing the outside change puts back the scene as Kettle saved it");
            Ok(k, "undo"); Ok(k, "undo");
            Expect.That(!k.Run("get World/Rock", Who.Check).Ok, "and undo carries on past it");
            Ok(k, "redo"); Ok(k, "redo"); Ok(k, "redo");
            Expect.Equal("\"#ABCDEF\"", Color(k, "World/Ground"), "redo comes back through the outside change");
            // revert an old entry, from a session two openings back, while keeping the later ones
            var t = Ok(k, $"revert #{rockSeq}");
            Expect.That(!k.Run("get World/Rock", Who.Check).Ok && Color(k, "World/Ground") == "\"#ABCDEF\"", "revert of an old session's entry: " + t);
            Ok(k, "save");
        }
        using (var k = Kernel.Kernel.Open(dir))
        {
            Expect.That(k.History.Find(rockSeq)?.Reverted == true, "the revert is remembered too");
            Expect.That(k.History.UndoStack.All(e => !e.Label.Contains("changed outside Kettle") || e.Who == Who.Disk) &&
                k.History.UndoStack.Count(e => e.Label.Contains("changed outside Kettle")) == 1, "no second step for the same outside change");
        }

        // 6: a long history is compacted to its newest entries, and still undoes
        using (var k = Kernel.Kernel.Open(dir))
        {
            for (int i = 0; i < 6200; i++) k.Do(new SetField(Scene, k.Scene.FindPath("World/Oak").Id, k.Scene.FindPath("World/Oak").Components.First(c => c.Type == "Transform").Id, "localPosition", Value.Vector(i % 7, 0, 2)), Who.Check);
            Ok(k, "save");
        }
        using (var k = Kernel.Kernel.Open(dir))
        {
            int lines = File.ReadAllLines(Path.Combine(dir, ".kettle", "history.jsonl")).Length;
            Expect.That(lines <= 3, $"compacted to a snapshot ({lines} lines)");
            Expect.Equal(HistoryStore.KeepEntries, k.History.Timeline.Count, "the newest entries kept");
            Ok(k, "undo");
            Expect.Equal("[(6198 % 7), 0, 2]".Replace("(6198 % 7)", (6198 % 7).ToString()), Ok(k, "get World/Oak.Transform.localPosition"), "undo after compacting");
        }
        Note.Add("undo reached the first edit three reopenings and a crash back; redo, back to a checkpoint and revert across sessions; " +
                 "an outside change to the scene is one undoable step; a long history compacts to its newest 2000 entries");
    }
}
