using Kettle.Kernel;
using static Kettle.Checks.KernelChecks;

namespace Kettle.Checks;

/// <summary>Milestone 6b: changes and merging. Scenes merge object by object and property by property; only the same
/// property changed both ways is a conflict, and it comes back with base, ours and theirs. Through git: branches that
/// touched different objects, or different properties of one object, merge with no hand fixes.</summary>
static class ChangesChecks
{
    const string MeadowScene = "scenes/meadow.scene.json";

    /// <summary>Makes the edits, takes the scene's text, then undoes them (so the kernel is back at base).</summary>
    static string Edited(Kernel.Kernel k, params string[] lines)
    {
        string before = Text(k);
        foreach (var l in lines) Ok(k, l);
        string after = Text(k);
        foreach (var _ in lines) Ok(k, "undo");
        Expect.Equal(before, Text(k), "edits undone");
        return after;
    }

    static string F(SceneData d, string path, string type, string field)
        => d.FindPath(path)?.GetComponent(type)?.Get(field)?.ToJson() ?? "(none)";

    [Check("scene-merge", Order = 18)]
    static void SceneMerge()
    {
        string dir = Meadow("scene-merge");
        using var k = Kernel.Kernel.Open(dir);
        string b = Text(k);

        // different objects, and different properties of one object (Oak's Shape: color here, mesh there — one line in
        // the file, which a line-based merge would call a conflict)
        string o = Edited(k, "set World/Oak.Shape.color #FF0000", "set Sun.Light.intensity 2", "set Sun.Light.color #000000",
            "create Rock in World with Shape mesh=sphere", "rename Camera Eye");
        string t = Edited(k, "set World/Oak.Shape.mesh cube", "set World/Oak.Transform.localPosition [4, 0, 2]",
            "set Sun.Light.color #000000", "create Bush at 0", "delete Player");
        var r = Merge.File(MeadowScene, b, o, t);
        Expect.That(r.Merged, "merged as a scene");
        Expect.That(r.Conflicts.Count == 0, "no conflicts:\n" + string.Join("\n", r.Conflicts));
        var m = SceneFormat.Read(r.Text, "merged");
        Expect.Equal("\"#FF0000\"", F(m, "World/Oak", "Shape", "color"), "ours: Oak's color");
        Expect.Equal("\"cube\"", F(m, "World/Oak", "Shape", "mesh"), "theirs: Oak's mesh");
        Expect.Equal("[4,0,2]", F(m, "World/Oak", "Transform", "localPosition").Replace(" ", ""), "theirs: Oak's position");
        Expect.Equal("2", F(m, "Sun", "Light", "intensity"), "ours: Sun's intensity");
        Expect.Equal("\"#000000\"", F(m, "Sun", "Light", "color"), "the same change on both sides");
        Expect.That(m.FindPath("World/Rock") != null, "ours: a new rock");
        Expect.That(m.FindPath("Bush") != null && m.Roots[0] == m.FindPath("Bush").Id, "theirs: a new bush, first");
        Expect.That(m.FindPath("Eye") != null && m.FindPath("Camera") == null, "ours: the camera renamed");
        Expect.That(m.FindPath("Player") == null, "theirs: the player deleted");
        Expect.Equal(SceneFormat.Write(m), r.Text, "merged text is the scene format");
        // merging the other way round gives the same scene, apart from order
        var r2 = Merge.File(MeadowScene, b, t, o);
        Expect.That(r2.Conflicts.Count == 0, "no conflicts either way");
        var m2 = SceneFormat.Read(r2.Text, "merged2");
        Expect.Equal(m.DepthFirst().Count(), m2.DepthFirst().Count(), "same objects either way");
        foreach (var x in m.DepthFirst())
            Expect.Equal(Snapshot.Take(m, x.Id).ToValue().ToJson().Length, Snapshot.Take(m2, x.Id).ToValue().ToJson().Length, "same " + x.Name + " either way");

        // the merge reaches the open scene as one undoable step, and lands exactly on the merged file
        var e = SceneDiff.Apply(k, MeadowScene, m, Who.Check, "merge");
        Expect.That(e != null, "applied");
        Expect.Equal(r.Text, Text(k), "the kernel's scene is the merged scene");
        Ok(k, "undo");
        Expect.Equal(b, Text(k), "one undo goes back");
        Ok(k, "redo");
        Expect.Equal(r.Text, Text(k), "and redo forward");
        Ok(k, "undo");

        // a real conflict: the same property changed both ways — the result keeps ours and says what each side had
        o = Edited(k, "set World/Oak.Shape.color #00FF00", "set Player.Walker.speed 6");
        t = Edited(k, "set World/Oak.Shape.color #0000FF", "delete Player");
        r = Merge.File(MeadowScene, b, o, t);
        Expect.Equal(2, r.Conflicts.Count, "two conflicts:\n" + string.Join("\n", r.Conflicts));
        var c = r.Conflicts.Single(x => x.Property == "color");
        Expect.Equal("World/Oak.Shape.color", c.Where, "where");
        Expect.Equal("\"#6B4A2B\"", c.Base.ToJson(), "base value");
        Expect.Equal("\"#00FF00\"", c.Ours.ToJson(), "our value");
        Expect.Equal("\"#0000FF\"", c.Theirs.ToJson(), "their value");
        var gone = r.Conflicts.Single(x => x.Property == "(object)");
        Expect.That(gone.Theirs == null && gone.Path == "Player", "deleted there, changed here: " + gone);
        m = SceneFormat.Read(r.Text, "conflicted");
        Expect.Equal("\"#00FF00\"", F(m, "World/Oak", "Shape", "color"), "the file keeps ours");
        Expect.Equal("6", F(m, "Player", "Walker", "speed"), "the changed player is kept");
        Expect.Equal(c, Conflict.FromValue(Value.ParseJson(c.ToValue().ToJson())), "conflicts round-trip as data");

        // other JSON files merge by key, arrays of things with $id by ID
        const string jb = """{"a": 1, "b": 1, "items": [{"$id": "1", "x": 1}, {"$id": "2", "x": 2}]}""";
        const string jo = """{"a": 2, "b": 1, "items": [{"$id": "1", "x": 5}, {"$id": "2", "x": 2}]}""";
        const string jt = """{"a": 1, "b": 3, "items": [{"$id": "1", "x": 1}, {"$id": "2", "x": 7}, {"$id": "3", "x": 3}]}""";
        var j = Value.ParseJson(Merge.File("data.json", jb, jo, jt).Text);
        Expect.Equal("""{"a":2,"b":3,"items":[{"$id":"1","x":5},{"$id":"2","x":7},{"$id":"3","x":3}]}""", j.ToJson().Replace(" ", ""), "JSON merged by key and $id");
        Expect.Equal(1, Merge.File("data.json", jb, jo, jo.Replace("\"a\": 2", "\"a\": 9")).Conflicts.Count, "one JSON conflict");
        Note.Add("10 edits on two sides merge clean; a real conflict keeps base, ours and theirs");
    }

    static string Git(string dir, params string[] args)
    {
        var r = SourceControl.Run(dir, args);
        Expect.Equal(0, r.Code, $"git {string.Join(" ", args)}: {r.Message}");
        return r.Out.Trim();
    }

    [Check("changes-git", Slow = true, Order = 19)]
    static void ThroughGit()
    {
        if (SourceControl.Run(Path.GetTempPath(), "--version").Code != 0) throw new SkipCheck("git isn't installed");
        Changes.DriverCommand = $"dotnet \"{MeadowChecks.EditorPath().Replace('\\', '/')}\" merge-driver";

        // `kettle new` makes a project that's ready for source control
        string fresh = Paths.Scratch("changes-new");
        var (code, text) = MeadowChecks.Kettle("new", Path.Combine(fresh, "Garden"));
        Expect.Equal(0, code, "kettle new\n" + text);
        string attrs = File.ReadAllText(Path.Combine(fresh, "Garden", ".gitattributes"));
        Expect.That(attrs.Contains("*.png filter=lfs") && attrs.Contains("*.wav filter=lfs") && attrs.Contains("*.scene.json merge=kettle"), "LFS and the merge driver in .gitattributes");
        Expect.Equal("scenes/main.scene.json", Project.Load(Path.Combine(fresh, "Garden")).StartScene, "the new project loads");

        string dir = Meadow("changes-git");
        Git(dir, "init", "-q", "-b", "main");
        Git(dir, "config", "user.name", "Kettle Checks");
        Git(dir, "config", "user.email", "checks@kettle.invalid");
        Git(dir, "config", "commit.gpgsign", "false");
        using var k = Kernel.Kernel.Open(dir);
        Expect.That(Ok(k, "changes setup").Contains("merge driver registered"), "setup");
        Ok(k, "changes save \"start\"");
        string first = Git(dir, "rev-parse", "--short", "HEAD");
        Expect.Equal("", Git(dir, "status", "--porcelain"), "everything checked in");
        No(k, "changes save", "nothing to save");

        // a branch edits Oak's mesh and position and adds a rock
        Ok(k, "changes branch feature");
        Ok(k, "set World/Oak.Shape.mesh cube");
        Ok(k, "set World/Oak.Transform.localPosition [4, 0, 2]");
        Ok(k, "create Rock in World with Shape mesh=sphere");
        string said = Ok(k, "changes");
        Expect.That(said.Contains("Oak") && said.Contains("Rock"), "changes in plain words:\n" + said);
        Ok(k, "save checkpoint \"feature edits\"");
        // main edits Oak's color (same line of the file as the mesh) and renames the camera
        Ok(k, "changes switch main");
        Expect.Equal("\"cylinder\"", Ok(k, "get World/Oak.Shape.mesh"), "switching branch reloads the scene");
        No(k, "get World/Rock");
        Ok(k, "set World/Oak.Shape.color #FF0000");
        Ok(k, "rename Camera Eye");
        Ok(k, "changes save \"main edits\"");

        string merged = Ok(k, "changes merge feature");
        Expect.That(merged.StartsWith("merged feature") && !merged.Contains("conflict"), "a clean merge: " + merged);
        Expect.Equal("\"cube\"", Ok(k, "get World/Oak.Shape.mesh"), "their mesh");
        Expect.Equal("\"#FF0000\"", Ok(k, "get World/Oak.Shape.color"), "our color");
        Expect.Equal("[4, 0, 2]", Ok(k, "get World/Oak.Transform.localPosition"), "their position");
        Ok(k, "get World/Rock"); Ok(k, "get Eye");
        Expect.Equal(File.ReadAllText(Path.Combine(dir, MeadowScene)), Text(k), "the open scene is the file");
        Expect.Equal("", Git(dir, "status", "--porcelain"), "git committed the merge");
        Expect.That(!File.Exists(Path.Combine(dir, ".git", "MERGE_HEAD")), "no merge left open");
        Ok(k, "undo");
        Expect.Equal("\"cylinder\"", Ok(k, "get World/Oak.Shape.mesh"), "the merge's reload is undoable");
        Ok(k, "redo");

        // a real conflict: both sides change Oak's color
        Ok(k, "changes branch rival");
        Ok(k, "set World/Oak.Shape.color #0000FF");
        Ok(k, "changes save");
        Ok(k, "changes switch main");
        Ok(k, "set World/Oak.Shape.color #00FF00");
        Ok(k, "set Sun.Light.intensity 3");
        Ok(k, "changes save");
        string clash = Ok(k, "changes merge rival");
        Expect.That(clash.Contains("1 conflict"), "one conflict: " + clash);
        string list = Ok(k, "changes conflicts");
        Expect.That(list.Contains("World/Oak.Shape.color") && list.Contains("#FF0000") && list.Contains("#00FF00") && list.Contains("#0000FF"),
            "the conflict shows base, ours and theirs:\n" + list);
        Expect.Equal("\"#00FF00\"", Ok(k, "get World/Oak.Shape.color"), "ours until resolved");
        No(k, "changes save", "conflict");
        Ok(k, "changes resolve World/Oak.Shape.color theirs");
        Expect.Equal("\"#0000FF\"", Ok(k, "get World/Oak.Shape.color"), "theirs taken");
        Expect.Equal("no conflicts", Ok(k, "changes conflicts"), "none left");
        Ok(k, "changes save");
        Expect.Equal("", Git(dir, "status", "--porcelain"), "the merge is committed");
        Expect.That(!File.Exists(Path.Combine(dir, ".git", "MERGE_HEAD")), "merge finished");
        Expect.That(Git(dir, "log", "-1", "--format=%s").Contains("rival"), "with git's merge message");
        Expect.Equal("3", Ok(k, "get Sun.Light.intensity"), "the clean part of the merge kept");

        // history of a property, of an object and of a file
        string h = Ok(k, "changes history World/Oak.Shape.color");
        Expect.That(h.Contains("#0000FF") && h.Contains("#FF0000") && h.Contains("#6B4A2B"), "property history:\n" + h);
        Expect.That(Ok(k, "changes history World/Oak").Split('\n').Length >= 3, "object history");
        Expect.That(Ok(k, "changes history scenes/meadow.scene.json").Split('\n').Length >= 6, "file history");

        // restore an object, then the whole file, from the first checkpoint — both undoable
        Ok(k, "changes restore World/Oak from " + first);
        Expect.Equal("\"#6B4A2B\"", Ok(k, "get World/Oak.Shape.color"), "Oak's color restored");
        Expect.Equal("[3, 0, 2]", Ok(k, "get World/Oak.Transform.localPosition"), "Oak's position restored");
        Ok(k, "get World/Rock");
        Ok(k, "undo");
        Expect.Equal("\"#0000FF\"", Ok(k, "get World/Oak.Shape.color"), "restore undone");
        Ok(k, "changes restore scenes/meadow.scene.json from " + first);
        No(k, "get World/Rock"); Ok(k, "get Camera");
        Ok(k, "undo");
        Ok(k, "get World/Rock"); Ok(k, "get Eye");
        Note.Add("branch, switch, clean merge of one line's two properties, conflict resolved, history, restore");
    }
}
