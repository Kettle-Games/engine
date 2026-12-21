using Kettle.Kernel;
using Kettle.Shells;
using Kettle.Shells.Studio;
using Kettle.UI;

namespace Kettle.Checks;

/// <summary>The Changes panel's pictures (goal 9): its Pictures button asks for what changed since the last checkpoint
/// (or the conflicts, when there are some), sends `changes pictures`, and lists each changed scene with its before and
/// after; with no host to draw (a check's kernel) the words still come.</summary>
static class ChangesPanelChecks
{
    [Check("editor-changes-pictures", Order = 61)]
    static void Pictures()
    {
        if (SourceControl.Run(Path.GetTempPath(), "--version").Code != 0) throw new SkipCheck("git isn't installed");
        Changes.DriverCommand = $"dotnet \"{MeadowChecks.EditorPath().Replace('\\', '/')}\" merge-driver";
        string dir = KernelChecks.Meadow("editor-changes-pictures");
        foreach (var args in new[] { new[] { "init", "-q", "-b", "main" }, new[] { "config", "user.name", "Kettle Checks" },
                     new[] { "config", "user.email", "checks@kettle.invalid" }, new[] { "config", "commit.gpgsign", "false" } })
            Expect.Equal(0, SourceControl.Run(dir, args).Code, "git " + string.Join(" ", args));
        using var k = Kernel.Kernel.Open(dir);
        foreach (var line in new[] { "changes setup", "changes save \"start\"", "create Ball in World with Shape mesh=sphere color=#FF2020" })
            Expect.That(k.Run(line, Who.Check).Ok, line);

        var c = EditorChecks.CanvasAt(1, out _);
        using var studio = new StudioShell(k) { Panels = PanelMode.All, BottomTab = 2 };
        var d = new EditorChecks.Driver(studio, c);
        void Idle(int n = 2) { for (int i = 0; i < n; i++) d.Frame(new ShellInput { Pointer = new(-1, -1), Dt = 1 / 60f }); }
        // bytes a frame over 30 frames in which the panel didn't read git again (it does every few seconds)
        long Steady()
        {
            for (int tries = 0; tries < 5; tries++)
            {
                int refreshes = studio.ChangesTab.Refreshes;
                long at = GC.GetAllocatedBytesForCurrentThread();
                Idle(30);
                long b = (GC.GetAllocatedBytesForCurrentThread() - at) / 30;
                if (studio.ChangesTab.Refreshes == refreshes) return b;
            }
            throw new InvalidOperationException("the panel read git in every window");
        }
        Idle();
        Expect.That(studio.ChangesTab.PicturesKind == null, "no pictures until asked for");
        var button = studio.Find("changes Pictures");
        Expect.That(button != null, "the Changes tab has a Pictures button");
        int sent = k.History.Timeline.Count;
        d.Click(button!.Value.Center);
        Idle();
        var titles = studio.ChangesTab.PictureTitles.ToList();
        Expect.That(studio.ChangesTab.PicturesKind == "since" && titles.Count == 1 && titles[0].Contains("meadow"),
            $"since the last checkpoint: the meadow ({studio.ChangesTab.PicturesKind}: {string.Join(" | ", titles)}; {studio.ChangesTab.PicturesNote})");
        Expect.That(studio.Find("pictures close") != null, "with a close button");

        // shown, they cost the frame next to nothing (until their files are there, a look every 15 frames)
        Idle(400);   // past the command's toast
        long bytes = Steady();

        // nothing left to show once checkpointed
        Expect.That(k.Run("changes save \"a ball\"", Who.Check).Ok, "checkpoint");
        d.Click(studio.Find("changes Pictures")!.Value.Center);
        Idle();
        Expect.That(studio.ChangesTab.PictureTitles.Count() == 0 && studio.ChangesTab.PicturesNote == "nothing changed since the last checkpoint",
            "then nothing changed: " + studio.ChangesTab.PicturesNote);
        d.Click(studio.Find("pictures close")!.Value.Center);
        Idle();
        Expect.That(studio.ChangesTab.PicturesKind == null, "closed");
        Idle(400);
        long plain = Steady();
        Expect.That(bytes <= plain + 64, $"{bytes} B a frame with the pictures shown, {plain} B closed");
        Note.Add($"Pictures: the meadow since the last checkpoint ({titles[0]}), {bytes - plain} B a frame for showing them; nothing after a checkpoint; closed");
    }
}
