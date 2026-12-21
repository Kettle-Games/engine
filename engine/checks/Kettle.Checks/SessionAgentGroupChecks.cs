using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>An agent's burst of edits ("rounder… a bit more… no, back") made one step: one undo takes it all back, for
/// everyone, and one redo puts it back; other people's edits in between stay theirs.</summary>
static class SessionAgentGroupChecks
{
    [Check("session-agent-group", Order = 97)]
    static void Group()
    {
        using var room = new SessionChecks.Room("agent-group");
        var you = room.Join("you", Role.Owner);
        var voice = room.Join("voice", Role.Agent);
        string before = room.Get("you", "World/Oak.Transform.localPosition");

        room.Ok("voice", "set World/Oak.Transform.localScale (2, 2, 2)");   // before the burst: stays its own step
        room.Settle();
        long from = voice.NextEdit;
        room.Ok("voice", "set World/Oak.Transform.localPosition (1, 0, 0)");
        room.Settle();
        room.Ok("you", "create \"Your Rock\" in World");                       // someone else's edit in the middle
        room.Settle();
        room.Ok("voice", "set World/Oak.Transform.localPosition (2, 0, 0)");
        room.Ok("voice", "set World/Oak.Transform.localPosition (3, 0, 0)");
        room.Settle();

        var a = voice.Group(from, "rounder");
        Expect.That(a.Ok, "the group was sent: " + a.Text);
        room.Settle();
        Expect.That(you.Messages.Any(m => m.Contains("voice: 3 edits are one step, \"rounder\"")), "the owner hears of the group: " + string.Join(" | ", you.Messages));
        room.Same("after grouping");
        // one feed line everywhere: the owner's, the agent's own and the server's
        foreach (var (who, feed, label) in new[] { ("you", you.Kernel.Feed, "voice: rounder"), ("voice", voice.Kernel.Feed, "rounder"), ("the server", room.Server.Kernel.Feed, "voice: rounder") })
        {
            var lines = feed.Recent.Select(e => e.Label).ToList();
            Expect.Equal(1, lines.Count(l => l == label), $"{who}'s feed has the burst as one line: {string.Join(" | ", lines)}");
            Expect.That(!lines.Any(l => l.Contains("localPosition")), $"and not its parts: {string.Join(" | ", lines)}");
            Expect.That(lines.Any(l => l.Contains("localScale")) && lines.Any(l => l.Contains("Your Rock")), $"the edits around it stay: {string.Join(" | ", lines)}");
        }

        room.Ok("voice", "undo");
        room.Settle();
        Expect.Equal(before, room.Get("you", "World/Oak.Transform.localPosition"), "one undo takes the whole burst back, for the owner too");
        Expect.That(room.Get("you", "World/Oak.Transform.localScale").Contains("2"), "the edit before the burst stays");
        Expect.That(you.Kernel.Run("get \"World/Your Rock\"", Who.Check).Ok, "the owner's rock, made mid-burst, stays");
        room.Same("after the undo");

        room.Ok("voice", "redo");
        room.Settle();
        Expect.That(room.Get("you", "World/Oak.Transform.localPosition").StartsWith("[3"), "one redo puts it back: " + room.Get("you", "World/Oak.Transform.localPosition"));
        room.Same("after the redo");

        // grouping across an undo and redo is refused, with what would work
        long again = voice.NextEdit;
        room.Ok("voice", "set World/Oak.Transform.localPosition (4, 0, 0)");
        room.Settle();
        room.Ok("voice", "undo");
        room.Settle();
        room.Ok("voice", "redo");
        room.Settle();
        room.Ok("voice", "set World/Oak.Transform.localPosition (5, 0, 0)");
        room.Settle();
        voice.Messages.Clear();
        voice.Group(again, "across an undo and redo");
        room.Settle();
        Expect.That(voice.Messages.Any(m => m.StartsWith("refused: ", StringComparison.Ordinal)), "a group across an undo and redo is refused: " + string.Join(" | ", voice.Messages));
        room.Same("after the refused group");

        // nothing since the start: said, nothing sent
        Expect.That(voice.Group(voice.NextEdit, "empty").Text.Contains("nothing to group"), "an empty group says so");
    }
}
