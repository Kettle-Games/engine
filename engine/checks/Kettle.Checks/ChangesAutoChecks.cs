using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>Goal 6: checkpoints made by themselves — once the editor has been idle a while, before a step git can't
/// undo (switching branch, getting the latest, merging, restoring), on closing — so nobody thinks about commits.
/// Named checkpoints stay as they were.</summary>
static class ChangesAutoChecks
{
    static string Git(string dir, params string[] args)
    {
        var r = SourceControl.Run(dir, args);
        Expect.Equal(0, r.Code, $"git {string.Join(" ", args)}: {r.Message}");
        return r.Out.Trim();
    }

    static string Ok(Kernel.Kernel k, string line)
    {
        var a = k.Run(line, Who.Check);
        Expect.That(a.Ok, $"`{line}` was refused: {a.Text}");
        return a.Text;
    }

    [Check("changes-auto", Slow = true, Order = 19)]
    static void Auto()
    {
        if (SourceControl.Run(Path.GetTempPath(), "--version").Code != 0) throw new SkipCheck("git isn't installed");
        Changes.DriverCommand = $"dotnet \"{MeadowChecks.EditorPath().Replace('\\', '/')}\" merge-driver";

        // a plain git checkout Kettle wasn't set up in is never committed to unasked
        string plain = KernelChecks.Meadow("changes-auto-plain");
        Git(plain, "init", "-q", "-b", "main");
        using (var k = Kernel.Kernel.Open(plain))
        {
            Ok(k, "set World/Oak.Shape.color #FF0000");
            Expect.That(k.Changes.Idle(DateTime.UtcNow.AddHours(1)) == null && !k.Changes.AutoApplies, "no automatic checkpoint where `changes setup` wasn't run");
            Expect.That(Ok(k, "changes auto").Contains("isn't set up"), "and it says why");
        }

        string dir = KernelChecks.Meadow("changes-auto");
        Git(dir, "init", "-q", "-b", "main");
        Git(dir, "config", "user.name", "Kettle Checks"); Git(dir, "config", "user.email", "checks@kettle.invalid"); Git(dir, "config", "commit.gpgsign", "false");
        using var k2 = Kernel.Kernel.Open(dir);
        Ok(k2, "changes setup");
        Ok(k2, "changes save \"start\"");
        Expect.That(Ok(k2, "changes auto").Contains("on (after 60 s idle"), "on once set up");
        int Commits() => Git(dir, "rev-list", "--count", "HEAD") is var c ? int.Parse(c) : 0;
        int before = Commits();

        // idle: not yet, then once, then not again until there's something new
        Ok(k2, "set World/Oak.Shape.color #FF0000");
        var now = DateTime.UtcNow;
        Expect.That(k2.Changes.Idle(now) == null, "not while the edit is fresh");
        // the waiting path costs nothing a frame
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) k2.Changes.Idle(now);
        Expect.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - bytes, "an idle check that has nothing to do allocates nothing");
        Expect.That(k2.Changes.Idle(now + Changes.IdleAfter + TimeSpan.FromSeconds(1)) != null, "a checkpoint once idle");
        string msg = Git(dir, "log", "-1", "--format=%s");
        Expect.That(msg.StartsWith("auto (idle): ") && msg.Contains("Oak"), "named for what changed: " + msg);
        Expect.That(k2.Changes.Idle(now + TimeSpan.FromMinutes(5)) == null && Commits() == before + 1, "and only once for that edit");

        // before a step git can't undo: switching branch with an edit not yet in a checkpoint
        Ok(k2, "changes branch side");
        Ok(k2, "set World/Ground.Shape.color #00FF00");
        Ok(k2, "changes switch main");
        Expect.That(Git(dir, "log", "-1", "--format=%s", "side").StartsWith("auto (before switching branch)"), "the edit was kept on side before switching");
        Expect.That(Ok(k2, "get World/Ground.Shape.color") != "\"#00FF00\"", "main hasn't it");
        Ok(k2, "changes switch side");
        Expect.Equal("\"#00FF00\"", Ok(k2, "get World/Ground.Shape.color"), "side has it");
        Ok(k2, "changes switch main");

        // before restore; named checkpoints as ever
        Ok(k2, "set World/Oak.Shape.color #0000FF");
        Ok(k2, "changes restore World/Oak from HEAD~1");
        Expect.That(Git(dir, "log", "-1", "--format=%s").StartsWith("auto (before restore)"), "the blue oak kept before restoring over it");
        Ok(k2, "changes save \"a named one\"");
        Expect.Equal("a named one", Git(dir, "log", "-1", "--format=%s"), "a named checkpoint keeps its name");

        // off: nothing by itself; on closing (what the editor calls as it quits)
        Ok(k2, "changes auto off");
        Ok(k2, "set World/Oak.Shape.color #FFFFFF");
        Expect.That(k2.Changes.Idle(DateTime.UtcNow.AddHours(1)) == null, "off: no checkpoint when idle");
        Ok(k2, "changes auto on");
        Expect.That(k2.Changes.Auto("closing") != null && Git(dir, "log", "-1", "--format=%s").StartsWith("auto (closing)"), "a checkpoint on closing");
        Expect.Equal("", Git(dir, "status", "--porcelain"), "nothing left out");
        Note.Add("checkpoints by themselves after 60 s idle (once per edit, nothing allocated while waiting), before switching branch and restoring, on closing; " +
                 "never in a checkout without `changes setup`; named ones unchanged");
    }
}
