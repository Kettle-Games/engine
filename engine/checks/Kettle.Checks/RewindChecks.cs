using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>Goal 6: rewind the world (or some objects, or a file) to a time, "15 minutes ago", while later edits to
/// anything else stay; one undoable step. The entries' times are set back here, so half an hour of editing takes no
/// time.</summary>
static class RewindChecks
{
    static string Ok(Kernel.Kernel k, string line) => KernelChecks.Ok(k, line);
    static string Get(Kernel.Kernel k, string address) => Ok(k, "get " + address);

    [Check("rewind", Order = 31)]
    static void Rewind()
    {
        // the words people use for when
        var now = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);
        Expect.Equal(now.AddMinutes(-10), Kernel.Kernel.ParseWhen("10 minutes ago", now), "10 minutes ago");
        Expect.Equal(now.AddMinutes(-10), Kernel.Kernel.ParseWhen("ten minutes ago", now), "ten minutes ago");
        Expect.Equal(now.AddHours(-1), Kernel.Kernel.ParseWhen("an hour ago", now), "an hour ago");
        Expect.Equal(now.AddMinutes(-30), Kernel.Kernel.ParseWhen("half an hour ago", now), "half an hour ago");
        Expect.Equal(now.AddSeconds(-90), Kernel.Kernel.ParseWhen("90 secs ago", now), "90 secs ago");
        var clock = Kernel.Kernel.ParseWhen("11:30", now.ToLocalTime().Date.Add(new TimeSpan(12, 0, 0)).ToUniversalTime());
        Expect.Equal(new TimeSpan(11, 30, 0), clock.ToLocalTime().TimeOfDay, "14:32 is a time today");

        string dir = KernelChecks.Meadow("rewind");
        using (var k = Kernel.Kernel.Open(dir))
        {
            var start = DateTime.UtcNow;
            void At(int minutesAgo) => k.History.Timeline[^1].Time = start.AddMinutes(-minutesAgo);
            string oakAt = Get(k, "World/Oak.Transform.localPosition");
            Ok(k, "set World/Oak.Shape.color #FF0000"); At(30);
            Ok(k, "create Rock in World with Shape mesh=sphere"); At(25);
            Ok(k, "file create data/tune.json \"{\\\"speed\\\": 1}\""); At(20);
            string then = KernelChecks.Text(k);   // the world 15 minutes ago
            Ok(k, "set World/Oak.Transform.localPosition (5, 0, 5)"); At(12);
            Ok(k, "rename Player Hero"); At(10);
            Ok(k, "begin moving two"); Ok(k, "set World/Oak.Transform.localScale (2, 2, 2)"); Ok(k, "set World/Rock.Transform.localPosition (1, 0, 1)"); Ok(k, "end"); At(9);
            Ok(k, "set World/Rock.Transform.localScale (3, 3, 3)"); At(7);   // Rock again, another field: independent
            Ok(k, "set World/Rock.Transform.localPosition (2, 0, 2)"); At(6);
            Ok(k, "file set data/tune.json speed 2"); At(5);                 // a file: unrelated to the world
            Ok(k, "set Sun.Light.intensity 3"); At(4);
            Ok(k, "undo"); At(3);
            string latest = KernelChecks.Text(k);

            string rockLatest = Get(k, "World/Rock.Transform.localPosition");

            // one object: the Oak's move and its part of the group taken back; the group's move of Rock, and everything
            // else since, kept
            string said = Ok(k, "rewind World/Oak to 15 minutes ago");
            Expect.That(said.Contains(": 2 changes, 6 later edits elsewhere kept", StringComparison.Ordinal), "the Oak's position and scale; the rename, Rock twice, the file, the light and its undo kept: " + said);
            Expect.Equal(oakAt, Get(k, "World/Oak.Transform.localPosition"), "the Oak where it was");
            Expect.Equal("(default)", Get(k, "World/Oak.Transform.localScale"), "the Oak's scale from the group taken back");
            Expect.Equal(rockLatest, Get(k, "World/Rock.Transform.localPosition"), "Rock, moved in the same group as the Oak, stays");
            Expect.That(Get(k, "World/Rock.Transform.localScale").Contains('3'), "Rock's scale kept");
            Expect.That(Ok(k, "find Hero").Length > 0, "the Player's rename, later and unrelated, kept");
            Expect.Equal("#FF0000", Get(k, "World/Oak.Shape.color").Trim('"'), "the Oak's colour from before then kept");
            Ok(k, "undo");
            Expect.Equal(latest, KernelChecks.Text(k), "undo puts the rewind back");

            // the world: every scene edit since then, the file edit kept; the undone light comes back as it was then
            said = Ok(k, "rewind to 15 minutes ago");
            Expect.Equal(then, KernelChecks.Text(k), "the world as it was 15 minutes ago: " + said);
            Expect.That(File.ReadAllText(Path.Combine(dir, "data", "tune.json")).Contains('2'), "the later file edit kept");
            Expect.That(said.Contains("1 later edit elsewhere kept", StringComparison.Ordinal), "the file edit kept: " + said);
            Ok(k, "undo");
            Expect.Equal(latest, KernelChecks.Text(k), "and undone");
            Ok(k, "redo");
            Expect.Equal(then, KernelChecks.Text(k), "and redone");
            Ok(k, "undo");

            // a file alone
            said = Ok(k, "rewind data/tune.json to 15 minutes ago");
            Expect.That(File.ReadAllText(Path.Combine(dir, "data", "tune.json")).Contains('1'), "the file as it was then: " + said);
            Expect.Equal(latest, KernelChecks.Text(k), "the world untouched");
            Ok(k, "undo");
            KernelChecks.No(k, $"rewind to #{k.History.Timeline[^1].Seq}", "nothing changed");
        }

        // after reopening: the history's reverses and keys are kept, so a rewind reaches before it (by entry here)
        using (var k = Kernel.Kernel.Open(dir))
        {
            Ok(k, "set World/Rock.Transform.localPosition (7, 0, 7)");
            Ok(k, "rename Hero Player");
            long rock = k.History.Timeline.First(e => e.Label.StartsWith("create Rock", StringComparison.Ordinal)).Seq;
            string said = Ok(k, $"rewind World/Rock to #{rock}");
            Expect.Equal("(default)", Get(k, "World/Rock.Transform.localPosition"), "Rock where it was made (no position set), over a reopening: " + said);
            Expect.That(Get(k, "World/Oak.Shape.color").Contains("FF0000"), "the Oak's edits kept");
            Expect.That(Ok(k, "find Player").Length > 0, "the later rename kept");
        }
        Note.Add("rewind the world, one object (exactly: its part of a group only) or a file to \"15 minutes ago\" (or a time, #entry, checkpoint): " +
                 "later unrelated edits stay; one undoable step; works after reopening");
    }
}
