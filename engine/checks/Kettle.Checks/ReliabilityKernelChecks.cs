using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>The kernel against the outside world: files other programs hold or have broken, writes that fail, people
/// and programs that send nonsense. Each is an operation refused with a message, the project as it was and the
/// person's work kept; never an exception in the editor's loop, and never a file lost.</summary>
static class ReliabilityKernelChecks
{
    const string Scene = "scenes/meadow.scene.json";

    static string Ok(Kernel.Kernel k, string line)
    {
        var a = k.Run(line, Who.Check);
        Expect.That(a.Ok, $"`{line}` was refused: {a.Text}");
        return a.Text;
    }

    static string No(Kernel.Kernel k, string line)
    {
        var a = k.Run(line, Who.Check);
        Expect.That(!a.Ok, $"`{line}` should be refused; it said: {a.Text}");
        return a.Text;
    }

    static string Second(string dir)
    {
        const string path = "scenes/second.scene.json";
        var s = new SceneData { Name = "second" };
        var o = new ObjectData { Id = ObjectId.New(), Name = "Barrel" };
        o.Components.Add(new ComponentData { Id = ObjectId.New(), Type = "Transform" });
        s.Insert(o, -1);
        SceneFormat.Save(s, Path.Combine(dir, path));
        return path;
    }

    /// <summary>Makes every write of <paramref name="file"/> fail, on any system: a folder sits where its temporary
    /// file goes. Disposing lets writes through again.</summary>
    sealed class Unwritable : IDisposable
    {
        readonly string at;
        public Unwritable(string file) { at = file + ".tmp"; Directory.CreateDirectory(at); }
        public void Dispose() => Directory.Delete(at);
    }

    static string Git(string dir, params string[] args)
    {
        var r = SourceControl.Run(dir, args);
        Expect.Equal(0, r.Code, $"git {string.Join(" ", args)}: {r.Message}");
        return r.Out.Trim();
    }

    static void Repository(string dir)
    {
        if (SourceControl.Run(Path.GetTempPath(), "--version").Code != 0) throw new SkipCheck("git isn't installed");
        Git(dir, "init", "-q", "-b", "main");
        Git(dir, "config", "user.name", "Check"); Git(dir, "config", "user.email", "check@example.com"); Git(dir, "config", "commit.gpgsign", "false");
        Git(dir, "config", "core.autocrlf", "false");
        File.WriteAllText(Path.Combine(dir, ".gitignore"), SourceControl.Ignore);
    }

    // ---- command lines ----

    [Check("reliability-command-lines", Order = 32)]
    static void CommandLines()
    {
        string dir = KernelChecks.Meadow("reliability-command-lines");
        string[] tails = ["", "[1,", "{\"a\":", "\"\\q\"", "World/Oak", "World/Oak.Shape.color [1,", "World/Oak.Shape.color {\"a\" 1}", "World/Oak.Shape.color \"\\q\"",
            "World/Oak.Shape.color[0] 1", "World/Oak.Shape[99999999999].color 1", "World/Oak.Transform.localPosition (1, 2", "Shape", "root", "objects", "\"a\0b\" \"c\0d\"", "\"a?b\"",
            "99999999999999999999", "-1", "#zz", "create", "create \"x:y.txt\" z", "set data/none.json a 1", "World/Oak at 99999999999", "\"\"", "start \"a|b\"", "social wide"];
        var verbs = (string[])typeof(CommandText).GetField("Verbs", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null);
        var thrown = new List<string>();
        foreach (bool scene in new[] { true, false })
        {
            string text = File.ReadAllText(Path.Combine(dir, "kettle.project.json"));
            using var k = Kernel.Kernel.Open(dir);
            if (!scene) k.ActiveScene = null;   // a project with no scene open (its start scene gone)
            foreach (var verb in verbs)
                foreach (var tail in tails)
                {
                    try { k.Run(verb + " " + tail, Who.Check); }
                    catch (Exception e) { thrown.Add($"`{verb} {tail}`{(scene ? "" : " (no scene)")}: {e.GetType().Name}"); }
                    if (k.InGroup) k.CancelGroup();
                    if (scene) k.ActiveScene ??= Scene;
                }
        }
        Expect.That(thrown.Count == 0, $"{thrown.Count} lines threw instead of answering: {string.Join("; ", thrown.Take(12))}");
    }

    [Check("reliability-paths-outside", Order = 32)]
    static void PathsOutside()
    {
        using var k = Kernel.Kernel.Open(KernelChecks.Meadow("reliability-paths-outside"));
        string outside = Path.Combine(Paths.Scratch("reliability-paths-outside-target"), "made.txt").Replace('\\', '/');
        No(k, $"file create \"{outside}\" hello");
        Expect.That(!File.Exists(outside), "a file command never writes outside the project");
        if (OperatingSystem.IsWindows())
        {
            No(k, "file create \"data/notes.txt:hidden\" hello");
            Expect.That(!File.Exists(k.Workspace.Abs("data/notes.txt")), "nor into a file's hidden stream");
        }
    }

    // ---- saving ----

    [Check("reliability-save-fails", Order = 32)]
    static void SaveFails()
    {
        string dir = KernelChecks.Meadow("reliability-save-fails");
        string second = Second(dir);
        string undo;
        using (var k = Kernel.Kernel.Open(dir))
        {
            Ok(k, $"open {second} additive");
            Ok(k, "save");
            Ok(k, "set World/Oak.Shape.color #FF0000");
            Ok(k, $"open {second} additive");
            k.ActiveScene = second;
            Ok(k, "rename Barrel Keg");
            string why;
            using (new Unwritable(Path.Combine(dir, second))) why = No(k, "save");
            Expect.That(why.Contains("second.scene.json"), "the refusal names the file: " + why);
            Ok(k, "save");
            undo = string.Join("\n", k.History.UndoStack.Select(e => e.Label));
        }
        using (var k = Kernel.Kernel.Open(dir))
        {
            Expect.Equal(undo, string.Join("\n", k.History.UndoStack.Select(e => e.Label)), "a save that failed half-way and then worked leaves the history as it was (no made-up outside change)");
            Expect.Equal("Keg", k.Workspace.Open(second).Data.Objects.Single().Name, "both scenes saved");
        }
    }

    [Check("reliability-save-while-read", Order = 32)]
    static void SaveWhileRead()
    {
        if (!OperatingSystem.IsWindows()) throw new SkipCheck("only Windows refuses to replace a file another program has open");
        string dir = KernelChecks.Meadow("reliability-save-while-read");
        using var k = Kernel.Kernel.Open(dir);
        Ok(k, "set World/Oak.Shape.color #FF0000");
        // a virus scanner, a sync program: the file is held for a moment as it's saved
        using var held = new FileStream(Path.Combine(dir, Scene), FileMode.Open, FileAccess.Read, FileShare.Read);
        var letGo = Task.Run(() => { Thread.Sleep(200); held.Dispose(); });
        Ok(k, "save");
        letGo.Wait();
        Expect.That(File.ReadAllText(Path.Combine(dir, Scene)).Contains("#FF0000"), "saved once the file was let go");
    }

    [Check("reliability-scene-changed-under", Order = 32)]
    static void SceneChangedUnder()
    {
        string dir = KernelChecks.Meadow("reliability-scene-changed-under");
        string file = Path.Combine(dir, Scene);
        using var k = Kernel.Kernel.Open(dir);
        Ok(k, "set World/Oak.Shape.color #FF0000");
        // a git pull, or a second Kettle, while the scene is open here with edits of its own
        string theirs = File.ReadAllText(file).Replace("#7DB35A", "#123456");
        File.WriteAllText(file, theirs);
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(3));
        Ok(k, "save");
        Expect.That(File.ReadAllText(file).Contains("#FF0000"), "this editor's edits are saved");
        Expect.That(Directory.GetFiles(Path.Combine(dir, ".kettle"), "*", SearchOption.AllDirectories).Any(f => File.ReadAllText(f) == theirs),
            "the version the save replaced is kept");
    }

    // ---- file commands ----

    [Check("reliability-file-gone", Order = 32)]
    static void FileGone()
    {
        string dir = KernelChecks.Meadow("reliability-file-gone");
        using var k = Kernel.Kernel.Open(dir);
        Ok(k, "file create data/a.json \"{\\\"n\\\": 1}\"");
        File.Delete(Path.Combine(dir, "data/a.json"));   // removed in the file manager
        foreach (var line in new[] { "file delete data/a.json", "file move data/a.json data/b.json", "file duplicate data/a.json data/c.json", "file set data/a.json n 2" }) No(k, line);
        // inside a group the whole group goes, and the kernel isn't left in it
        Ok(k, "begin \"two things\"");
        Ok(k, "set World/Oak.Shape.color #FF0000");
        No(k, "file set data/a.json n 2");
        Expect.That(!k.InGroup, "the group was dropped");
        Expect.That(Ok(k, "get World/Oak.Shape.color") != "\"#FF0000\"", "with what it had done");
    }

    sealed class Faulty : Command
    {
        public override string Op => "faulty";
        public override Command Apply(Workspace w, List<Delta> deltas) => throw new InvalidOperationException("a fault in a command");
        public override string Describe(Workspace w) => "faulty";
        public override Value ToValue() => Obj(("op", S(Op)));
    }

    [Check("reliability-group-fault", Order = 32)]
    static void GroupFault()
    {
        using var k = Kernel.Kernel.Open(KernelChecks.Meadow("reliability-group-fault"));
        string before = KernelChecks.Text(k);
        Ok(k, "begin \"two things\"");
        Ok(k, "set World/Oak.Shape.color #FF0000");
        Expect.Throws<InvalidOperationException>(() => k.Do(new Faulty(), Who.Check), "the fault isn't hidden");
        Expect.That(!k.InGroup, "a fault inside a group drops the group (else every later edit disappears into it)");
        Expect.Equal(before, KernelChecks.Text(k), "with what it had done");
    }

    [Check("reliability-refused-file-edit", Order = 32)]
    static void RefusedFileEdit()
    {
        string dir = KernelChecks.Meadow("reliability-refused-file-edit");
        string made = Path.Combine(dir, "data", "made.json"), old = Path.Combine(dir, "data", "old.json");
        using (var k = Kernel.Kernel.Open(dir))
        {
            Ok(k, "file create data/old.json \"{\\\"n\\\": 1}\"");
            Ok(k, "save");
            Expect.Throws<CommandError>(() => k.Do(new MoveFile("data/none.json", "data/made.json"), Who.Check), "no such file");
            Expect.Throws<CommandError>(() => k.Do(new CreateFile("data/old.json", [1]), Who.Check), "there already");
        }
        // with Kettle closed, another program makes one of those files and changes the other
        File.WriteAllText(made, "theirs");
        File.WriteAllText(old, "{\"n\": 2}");
        using (Kernel.Kernel.Open(dir)) { }
        Expect.That(File.Exists(made), "a file made outside isn't taken for a refused command's leftover and deleted");
        Expect.Equal("{\"n\": 2}", File.ReadAllText(old), "nor is an outside change put back");
    }

    [Check("reliability-rollback-fails", Order = 32)]
    static void RollbackFails()
    {
        string dir = KernelChecks.Meadow("reliability-rollback-fails");
        string file = Path.Combine(dir, "data", "tune.json"), was;
        using (var k = Kernel.Kernel.Open(dir))
        {
            Ok(k, "file create data/tune.json \"{\\\"speed\\\": 1}\"");
            was = File.ReadAllText(file);
            Ok(k, "begin \"tuning\"");
            Ok(k, "file set data/tune.json speed 2");
        }   // killed inside the group: the next open puts the file back
        using (new Unwritable(file))
            using (Kernel.Kernel.Open(dir)) { }
        Expect.That(Directory.GetFiles(Path.Combine(dir, ".kettle"), "*", SearchOption.AllDirectories).Any(f => new FileInfo(f).Length == was.Length && File.ReadAllText(f) == was),
            "a file that couldn't be put back still has its copy");
    }

    [Check("reliability-move-open-scene", Order = 32)]
    static void MoveOpenScene()
    {
        string dir = KernelChecks.Meadow("reliability-move-open-scene");
        string second = Second(dir);
        using var k = Kernel.Kernel.Open(dir);
        Ok(k, $"file move {Scene} scenes/field.scene.json");
        Expect.Equal("scenes/field.scene.json", string.Join(",", k.Workspace.OpenScenes), "the open scenes' list follows the move");
        Ok(k, "undo");
        Expect.Equal(Scene, string.Join(",", k.Workspace.OpenScenes), "and its undo");
        Ok(k, "redo");
        Ok(k, "open " + second);
        Expect.Equal(second, string.Join(",", k.Workspace.OpenScenes), "another scene opens alone");
    }

    // ---- the history and the command log ----

    [Check("reliability-history-unwritable", Order = 32, Errors = ["can't be written"])]
    static void HistoryUnwritable()
    {
        string dir = KernelChecks.Meadow("reliability-history-unwritable");
        string history = Path.Combine(dir, ".kettle", "history.jsonl"), log = Path.Combine(dir, ".kettle", "session.log"), kept;
        using (var k = Kernel.Kernel.Open(dir))
        {
            Ok(k, "save");
            kept = File.ReadAllText(history);
            File.Delete(history);
            Directory.CreateDirectory(history); Directory.CreateDirectory(log);   // neither can be written: a full or failing disk
            int told = 0;
            k.Feed.Changed += e => { if (e.Kind == EntryKind.Do) told++; };
            Ok(k, "set World/Oak.Shape.color #FF0000");
            Ok(k, "rename Player Hero");
            Expect.Equal(2, told, "the edits reach the feed (the game follows)");
            Ok(k, "undo"); Ok(k, "redo");
            Directory.Delete(history); Directory.Delete(log);
            File.WriteAllText(history, kept);
            Ok(k, "set Sun.Light.intensity 2");   // the disk is back: what waited goes first
        }
        using (var k = Kernel.Kernel.Open(dir))
        {
            Expect.Equal("\"#FF0000\"", Ok(k, "get World/Oak.Shape.color"), "the first edit recovered");
            Ok(k, "find Hero");
            Expect.Equal("2", Ok(k, "get Sun.Light.intensity"), "and the last");
        }
    }

    [Check("reliability-broken-project-files", Order = 32, Errors = ["meadow.scene.json", "second.scene.json"])]
    static void BrokenProjectFiles()
    {
        string dir = KernelChecks.Meadow("reliability-broken-project-files");
        string second = Second(dir);
        string index = Path.Combine(dir, "kettle.assets.json"), history = Path.Combine(dir, ".kettle", "history.jsonl");
        Dictionary<string, ObjectId> ids;
        using (var k = Kernel.Kernel.Open(dir))
        {
            Ok(k, "file create data/a.json \"{\\\"n\\\": 1}\"");
            Ok(k, $"open {second} additive");
            k.ActiveScene = second;
            Ok(k, "rename Barrel Keg");
            Ok(k, "save");
            ids = k.Workspace.Files.All.ToDictionary(e => e.Path, e => e.Id);
        }
        void Opens(string what, Action<Kernel.Kernel> then = null)
        {
            try { using var k = Kernel.Kernel.Open(dir); then?.Invoke(k); }
            catch (Exception e) when (e is not CheckFailed) { throw new CheckFailed($"{what}: the project doesn't open ({e.GetType().Name}: {e.Message})"); }
        }
        // the file index with a git merge's conflict marks in it
        var lines = File.ReadAllLines(index).ToList();
        lines.Insert(4, "<<<<<<< HEAD"); lines.Insert(6, "======="); lines.Insert(7, ">>>>>>> theirs");
        File.WriteAllLines(index, lines);
        Opens("conflict marks in the file index", k => { foreach (var (path, id) in ids) Expect.Equal(id, k.Workspace.Files.Get(path)?.Id ?? default, path + " keeps its ID"); });
        // an entry with no ID, and one ID twice (edited by hand)
        File.WriteAllText(index, "{\"kettle\": \"assets\", \"version\": 2, \"assets\": {\"data/a.json\": {}, \"" + Scene + "\": {\"id\": \"00000000000000aa\"}, \"" + second + "\": {\"id\": \"00000000000000aa\"}}}");
        Opens("a file index edited by hand", k => Expect.Equal(k.Workspace.Files.All.Count(), k.Workspace.Files.All.Select(e => e.Id).Distinct().Count(), "every file has its own ID"));
        // Kettle's own records cut short
        Directory.CreateDirectory(Path.Combine(dir, ".kettle", "history"));
        File.WriteAllText(Path.Combine(dir, ".kettle", "history", "files.json"), "{\"data/a.js");
        Opens("the list of file versions cut short");
        foreach (var odd in new[] { "{}", "null", "[1]", "{\"op\": 3}", "{\"op\": \"push\"}", "{\"op\": \"saved\"}", "{\"op\": \"saving\"}", "{\"op\": \"state\"}", "{\"op\": \"doing\"}" })
        {
            Durable.Flush();   // the background flush may have the file open a moment longer
            string keep = File.ReadAllText(history);
            File.AppendAllText(history, odd + "\n");
            Opens("a history line " + odd);
            Durable.Flush();
            File.WriteAllText(history, odd + "\n" + keep);
            Opens("a history starting " + odd);
            Durable.Flush();
            File.WriteAllText(history, keep);
        }
        File.Delete(history);
        File.WriteAllLines(Path.Combine(dir, ".kettle", "session.log"), ["null", "{\"cmd\": null}", "{\"cmd\": {\"op\": \"set\"}}", "{\"cmd\": {\"op\": \"nonsense\"}}", "{\"cmd\": 4, \"who\": 4}"]);
        Opens("a command log of odd lines");
        // scenes with conflict marks: one the history names, then the start scene
        using (var k = Kernel.Kernel.Open(dir)) { Ok(k, $"open {second} additive"); k.ActiveScene = second; Ok(k, "rename Keg Cask"); Ok(k, "save"); }
        foreach (var scene in new[] { second, Scene })
        {
            string file = Path.Combine(dir, scene), broken = "<<<<<<< HEAD\n" + File.ReadAllText(file);
            File.WriteAllText(file, broken);
            Opens(scene + " with conflict marks", k => k.Save());
            Expect.Equal(broken, File.ReadAllText(file), "and the broken scene is left as it is");
        }
    }

    [Check("reliability-rollback-torn", Order = 32)]
    static void RollbackTorn()
    {
        string dir = KernelChecks.Meadow("reliability-rollback-torn");
        string history = Path.Combine(dir, ".kettle", "history.jsonl"), made = Path.Combine(dir, "data", "made.txt");
        using (var k = Kernel.Kernel.Open(dir))
        {
            Ok(k, "save");
            Ok(k, "begin \"making\"");
            Ok(k, "file create data/made.txt one");
        }
        File.AppendAllText(history, "{\"op\": \"pu");   // killed inside the group, in the middle of a line
        using (Kernel.Kernel.Open(dir)) Expect.That(!File.Exists(made), "the unfinished edit is taken back");
        File.WriteAllText(made, "made outside since");
        using (Kernel.Kernel.Open(dir)) { }
        Expect.That(File.Exists(made), "once: the next open leaves a file of that name alone");
    }

    [Check("reliability-seam-cut-short", Order = 32)]
    static void SeamCutShort()
    {
        string dir = KernelChecks.Meadow("reliability-seam-cut-short");
        string scene = Path.Combine(dir, Scene), history = Path.Combine(dir, ".kettle", "history.jsonl");
        using (var k = Kernel.Kernel.Open(dir))
        {
            Ok(k, "save");
            Ok(k, "rename Player Hero");   // unsaved when the editor is killed
        }
        File.WriteAllText(scene, File.ReadAllText(scene).Replace("#7DB35A", "#123456"));   // and a pull changes the scene
        string then = null;
        void Look(string level, string line)
        {
            // in the middle of the open, where a second kill could land
            if (then == null && line.Contains("changed outside Kettle since the last save", StringComparison.Ordinal))
                then = string.Join("\n", CommandLog.SharedLines(history));
        }
        Log.Written += Look;
        try { using var k = Kernel.Kernel.Open(dir); Ok(k, "find Hero"); }
        finally { Log.Written -= Look; }
        Expect.That(then != null && then.Contains("rename to Hero", StringComparison.Ordinal), "the unsaved edit is on the disk all through the open: " + then);
        using (var k = Kernel.Kernel.Open(dir)) Ok(k, "find Hero");
    }

    [Check("reliability-damaged-history", Order = 32, Errors = ["meadow.scene.json"])]
    static void DamagedHistory()
    {
        string dir = KernelChecks.Meadow("reliability-damaged-history");
        string history = Path.Combine(dir, ".kettle", "history.jsonl"), scene = Path.Combine(dir, Scene);
        using (var k = Kernel.Kernel.Open(dir))
        {
            Ok(k, "save");
            Ok(k, "rename Player Hero");
            Ok(k, "set World/Oak.Shape.color #FF0000");
            Ok(k, "save");
            Ok(k, "set World/Oak.Shape.color #00FF00");   // not saved
        }
        var lines = File.ReadAllLines(history).ToList();
        lines.Insert(1, "\0\0\0\0");   // what a power cut can leave in the middle of a file
        File.WriteAllLines(history, lines);
        using (var k = Kernel.Kernel.Open(dir))
        {
            Expect.Equal("\"#00FF00\"", Ok(k, "get World/Oak.Shape.color"), "the unsaved edit is recovered all the same");
            Ok(k, "undo"); Ok(k, "undo"); Ok(k, "undo");
            Ok(k, "find Player");
            Ok(k, "redo"); Ok(k, "redo"); Ok(k, "redo");
        }
        // unsaved edits to a scene that can't be read at the next open: not dropped by a save made meanwhile
        string good = File.ReadAllText(scene);
        File.WriteAllText(scene, "<<<<<<< HEAD\n" + good);
        using (var k = Kernel.Kernel.Open(dir)) k.Save();
        Expect.That(Directory.GetFiles(Path.Combine(dir, ".kettle"), "*history.jsonl", SearchOption.AllDirectories).Any(f => File.ReadAllText(f).Contains("#00FF00", StringComparison.Ordinal)),
            "the unsaved edits are still on disk");
    }

    // ---- files changed outside ----

    [Check("reliability-outside-file-held", Order = 32)]
    static void OutsideFileHeld()
    {
        string dir = KernelChecks.Meadow("reliability-outside-file-held");
        string file = Path.Combine(dir, "data", "sheet.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, new byte[100]);
        using (var held = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))   // open in a program that lets nobody else in
        using (var k = Kernel.Kernel.Open(dir))
            Expect.That(k.Workspace.Files.Get("data/sheet.bin") != null, "the project opens, the file listed");
    }

    [Check("reliability-outside-gone", Order = 32)]
    static void OutsideGone()
    {
        string dir = KernelChecks.Meadow("reliability-outside-gone");
        string file = Path.Combine(dir, "data", "a.txt");
        int undo;
        using (var k = Kernel.Kernel.Open(dir))
        {
            Ok(k, "file create data/a.txt one");
            File.WriteAllText(file, "two, from outside");
            Ok(k, "outside");   // kept from here on
            File.WriteAllText(file, "three, from outside");
            Ok(k, "outside");
            File.Delete(file);
            Ok(k, "undo");   // puts back a file that has gone since
            Expect.Equal("two, from outside", File.ReadAllText(file), "undo brings it back");
            Ok(k, "redo");
            Expect.Equal("three, from outside", File.ReadAllText(file), "and redo what it last held");
            Ok(k, "undo");
            Ok(k, "set World/Oak.Shape.color #FF0000");
            Ok(k, "save");
            undo = k.History.UndoStack.Count;
        }
        using (var k = Kernel.Kernel.Open(dir)) Expect.Equal(undo, k.History.UndoStack.Count, "the history reads back whole");
    }

    [Check("reliability-outside-not-kept", Order = 32)]
    static void OutsideNotKept()
    {
        string dir = KernelChecks.Meadow("reliability-outside-not-kept");
        using var k = Kernel.Kernel.Open(dir);
        Ok(k, "file create data/a.txt one");
        Directory.CreateDirectory(Path.Combine(dir, ".kettle", "history"));
        string store = Path.Combine(dir, ".kettle", "history", "files");
        if (Directory.Exists(store)) Directory.Delete(store, true);
        File.WriteAllText(store, "");   // versions can't be kept: the disk is full
        k.OutsideQuietMs = 0;
        k.Workspace.Versions.Watch();
        File.WriteAllText(Path.Combine(dir, "data/a.txt"), "two, from outside");
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 1500) { k.CheckOutside(); Thread.Sleep(10); }   // the editor's loop goes on
    }

    [Check("reliability-watcher-overflow", Order = 32)]
    static void WatcherOverflow()
    {
        string dir = KernelChecks.Meadow("reliability-watcher-overflow");
        using var k = Kernel.Kernel.Open(dir);
        Ok(k, "file create data/a.txt one");
        File.WriteAllText(Path.Combine(dir, "data/a.txt"), "two, from outside");
        Ok(k, "outside");   // kept from here on
        File.WriteAllText(Path.Combine(dir, "data/a.txt"), "three, from outside");   // before the watcher looks: an event it will never give
        k.OutsideQuietMs = 0;
        k.Workspace.Versions.Watch();
        Thread.Sleep(100);
        while (k.CheckOutside() > 0) { }
        Expect.Equal(0, k.History.UndoStack.Count(e => e.Who == Who.Disk), "not seen yet");
        // more changes at once than the system's buffer holds (a git checkout): the events are lost and it says so
        var watcher = (FileSystemWatcher)typeof(FileVersions).GetField("watcher", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(k.Workspace.Versions);
        typeof(FileSystemWatcher).GetMethod("OnError", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(watcher, [new ErrorEventArgs(new InternalBufferOverflowException("too many changes"))]);
        var clock = Stopwatch.StartNew();
        while (k.History.UndoStack.All(e => e.Who != Who.Disk) && clock.ElapsedMilliseconds < 2000) { k.CheckOutside(); Thread.Sleep(10); }
        Expect.Equal(1, k.History.UndoStack.Count(e => e.Who == Who.Disk), "every file is looked at again: the lost change is found");
    }

    // ---- source control ----

    [Check("reliability-git-broken-files", Order = 32, Errors = ["meadow.scene.json"])]
    static void GitBrokenFiles()
    {
        string dir = KernelChecks.Meadow("reliability-git-broken-files");
        Repository(dir);
        Git(dir, "config", "merge.kettle.driver", "true");
        string file = Path.Combine(dir, Scene), good = File.ReadAllText(file);
        File.WriteAllText(file, "<<<<<<< HEAD\n" + good);   // a merge's marks committed by mistake
        Git(dir, "add", "-A"); Git(dir, "commit", "-q", "-m", "start");
        File.WriteAllText(file, good);
        string second = Second(dir);
        using var k = Kernel.Kernel.Open(dir);
        Ok(k, "set World/Oak.Shape.color #FF0000");
        Expect.That(k.Changes.Idle(DateTime.UtcNow.AddHours(1)) != null, "the idle checkpoint is made over a scene git has broken");
        // the list of conflicts cut short
        string conflicts = Path.Combine(dir, ".git", "kettle-conflicts.json");
        File.WriteAllText(conflicts, "[{\"file\": \"sce");
        Ok(k, "set World/Oak.Shape.color #00FF00");
        k.Changes.Idle(DateTime.UtcNow.AddHours(2));
        No(k, "changes conflicts");
        File.Delete(conflicts);
        // get latest leaves one scene with conflict marks: the others still come in, and it isn't written over
        Ok(k, $"open {second} additive");
        Ok(k, "save");
        string marked = "<<<<<<< HEAD\n" + File.ReadAllText(file);
        File.WriteAllText(file, marked);
        File.WriteAllText(Path.Combine(dir, second), File.ReadAllText(Path.Combine(dir, second)).Replace("Barrel", "Keg"));
        string why = null;
        try { k.Changes.Reload(Who.Disk, "get latest"); } catch (CommandError e) { why = e.Message; }
        Expect.That(why != null && why.Contains(Scene), "it says which scene couldn't be read: " + why);
        Expect.Equal("Keg", k.Workspace.Scene(second).Data.Objects.Single().Name, "the other scene is up to date");
        Expect.Equal(marked, File.ReadAllText(file), "the marked file is as git left it");
    }

    // ---- other programs' messages ----

    [Check("reliability-post-reply", Order = 32)]
    static void PostReply()
    {
        using var k = Kernel.Kernel.Open(KernelChecks.Meadow("reliability-post-reply"));
        k.Through = (_, _) => throw new InvalidOperationException("a fault while running the line");
        Answer? got = null;
        k.Post("get World/Oak", Who.Agent, a => got = a);
        Expect.Throws<InvalidOperationException>(k.Drain, "the fault isn't hidden");
        Expect.That(got is { Ok: false }, "whoever asked is answered (an agent waits for it on another thread)");
    }

    [Check("reliability-session-nonsense", Order = 32)]
    static void SessionNonsense()
    {
        using var kernel = Kernel.Kernel.Open(KernelChecks.Meadow("reliability-session-nonsense"));
        using var server = new SessionServer(kernel);
        // something that isn't Kettle finds the port
        using (var host = new TcpHost(0))
        using (var c = new TcpClient())
        {
            c.Connect(IPAddress.Loopback, host.Port);
            c.GetStream().Write("GET / HTTP/1.1\r\nHost: here\r\n\r\n"u8);
            TcpWire w = null;
            while ((w = host.Accept()) == null) Thread.Sleep(5);
            server.Connect(w);
            var clock = Stopwatch.StartNew();
            while (w.Open && clock.ElapsedMilliseconds < 3000) { server.Pump(); Thread.Sleep(5); }
            Expect.That(!w.Open, "it is sent away");
        }
        // someone in the session sends messages with parts missing or of the wrong kind
        var (a, b) = MemoryWire.Pair();
        server.Connect(b);
        a.Send(Value.ParseJson("{\"t\": \"hello\", \"name\": \"mal\"}"));
        server.Pump();
        string before = KernelChecks.Text(kernel);
        var thrown = new List<string>();
        foreach (var m in new[] { "null", "4", "{}", "{\"t\": 4}", "{\"t\": \"op\"}", "{\"t\": \"op\", \"id\": \"x\"}", "{\"t\": \"op\", \"id\": 1}", "{\"t\": \"op\", \"id\": 2, \"cmd\": 3}",
            "{\"t\": \"op\", \"id\": 3, \"cmd\": {\"op\": \"set\"}}", "{\"t\": \"op\", \"id\": 4, \"cmd\": {\"op\": \"create\", \"scene\": \"" + Scene + "\"}}", "{\"t\": \"op\", \"id\": 5, \"cmd\": {\"op\": \"group\", \"label\": \"x\", \"commands\": [null]}}",
            "{\"t\": \"op\", \"id\": 6, \"cmd\": {\"op\": \"file-create\", \"path\": \"a.txt\", \"bytes\": \"***\"}}", "{\"t\": \"op\", \"id\": 7, \"cmd\": {\"op\": \"file-create\", \"path\": null, \"bytes\": \"\"}}",
            "{\"t\": \"op\", \"id\": 8, \"cmd\": {\"op\": \"set\", \"scene\": null, \"object\": \"4d65616430000005\", \"component\": \"4d65616430000005\", \"field\": \"x\"}}",
            "{\"t\": \"lock\"}", "{\"t\": \"lock\", \"object\": \"zz\"}", "{\"t\": \"squash\", \"from\": \"x\"}", "{\"t\": \"revert\", \"seq\": \"x\"}", "{\"t\": \"checkpoint\", \"name\": 4}",
            "{\"t\": \"invite\", \"folders\": [1]}", "{\"t\": \"play\"}", "{\"t\": \"stop\"}", "{\"t\": \"filelock\"}", "{\"t\": \"presence\", \"selection\": 3}", "{\"t\": \"ping\"}" })
        {
            a.Send(Value.ParseJson(m));
            try { server.Pump(); } catch (Exception e) { thrown.Add($"{m}: {e.GetType().Name}"); }
        }
        Expect.That(thrown.Count == 0, $"{thrown.Count} messages would end the host's editor: {string.Join("; ", thrown)}");
        Expect.Equal(before, KernelChecks.Text(kernel), "and none changed the scene");
        foreach (var m in new[] { "null", "{\"t\": \"hello\", \"name\": 4}", "{\"t\": \"hello\", \"name\": \"x\", \"folders\": [1]}" })
        {
            var (c, d) = MemoryWire.Pair();
            server.Connect(d);
            c.Send(Value.ParseJson(m));
            server.Pump();
        }
    }

    [Check("reliability-session-invite-name", Order = 32)]
    static void InviteName()
    {
        string dir = KernelChecks.Meadow("reliability-session-invite-name");
        using var kernel = Kernel.Kernel.Open(dir);
        using var cert = SessionCertificate.LoadOrMake(dir);
        var invites = new SessionInvites(dir, SessionCertificate.Pin(cert));
        using var server = new SessionServer(kernel) { Invites = invites };
        using var mine = Kernel.Kernel.Open(KernelChecks.Meadow("reliability-session-invite-name-ada"));
        var (a, b) = MemoryWire.Pair();
        server.Connect(b);
        using var ada = new SessionClient(mine, a, "ada", Role.Owner, token: invites.Make(Role.Owner, "ada"));
        void Settle() { for (int i = 0; i < 20; i++) { server.Pump(); ada.Pump(); } }
        Settle();
        ada.RequestInvite(Role.Editor, "Bo Smith");
        Settle();
        Expect.That(ada.Messages.Any(m => m.Contains("one word")), "a name of two words is refused, not the end of the host: " + string.Join(" | ", ada.Messages));
        // the invites' file cut short: nobody new gets in, and nobody is put out
        File.WriteAllText(Path.Combine(SessionCertificate.Folder(dir), "invites.json"), "{\"invites\": [{\"id\"");
        var (c, d) = MemoryWire.Pair();
        server.Connect(d);
        c.Send(Value.ParseJson("{\"t\": \"hello\", \"name\": \"eve\", \"token\": \"AAAA." + invites.Pin + "\"}"));
        Settle();
        Expect.That(ada.Connected && server.People.Count == 1, "the session goes on");
    }

    [Check("reliability-session-missing-scene", Order = 32)]
    static void MissingScene()
    {
        string host = KernelChecks.Meadow("reliability-session-missing-scene-host");
        string second = Second(host);
        using var kernel = Kernel.Kernel.Open(host);
        Ok(kernel, $"open {second} additive");
        using var server = new SessionServer(kernel);
        using var mine = Kernel.Kernel.Open(KernelChecks.Meadow("reliability-session-missing-scene-ada"));
        var (a, b) = MemoryWire.Pair();
        server.Connect(b);
        using var ada = new SessionClient(mine, a, "ada");
        for (int i = 0; i < 20; i++) { server.Pump(); ada.Pump(); }
        Expect.That(ada.Welcomed, "in, though this copy hasn't got one of the host's scenes");
        Expect.Equal("Barrel", mine.Workspace.Scene(second).Data.Objects.Single().Name, "and has it now");
        Ok(mine, "save");
        Expect.That(File.Exists(mine.Workspace.Abs(second)), "saved with the project");
    }

    [Check("reliability-session-save-fails", Order = 32)]
    static void SessionSaveFails()
    {
        string host = KernelChecks.Meadow("reliability-session-save-fails-host"), dir = KernelChecks.Meadow("reliability-session-save-fails-ada");
        using var kernel = Kernel.Kernel.Open(host);
        using var server = new SessionServer(kernel);
        using var mine = Kernel.Kernel.Open(dir);
        var (a, b) = MemoryWire.Pair();
        server.Connect(b);
        using var ada = new SessionClient(mine, a, "ada");
        void Settle() { for (int i = 0; i < 20; i++) { server.Pump(); ada.Pump(); } }
        Settle();
        Ok(mine, "set World/Oak.Shape.color #FF0000");
        Settle();
        using (new Unwritable(Path.Combine(dir, Scene))) No(mine, "save");
        using (new Unwritable(Path.Combine(host, Scene))) { Ok(mine, "save"); Settle(); }
        Expect.That(ada.Connected && ada.Messages.Any(m => m.Contains("meadow.scene.json")), "the host says its save failed and goes on: " + string.Join(" | ", ada.Messages));
    }

    [Check("reliability-session-stalled", Order = 32)]
    static void Stalled()
    {
        using var host = new TcpHost(0);
        using var c = new TcpClient();
        c.Connect(IPAddress.Loopback, host.Port);   // a laptop that went to sleep: connected, reading nothing
        TcpWire w;
        while ((w = host.Accept()) == null) Thread.Sleep(5);
        var limit = typeof(TcpWire).GetField("SendTimeoutMs", BindingFlags.Public | BindingFlags.Static);
        object was = limit?.GetValue(null);
        limit?.SetValue(null, 500);
        try
        {
            using var wire = limit == null ? w : new TcpWire(Accepted(out var peer));
            var big = Value.Of(new string('x', 1 << 20));
            var sending = Task.Run(() => { for (int i = 0; i < 64 && wire.Open; i++) wire.Send(big); });
            bool done = sending.Wait(5000);
            wire.Dispose();
            sending.Wait(5000);
            Expect.That(done, "sending to someone who reads nothing gives up (it held the host's editor for good)");
        }
        finally { limit?.SetValue(null, was); w.Dispose(); }
    }

    static TcpClient Accepted(out TcpClient peer)
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        peer = new TcpClient();
        peer.Connect(IPAddress.Loopback, ((IPEndPoint)l.LocalEndpoint).Port);
        var got = l.AcceptTcpClient();
        l.Stop();
        return got;
    }
}
