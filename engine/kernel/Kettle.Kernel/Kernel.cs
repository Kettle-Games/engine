namespace Kettle.Kernel;

/// <summary>
/// The editor kernel: no UI, fixed, and every edit goes through it. Shells, scripts, VR hands and agents send it
/// commands; it validates and applies them to the saved data, records them in the timeline and the command log, and
/// publishes them on the change feed (where the live bridge, milestone 3, makes the running game follow).
/// Main thread only: clients on other threads queue their commands (<see cref="Post"/>), drained by <see cref="Drain"/>.
/// </summary>
public sealed partial class Kernel : IDisposable
{
    public readonly Project Project;
    public readonly Workspace Workspace;
    public readonly History History = new();
    public readonly ChangeFeed Feed = new();
    public readonly Selection Selection = new();
    public readonly CommandLog Log;
    public Recorder Recorder;
    /// <summary>The running game, when there is one (set by <see cref="LiveBridge"/>).</summary>
    public LiveBridge Live { get; internal set; }
    /// <summary>Terrain brushes: a stroke drawn dab by dab, one History entry (TerrainBrush.cs).</summary>
    public TerrainBrush Terrain => terrain ??= new TerrainBrush(this);
    TerrainBrush terrain;
    public string ActiveScene;
    /// <summary>The frame number, set by the host's loop (0 when there is none).</summary>
    public long Frame;
    /// <summary>Entries replayed from a command log left by a session that didn't save.</summary>
    public int Recovered { get; private set; }

    Kernel(Project project, Workspace workspace, CommandLog log)
    {
        Project = project; Workspace = workspace; Log = log;
    }

    /// <summary>Opens a project: its file index (adding files that appeared, dropping ones that went), its start scene,
    /// and any unsaved changes a killed session left in the command log.</summary>
    public static Kernel Open(string projectFolder)
    {
        var project = Kettle.Project.Load(projectFolder);
        // file edits a killed editor left without their entries are taken back first, before the index reads the disk
        HistoryStore.RollBackUnfinished(Path.Combine(project.Root, ".kettle"), project.Root);
        var w = new Workspace(project.Root);
        var (added, removed) = w.Files.Load();
        var k = new Kernel(project, w, new CommandLog(Path.Combine(project.Root, ".kettle", "session.log")));
        k.ActiveScene = OpenStartScene(project, w);
        foreach (var a in added) Kettle.Log.Info($"new file {a} (from outside the editor) added to the index");
        foreach (var r in removed) Kettle.Log.Info($"file {r} is gone from disk; dropped from the index");
        foreach (var (from, to) in w.Files.Moved) Kettle.Log.Info($"file {from} was moved to {to} outside the editor; it keeps its ID");
        k.LoadHistory();   // and the unsaved changes of a session that was killed
        w.Versions = new FileVersions(project.Root);
        k.OutsideSinceLastOpen();   // files changed while Kettle was closed: a step each
        if (k.ActiveScene == null && w.OpenScenes.Count > 0) k.ActiveScene = w.OpenScenes[0];   // no start scene, but recovery opened some
        return k;
    }

    /// <summary>Opens the project's start scene, or (when that file was moved, deleted or can't be read) the first listed
    /// scene that can be; null when none can. A missing or damaged start scene mustn't keep the project from opening.</summary>
    static string OpenStartScene(Kettle.Project project, Workspace w)
    {
        if (project.StartScene is not { } start) return null;
        bool there = File.Exists(project.PathOf(start));
        if (there && TryOpen(w, start)) return start;
        string other = project.Scenes.FirstOrDefault(s => s != start && File.Exists(project.PathOf(s)) && TryOpen(w, s));
        Kettle.Log.Warn($"start scene {start} {(there ? "can't be read" : "isn't on disk")}; opening {other ?? "no scene"} (set \"start\" in {Kettle.Project.FileName})");
        return other;
    }

    /// <summary>Opens a scene while the project opens: one that can't be read (a merge's conflict marks, a file cut short)
    /// is said and left alone, not the whole project's end.</summary>
    static bool TryOpen(Workspace w, string path)
    {
        try { w.Open(path); return true; }
        catch (Exception e) when (Disk.Unreadable(e)) { Kettle.Log.Error($"{path} can't be opened: {e.Message}"); return false; }
    }

    /// <summary>A kernel over one in-memory scene: no folder, no log (checks, tools).</summary>
    public static Kernel InMemory(string scenePath, SceneData data)
    {
        var w = new Workspace(null);
        w.Add(scenePath, data);
        return new Kernel(null, w, null) { ActiveScene = scenePath };
    }

    /// <summary>The timeline as it was at the last save (HistoryStore), so undo reaches back past closing and
    /// reopening; the scenes its undo and redo stacks name are opened; a scene changed outside Kettle since becomes one
    /// undoable step from the copy saved then to the file as it is.</summary>
    void LoadHistory()
    {
        var store = new HistoryStore(Path.Combine(Project.Root, ".kettle"));
        History.Store = store;
        int n = store.Load(History);
        if (!store.HasBaseline)
        {
            // no history yet (a new project, or one last saved before there was one): the files as they are now start
            // it, and the command log, if a killed session left one, is the recovery (its steps then go on the history)
            store.Saved(Workspace);
            RecoverLog();
            return;
        }
        var scenes = new HashSet<string>();
        foreach (var e in History.UndoStack.Concat(History.RedoStack))
        {
            if (e.Forward != null) ScenesNamed(e.Forward.ToValue(), scenes);
            if (e.Inverse != null) ScenesNamed(e.Inverse.ToValue(), scenes);
        }
        bool unread = false;
        foreach (var path in scenes)
            if (!Workspace.Scenes.ContainsKey(path) && File.Exists(Workspace.Abs(path))) unread |= !TryOpen(Workspace, path);
        // unsaved edits to a scene that can't be read now can't be applied: the next save would drop them for good
        if (unread && store.Unsaved > 0 && Disk.KeepAside(Project.Root, "history.jsonl", File.ReadAllBytes(store.Path)) is { } kept)
            Kettle.Log.Warn($"the unsaved edits to it are kept in {kept}");
        bool seams = false;
        foreach (var path in Workspace.Scenes.Keys.ToList())
        {
            var (saved, changed, halfSaved) = store.Outside(Workspace, path);
            if (halfSaved && saved != null)
            {
                // written by a save that was cut short: its edits are the history's unsaved steps, which go on the copy
                // as last saved (below), so they aren't applied twice
                Workspace.Scene(path).Data = SceneFormat.Read(saved, path);
                Workspace.Scene(path).Dirty = true;
                continue;
            }
            if (!changed) continue;
            if (saved == null) { Kettle.Log.Warn($"{path} changed outside Kettle and no copy of it as saved was kept: undo stops at this change"); continue; }
            if (!seams) store.CutTail();   // a killed session's unsaved steps go after the seam
            var doc = Workspace.Scene(path);
            var now = doc.Data;
            doc.Data = SceneFormat.Read(saved, path);
            if (Log != null) Log.Paused = true;
            try { SceneDiff.Apply(this, path, now, Who.Disk, $"{path} changed outside Kettle"); }
            finally { if (Log != null) Log.Paused = false; }
            doc.Data = now;          // the file's own data, exactly as read (the diff made the same)
            doc.Dirty = false;
            seams = true;
            Kettle.Log.Info($"{path} changed outside Kettle since the last save: one step in the history (undo takes it back)");
        }
        if (seams) store.Saved(Workspace);
        // the unsaved steps of a session that was killed: applied again from the history itself, so undo, redo, labels
        // and times come back as they were (the command log holds the same edits; it is the fallback, above)
        Recovered = store.Recover(History, Reapply, rewrite: seams);
        if (Recovered > 0) Kettle.Log.Info($"recovered {Recovered} unsaved change(s) from {store.Path}");
        Kettle.Log.Info($"history: {n} entr{(n == 1 ? "y" : "ies")} from {store.Path}, {History.UndoStack.Count} to undo");
    }

    readonly List<Delta> reapplied = new();
    readonly HashSet<string> reapplyScenes = new();

    /// <summary>A recovered step's change to the data: its file parts are on disk already (a file command writes at
    /// once), the rest is applied again.</summary>
    void Reapply(Command c)
    {
        if (c == null || WithoutFiles(c) is not { } rest) return;
        reapplyScenes.Clear(); ScenesNamed(rest.ToValue(), reapplyScenes);
        foreach (var path in reapplyScenes)
            if (!Workspace.Scenes.ContainsKey(path) && File.Exists(Workspace.Abs(path))) TryOpen(Workspace, path);
        try { rest.Apply(Workspace, reapplied); }
        catch (CommandError e) { Kettle.Log.Warn($"an unsaved step couldn't be recovered: {e.Message}"); }
        reapplied.Clear();
    }

    void RecoverLog()
    {
        var pending = Log.Pending();
        if (pending.Count == 0) return;
        var scenes = new HashSet<string>();
        foreach (var line in pending)
        {
            string label = SessionServer.S(line, "label");
            Command cmd;
            try { cmd = Command.FromValue(line.Get("cmd")); }
            catch (Exception e) when (Disk.Unreadable(e)) { Kettle.Log.Warn($"{Log.Path}: \"{label}\" can't be read: {e.Message}"); continue; }
            // a change to a scene that isn't open yet (one opened beside the start scene) opens it first
            scenes.Clear(); ScenesNamed(line.Get("cmd"), scenes);
            foreach (var path in scenes)
                if (!Workspace.Scenes.ContainsKey(path) && File.Exists(Workspace.Abs(path))) TryOpen(Workspace, path);
            // a line that no longer applies (a file it used has gone since) is skipped, not the whole recovery
            try { Apply(cmd, ParseWho(SessionServer.S(line, "who")), "recovered: " + label, EntryKind.Do, 0, log: false); }
            catch (CommandError e) { Kettle.Log.Warn($"{Log.Path}: \"{label}\" couldn't be recovered: {e.Message}"); }
        }
        Recovered = pending.Count;
        Kettle.Log.Info($"recovered {pending.Count} unsaved change(s) from {Log.Path}");
        // keep the log as it is: the recovered changes are still unsaved until the next save
    }

    /// <summary>The scene paths a logged command names (its <c>"scene"</c> fields, a group's included).</summary>
    static void ScenesNamed(Value v, HashSet<string> into)
    {
        if (v == null) return;
        if (v.Kind == ValueKind.Array) foreach (var x in v.Items) ScenesNamed(x, into);
        if (v.Kind != ValueKind.Object) return;
        for (int i = 0; i < v.Count; i++)
            if (v.KeyAt(i) == "scene" && v[i].Kind == ValueKind.String) into.Add(v[i].AsString);
            else ScenesNamed(v[i], into);
    }

    public static Who ParseWho(string s) => Enum.TryParse<Who>(s, ignoreCase: true, out var w) ? w : Who.Kernel;

    public SceneData Scene => Workspace.Scene(ActiveScene).Data;

    Changes changes;
    /// <summary>Source control: the Changes panel's commands (git underneath).</summary>
    public Changes Changes => changes ??= new Changes(this);

    // ---- the commands ----

    /// <summary>Applies a command. Throws <see cref="CommandError"/> (nothing changed) if it is refused.</summary>
    public Entry Do(Command command, Who who, string label = null)
        => Apply(command, who, label ?? command.Describe(Workspace), EntryKind.Do, 0, log: true);

    sealed class OpenGroup { public string Label; public Who Who; public List<Command> Forward = new(), Inverse = new(); public List<Delta> Deltas = new(); }
    OpenGroup group;
    public bool InGroup => group != null;

    /// <summary>Starts collecting commands into one step (one undo, one feed entry): a gizmo drag, a script's block.</summary>
    public void BeginGroup(string label, Who who)
    {
        if (group != null) throw new CommandError($"already inside \"{group.Label}\"");
        group = new OpenGroup { Label = label, Who = who };
    }

    /// <summary>Ends the group: one entry for all its commands (none if it was empty).</summary>
    public Entry EndGroup()
    {
        var g = group ?? throw new CommandError("no group to end: begin one first (`begin \"label\"`, or the group tool's begin)");
        group = null;
        if (g.Forward.Count == 0) return null;
        g.Inverse.Reverse();
        var e = History.NewEntry(EntryKind.Do, g.Who, g.Label);
        e.Forward = new Group(g.Label, g.Forward); e.Inverse = new Group(g.Label, g.Inverse); e.Reverse = e.Inverse; e.Deltas = g.Deltas; e.Frame = Frame;
        e.Keys = g.Deltas.Select(d => d.Key).ToHashSet();
        History.Pushed(e);
        Logged(g.Who, g.Label, e.Forward, log: true);
        AfterFileCommand(e.Forward);
        Publish(e);
        return e;
    }

    /// <summary>Drops the open group, undoing what it applied: nothing has changed.</summary>
    public void CancelGroup()
    {
        var g = group ?? throw new CommandError("no group to cancel");
        group = null;
        var discard = new List<Delta>();
        for (int i = g.Inverse.Count - 1; i >= 0; i--) { Group.TakeBack(g.Inverse[i], Workspace, discard); AfterFiles(g.Inverse[i]); }
        History.Store?.Cancelled();
    }

    /// <summary>Files a command of Kettle's own just wrote: their versions are known, so the watcher doesn't take the
    /// writes for changes made outside (FileVersions).</summary>
    void AfterFiles(Command c)
    {
        if (Workspace.Versions is not { } v || !HasFileCommand(c)) return;
        var touched = new List<string>();
        HistoryStore.Touched(c.ToValue(), touched);
        foreach (var path in touched)
        {
            if (FileIndex.TypeOf(path) == "scene" || !File.Exists(Workspace.Abs(path))) { v.Saw(path); continue; }
            try { v.Wrote(path, FileVersions.Hash(File.ReadAllBytes(Workspace.Abs(path)))); }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>A command about to change files: the history keeps copies of them first (HistoryStore.Doing).</summary>
    void BeforeFiles(Command c)
    {
        if (History.Store != null && HasFileCommand(c)) History.Store.Doing(Workspace, c);
    }

    /// <summary>Changes the data (and, for a file command, the files); returns the inverse. When it throws nothing has
    /// changed, so there is nothing unfinished for the next open to take back; an open group is dropped whole, whatever
    /// went wrong (left open, it would swallow every later edit).</summary>
    Command Change(Command command, List<Delta> deltas)
    {
        Command inverse;
        try { BeforeFiles(command); inverse = command.Apply(Workspace, deltas); }
        catch
        {
            if (group != null) CancelGroup(); else History.Store?.Cancelled();
            throw;
        }
        AfterFiles(command);
        return inverse;
    }

    Entry Apply(Command command, Who who, string label, EntryKind kind, long of, bool log)
    {
        SaveBeforeMoving(command);
        var deltas = new List<Delta>();
        var inverse = Change(command, deltas);
        if (group != null && kind == EntryKind.Do)
        {
            group.Forward.Add(command); group.Inverse.Add(inverse); group.Deltas.AddRange(deltas);
            return null;
        }
        var e = History.NewEntry(kind, who, label);
        e.Forward = command; e.Inverse = inverse; e.Reverse = inverse; e.Deltas = deltas; e.Of = of; e.Frame = Frame;
        e.Keys = deltas.Select(d => d.Key).ToHashSet();
        History.Pushed(e);
        Logged(who, label, command, log);
        AfterFileCommand(command);
        Publish(e);
        return e;
    }

    /// <summary>Applies a command that isn't on this kernel's undo stack: another person's edit in a shared session,
    /// or one of our own taken off and put back on top of it. It reaches the feed (the game follows) and the command
    /// log; with <paramref name="timeline"/> it is also on the timeline. Throws <see cref="CommandError"/> (nothing
    /// changed) if it can't apply.</summary>
    public Entry ApplyShared(Command command, Who who, string label, bool timeline = true)
    {
        NotInGroup();
        SaveBeforeMoving(command);
        var deltas = new List<Delta>();
        var inverse = Change(command, deltas);
        var e = History.NewEntry(EntryKind.Shared, who, label);
        e.Forward = command; e.Inverse = inverse; e.Reverse = inverse; e.Deltas = deltas; e.Frame = Frame;
        e.Keys = deltas.Select(d => d.Key).ToHashSet();
        if (timeline) History.Record(e);
        else History.Store?.Applied(command);   // off the timeline, but a recovery must apply it again
        Logged(who, label, command, log: true);
        Publish(e);
        return e;
    }

    void Logged(Who who, string label, Command applied, bool log)
    {
        // file commands are on disk already: the log keeps the rest (a group's scene parts), to replay over the saved files
        if (log && WithoutFiles(applied) is { } rest) Log?.Append(who, label, rest);
        Recorder?.Command(Frame, who, applied);
    }

    static bool IsFileCommand(Command c) => c.Op.StartsWith("file-", StringComparison.Ordinal);
    static bool HasFileCommand(Command c) => IsFileCommand(c) || (c is Group g && g.Commands.Any(HasFileCommand));

    /// <summary>The command without its file commands (null when nothing is left).</summary>
    static Command WithoutFiles(Command c)
    {
        if (IsFileCommand(c)) return null;
        if (c is not Group g || !HasFileCommand(g)) return c;
        var rest = g.Commands.Select(WithoutFiles).Where(x => x != null).ToList();
        return rest.Count == 0 ? null : new Group(g.Label, rest);
    }

    /// <summary>File commands change the disk at once: the file index is saved right after, to stay in step with the
    /// disk. The scenes aren't saved (a big scene is megabytes to write), and their edits stay in the command log.</summary>
    void AfterFileCommand(Command c)
    {
        if (HasFileCommand(c)) SaveFiles();
    }

    /// <summary>A file move of an open scene with unsaved edits writes the project first (and empties the log): the log
    /// addresses those edits by the scene's old path, which a recovery after the move couldn't find. Only then: other
    /// file commands leave the scenes unwritten. (Inside a group the earlier parts aren't logged yet: no save there.)</summary>
    void SaveBeforeMoving(Command c)
    {
        if (group == null && Workspace.Root != null && MovesDirtyScene(c)) Save();
    }

    bool MovesDirtyScene(Command c) => c switch
    {
        MoveFile m => Workspace.Scenes.TryGetValue(m.From, out var d) && d.Dirty,
        Group g => g.Commands.Any(MovesDirtyScene),
        _ => false,
    };

    /// <summary>Writes the file index if it changed (after a file command); the scenes stay as they are, saved or not. The
    /// command is done by then: an index that can't be written is said, and written with the next one or the next save.</summary>
    public void SaveFiles()
    {
        if (Workspace.Root == null || !Workspace.Files.Dirty) return;
        try { Workspace.Files.Save(); }
        catch (CommandError e) { Kettle.Log.Error(e.Message); }
    }

    /// <summary>Publishes an entry to the feed; a file move of the active scene (or its undo) takes the active scene along.</summary>
    void Publish(Entry e)
    {
        if (e.Deltas != null)
            foreach (var d in e.Deltas)
                if (d.Kind == DeltaKind.FileMoved && d.Path != d.OldPath && d.OldPath == ActiveScene) ActiveScene = d.Path;
        Feed.Publish(e);
    }

    void NotInGroup() { if (group != null) throw new CommandError($"finish \"{group.Label}\" first (end)"); }

    public Entry Undo(Who who)
    {
        NotInGroup();
        if (!History.CanUndo) throw new CommandError("nothing to undo");
        var target = History.UndoStack[^1];
        SaveBeforeMoving(target.Inverse);
        var deltas = new List<Delta>();
        var redoCommand = Change(target.Inverse, deltas);
        History.PopUndo();
        target.Forward = redoCommand;    // the same edit, re-captured against the data as it is now
        var e = History.NewEntry(EntryKind.Undo, who, "undo " + target.Label);
        e.Reverse = redoCommand;
        e.Of = target.Seq; e.Deltas = deltas; e.Frame = Frame; e.Keys = deltas.Select(d => d.Key).ToHashSet();
        History.Record(e);
        Logged(who, e.Label, target.Inverse, log: true);
        AfterFileCommand(target.Inverse);
        Publish(e);
        return e;
    }

    public Entry Redo(Who who)
    {
        NotInGroup();
        if (!History.CanRedo) throw new CommandError("nothing to redo");
        var target = History.RedoStack[^1];
        SaveBeforeMoving(target.Forward);
        var deltas = new List<Delta>();
        target.Inverse = Change(target.Forward, deltas);
        History.PopRedo();
        var e = History.NewEntry(EntryKind.Redo, who, "redo " + target.Label);
        e.Reverse = target.Inverse;
        e.Of = target.Seq; e.Deltas = deltas; e.Frame = Frame; e.Keys = deltas.Select(d => d.Key).ToHashSet();
        History.Record(e);
        Logged(who, e.Label, target.Forward, log: true);
        AfterFileCommand(target.Forward);
        Publish(e);
        return e;
    }

    public Entry Checkpoint(string name, Who who)
    {
        History.Mark(name);
        var e = History.NewEntry(EntryKind.Checkpoint, who, $"checkpoint \"{name}\"");
        e.Frame = Frame;
        History.Record(e);
        Publish(e);
        return e;
    }

    /// <summary>Undoes everything after checkpoint <paramref name="name"/>, as one step in the feed.</summary>
    public Entry Back(string name, Who who)
    {
        NotInGroup();
        int steps = History.StepsBackTo(name, out string why);
        if (steps < 0) throw new CommandError(why);
        var all = new List<Delta>();
        for (int i = 0; i < steps; i++) all.AddRange(Undo(who).Deltas);
        var e = History.NewEntry(EntryKind.Back, who, $"back to \"{name}\" ({steps} step{(steps == 1 ? "" : "s")})");
        e.Deltas = all; e.Frame = Frame;
        History.Record(e);
        Publish(e);
        return e;
    }

    /// <summary>Undoes one earlier entry while keeping the later ones, as a new entry (itself undoable). Refused, with
    /// the entries in the way, when a later entry touched what it touched.</summary>
    public Entry Revert(long seq, Who who)
    {
        NotInGroup();
        var target = History.UndoStack.FirstOrDefault(x => x.Seq == seq)
            ?? throw new CommandError($"#{seq} isn't an applied change (see `history`)");
        if (target.Reverted) throw new CommandError($"#{seq} is already reverted");
        var blockers = History.Dependents(target);
        if (blockers.Count > 0)
            throw new CommandError($"#{seq} can't be reverted alone: later change{(blockers.Count == 1 ? "" : "s")} {string.Join(", ", blockers.Select(b => "#" + b.Seq))} touched the same thing");
        var e = Apply(target.Inverse, who, "revert #" + seq + " (" + target.Label + ")", EntryKind.Revert, seq, log: true);
        target.Reverted = true;
        return e;
    }

    public void Select(IEnumerable<ObjectId> ids, Who who)
    {
        var list = ids.ToList();
        foreach (var id in list) if (NameOf(id) == null) throw new CommandError($"no object {id}");
        Selection.Selected.Clear();
        Selection.Selected.AddRange(list);
        Selection.Scene = ActiveScene;
        Context(who, list.Count == 0 ? "select none" : "select " + string.Join(", ", list.Select(NameOf)));
    }

    /// <summary>An object's name in the open scene or, while it runs, one made for now (Live edit off); null if neither.</summary>
    public string NameOf(ObjectId id)
    {
        if (Workspace.Scene(ActiveScene).Data.Get(id) is { } o) return o.Name;
        if (Live is { Running: true } live && live.Active?.Find(id) is { destroyed: false } e) return e.name;
        return null;
    }

    /// <summary>Stop: what was selected and only ran (made for now) is gone.</summary>
    internal void ForgetRunOnlySelection()
    {
        var data = Workspace.Scene(ActiveScene).Data;
        Selection.Selected.RemoveAll(id => data.Get(id) == null);
    }

    public void Hover(ObjectId id, Who who) { Selection.Hovered = id; Context(who, "hover " + (id.IsNone ? "none" : Scene.Get(id)?.Name)); }
    public void Point(System.Numerics.Vector3? at, Who who) { Selection.Pointed = at; Context(who, "point " + (at?.ToString() ?? "none")); }

    /// <summary>Playback (pause, step, reset, restart, bookmarks): in the feed, never in the undo timeline.</summary>
    internal Entry Playback(Who who, string label)
    {
        var e = History.NewEntry(EntryKind.Playback, who, label);
        e.Frame = Frame;
        Publish(e);
        return e;
    }

    internal void Context(Who who, string label)
    {
        var e = History.NewEntry(EntryKind.Context, who, label);
        e.Frame = Frame;
        Publish(e);   // context changes are in the feed, not in the undo timeline
    }

    /// <summary>Writes every changed file and empties the command log. Returns how many files were written. Throws
    /// <see cref="CommandError"/> when one can't be: every edit is then still unsaved, and still in the log.</summary>
    public int Save()
    {
        // the history notes the save (flushed to the disk) before the scenes are written; the scenes are written to the
        // disk itself; only then does the command log go
        int n = Workspace.Save(written => History.Store?.Saving(Workspace, written));
        History.Store?.SaveDone();
        Log?.Clear();
        return n;
    }

    // ---- the command language (scripts, the command bar, agents) ----

    readonly Queue<(string line, Who who, Action<Answer> reply)> posted = new();
    readonly object postLock = new();

    /// <summary>Queues a command line from another thread; <see cref="Drain"/> runs it on the main thread.</summary>
    public void Post(string line, Who who, Action<Answer> reply = null) { lock (postLock) posted.Enqueue((line, who, reply)); }

    public void Drain()
    {
        while (true)
        {
            (string line, Who who, Action<Answer> reply) item;
            lock (postLock) { if (posted.Count == 0) return; item = posted.Dequeue(); }
            Answer a;
            try { a = Run(item.line, item.who); }
            catch (Exception e) { item.reply?.Invoke(Answer.No("a fault in Kettle: " + e.Message)); throw; }   // whoever waits for it is let go
            item.reply?.Invoke(a);
        }
    }

    CommandText text;
    /// <summary>Runs one line of the command language. Lines the kernel doesn't know come back with
    /// <see cref="Answer.Unknown"/> so the host can handle its own directives (frames, shot, …).</summary>
    public Answer Run(string line, Who who) => Through != null ? Through(line, who) : RunHere(line, who);

    /// <summary>When set (this kernel is in a shared session), every command line goes through it; it runs them here
    /// with <see cref="RunHere"/> and shares the edits.</summary>
    public Func<string, Who, Answer> Through;
    /// <summary>The shared session this kernel joined, or null (shells read its people, presence and locks).</summary>
    public SessionClient Session { get; internal set; }

    /// <summary>Runs a line on this kernel alone, whatever <see cref="Through"/> says.</summary>
    public Answer RunHere(string line, Who who) => (text ??= new CommandText(this)).Run(line, who);

    public void Dispose() { Log?.Dispose(); Recorder?.Dispose(); History.Store?.Dispose(); Workspace.Versions?.Dispose(); }
}

/// <summary>The kernel's one-line answer to a command line.</summary>
public readonly record struct Answer(bool Ok, string Text, bool Unknown = false)
{
    public static Answer Yes(string text) => new(true, text);
    public static Answer No(string text) => new(false, text);
    public override string ToString() => (Ok ? "" : "no: ") + Text;
}
