using System.Globalization;

namespace Kettle.Kernel;

/// <summary>
/// The Changes panel's side of the kernel: what changed since the last checkpoint in plain words, saving a checkpoint
/// (a commit), get latest and share (pull and push), branches and merging, the history of an object, property or file,
/// and restoring one from an earlier checkpoint. Files that change on disk reach the open scene (and the game) as
/// ordinary undoable commands, object by object. Git does the storing, run as a separate program.
/// </summary>
public sealed class Changes
{
    readonly Kernel k;
    SourceControl git;

    /// <summary>The command git runs as Kettle's merge driver (set by the host program that can act as one).</summary>
    public static string DriverCommand;

    public Changes(Kernel kernel) { k = kernel; }

    public SourceControl Git => git ??= (k.Workspace.Root == null ? null : SourceControl.Find(k.Workspace.Root))
        ?? throw new CommandError("this project isn't in a git repository (or git isn't installed): `git init` in its folder, then `changes setup` and `changes save \"first\"`");

    // ---- what changed ----

    /// <summary>Plain-words changes since the last checkpoint: edits in the open scenes (saved or not), then other files.</summary>
    public List<string> List()
    {
        var g = Git;
        var lines = new List<string>();
        var scenes = new HashSet<string>();
        foreach (var d in k.Workspace.Scenes.Values)
        {
            scenes.Add(d.Path);
            string was = g.Show("HEAD", d.Path);
            if (was == null) { lines.Add($"new scene {d.Path}"); continue; }
            SceneData before;
            try { before = SceneFormat.Read(was, d.Path); }
            catch (FormatException) { lines.Add($"changed scene {d.Path}"); continue; }   // checkpointed with a merge's marks in it, say
            foreach (var l in SceneDiff.Describe(before, d.Data)) lines.Add(k.Workspace.Scenes.Count > 1 ? $"{d.Path}: {l}" : l);
        }
        foreach (var (st, path) in g.Status())
        {
            if (scenes.Contains(path) || path == FileIndex.FileName) continue;
            string what = st.Contains('?') || st.Contains('A') ? "new file" : st.Contains('D') ? "deleted file" : st.Contains('U') ? "conflicted file" : "changed file";
            lines.Add($"{what} {path}");
        }
        return lines;
    }

    public string Suggest()
    {
        var l = List();
        if (l.Count == 0) return "no changes";
        string m = string.Join("; ", l.Take(3));
        return l.Count > 3 ? $"{m}; and {l.Count - 3} more" : m;
    }

    // ---- checkpoints ----

    /// <summary>Saves the open files and commits the project. Refused while a merge still has conflicts.</summary>
    public string SaveCheckpoint(string message)
    {
        var g = Git;
        var open = g.Conflicts();
        if (open.Count > 0) throw new CommandError($"{open.Count} conflict{(open.Count == 1 ? "" : "s")} left: `changes conflicts`, then `changes resolve …`");
        message ??= g.Merging ? null : Suggest();
        k.Save();
        if (message == null)
        {
            string file = Path.Combine(g.GitDir, "MERGE_MSG");
            string mh = File.Exists(file) ? Disk.ReadText(file, file).Split('\n')[0].Trim() : "";
            message = mh.Length > 0 ? mh : "merge";
        }
        if (!g.Merging && g.Status().Count == 0) throw new CommandError("nothing to save: no changes since the last checkpoint");
        return g.Commit(message);
    }

    // ---- automatic checkpoints (goal 6: nobody thinks about commits) ----

    /// <summary>How long after the last edit an idle editor checkpoints by itself.</summary>
    public static TimeSpan IdleAfter = TimeSpan.FromSeconds(60);
    /// <summary>Whether this project checkpoints by itself (<c>changes auto on|off</c>; on by default once
    /// <c>changes setup</c> has registered the merge driver, so a plain git checkout is never committed to unasked).</summary>
    public bool AutoOn = true;
    bool? autoRepo;
    long autoSeq = -1;
    DateTime autoTried;

    /// <summary>Whether automatic checkpoints apply here: a git repository Kettle was set up in.</summary>
    public bool AutoApplies => AutoOn && (autoRepo ??= k.Workspace.Root != null && SourceControl.Find(k.Workspace.Root) is { } g
        && g.Git("config", "--get", "merge.kettle.driver").Code == 0);

    /// <summary>Saves and checkpoints what changed since the last checkpoint, as "auto (why): …"; null when there was
    /// nothing to keep, a merge is open, or automatic checkpoints don't apply. Named checkpoints are untouched.</summary>
    public string Auto(string why)
    {
        if (!AutoApplies) return null;
        var g = Git;
        if (g.Merging || g.Conflicts().Count > 0) return null;
        k.Save();
        if (g.Status().Count == 0) return null;
        string made = g.Commit($"auto ({why}): {Suggest()}");
        if (k.History.Timeline.Count > 0) autoSeq = k.History.Timeline[^1].Seq;
        return made;
    }

    /// <summary>Called by the editor's loop (any rate): once the last edit is <see cref="IdleAfter"/> old and not yet in
    /// a checkpoint, makes one. Cheap until then (no allocation, no git).</summary>
    public string Idle(DateTime utcNow)
    {
        var t = k.History.Timeline;
        if (!AutoOn || t.Count == 0) return null;
        var last = t[^1];
        if (last.Seq == autoSeq || utcNow - last.Time < IdleAfter || utcNow - autoTried < TimeSpan.FromSeconds(10)) return null;
        autoTried = utcNow;
        try { return Auto("idle"); }
        catch (CommandError e) { Kettle.Log.Warn("automatic checkpoint: " + e.Message); return null; }
        finally { autoSeq = last.Seq; }
    }

    void NeedClean(string what)
    {
        Auto("before " + what);   // a step git can't undo starts from a checkpoint: nobody has to make one first
        k.Save();
        var st = Git.Status();
        if (st.Count > 0) throw new CommandError($"save a checkpoint before {what} ({st.Count} changed file{(st.Count == 1 ? "" : "s")}: {string.Join(", ", st.Take(3).Select(x => x.Path))})");
        if (Git.Merging) throw new CommandError("a merge is still open: resolve it and save a checkpoint first");
    }

    /// <summary>Pulls, then brings changed scenes up to date in place. Conflicts (if any) are returned.</summary>
    public (int edits, List<Conflict> conflicts) GetLatest(Who who)
    {
        NeedClean("getting the latest");
        var r = Git.Pull();
        return After(r, "get latest", who);
    }

    public string Share()
    {
        var open = Git.Conflicts();
        if (open.Count > 0) throw new CommandError($"{open.Count} conflict{(open.Count == 1 ? "" : "s")} left: `changes resolve …`, save a checkpoint, then share");
        if (Git.Merging) throw new CommandError("a merge is still open: save a checkpoint, then share");
        var r = Git.Push();
        if (r.Code != 0 && (r.Message.Contains("[rejected]") || r.Message.Contains("fetch first") || r.Message.Contains("non-fast-forward")))
            throw new CommandError("someone shared first: `changes get latest` to take theirs in, then share");
        if (r.Code != 0) throw new CommandError("share (git push): " + r.Message);
        return Git.Branch;
    }

    public void Branch(string name) { if (string.IsNullOrWhiteSpace(name)) throw new CommandError("changes branch <name>"); Git.NewBranch(name); }

    public int SwitchTo(string name, Who who)
    {
        NeedClean("switching branch");
        Git.SwitchTo(name);
        return Reload(who, "switch to " + name);
    }

    public (int edits, List<Conflict> conflicts) MergeFrom(string name, Who who)
    {
        NeedClean("merging");
        var r = Git.MergeBranch(name);
        return After(r, "merge " + name, who);
    }

    (int, List<Conflict>) After(SourceControl.Output r, string label, Who who)
    {
        var conflicts = Git.Merging ? Git.Conflicts() : new List<Conflict>();
        if (r.Code != 0 && !Git.Merging) throw new CommandError($"{label}: {r.Message}");
        if (r.Code != 0 && conflicts.Count == 0)
        {
            // git stopped on something the driver didn't see (a binary file, a deleted file): say which
            var un = Git.Status().Where(s => s.Status.Contains('U') || s.Status == "AA" || s.Status == "DD").Select(s => s.Path).ToList();
            foreach (var p in un) conflicts.Add(new Conflict(Git.RepoPath(p), ObjectId.None, p, ObjectId.None, null, "(file)", null, Value.Of("ours"), Value.Of("theirs")));
            Git.SaveConflicts(conflicts);
        }
        int edits = Reload(who, label);
        return (edits, conflicts);
    }

    /// <summary>Brings every open scene up to its file on disk, as one undoable step per scene; re-reads the file
    /// index. Returns how many objects' worth of edits were made. A scene that can't be read (conflict marks in it) stays
    /// as it was open, its file untouched, and is named in the <see cref="CommandError"/> once the others are done.</summary>
    public int Reload(Who who, string label)
    {
        int edits = 0;
        var bad = new List<string>();
        k.Workspace.Files.Load();
        foreach (var d in k.Workspace.Scenes.Values.ToList())
        {
            string abs = k.Workspace.Abs(d.Path);
            if (!File.Exists(abs)) continue;
            byte[] bytes;
            SceneData disk;
            try { bytes = Disk.Read(abs, d.Path); disk = SceneFormat.Read(bytes, d.Path); }
            catch (Exception e) when (e is CommandError or FormatException) { bad.Add(e.Message); continue; }
            var step = SceneDiff.Apply(k, d.Path, disk, who, $"{label}: {d.Path}");
            if (step != null) edits += step.Deltas.Select(x => x.Object).Distinct().Count();
            d.Dirty = false;
            k.Workspace.Saw(d, bytes);
        }
        k.Save();   // nothing to write but the index if it changed; empties the command log
        if (bad.Count > 0) throw new CommandError($"{label}: {string.Join("; ", bad)}. Everything else is up to date");
        return edits;
    }

    // ---- conflicts ----

    public List<Conflict> Conflicts() => Git.Conflicts();

    /// <summary>Settles the conflicts on an object (or one of its components, or one property) with ours or theirs,
    /// as an undoable edit. A file whose conflicts are all settled is saved and marked resolved for git.</summary>
    public int Resolve(ObjectId obj, ObjectId component, string field, bool theirs, Who who)
    {
        var g = Git;
        var all = g.Conflicts();
        var mine = all.Where(c => c.Object == obj && (component.IsNone || c.Component == component) && (field == null || c.Property == field)).ToList();
        if (mine.Count == 0) throw new CommandError("no conflict there (see `changes conflicts`)");
        var files = mine.Select(c => c.File).Distinct().ToList();
        k.BeginGroup($"resolve {mine.Count} conflict{(mine.Count == 1 ? "" : "s")} with {(theirs ? "theirs" : "ours")}", who);
        try
        {
            foreach (var c in mine)
            {
                if (!theirs) continue;   // the merged file already has ours
                string scene = g.ProjectPath(c.File) ?? throw new CommandError($"{c.File} isn't in this project");
                var data = k.Workspace.Scene(scene).Data;
                var v = c.Theirs;
                switch (c.Property)
                {
                    case "(object)":
                        if (v == null && data.Contains(c.Object)) k.Do(new DeleteObject(scene, c.Object), who);
                        break;
                    case "(component)":
                        if (v == null && data.Get(c.Object)?.GetComponent(c.Component) != null) k.Do(new RemoveComponent(scene, c.Object, c.Component), who);
                        break;
                    case "name" when c.Component.IsNone:
                        k.Do(new RenameObject(scene, c.Object, v.AsString), who);
                        break;
                    case "active" when c.Component.IsNone:
                        k.Do(new SetObjectActive(scene, c.Object, v == null || v.Kind != ValueKind.Bool || v.AsBool), who);
                        break;
                    case "(order)" when c.Component.IsNone:
                        // their place among the siblings, under the parent it has now
                        if (data.Get(c.Object) is { } moved && v is { Kind: ValueKind.Number })
                            k.Do(new ReparentObject(scene, c.Object, moved.Parent, (int)v.AsNumber), who);
                        break;
                    case "parent" when c.Component.IsNone:
                        k.Do(new ReparentObject(scene, c.Object, v.IsRef ? v.RefId : ObjectId.None), who);
                        break;
                    default:
                        if (!c.Component.IsNone) k.Do(new SetField(scene, c.Object, c.Component, c.Property, v), who);
                        break;
                }
            }
            k.EndGroup();
        }
        catch
        {
            if (k.InGroup) k.CancelGroup();
            throw;
        }
        all.RemoveAll(mine.Contains);
        g.SaveConflicts(all);
        k.Save();
        foreach (var f in files) if (!all.Any(c => c.File == f)) g.Stage(g.ProjectPath(f));
        return mine.Count;
    }

    // ---- history and restore ----

    /// <summary>Checkpoints that changed a file, newest first.</summary>
    public List<string> FileHistory(string path)
    {
        var log = Git.Log(path);
        if (log.Count == 0) throw new CommandError($"{path} has no checkpoints");
        return log.Select(c => $"{c.Rev} {c.Date} {c.Author}: {c.Subject}").ToList();
    }

    /// <summary>Checkpoints where an object (or one of its components' fields) changed, newest first, with what it
    /// became: "a1b2c3d 2026-12-19 Ada: [3, 0, 2]".</summary>
    public List<string> ObjectHistory(string scene, ObjectId obj, ObjectId component, string field)
    {
        var g = Git;
        var log = g.Log(scene, 200);
        var lines = new List<string>();
        string last = null;
        bool seen = false;
        foreach (var c in Enumerable.Reverse(log))
        {
            string text = g.Show(c.Rev, scene);
            var data = text == null ? null : SceneFormat.Read(text, scene);
            var o = data?.Get(obj);
            string now;
            if (o == null) now = seen ? "(gone)" : null;
            else if (field != null) now = o.GetComponent(component)?.Get(field)?.ToJson() ?? "(default)";
            else if (!component.IsNone) now = o.GetComponent(component) is { } cd ? Snapshot.ComponentToValue(cd).ToJson() : "(gone)";
            else now = Snapshot.Take(data, obj).ToValue().ToJson();
            if (now == null) continue;
            if (now != last)
            {
                string what = field != null ? now : o == null ? "(gone)" : !seen ? "added" : string.Join(", ", Describe(data, obj, last));
                lines.Add($"{c.Rev} {c.Date} {c.Author}: {what} — {c.Subject}");
                last = now; seen = true;
            }
        }
        lines.Reverse();
        if (lines.Count == 0) throw new CommandError("no checkpoint has it");
        return lines;
    }

    static IEnumerable<string> Describe(SceneData data, ObjectId obj, string before)
    {
        // what changed against the previous version of the object (its own snapshot, kept as JSON)
        var was = Snapshot.FromValue(Value.ParseJson(before));
        var prev = new SceneData();
        Insert(prev, was, ObjectId.None);
        var cur = new SceneData();
        Insert(cur, Snapshot.Take(data, obj), ObjectId.None);
        var l = SceneDiff.Describe(prev, cur);
        return l.Count == 0 ? new[] { "changed" } : l;
    }

    static void Insert(SceneData s, Snapshot snap, ObjectId parent)
    {
        var o = new ObjectData { Id = snap.Id, Name = snap.Name, Parent = parent };
        foreach (var c in snap.Components) o.Components.Add(c.Clone());
        o.Extra.AddRange(snap.Extra);
        s.Insert(o, -1);
        foreach (var ch in snap.Children) Insert(s, ch, snap.Id);
    }

    /// <summary>Puts an object (with its children) back as it was at a checkpoint, as one undoable edit.</summary>
    public Entry RestoreObject(string scene, ObjectId obj, string rev, Who who)
    {
        var text = Git.Show(rev, scene) ?? throw new CommandError($"{scene} didn't exist at {rev}");
        var old = SceneFormat.Read(text, scene);
        if (!old.Contains(obj)) throw new CommandError($"that object wasn't in {scene} at {rev}");
        var cur = k.Workspace.Scene(scene).Data;
        var target = SceneFormat.Read(SceneFormat.Write(cur), scene);   // a copy
        var o = old.Get(obj);
        int index = -1;
        var parent = o.Parent.IsNone || target.Contains(o.Parent) ? o.Parent : ObjectId.None;
        if (target.Contains(obj))
        {
            parent = target.Get(obj).Parent;
            index = target.SiblingsOf(parent).IndexOf(obj);
            RemoveTree(target, obj);
        }
        else index = parent.IsNone ? old.Roots.IndexOf(obj) : -1;
        var snap = Snapshot.Take(old, obj);
        foreach (var id in snap.AllIds().Skip(1)) if (target.Contains(id)) RemoveTree(target, id);   // moved elsewhere since: comes back here
        InsertAt(target, snap, parent, index);
        var e = SceneDiff.Apply(k, scene, target, who, $"restore {old.PathOf(obj)} from {rev}");
        return e ?? throw new CommandError($"{old.PathOf(obj)} is already as it was at {rev}");
    }

    /// <summary>Puts a whole file back as it was at a checkpoint, as one undoable edit. An open scene or prefab is
    /// changed in place; one that isn't open is opened beside the others and changed the same way, so the step shows
    /// what changed; any other file (or one deleted since) is put back whole with its file ID, so what uses it still
    /// finds it.</summary>
    public Entry RestoreFile(string path, string rev, Who who)
    {
        var w = k.Workspace;
        string type = FileIndex.TypeOf(path);
        bool scene = type is "scene" or "prefab";
        bool exists = File.Exists(w.Abs(path));
        if (scene && (w.Scenes.ContainsKey(path) || exists))
        {
            var text = Git.Show(rev, path) ?? throw new CommandError($"{path} didn't exist at {rev}");
            if (!w.Scenes.ContainsKey(path)) w.Open(path);
            var e = SceneDiff.Apply(k, path, SceneFormat.Read(text, path), who, $"restore {path} from {rev}");
            return e ?? throw new CommandError($"{path} is already as it was at {rev}");
        }
        var bytes = Git.ShowBytes(rev, path) ?? throw new CommandError($"{path} didn't exist at {rev}");
        var now = w.Files.Get(path);
        string label = $"restore {path} from {rev}";
        if (exists && now != null)
        {
            if (Disk.Read(w.Abs(path), path).AsSpan().SequenceEqual(bytes)) throw new CommandError($"{path} is already as it was at {rev}");
            return k.Do(new Group(label, [new DeleteFile(path), new CreateFile(path, bytes, now.Id, now.Labels.ToList())]), who);
        }
        if (exists) throw new CommandError($"{path} is on disk but not in the file index yet");
        // deleted since: back with the ID (and labels) it had then, unless another file has taken that ID
        ObjectId id = default; List<string> labels = null;
        if (Git.Show(rev, FileIndex.FileName) is { } index)
            try
            {
                if (Value.ParseJson(index).Get("assets")?.Get(path) is { } m)
                {
                    id = ObjectId.Parse(m.Get("id").AsString);
                    if (m.Get("labels") is { Kind: ValueKind.Array } ls) { labels = new(); for (int i = 0; i < ls.Count; i++) labels.Add(ls[i].AsString); }
                    if (w.Files.Get(id) != null) id = default;
                }
            }
            catch (Exception e) when (Disk.Unreadable(e)) { id = default; labels = null; }
        return k.Do(new Group(label, [new CreateFile(path, bytes, id, labels)]), who);
    }

    static void RemoveTree(SceneData s, ObjectId id)
    {
        var o = s.Get(id);
        for (int i = o.Children.Count - 1; i >= 0; i--) RemoveTree(s, o.Children[i]);
        s.RemoveLeaf(id);
    }

    static void InsertAt(SceneData s, Snapshot snap, ObjectId parent, int index)
    {
        var o = new ObjectData { Id = snap.Id, Name = snap.Name, Parent = parent };
        foreach (var c in snap.Components) o.Components.Add(c.Clone());
        o.Extra.AddRange(snap.Extra);
        s.Insert(o, index);
        foreach (var ch in snap.Children) InsertAt(s, ch, snap.Id, -1);
    }

    // ---- setup ----

    /// <summary>Registers the merge driver in the repository and writes the project's .gitattributes (and
    /// .gitignore) if it has none.</summary>
    public string SetUp()
    {
        var g = Git;
        if (DriverCommand == null) throw new CommandError("this program can't act as the merge driver; run `kettle do \"changes setup\"`");
        g.SetUpMergeDriver(DriverCommand);
        var notes = new List<string> { "merge driver registered" };
        string attrs = Path.Combine(k.Workspace.Root, ".gitattributes");
        if (!File.Exists(attrs)) { File.WriteAllText(attrs, SourceControl.Attributes); notes.Add(".gitattributes written"); }
        string ignore = Path.Combine(k.Workspace.Root, ".gitignore");
        if (!File.Exists(ignore)) { File.WriteAllText(ignore, SourceControl.Ignore); notes.Add(".gitignore written"); }
        return string.Join("; ", notes);
    }

    public static string Plural(int n, string what) => n.ToString(CultureInfo.InvariantCulture) + " " + what + (n == 1 ? "" : "s");
}
