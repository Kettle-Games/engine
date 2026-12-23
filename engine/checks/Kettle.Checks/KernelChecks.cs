using System.Diagnostics;
using System.Text;
using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>Milestone 2: the kernel and saved files. Every command applies, undoes, redoes and survives save+reload;
/// a refused command changes nothing; the scene file reads and writes byte-stable.</summary>
static class KernelChecks
{
    const string MeadowScene = "scenes/meadow.scene.json";

    /// <summary>A fresh copy of the Meadow project in scratch, so checks never touch the Meadow clone.</summary>
    internal static string Meadow(string name)
    {
        string dir = Paths.Scratch(name);
        CopyMeadow(dir);
        return dir;
    }

    public static void CopyMeadow(string dir) => Copy(Paths.Meadow, dir);

    static void Copy(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from))
            if (Path.GetFileName(f) is not (".gitattributes" or ".gitignore"))   // Meadow's repository's, not the project's
                File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
        foreach (var d in Directory.GetDirectories(from))
        {
            string n = Path.GetFileName(d);
            if (n is ".git" or ".kettle" or "build" or "bin" or "obj") continue;   // Meadow is its own git checkout
            Copy(d, Path.Combine(to, n));
        }
    }

    internal static string Ok(Kernel.Kernel k, string line)
    {
        var a = k.Run(line, Who.Check);
        Expect.That(a.Ok, $"`{line}` was refused: {a.Text}");
        return a.Text;
    }

    internal static string No(Kernel.Kernel k, string line, string contains = null)
    {
        var a = k.Run(line, Who.Check);
        Expect.That(!a.Ok && !a.Unknown, $"`{line}` should have been refused, got {(a.Unknown ? "unknown" : a.Text)}");
        if (contains != null) Expect.That(a.Text.Contains(contains), $"`{line}`: \"{a.Text}\" doesn't say \"{contains}\"");
        return a.Text;
    }

    internal static string Text(Kernel.Kernel k) => SceneFormat.Write(k.Scene, k.Workspace.Files.PathOf);

    [Check("scene-format", Order = 10)]
    static void Format()
    {
        string path = Paths.InMeadow(MeadowScene);
        string text = File.ReadAllText(path);
        var report = new SceneFormat.ReadReport();
        var s = SceneFormat.Read(text, path, report);
        Expect.Equal(0, report.Repairs.Count, "repairs on a clean file");
        Expect.Equal(6, s.Count, "objects");
        Expect.Equal("World/Oak", s.PathOf(s.FindPath("World/Oak").Id), "path");
        Expect.Equal(text, SceneFormat.Write(s), "the written file equals the hand-written one, byte for byte");
        // a ref whose id is gone is repaired by its path; a parent too
        string broken = text.Replace("{\"$ref\": \"4d65616430000005\", \"path\": \"World/Oak\"}", "{\"$ref\": \"00000000000000ff\", \"path\": \"World/Oak\"}")
                            .Replace("\"parent\": {\"$ref\": \"4d65616430000003\", \"path\": \"World\"}, \"components\": [\n      {\"$type\": \"Transform\", \"$id\": \"4d65616431000008\"",
                                     "\"parent\": {\"$ref\": \"00000000000000fe\", \"path\": \"World\"}, \"components\": [\n      {\"$type\": \"Transform\", \"$id\": \"4d65616431000008\"");
        Expect.That(broken != text, "test edit applied");
        report = new SceneFormat.ReadReport();
        var r = SceneFormat.Read(broken, "broken", report);
        Expect.That(report.Repairs.Count >= 2, $"two repairs reported, got {report.Repairs.Count}");
        Expect.Equal(text, SceneFormat.Write(r), "repaired file writes back as the clean one");
        // a path that moved is refreshed from the id on write
        string moved = text.Replace("\"path\": \"World/Oak\"", "\"path\": \"Old/Place/Oak\"");
        Expect.Equal(text, SceneFormat.Write(SceneFormat.Read(moved, "moved")), "stale ref path refreshed on write");
        // versions
        Expect.Throws<FormatException>(() => SceneFormat.Read(text.Replace("\"version\": 2,", "\"version\": 1,"), "v1"), "v1 refused", "converter");
        Expect.Throws<FormatException>(() => SceneFormat.Read(text.Replace("\"version\": 2,", "\"version\": 3,"), "v3"), "newer refused", "newer");
        Expect.Throws<FormatException>(() => SceneFormat.Read(text.Replace("\"4d65616430000006\"", "\"4d65616430000005\""), "dup"), "duplicate id refused");
        // the reader: UTF-8 straight to values (a byte-order mark, comments, escapes, numbers keeping their text)
        var v = Value.ParseUtf8([0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(
            "{\"a\": [0.50, 0.50, 1e3, -2], // a note\n \"s\": \"tab\\tq\\\"\\u00e9\", \"t\": \"Transform\", \"u\": \"Transform\", \"n\": null, \"b\": [true, false, {}, []]}")]);
        Expect.That(v.Get("a")[0].NumberText == "0.50" && v.Get("a")[2].AsNumber == 1000 && v.Get("a")[3].AsNumber == -2, $"numbers keep their text ({v.ToJson()})");
        Expect.Equal("tab\tq\"é", v.Get("s").AsString, "escapes read");
        Expect.That(ReferenceEquals(v.Get("a")[0], v.Get("a")[1]) && ReferenceEquals(v.Get("t"), v.Get("u")), "equal short values are one value");
        Expect.That(v.Get("n").IsNull && v.Get("b")[0].AsBool && v.Get("b")[2].Kind == ValueKind.Object && v.Get("b")[3].Count == 0, "null, bools, empty object and array");
        Expect.Throws<System.Text.Json.JsonException>(() => Value.ParseUtf8("{\"a\": 1} 2"u8), "more after the value refused");
        Expect.Throws<System.Text.Json.JsonException>(() => Value.ParseUtf8("{\"a\": "u8), "a cut-off document refused");
        Note.Add($"{text.Length} bytes round-trip; ref and parent repaired by path");
    }

    /// <summary>Each line is applied, then undone (scene back to the start), redone (scene as after), then the project
    /// is saved, reopened, and compared.</summary>
    [Check("commands", Order = 11)]
    static void Commands()
    {
        string dir = Meadow("commands");
        var lines = new[]
        {
            "create Rock in World with Shape mesh=sphere color=#808080",
            "create Bush at 0",
            "delete World/Oak",
            "rename Player Hero",
            "active World/Oak off",
            "reparent Player World at 0",
            "reparent World/Ground root",
            "add Player Collider as body size=(1, 2, 1)",
            "remove World/Oak.Collider[1]",
            "remove World/Oak.Collider[\"feet\"]",
            "set Player.Walker.speed 6.5",
            "set Player.Walker.jump 2",
            "set Player.Walker.target @Camera",
            "set World/Oak.Collider[\"feet\"].size (3, 1, 3)",
            "set World/Oak.Collider[1].size [3, 1, 3]",
            "set Sun.Light.color #ffcc00",
            "set Sun.Light.tags {\"a\": [1, 2], \"b\": \"x\"}",
            "clear Player.Walker.speed",
            "clear Sun.Transform.localRotation",
        };
        int n = 0;
        foreach (var line in lines)
        {
            using (var k = Kernel.Kernel.Open(dir))
            {
                string before = Text(k);
                Ok(k, line);
                string after = Text(k);
                Expect.That(after != before, $"`{line}` changed nothing");
                Ok(k, "undo");
                Expect.Equal(before, Text(k), $"`{line}` undone");
                Ok(k, "redo");
                Expect.Equal(after, Text(k), $"`{line}` redone");
                Ok(k, "undo"); Ok(k, "redo");
                Expect.Equal(after, Text(k), $"`{line}` redone twice");
                Ok(k, "save");
                using var k2 = Kernel.Kernel.Open(dir);
                Expect.Equal(after, Text(k2), $"`{line}` reloaded");
                Expect.Equal(0, k2.Recovered, "nothing to recover after save");
                // put the file back for the next line
                File.WriteAllText(Path.Combine(dir, MeadowScene), before);
            }
            n++;
        }
        Note.Add($"{n} command lines apply, undo, redo and reload");
    }

    [Check("refusals", Order = 12)]
    static void Refusals()
    {
        using var k = Kernel.Kernel.Open(Meadow("refusals"));
        string start = Text(k);
        int feed = k.Feed.Recent.Count();
        No(k, "delete Nobody", "no object");
        No(k, "set Player.Walker", "field");
        No(k, "set Player.Light.color #fff000", "no Light");
        No(k, "remove World/Oak.Collider[5]", "Collider[5]");
        No(k, "reparent World World/Oak", "");    // a cycle
        No(k, "set Player.Walker.speed null", "clear");
        No(k, "create");
        No(k, "undo", "nothing");
        No(k, "redo", "nothing");
        No(k, "back nowhere");
        No(k, "end", "no group");
        No(k, "rename Player");
        No(k, "file delete nope.txt", "no file");
        Expect.Equal(start, Text(k), "refused commands changed nothing");
        var a = k.Run("frames 10", Who.Check);
        Expect.That(a.Unknown, "unknown lines are left to the host");
        Note.Add("refused lines change nothing; unknown lines go to the host");
    }

    /// <summary>Whether a component ID is taken is one lookup in the scene's index (CreateObject and AddComponent ask
    /// once per ID): the index follows every way components come and go, and undoing a delete brings the same IDs
    /// back without being refused.</summary>
    [Check("component-ids", Order = 12)]
    static void ComponentIds()
    {
        var s = new SceneData { Name = "ids" };
        ComponentData Comp(string type) => new() { Id = ObjectId.New(), Type = type };
        var a = new ObjectData { Id = ObjectId.New(), Name = "A" };
        var at = Comp("Transform");
        a.Components.Add(at);
        s.Insert(a, -1);
        Expect.That(s.UsesComponentId(at.Id), "a component there before its object joined");
        var b = Comp("Light");
        a.Components.Add(b);
        Expect.That(s.UsesComponentId(b.Id), "added");
        var c = Comp("Shape");
        a.Components.Insert(0, c);
        Expect.That(s.UsesComponentId(c.Id), "inserted");
        a.Components.RemoveAt(0);
        Expect.That(!s.UsesComponentId(c.Id) && s.UsesComponentId(b.Id), "removed by index, the others kept");
        var d = Comp("Shape");
        a.Components[a.Components.IndexOf(b)] = d;
        Expect.That(!s.UsesComponentId(b.Id) && s.UsesComponentId(d.Id), "replaced in place");
        a.Components.RemoveAll(x => x.Type == "Shape");
        Expect.That(!s.UsesComponentId(d.Id) && s.UsesComponentId(at.Id), "RemoveAll");
        a.Components.Remove(at);
        Expect.That(!s.UsesComponentId(at.Id), "Remove");
        a.Components.Add(at);
        var child = new ObjectData { Id = ObjectId.New(), Name = "Child", Parent = a.Id };
        var ct = Comp("Transform");
        child.Components.Add(ct);
        s.Insert(child, -1);
        Expect.That(s.UsesComponentId(ct.Id), "a child's");
        s.RemoveLeaf(child.Id);
        Expect.That(!s.UsesComponentId(ct.Id), "gone with its object");
        var e = Comp("Light");
        child.Components.Add(e);   // an object out of the scene tells it nothing
        Expect.That(!s.UsesComponentId(e.Id), "an object no longer in the scene");
        a.Components.Clear();
        Expect.That(!s.UsesComponentId(at.Id), "Clear");
        int seen = 0;
        a.Components.Add(at);
        foreach (var x in a.Components) seen++;   // List's struct enumerator
        Expect.Equal(1, seen, "foreach");

        // through the kernel: a delete undone brings the same IDs back; a second object can't reuse a component's ID
        using var k = Kernel.Kernel.Open(Meadow("component-ids"));
        var made = k.Run("create Rock with Shape mesh=sphere", Who.Check);
        Expect.That(made.Ok, "made: " + made.Text);
        var rock = k.Scene.Objects.First(o => o.Name == "Rock");
        var shapeId = rock.Components.First(x => x.Type == "Shape").Id;
        var snap = Snapshot.Take(k.Scene, rock.Id);
        Expect.That(k.Run("delete Rock", Who.Check).Ok, "deleted");
        Expect.That(k.Run("undo", Who.Check).Ok && k.Scene.Objects.Any(o => o.Name == "Rock"), "undone: Rock back with its IDs");
        snap.Id = ObjectId.New();
        foreach (var x in snap.Components) if (x.Id != shapeId) x.Id = ObjectId.New();
        try { k.Do(new CreateObject(k.ActiveScene, snap, ObjectId.None), Who.Check); throw new CheckFailed("a component ID used twice was let in"); }
        catch (CommandError ce) { Expect.That(ce.Message.Contains("in use"), ce.Message); }

        // one lookup, against walking 21,000 objects
        for (int i = 0; i < 21_000; i++)
        {
            var o = new ObjectData { Id = ObjectId.New(), Name = "Stone" };
            o.Components.Add(Comp("Transform"));
            o.Components.Add(Comp("Shape"));
            s.Insert(o, -1);
        }
        var sw = Stopwatch.StartNew();
        int hits = 0;
        for (int i = 0; i < 10_000; i++) if (s.UsesComponentId(ObjectId.New())) hits++;
        double perAsk = sw.Elapsed.TotalMilliseconds * 1000 / 10_000;
        sw.Restart();
        bool walked = false;
        foreach (var o in s.Objects) foreach (var x in o.Components) if (x.Id == shapeId) walked = true;
        double walk = sw.Elapsed.TotalMilliseconds * 1000;
        Expect.That(hits == 0 && !walked && perAsk < 5, $"{perAsk:F2} µs an ask");
        Note.Add($"the index follows Add, Insert, RemoveAt, Remove, RemoveAll, Clear, replacing, objects in and out; a delete undone keeps its IDs; a reused component ID refused; {perAsk:F2} µs an ask in 21k objects (walking them: {walk:F0} µs)");
    }

    [Check("place-prefab-key", Order = 12)]
    static void PlaceKey()
    {
        using var k = Kernel.Kernel.Open(Meadow("place-key"));
        var a = k.Run("place \"prefabs/rock.prefab.json\" in World at (2, 0, -3) as Stone", Who.Check);
        Expect.That(a.Ok, "place answers yes: " + a);
        var stone = k.Scene.Objects.First(o => o.Name == "Stone");
        var key = stone.Extra.FirstOrDefault(kv => kv.Key == "prefab").Value;
        Expect.Equal("prefabs/rock.prefab.json", key?.AsString, "a placed prefab's root names its prefab (\"prefab\")");
        Expect.That(stone.Children.All(c => k.Scene.Get(c).Extra.All(kv => kv.Key != "prefab")), "only the root carries it");
        Expect.That(Text(k).Contains("\"prefab\": \"prefabs/rock.prefab.json\""), "and it's saved with the scene");
        Note.Add("a placed prefab's root carries \"prefab\": its path");
    }

    [Check("groups-and-timeline", Order = 13)]
    static void Groups()
    {
        using var k = Kernel.Kernel.Open(Meadow("groups"));
        string start = Text(k);
        var feed = new List<Entry>();
        k.Feed.Changed += feed.Add;

        // a group is one undo step and one feed entry
        Ok(k, "begin drag oak");
        Ok(k, "set World/Oak.Transform.localPosition (4, 0, 2)");
        Ok(k, "set World/Oak.Transform.localPosition (5, 0, 2)");
        Ok(k, "set World/Oak.Transform.localPosition (6, 0, 2)");
        No(k, "undo", "first");
        Ok(k, "end");
        Expect.Equal(1, feed.Count(e => e.Kind == EntryKind.Do), "one feed entry for the group");
        Expect.Equal("[6, 0, 2]", Ok(k, "get World/Oak.Transform.localPosition"), "group applied");
        Ok(k, "undo");
        Expect.Equal(start, Text(k), "group undone in one step");
        Ok(k, "redo");

        // a failing command inside a group cancels the whole group
        string mid = Text(k);
        Ok(k, "begin bad");
        Ok(k, "rename Player Hero");
        No(k, "delete Nobody");
        Expect.That(!k.InGroup, "group closed after failure");
        Expect.Equal(mid, Text(k), "failed group changed nothing");

        // checkpoints
        Ok(k, "checkpoint tidy");
        Ok(k, "rename Player A");
        Ok(k, "rename Camera B");
        Ok(k, "set Sun.Light.intensity 3");
        Ok(k, "back tidy");
        Expect.Equal(mid, Text(k), "back to checkpoint");
        Ok(k, "redo");
        Expect.That(Ok(k, "find A").Length == 16, "redo after back");

        // revert one change while keeping later ones
        Ok(k, "redo"); // rename Camera B
        long renameCam = k.History.UndoStack.Last().Seq;
        Ok(k, "set A.Walker.speed 9");                           // touches the player, not the camera
        Ok(k, $"revert #{renameCam}");
        Expect.That(Ok(k, "find Camera").Length == 16, "camera name reverted");
        Expect.Equal("9", Ok(k, "get A.Walker.speed"), "later change kept");
        Ok(k, "undo");                                           // undo the revert
        Expect.That(Ok(k, "find B").Length == 16, "revert undone");

        long speed = k.History.UndoStack.Last().Seq;
        Ok(k, "set A.Walker.speed 10");
        No(k, $"revert #{speed}", "touched the same thing");

        // selection and context are in the feed, not the timeline
        int timeline = k.History.UndoStack.Count;
        Ok(k, "select A B");
        Ok(k, "set this.Walker.speed 11");
        Ok(k, "hover World/Oak");
        Ok(k, "point (1, 0, 2)");
        Expect.Equal(timeline + 1, k.History.UndoStack.Count, "context isn't undoable");
        Expect.That(feed.Count(e => e.Kind == EntryKind.Context) == 3, "context in the feed");
        Expect.That(Ok(k, "expect get A.Walker.speed == 11").StartsWith("ok"), "expect passes");
        No(k, "expect get A.Walker.speed == 12", "got 11");
        Note.Add($"{k.History.Timeline.Count} timeline entries; groups atomic, revert refuses overlap");
    }

    [Check("files", Order = 14)]
    static void FileCommands()
    {
        string dir = Meadow("files");
        using var k = Kernel.Kernel.Open(dir);
        Ok(k, "file create textures/bark.png PNG");
        var bark = k.Workspace.Files.Get("textures/bark.png");
        Expect.That(bark != null && bark.Type == "texture", "indexed as a texture");
        Expect.That(File.Exists(Path.Combine(dir, "textures/bark.png")), "on disk");
        Ok(k, "set World/Oak.Shape.texture asset:textures/bark.png");
        Ok(k, "save");
        Ok(k, "file move textures/bark.png art/oak-bark.png");
        Expect.Equal(bark.Id, k.Workspace.Files.Get("art/oak-bark.png").Id, "id kept across a move");
        Expect.That(Text(k).Contains("\"art/oak-bark.png\""), "scene's asset path refreshed");
        Ok(k, "file rename art/oak-bark.png bark.png");
        Ok(k, "file duplicate art/bark.png art/bark2.png");
        Expect.That(k.Workspace.Files.Get("art/bark2.png").Id != bark.Id, "a duplicate gets a new id");
        Ok(k, "file label art/bark2.png wood spare");
        Expect.Equal("art/bark2.png", Ok(k, "files label=spare"), "query by label");
        Expect.Equal("art/bark.png, art/bark2.png", Ok(k, "files type=texture"), "query by type");
        Expect.That(Ok(k, "uses art/bark.png").Contains("Oak.Shape.texture"), "uses");
        string del = Ok(k, "file delete art/bark.png");
        Expect.That(del.Contains("still used by"), "delete reports users: " + del);
        Expect.That(!File.Exists(Path.Combine(dir, "art/bark.png")), "deleted from disk");
        Ok(k, "undo");
        Expect.That(File.Exists(Path.Combine(dir, "art/bark.png")), "undo brings the file back");
        Expect.Equal(bark.Id, k.Workspace.Files.Get("art/bark.png").Id, "with its id");
        // files appearing from outside are picked up on open
        File.WriteAllText(Path.Combine(dir, "notes.txt"), "hello");
        k.Dispose();
        using var k2 = Kernel.Kernel.Open(dir);
        Expect.That(k2.Workspace.Files.Get("notes.txt") != null, "outside file indexed on open");
        Expect.That(Text(k2).Contains("\"art/bark.png\""), "scene saved with the moved path");
        Note.Add($"{k2.Workspace.Files.All.Count()} files indexed; ids survive move, rename, delete+undo");
    }

    /// <summary>Files moved or renamed outside the editor (git, the file manager, an agent) keep their IDs, so the
    /// scenes that use them keep working: by content when the local cache knows it, else by a unique file name.
    /// Anything ambiguous gets a new ID rather than the wrong one.</summary>
    [Check("files-moved-outside", Order = 14)]
    static void FilesMovedOutside()
    {
        string dir = Meadow("files-moved-outside");
        ObjectId bark, jump, note;
        using (var k = Kernel.Kernel.Open(dir))
        {
            Ok(k, "file create textures/bark.png PNG");
            Ok(k, "set World/Oak.Shape.texture asset:textures/bark.png");
            Ok(k, "save");
            bark = k.Workspace.Files.Get("textures/bark.png").Id;
            jump = k.Workspace.Files.Get("sounds/jump.wav").Id;
            File.WriteAllText(Path.Combine(dir, "note.txt"), "one");
        }
        using (var k = Kernel.Kernel.Open(dir)) note = k.Workspace.Files.Get("note.txt").Id;

        // renamed and moved at once: matched by content
        Directory.CreateDirectory(Path.Combine(dir, "art"));
        File.Move(Path.Combine(dir, "textures/bark.png"), Path.Combine(dir, "art/oak.png"));
        // a different file replaces note.txt under another name: not a move
        File.Delete(Path.Combine(dir, "note.txt"));
        File.WriteAllText(Path.Combine(dir, "todo.txt"), "two!");
        using (var k = Kernel.Kernel.Open(dir))
        {
            var f = k.Workspace.Files;
            Expect.That(f.Get("textures/bark.png") == null, "old path gone from the index");
            Expect.Equal(bark, f.Get("art/oak.png")?.Id ?? ObjectId.None, "renamed outside: id kept (by content)");
            Expect.That(f.Moved.Contains(("textures/bark.png", "art/oak.png")), "reported as moved");
            Expect.That(f.Get("note.txt") == null && f.Get("todo.txt") != null && f.Get("todo.txt").Id != note, "different content, different name: a new id");
            Ok(k, "uses art/oak.png");
            Expect.That(Ok(k, "uses art/oak.png").Contains("Oak.Shape.texture"), "the scene still uses it");
            Ok(k, "save");   // no edit needed: the scene's stored path is stale, so it's written
            Expect.That(File.ReadAllText(Path.Combine(dir, MeadowScene)).Contains("\"art/oak.png\""), "scene saved with the new path");
        }

        // a fresh clone has no cache: a file that kept its name but changed folder still keeps its id
        Directory.Delete(Path.Combine(dir, ".kettle", "cache"), recursive: true);
        Directory.CreateDirectory(Path.Combine(dir, "audio"));
        File.Move(Path.Combine(dir, "sounds/jump.wav"), Path.Combine(dir, "audio/jump.wav"));
        using (var k = Kernel.Kernel.Open(dir))
            Expect.Equal(jump, k.Workspace.Files.Get("audio/jump.wav")?.Id ?? ObjectId.None, "moved with no cache: id kept (by name)");

        // two identical files swapped for two new names: ambiguous, so neither is guessed
        File.WriteAllText(Path.Combine(dir, "a.txt"), "same");
        File.WriteAllText(Path.Combine(dir, "b.txt"), "same");
        ObjectId a, b;
        using (var k = Kernel.Kernel.Open(dir)) { a = k.Workspace.Files.Get("a.txt").Id; b = k.Workspace.Files.Get("b.txt").Id; }
        File.Move(Path.Combine(dir, "a.txt"), Path.Combine(dir, "c.txt"));
        File.Move(Path.Combine(dir, "b.txt"), Path.Combine(dir, "d.txt"));
        using (var k = Kernel.Kernel.Open(dir))
        {
            var c = k.Workspace.Files.Get("c.txt").Id; var d = k.Workspace.Files.Get("d.txt").Id;
            Expect.That(c != a && c != b && d != a && d != b, "ambiguous moves get new ids");
        }
        Note.Add("ids survive renames and moves made outside the editor (by content, or by name with no cache)");
    }

    [Check("crash-recovery", Order = 15)]
    static void Recovery()
    {
        string dir = Meadow("recovery");
        string expected;
        {
            var k = Kernel.Kernel.Open(dir);
            Ok(k, "rename Player Hero");
            Ok(k, "begin plant");
            Ok(k, "create Pine in World with Shape mesh=cone");
            Ok(k, "set World/Pine.Transform.localPosition (5, 0, 5)");
            Ok(k, "end");
            Ok(k, "set Hero.Walker.speed 7");
            Ok(k, "undo");
            Ok(k, "set Hero.Walker.speed 8");
            expected = Text(k);
            k.Log.Dispose();   // "killed": no save, the log is all that's left
        }
        using (var k = Kernel.Kernel.Open(dir))
        {
            Expect.That(k.Recovered > 0, "recovered entries");
            Expect.Equal(expected, Text(k), "recovered scene equals the one before the kill");
            Ok(k, "undo");
            Expect.Equal("4", Ok(k, "get Hero.Walker.speed"), "recovered steps are undoable");
            Ok(k, "save");
        }
        using (var k = Kernel.Kernel.Open(dir))
            Expect.Equal(0, k.Recovered, "nothing to recover after save");
        Note.Add("killed session's edits replayed from .kettle/session.log");
    }

    [Check("recording", Order = 16)]
    static void Recording()
    {
        string dir = Meadow("recording");
        string rec = Path.Combine(dir, ".kettle", "take.jsonl");
        string start, end;
        using (var k = Kernel.Kernel.Open(dir))
        {
            start = Text(k);
            k.Recorder = new Recorder(rec);
            k.Recorder.Seed(0, MeadowScene, 12345);
            k.Frame = 1; Ok(k, "create Stone in World");
            k.Frame = 2; Ok(k, "set World/Stone.Transform.localScale (2, 2, 2)");
            k.Recorder.Input(3, Value.Object(("key", Value.Of("space"))));
            k.Frame = 4; Ok(k, "undo");
            k.Frame = 5; Ok(k, "rename Camera Eye");
            end = Text(k);
            k.Recorder.Dispose(); k.Recorder = null;
        }
        // replay the recorded commands onto the start
        var events = Recorder.Read(rec);
        Expect.That(events.Count == 6, $"6 events after the header, got {events.Count}");
        var r = Kernel.Kernel.InMemory(MeadowScene, SceneFormat.Read(start));
        foreach (var e in events)
            if (e.Get("k")?.AsString == "cmd") r.Do(Command.FromValue(e.Get("cmd")), Who.Check);
        Expect.Equal(end, SceneFormat.Write(r.Scene), "replay equals the recorded session");
        Note.Add($"{events.Count} events replay to the same scene");
    }

    [Check("posted-lines", Order = 17)]
    static void Posted()
    {
        using var k = Kernel.Kernel.Open(Meadow("posted"));
        var answers = new List<Answer>();
        var t = new Thread(() => { for (int i = 0; i < 50; i++) k.Post($"set Player.Walker.speed {i}", Who.Agent, a => { lock (answers) answers.Add(a); }); });
        t.Start(); t.Join();
        Expect.Equal(0, k.History.UndoStack.Count, "nothing applied until drained");
        k.Drain();
        Expect.Equal(50, answers.Count(a => a.Ok), "all applied on the main thread");
        Expect.Equal("49", Ok(k, "get Player.Walker.speed"), "in order");
    }
}
