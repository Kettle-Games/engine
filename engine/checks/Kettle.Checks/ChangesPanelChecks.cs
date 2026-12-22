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

        // Focus (the editor as people use it): History's row says what changed since the checkpoint; its Pictures
        // button opens the Changes window over the middle; Escape closes it
        Expect.That(k.Run("create Bush in World with Shape mesh=sphere color=#20A020", Who.Check).Ok, "a bush");
        Expect.That(k.Run("set World/Bush.Transform.localScale (2, 2, 2)", Who.Check).Ok, "its scale, set for the first time");
        using var focus = new StudioShell(k) { Panels = PanelMode.Focus };
        var f = new EditorChecks.Driver(focus, c);
        void FIdle(int n = 2) { for (int i = 0; i < n; i++) f.Frame(new ShellInput { Pointer = new(-1, -1), Dt = 1 / 60f }); }
        FIdle();
        f.Click(focus.Find("history")!.Value.Center);
        FIdle();
        Expect.That(focus.Showing == StudioShell.Menu.History && focus.Find("history pictures") != null, "History shows the checkpoint row with Pictures");
        string scaled = focus.Versions.Rows.FirstOrDefault(r => r.What.Contains("scale"))?.What;
        Expect.Equal("set scale to 2, 2, 2", scaled, "a field set for the first time reads \"set … to\", not \"nothing →\"");
        f.Click(focus.Find("history pictures")!.Value.Center);
        FIdle();
        var focusTitles = focus.ChangesTab.PictureTitles.ToList();
        Expect.That(focus.ChangesOpen && focus.Showing == StudioShell.Menu.None && focus.ChangesTab.PicturesKind == "since" && focusTitles.Count == 1,
            $"Pictures opens the Changes window: {focus.ChangesTab.PicturesKind}: {string.Join(" | ", focusTitles)}");
        Expect.That(focus.Find("changes close") != null && focus.Find("changes incoming") != null && focus.Find("Checkpoint") == null,
            "with its kinds and Esc, and no developer top bar");
        f.Frame(new ShellInput { Pointer = new(-1, -1), Keys = ShellKeys.Escape });
        FIdle();
        Expect.That(!focus.ChangesOpen && focus.ChangesTab.PicturesKind == null, "Escape closes it");
        Note.Add($"Pictures: the meadow since the last checkpoint ({titles[0]}), {bytes - plain} B a frame for showing them; nothing after a checkpoint; closed; in Focus, History → Pictures opens the Changes window, Esc closes it");
    }
}

static class WidePictureChecks
{
    /// <summary>A wide picture is cover-cropped, not stretched: a 4:3 image's top and bottom are cut to make 16:9,
    /// its middle kept, and a pixel is the average of those under it.</summary>
    [Check("ui-wide-picture-crop", Order = 61)]
    static void Crop()
    {
        // 640 × 480: rows 0-59 red, 60-419 green, 420-479 blue (16:9 of 640 wide is 360 tall: rows 60-419)
        const int sw = 640, sh = 480;
        var src = new byte[sw * sh * 4];
        for (int y = 0; y < sh; y++)
            for (int x = 0; x < sw; x++)
            {
                int i = (y * sw + x) * 4;
                src[i] = (byte)(y < 60 ? 255 : 0); src[i + 1] = (byte)(y is >= 60 and < 420 ? 255 : 0); src[i + 2] = (byte)(y >= 420 ? 255 : 0); src[i + 3] = 255;
            }
        var px = Kettle.UI.Thumbnails.CoverCrop(src, sw, sh, Kettle.UI.IPictureAtlas.WideWidth, Kettle.UI.IPictureAtlas.WideHeight);
        Expect.Equal(512 * 288 * 4, px.Length, "512 × 288 RGBA8");
        int red = 0, blue = 0, green = 0;
        for (int i = 0; i < px.Length; i += 4) { if (px[i] > 8) red++; if (px[i + 2] > 8) blue++; if (px[i + 1] == 255) green++; }
        Expect.That(red == 0 && blue == 0 && green == 512 * 288, $"only the middle is kept: {red} red, {blue} blue, {green} of {512 * 288} green");
        Note.Add("640 × 480 → 512 × 288: the 4:3 image's top and bottom cut, its middle kept, averaged");
    }
}
