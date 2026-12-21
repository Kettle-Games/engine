using System.Numerics;
using System.Text.Json;
using Kettle.Kernel;
using Kettle.Shells;
using Kettle.Shells.Level;
using Kettle.Shells.Studio;
using Kettle.UI;

namespace Kettle.Checks;

/// <summary>Milestone 11: the studio shell, and both shells editing the same game.</summary>
static class StudioChecks
{
    static string Git(string dir, params string[] args)
    {
        var r = SourceControl.Run(dir, args);
        Expect.Equal(0, r.Code, $"git {string.Join(" ", args)}: {r.Message}");
        return r.Out.Trim();
    }

    /// <summary>The proof: games/Meadow/checks/studio.kcmd, in the real editor with a screen it draws but nobody
    /// watches. The level shell places a rock; the studio renames it, moves it with its gizmo and its inspector, adds a
    /// component, places a pine from the project window, makes an object and renames it from the command bar, undoes
    /// with ctrl+z and names a checkpoint; the level shell picks the rock on its grid and nudges it.</summary>
    [Check("both-shells", Slow = true, Order = 52)]
    static void BothShells()
    {
        string dir = Paths.Scratch("both-shells");
        KernelChecks.CopyMeadow(dir);
        bool git = SourceControl.Run(Path.GetTempPath(), "--version").Code == 0;
        if (git)
        {
            Git(dir, "init", "-q", "-b", "main");
            Git(dir, "config", "user.name", "Kettle Checks");
            Git(dir, "config", "user.email", "checks@kettle.invalid");
            Git(dir, "config", "commit.gpgsign", "false");
            Git(dir, "add", "-A");
            Git(dir, "commit", "-q", "-m", "start");
        }
        var (code, text) = MeadowChecks.Kettle("--headless", "--write", "--project", dir, "--script", "checks/studio.kcmd", "--size", "1280x720");   // in place: a git checkout is otherwise copied
        Expect.Equal(0, code, "kettle --headless --script checks/studio.kcmd\n" + text);
        string outDir = Path.Combine(dir, "build", "script", "studio");

        // every change came from a shell: a click, a drag, a typed field or the command bar
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "end.json")));
        var entries = doc.RootElement.GetProperty("history").EnumerateArray().Select(e => e.GetString()!).ToList();
        Expect.That(entries.Count >= 12, $"the shells made {entries.Count} timeline entries");
        foreach (var e in entries) Expect.That(e.Contains(" mouse:") || e.Contains(" bar:"), "a change that didn't come from a shell: " + e);

        // each shell did its part
        string[] sent = File.ReadAllLines(Path.Combine(outDir, "shell-commands.kcmd"));
        bool Has(string start) => sent.Any(l => l.StartsWith(start, StringComparison.Ordinal));
        Expect.That(Has("place prefabs/rock.prefab.json"), "the level shell placed the rock");
        Expect.That(sent.Any(l => l.StartsWith("set World/Rock.Transform.localPosition (", StringComparison.Ordinal) && !l.Contains("(4.5, ")), "the studio gizmo moved the rock off its cell");
        Expect.That(Has("rename World/Rock Boulder") && Has("add World/Boulder Collider") && Has("place prefabs/pine.prefab.json"), "the studio renamed, added and placed");
        Expect.That(Has("rename Object Marker") && (sent.Contains("undo") || sent.Contains("undo mine")) && Has("checkpoint"), "the command bar, ctrl+z and a checkpoint");
        Expect.That(sent.Contains("set World/Boulder.Transform.localPosition (4, 0, -6)"), "the level shell nudged what the studio moved");

        // the lines alone, replayed on a fresh copy, make the same saved scene
        string replayDir = Paths.Scratch("both-shells-replay");
        KernelChecks.CopyMeadow(replayDir);
        using (var k = Kernel.Kernel.Open(replayDir))
        {
            var live = new LiveBridge(k, new Runtime { Deterministic = true });
            live.Start();
            foreach (var line in sent)
            {
                var a = k.Run(line, Who.Check);
                Expect.That(a.Ok, $"replay `{line}`: {a.Text}");
            }
            k.Save();
        }
        const string scene = "scenes/meadow.scene.json";
        string saved = File.ReadAllText(Path.Combine(dir, scene));
        Expect.Equal(Ids(File.ReadAllText(Path.Combine(replayDir, scene))), Ids(saved), "the shells' saved scene = their command lines replayed");
        var data = SceneFormat.Read(saved, scene);
        var boulder = data.FindPath("World/Boulder") ?? throw new CheckFailed("no World/Boulder in the saved scene");
        Expect.Equal(1, boulder.Components.Count(c => c.Type == "Collider"), "the added Collider was saved (the rock had none on its root)");
        Expect.That(data.FindPath("World/Pine") != null && data.FindPath("Object") != null && data.FindPath("Marker") == null, "the pine and the object were saved, the undone rename wasn't");

        // the pictures: the studio's panels around a 3D view of the ground
        var img = StbImageSharp.ImageResult.FromMemory(File.ReadAllBytes(Path.Combine(outDir, "2-inspector.png")), StbImageSharp.ColorComponents.RedGreenBlue);
        (int r, int g, int b) Px(int x, int y) { int i = (y * img.Width + x) * 3; return (img.Data[i], img.Data[i + 1], img.Data[i + 2]); }
        var panel = Px(100, 400);
        var ground = Px(600, 440);
        Expect.That(ground.g > ground.r && ground.g > ground.b && ground.g > 120, $"the scene view shows the ground, got {ground}");
        // the hierarchy is a panel over the picture: solid and dark (Dark), or a dark glass tint over the world (Frost)
        static float Luma((int r, int g, int b) p) => 0.2126f * p.r + 0.7152f * p.g + 0.0722f * p.b;
        Expect.That(Luma(panel) < Luma(ground) * 0.75f, $"the hierarchy panel darkens what's under it, got {panel} against the ground's {ground}");
        var sky = Px(400, 60);   // beside the run pill (centred, 232 wide), not under it
        Expect.That(sky.b > sky.r && sky.b > 150, $"and the sky above it, got {sky}");
        Note.Add($"{sent.Length} lines from two shells, {entries.Count} timeline entries; the replay saves the same scene");
    }

    /// <summary>Locks in both shells, in a shared session: ada drags the oak with the studio's gizmo, which locks it;
    /// bo's level shell shows the lock and can't drag it; when ada lets go, bo sees the oak moved and the lock gone.
    /// Both shells' History panels list the people.</summary>
    [Check("shell-locks", Order = 53)]
    static void Locks()
    {
        using var room = new SessionChecks.Room("shell-locks");
        var ada = room.Join("ada", Role.Editor);
        var bo = room.Join("bo", Role.Editor);
        var font = UiFont.LoadSystem(sprites: Icons.Sprites);
        var canvasA = new UiCanvas(font);
        var canvasB = new UiCanvas(font);
        canvasA.Begin(1280, 720);
        canvasB.Begin(1280, 720);
        using var studio = new StudioShell(ada.Kernel);
        using var level = new LevelShell(bo.Kernel);
        void A(ShellInput i) { studio.Frame(i, canvasA, null); room.Settle(); }
        void B(ShellInput i) { level.Frame(i, canvasB, null); room.Settle(); }
        var idle = new ShellInput { Pointer = new(-1, -1) };
        A(idle); B(idle);

        // ada selects the oak in the hierarchy, then starts dragging its x handle
        var row = studio.Find("hierarchy World/Oak") ?? throw new CheckFailed("no Oak in the studio's hierarchy");
        A(new ShellInput { Pointer = row.Center });
        A(new ShellInput { Pointer = row.Center, Pressed = true, Released = true });
        Expect.Equal("World/Oak", Selection(ada.Kernel), "ada selected the oak");
        A(idle);
        var handle = (studio.Find("move x") ?? throw new CheckFailed("no gizmo on the oak")).Center;
        A(new ShellInput { Pointer = handle, Pressed = true, Held = true });
        A(new ShellInput { Pointer = handle + new Vector2(30, 0), Held = true });
        var oak = ada.Kernel.Scene.FindPath("World/Oak")!.Id;
        Expect.Equal("ada", bo.Locks.GetValueOrDefault(oak), "bo's copy knows ada holds the oak");
        Expect.Equal("ada", Lines.LockedBy(bo.Kernel, oak), "bo's shells see the lock");
        Expect.Equal(null, Lines.LockedBy(ada.Kernel, oak), "ada's own lock doesn't stop ada");

        // bo's level shell: pressing on the oak to drag it is refused, saying who holds it
        B(idle);
        var at = level.ScreenOf(LevelShell.SavedWorld(bo.Kernel.Scene, oak))!.Value;
        B(new ShellInput { Pointer = at });
        B(new ShellInput { Pointer = at, Pressed = true, Held = true });
        Expect.That(level.Commands.LastAnswer.Contains("locked by ada"), "bo's drag is refused: " + level.Commands.LastAnswer);
        B(new ShellInput { Pointer = at, Released = true });
        Expect.That(!level.Commands.Sent.Any(l => l.StartsWith("set ", StringComparison.Ordinal)), "bo sent no move");

        // ada lets go: one move, the lock is gone, and bo has the oak where ada put it
        A(new ShellInput { Pointer = handle + new Vector2(60, 0), Held = true });
        A(new ShellInput { Pointer = handle + new Vector2(60, 0), Released = true });
        Expect.Equal(0, bo.Locks.Count, "the lock went with the drag");
        var moved = studio.Commands.Sent.Where(l => l.StartsWith("set World/Oak.Transform.localPosition", StringComparison.Ordinal)).ToList();
        Expect.Equal(1, moved.Count, "the whole drag is one command");
        room.Same("after ada's drag");
        Expect.That(Placement.World(bo.Kernel.Scene, oak).Translation.X > 4.5f, "bo sees the oak moved along x: " + Placement.World(bo.Kernel.Scene, oak).Translation);

        // both History panels: the people, and the move on the timeline
        studio.BottomTab = 3; level.RightTab = 2;
        A(idle); B(idle);
        var mine = ada.Kernel.History.Timeline.LastOrDefault(e => e.Label.Contains("Oak.Transform.localPosition")) ?? throw new CheckFailed("ada's timeline has no move");
        var theirs = bo.Kernel.History.Timeline.LastOrDefault(e => e.Kind == EntryKind.Shared && e.Label.Contains("Oak")) ?? throw new CheckFailed("bo's timeline has no shared move");
        Expect.That(studio.Find("entry #" + mine.Seq) != null, "the studio's History panel lists the move");
        Expect.That(level.Find("entry #" + theirs.Seq) != null, "the level shell's History panel lists ada's move: " + theirs);
        Expect.That(studio.History.RowText(mine.Seq) is { } myRow && myRow.StartsWith("Oak · position ", StringComparison.Ordinal) && !myRow.Contains("Transform"),
            "the studio's History row is in plain words: " + studio.History.RowText(mine.Seq));
        Expect.That(level.History.RowText(theirs.Seq) is { } row2 && row2.StartsWith("peer: Oak · position ", StringComparison.Ordinal),
            "the level shell's row says it came from someone else: " + level.History.RowText(theirs.Seq));
        Note.Add($"ada's drag locked the oak for bo's level shell and moved it in one command: {moved[0]}");
    }

    static string Selection(Kernel.Kernel k) => string.Join(",", k.Selection.Selected.Select(id => k.Scene.PathOf(id)));

    static string Ids(string text)
    {
        var map = new Dictionary<string, int>();
        return System.Text.RegularExpressions.Regex.Replace(text, "\"[0-9a-f]{16}\"", m => map.TryGetValue(m.Value, out int i) ? $"\"id{i}\"" : $"\"id{map[m.Value] = map.Count}\"");
    }
}

/// <summary>Milestone 11: before-and-after pictures of scene changes between two checkpoints, as a pull request's CI
/// posts them (engine/ci/pr-pictures.sh).</summary>
static class PictureChecks
{
    [Check("scene-pictures", Slow = true, Order = 54)]
    static void ScenePictures()
    {
        if (SourceControl.Run(Path.GetTempPath(), "--version").Code != 0) throw new SkipCheck("git isn't installed");
        string dir = Paths.Scratch("scene-pictures");
        KernelChecks.CopyMeadow(dir);
        string Git(params string[] args)
        {
            var r = SourceControl.Run(dir, args);
            Expect.Equal(0, r.Code, $"git {string.Join(" ", args)}: {r.Message}");
            return r.Out.Trim();
        }
        Git("init", "-q", "-b", "main");
        Git("config", "user.name", "Kettle Checks");
        Git("config", "user.email", "checks@kettle.invalid");
        Git("config", "commit.gpgsign", "false");
        Git("add", "-A");
        Git("commit", "-q", "-m", "start");
        var (code, text) = MeadowChecks.Kettle("do", "--project", dir, "set World/Oak.Transform.localPosition (1, 0, 5)", "place prefabs/rock.prefab.json in World at (-3, 0, 2)");
        Expect.Equal(0, code, "kettle do\n" + text);
        Git("add", "-A");
        Git("commit", "-q", "-m", "move the oak, add a rock");

        string outDir = Path.Combine(dir, "build", "pr");
        (code, text) = MeadowChecks.Kettle("pictures", "--project", dir, "--from", "HEAD~1", "--to", "HEAD", "--out", outDir, "--size", "480x270",
            "--image-url", "https://example.invalid/pr-1/Meadow");
        Expect.Equal(0, code, "kettle pictures\n" + text);
        string md = File.ReadAllText(Path.Combine(outDir, "pictures.md"));
        Expect.That(md.Contains("scenes/meadow.scene.json") && md.Contains("Oak") && md.Contains("added World/Rock"), "the changes in plain words:\n" + md);
        Expect.That(md.Contains("](https://example.invalid/pr-1/Meadow/meadow/compare.png)"), "the picture's link for the comment:\n" + md);
        string pics = Path.Combine(outDir, "meadow");
        foreach (var f in new[] { "before.png", "after.png", "compare.png" }) Expect.That(File.Exists(Path.Combine(pics, f)), f + " made");
        var before = StbImageSharp.ImageResult.FromMemory(File.ReadAllBytes(Path.Combine(pics, "before.png")), StbImageSharp.ColorComponents.RedGreenBlue);
        var after = StbImageSharp.ImageResult.FromMemory(File.ReadAllBytes(Path.Combine(pics, "after.png")), StbImageSharp.ColorComponents.RedGreenBlue);
        var compare = StbImageSharp.ImageResult.FromMemory(File.ReadAllBytes(Path.Combine(pics, "compare.png")), StbImageSharp.ColorComponents.RedGreenBlue);
        Expect.Equal(480, before.Width, "picture width");
        Expect.That(compare.Width > 2 * 480 && compare.Height >= 270, $"side by side: {compare.Width}x{compare.Height}");
        int differ = 0;
        for (int i = 0; i < before.Data.Length; i += 3)
            if (Math.Abs(before.Data[i] - after.Data[i]) + Math.Abs(before.Data[i + 1] - after.Data[i + 1]) + Math.Abs(before.Data[i + 2] - after.Data[i + 2]) > 30) differ++;
        double share = differ / (double)(before.Width * before.Height);
        Expect.That(share > 0.002 && share < 0.25, $"before and after differ where things changed ({share:P1} of the picture)");

        // nothing changed: a summary that says so and no picture
        (code, text) = MeadowChecks.Kettle("pictures", "--project", dir, "--from", "HEAD", "--to", "HEAD", "--out", Path.Combine(dir, "build", "none"));
        Expect.Equal(0, code, "kettle pictures with nothing changed\n" + text);
        Expect.That(File.ReadAllText(Path.Combine(dir, "build", "none", "pictures.md")).Contains("No scene changed"), "says nothing changed");
        Note.Add($"two commits apart: {share:P1} of the picture changed; summary and link ready for a pull request comment");
    }
}
