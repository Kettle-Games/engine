using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>Goal 9's `share` and `get latest` against a real remote: a bare repository on this machine (no network)
/// and two clones of it, ada's and bo's. Concurrent edits merge object by object as they're pushed and pulled both
/// ways; one who shares second is told to get the latest first; a real conflict is settled and shared. Then the same
/// while a session is live: ada's copy is in a session with cy, bo shares from outside, ada gets the latest and cy
/// sees it at once; cy's edit, checkpointed and shared by ada, reaches bo.</summary>
static class ChangesRemoteChecks
{
    const string Scene = "scenes/meadow.scene.json";

    static string Git(string dir, params string[] args)
    {
        var r = SourceControl.Run(dir, args);
        Expect.Equal(0, r.Code, $"git {string.Join(" ", args)} in {Path.GetFileName(dir)}: {r.Message}");
        return r.Out.Trim();
    }

    static void Identity(string dir, string name)
    {
        Git(dir, "config", "user.name", name);
        Git(dir, "config", "user.email", name.ToLowerInvariant() + "@kettle.invalid");
        Git(dir, "config", "commit.gpgsign", "false");
    }

    static string Ok(Func<string, Answer> run, string line)
    {
        var a = run(line);
        Expect.That(a.Ok, $"`{line}` was refused: {a.Text}");
        return a.Text;
    }

    static string No(Func<string, Answer> run, string line, string why)
    {
        Answer a;
        try { a = run(line); } catch (CommandError e) { a = Answer.No(e.Message); }
        Expect.That(!a.Ok && a.Text.Contains(why), $"`{line}` refused with \"{why}\": {a.Text}");
        return a.Text;
    }

    static string Roots(Kernel.Kernel k) => string.Join(" ", k.Workspace.Scene(Scene).Data.Roots.Select(id => k.Workspace.Scene(Scene).Data.Get(id).Name));

    [Check("changes-remote", Slow = true, Order = 19)]
    static void Remote()
    {
        if (SourceControl.Run(Path.GetTempPath(), "--version").Code != 0) throw new SkipCheck("git isn't installed");
        Changes.DriverCommand = $"dotnet \"{MeadowChecks.EditorPath().Replace('\\', '/')}\" merge-driver";
        string root = Paths.Scratch("changes-remote");
        string remote = Path.Combine(root, "remote.git"), adaDir = KernelChecks.Meadow("changes-remote-ada"), boDir = Path.Combine(root, "bo");
        Directory.CreateDirectory(remote);
        Git(remote, "init", "-q", "--bare", "-b", "main");

        // ada starts the project and shares it; bo clones it
        Git(adaDir, "init", "-q", "-b", "main");
        Identity(adaDir, "Ada");
        Git(adaDir, "remote", "add", "origin", remote);
        using var ada = Kernel.Kernel.Open(adaDir);
        Answer A(string l) => ada.Run(l, Who.Check);
        Ok(A, "changes setup");
        Ok(A, "changes save \"start\"");
        Expect.That(Ok(A, "changes share").Contains("main"), "ada shares main");
        Git(root, "clone", "-q", remote, boDir);
        Identity(boDir, "Bo");
        using var bo = Kernel.Kernel.Open(boDir);
        Answer B(string l) => bo.Run(l, Who.Check);
        Ok(B, "changes setup");   // the driver is per clone (.git/config); .gitattributes came with the clone
        Expect.Equal("Sun Camera World Player", Roots(bo), "bo has the project");

        // both edit at once: different properties of the Oak (one line of the file), a reorder there, an addition here
        Ok(A, "set World/Oak.Shape.color #FF0000");
        Ok(A, "reparent Player to root at 0");
        Ok(A, "changes save \"ada: red oak, player first\"");
        Ok(B, "set World/Oak.Shape.mesh cube");
        Ok(B, "create Rock in World with Shape mesh=sphere");
        Ok(B, "changes save \"bo: cube oak, a rock\"");
        Ok(A, "changes share");
        No(B, "changes share", "changes get latest");          // ada shared first: bo is told what to do
        string got = Ok(B, "changes get latest");
        Expect.That(got.StartsWith("got the latest") && !got.Contains("conflict"), "bo takes ada's in, cleanly: " + got);
        Expect.Equal("\"#FF0000\"", Ok(B, "get World/Oak.Shape.color"), "ada's color at bo's");
        Expect.Equal("\"cube\"", Ok(B, "get World/Oak.Shape.mesh"), "bo's mesh kept");
        Expect.Equal("Player Sun Camera World", Roots(bo), "ada's reorder at bo's");
        Expect.Equal("", Git(boDir, "status", "--porcelain"), "the merge is committed at bo's");
        Ok(B, "changes share");
        got = Ok(A, "changes get latest");
        Expect.That(Ok(A, "get World/Oak.Shape.mesh") == "\"cube\"" && A("get World/Rock").Ok, "bo's mesh and rock at ada's: " + got);
        Expect.Equal(File.ReadAllText(Path.Combine(boDir, Scene)), File.ReadAllText(Path.Combine(adaDir, Scene)), "the two clones' scenes are the same");

        // a real conflict: both change the Oak's color
        Ok(A, "set World/Oak.Shape.color #00FF00");
        Ok(A, "changes save");
        Ok(A, "changes share");
        Ok(B, "set World/Oak.Shape.color #0000FF");
        Ok(B, "set Sun.Light.intensity 3");
        Ok(B, "changes save");
        got = Ok(B, "changes get latest");
        Expect.That(got.Contains("1 conflict") && got.Contains("World/Oak.Shape.color"), "one conflict, the Oak's color: " + got);
        No(B, "changes share", "conflict");                    // not shared half-merged
        Ok(B, "changes resolve World/Oak.Shape.color theirs");
        Ok(B, "changes save");
        Ok(B, "changes share");
        Ok(A, "changes get latest");
        Expect.Equal("\"#00FF00\"", Ok(A, "get World/Oak.Shape.color"), "settled with ada's green, everywhere");
        Expect.Equal("3", Ok(A, "get Sun.Light.intensity"), "and bo's sun reached ada");
        Expect.Equal(File.ReadAllText(Path.Combine(boDir, Scene)), File.ReadAllText(Path.Combine(adaDir, Scene)), "the same again after the conflict");

        // live: ada's copy is the owner's in a session (served from a copy of it, as `kettle share` does) with cy
        string hostDir = Path.Combine(root, "host"), cyDir = Path.Combine(root, "cy");
        CopyTree(adaDir, hostDir); CopyTree(adaDir, cyDir);
        ada.Dispose();
        using var server = new SessionServer(Kernel.Kernel.Open(hostDir));
        var (wa, sa) = MemoryWire.Pair(); server.Connect(sa);
        var (wc, sc) = MemoryWire.Pair(); server.Connect(sc);
        var you = new SessionClient(Kernel.Kernel.Open(adaDir), wa, "ada", Role.Owner);
        var cy = new SessionClient(Kernel.Kernel.Open(cyDir), wc, "cy", Role.Editor);
        try
        {
            void Settle() { for (int i = 0; i < 1000; i++) { int n = server.Pump() + you.Pump() + cy.Pump(); if (n == 0) return; } throw new CheckFailed("never settled"); }
            Answer Y(string l) => you.Run(l, Who.Check);
            Answer C(string l) => cy.Run(l, Who.Check);
            Settle();
            Expect.That(you.Welcomed && cy.Welcomed, "both in the session");
            // bo, outside the session, shares an edit
            Ok(B, "set World/Ground.Shape.color #123456");
            Ok(B, "changes save \"bo: ground\"");
            Ok(B, "changes share");
            // cy edits in the session meanwhile; ada checkpoints the session's state before getting the latest
            Ok(C, "create Bench in World with Shape mesh=cube");
            Settle();
            Ok(Y, "changes save \"session: a bench\"");
            got = Ok(Y, "changes get latest");
            Settle();
            Expect.That(!got.Contains("conflict"), "the latest merges with the session's bench: " + got);
            Expect.Equal("\"#123456\"", cy.Kernel.Run("get World/Ground.Shape.color", Who.Check).Text, "bo's ground reaches cy, in the session, at once");
            Expect.Equal("\"#123456\"", server.Kernel.Run("get World/Ground.Shape.color", Who.Check).Text, "and the session's own copy");
            Expect.That(cy.Kernel.Run("get World/Bench", Who.Check).Ok, "cy's bench is still there");
            // what the session made goes out: it was checkpointed before the latest, so ada just shares; bo gets cy's bench
            No(Y, "changes save", "nothing to save");
            Ok(Y, "changes share");
            Ok(B, "changes get latest");
            Expect.That(B("get World/Bench").Ok, "cy's bench, made in the session, reaches bo through ada's share");
            Expect.Equal(SceneFormat.Write(server.Kernel.Workspace.Scene(Scene).Data, server.Kernel.Workspace.Files.PathOf),
                SceneFormat.Write(cy.Kernel.Workspace.Scene(Scene).Data, cy.Kernel.Workspace.Files.PathOf), "cy's copy is the session's");
        }
        finally
        {
            you.Kernel.Dispose(); you.Dispose(); cy.Kernel.Dispose(); cy.Dispose(); server.Kernel.Dispose();
        }
        Note.Add("a bare remote and two clones: concurrent edits merged both ways by object, a second sharer told to get the latest, " +
                 "a conflict settled and shared; live, the latest reached a session member at once and the session's edit reached the other clone");
    }

    /// <summary>Goal 9: `changes restore <file> from <checkpoint>` for files that aren't open: a prefab (opened beside
    /// the scene and changed in place), a sound overwritten since (put back whole, same file ID) and one deleted since
    /// (back with the ID it had, so what uses it still finds it). Each is one undoable step.</summary>
    [Check("changes-restore-closed", Slow = true, Order = 19)]
    static void RestoreClosed()
    {
        if (SourceControl.Run(Path.GetTempPath(), "--version").Code != 0) throw new SkipCheck("git isn't installed");
        Changes.DriverCommand = $"dotnet \"{MeadowChecks.EditorPath().Replace('\\', '/')}\" merge-driver";
        string dir = KernelChecks.Meadow("changes-restore-closed");
        Git(dir, "init", "-q", "-b", "main");
        Identity(dir, "Ada");
        using var k = Kernel.Kernel.Open(dir);
        Answer K(string l) => k.Run(l, Who.Check);
        Ok(K, "changes setup");
        Ok(K, "changes save \"start\"");
        string first = Git(dir, "rev-parse", "--short", "HEAD");
        const string Rock = "prefabs/rock.prefab.json", Jump = "sounds/jump.wav", Land = "sounds/land.wav";
        byte[] jump = File.ReadAllBytes(Path.Combine(dir, Jump)), land = File.ReadAllBytes(Path.Combine(dir, Land));
        var landId = k.Workspace.Files.Get(Land).Id;

        // changed since, none of them open: the rock's color by hand, the jump sound overwritten, the land sound deleted
        string rock = Path.Combine(dir, Rock);
        File.WriteAllText(rock, File.ReadAllText(rock).Replace("\"#8E8E86\"", "\"#FF00FF\""));
        File.WriteAllBytes(Path.Combine(dir, Jump), [1, 2, 3, 4]);
        Ok(K, $"file delete {Land}");
        Ok(K, "changes save \"later\"");
        Expect.That(!k.Workspace.Scenes.ContainsKey(Rock), "the rock prefab isn't open");

        string said = Ok(K, $"changes restore {Rock} from {first}");
        Expect.That(said.Contains("1 change"), "the prefab comes back as one field's change: " + said);
        Expect.Equal("#8E8E86", k.Workspace.Scene(Rock).Data.Objects.SelectMany(o => o.Components).First(c => c.Type == "Shape").Get("color")?.AsString, "the rock's color restored");
        Ok(K, "undo");
        Expect.Equal("#FF00FF", k.Workspace.Scene(Rock).Data.Objects.SelectMany(o => o.Components).First(c => c.Type == "Shape").Get("color")?.AsString, "and undone");
        Ok(K, "redo");

        Ok(K, $"changes restore {Jump} from {first}");
        Expect.That(File.ReadAllBytes(Path.Combine(dir, Jump)).AsSpan().SequenceEqual(jump), "the jump sound's bytes restored");
        No(K, $"changes restore {Jump} from {first}", "already as it was");
        Ok(K, "undo");
        Expect.Equal(4, File.ReadAllBytes(Path.Combine(dir, Jump)).Length, "the overwrite is back after undo");
        Ok(K, "redo");

        Ok(K, $"changes restore {Land} from {first}");
        Expect.That(File.ReadAllBytes(Path.Combine(dir, Land)).AsSpan().SequenceEqual(land), "the deleted land sound is back");
        Expect.Equal(landId, k.Workspace.Files.Get(Land)?.Id ?? default, "with the file ID it had, so references to it hold");
        Ok(K, "undo");
        Expect.That(!File.Exists(Path.Combine(dir, Land)), "undo deletes it again");
        Ok(K, "redo");
        No(K, $"changes restore sounds/never.wav from {first}", "didn't exist");

        Ok(K, "changes auto now");   // what the restores did is in a checkpoint (each restore made one before itself)
        Expect.Equal("", Git(dir, "diff", "--stat", first, "--", Jump, Land, Rock), "the three files are as they were at the first checkpoint");
        Note.Add("a closed prefab, an overwritten sound and a deleted one restored from a checkpoint, each one undoable step; the deleted file keeps its ID");
    }

    static void CopyTree(string from, string to)
    {
        foreach (var d in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
            if (!d.Contains(Path.DirectorySeparatorChar + ".git")) Directory.CreateDirectory(d.Replace(from, to));
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            if (!f.Contains(Path.DirectorySeparatorChar + ".git" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + ".kettle" + Path.DirectorySeparatorChar))
                File.Copy(f, f.Replace(from, to), true);
    }
}
