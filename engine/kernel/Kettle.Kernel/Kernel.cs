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
        var w = new Workspace(project.Root);
        var (added, removed) = w.Files.Load();
        var k = new Kernel(project, w, new CommandLog(Path.Combine(project.Root, ".kettle", "session.log")));
        if (project.StartScene != null) k.ActiveScene = w.Open(project.StartScene).Path;
        foreach (var a in added) Kettle.Log.Info($"new file {a} (from outside the editor) added to the index");
        foreach (var r in removed) Kettle.Log.Info($"file {r} is gone from disk; dropped from the index");
        k.RecoverLog();
        return k;
    }

    /// <summary>A kernel over one in-memory scene: no folder, no log (checks, tools).</summary>
    public static Kernel InMemory(string scenePath, SceneData data)
    {
        var w = new Workspace(null);
        w.Add(scenePath, data);
        return new Kernel(null, w, null) { ActiveScene = scenePath };
    }

    void RecoverLog()
    {
        var pending = Log.Pending();
        if (pending.Count == 0) return;
        foreach (var line in pending)
        {
            var cmd = Command.FromValue(line.Get("cmd"));
            Apply(cmd, ParseWho(line.Get("who")?.AsString), "recovered: " + line.Get("label")?.AsString, EntryKind.Do, 0, log: false);
        }
        Recovered = pending.Count;
        Kettle.Log.Info($"recovered {pending.Count} unsaved change(s) from {Log.Path}");
        // keep the log as it is: the recovered changes are still unsaved until the next save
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
        var g = group ?? throw new CommandError("no group to end");
        group = null;
        if (g.Forward.Count == 0) return null;
        g.Inverse.Reverse();
        var e = History.NewEntry(EntryKind.Do, g.Who, g.Label);
        e.Forward = new Group(g.Label, g.Forward); e.Inverse = new Group(g.Label, g.Inverse); e.Reverse = e.Inverse; e.Deltas = g.Deltas; e.Frame = Frame;
        e.Keys = g.Deltas.Select(d => d.Key).ToHashSet();
        History.Pushed(e);
        Logged(g.Who, g.Label, e.Forward, log: true);
        Feed.Publish(e);
        AfterFileCommand(e.Forward);
        return e;
    }

    /// <summary>Drops the open group, undoing what it applied: nothing has changed.</summary>
    public void CancelGroup()
    {
        var g = group ?? throw new CommandError("no group to cancel");
        group = null;
        var discard = new List<Delta>();
        for (int i = g.Inverse.Count - 1; i >= 0; i--) g.Inverse[i].Apply(Workspace, discard);
    }

    Entry Apply(Command command, Who who, string label, EntryKind kind, long of, bool log)
    {
        var deltas = new List<Delta>();
        Command inverse;
        try { inverse = command.Apply(Workspace, deltas); }
        catch (CommandError) when (group != null) { CancelGroup(); throw; }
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
        Feed.Publish(e);
        AfterFileCommand(command);
        return e;
    }

    /// <summary>Applies a command that isn't on this kernel's undo stack: another person's edit in a shared session,
    /// or one of our own taken off and put back on top of it. It reaches the feed (the game follows) and the command
    /// log; with <paramref name="timeline"/> it is also on the timeline. Throws <see cref="CommandError"/> (nothing
    /// changed) if it can't apply.</summary>
    public Entry ApplyShared(Command command, Who who, string label, bool timeline = true)
    {
        NotInGroup();
        var deltas = new List<Delta>();
        var inverse = command.Apply(Workspace, deltas);
        var e = History.NewEntry(EntryKind.Shared, who, label);
        e.Forward = command; e.Inverse = inverse; e.Reverse = inverse; e.Deltas = deltas; e.Frame = Frame;
        e.Keys = deltas.Select(d => d.Key).ToHashSet();
        if (timeline) History.Record(e);
        Logged(who, label, command, log: true);
        Feed.Publish(e);
        return e;
    }

    void Logged(Who who, string label, Command applied, bool log)
    {
        if (log) Log?.Append(who, label, applied);
        Recorder?.Command(Frame, who, applied);
    }

    /// <summary>File commands change the disk at once; saving right after keeps them out of the command log.</summary>
    void AfterFileCommand(Command c)
    {
        if (Workspace.Root == null) return;
        if (c.Op.StartsWith("file-", StringComparison.Ordinal) || (c is Group g && g.Commands.Any(x => x.Op.StartsWith("file-", StringComparison.Ordinal)))) Save();
    }

    void NotInGroup() { if (group != null) throw new CommandError($"finish \"{group.Label}\" first (end)"); }

    public Entry Undo(Who who)
    {
        NotInGroup();
        if (!History.CanUndo) throw new CommandError("nothing to undo");
        var target = History.UndoStack[^1];
        var deltas = new List<Delta>();
        var redoCommand = target.Inverse.Apply(Workspace, deltas);
        History.PopUndo();
        target.Forward = redoCommand;    // the same edit, re-captured against the data as it is now
        var e = History.NewEntry(EntryKind.Undo, who, "undo " + target.Label);
        e.Reverse = redoCommand;
        e.Of = target.Seq; e.Deltas = deltas; e.Frame = Frame; e.Keys = deltas.Select(d => d.Key).ToHashSet();
        History.Record(e);
        Logged(who, e.Label, target.Inverse, log: true);
        Feed.Publish(e);
        AfterFileCommand(target.Inverse);
        return e;
    }

    public Entry Redo(Who who)
    {
        NotInGroup();
        if (!History.CanRedo) throw new CommandError("nothing to redo");
        var target = History.RedoStack[^1];
        var deltas = new List<Delta>();
        target.Inverse = target.Forward.Apply(Workspace, deltas);
        History.PopRedo();
        var e = History.NewEntry(EntryKind.Redo, who, "redo " + target.Label);
        e.Reverse = target.Inverse;
        e.Of = target.Seq; e.Deltas = deltas; e.Frame = Frame; e.Keys = deltas.Select(d => d.Key).ToHashSet();
        History.Record(e);
        Logged(who, e.Label, target.Forward, log: true);
        Feed.Publish(e);
        AfterFileCommand(target.Forward);
        return e;
    }

    public Entry Checkpoint(string name, Who who)
    {
        History.Mark(name);
        var e = History.NewEntry(EntryKind.Checkpoint, who, $"checkpoint \"{name}\"");
        e.Frame = Frame;
        History.Record(e);
        Feed.Publish(e);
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
        Feed.Publish(e);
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
        Feed.Publish(e);
        return e;
    }

    internal void Context(Who who, string label)
    {
        var e = History.NewEntry(EntryKind.Context, who, label);
        e.Frame = Frame;
        Feed.Publish(e);   // context changes are in the feed, not in the undo timeline
    }

    /// <summary>Writes every changed file and empties the command log. Returns how many files were written.</summary>
    public int Save()
    {
        int n = Workspace.Save();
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
            var a = Run(item.line, item.who);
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

    public void Dispose() { Log?.Dispose(); Recorder?.Dispose(); }
}

/// <summary>The kernel's one-line answer to a command line.</summary>
public readonly record struct Answer(bool Ok, string Text, bool Unknown = false)
{
    public static Answer Yes(string text) => new(true, text);
    public static Answer No(string text) => new(false, text);
    public override string ToString() => (Ok ? "" : "no: ") + Text;
}
