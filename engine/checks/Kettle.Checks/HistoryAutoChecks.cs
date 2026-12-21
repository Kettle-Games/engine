using Kettle.Kernel;
using Kettle.Shells;

namespace Kettle.Checks;

/// <summary>The History panel's "in checkpoints" list tells the checkpoints Kettle made by itself (goal 6: "auto (idle):
/// …") from the ones a person named, and draws them quieter.</summary>
static class HistoryAutoChecks
{
    [Check("history-auto-rows", Order = 60)]
    static void AutoRows()
    {
        if (SourceControl.Run(Path.GetTempPath(), "--version").Code != 0) throw new SkipCheck("git isn't installed");
        Changes.DriverCommand = $"dotnet \"{MeadowChecks.EditorPath().Replace('\\', '/')}\" merge-driver";
        string dir = KernelChecks.Meadow("history-auto-rows");
        foreach (var args in new[] { new[] { "init", "-q", "-b", "main" }, new[] { "config", "user.name", "Kettle Checks" },
                     new[] { "config", "user.email", "checks@kettle.invalid" }, new[] { "config", "commit.gpgsign", "false" } })
            Expect.Equal(0, SourceControl.Run(dir, args).Code, "git " + string.Join(" ", args));
        using var k = Kernel.Kernel.Open(dir);
        foreach (var line in new[] { "changes setup", "set World/Oak.Shape.color #00FF00", "changes save \"greener oak\"", "set World/Oak.Shape.color #FF0000" })
            Expect.That(k.Run(line, Who.Check).Ok, line);
        Expect.That(k.Changes.Auto("idle") != null, "an automatic checkpoint");
        var oak = k.Scene.FindPath("World/Oak")!.Id;
        var lines = k.Changes.ObjectHistory(k.ActiveScene, oak, ObjectId.None, null);
        Expect.That(lines.Count(HistoryPanel.IsAuto) == 1 && lines.Any(l => l.Contains("greener oak") && !HistoryPanel.IsAuto(l)),
            "one automatic, the named one not: " + string.Join(" | ", lines));
        Note.Add(string.Join(" | ", lines));
    }
}
