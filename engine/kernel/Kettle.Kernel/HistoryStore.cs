using System.Globalization;
using System.Security.Cryptography;

namespace Kettle.Kernel;

/// <summary>
/// The undo timeline on disk (<c>.kettle/history.jsonl</c>, one JSON line per change to it), so undo, redo, revert and
/// the History panel reach back past closing the editor, a restart or a crash: one history with no seam (goal 6).
/// <list type="bullet">
/// <item>Each push, undo, redo, revert, checkpoint and shared edit is a line, with its commands, keys and deltas.</item>
/// <item>A save writes a <c>saving</c> line with each scene's hash as it is about to be written (and keeps a copy of
/// each scene as saved), flushed to the disk, then writes the scenes, then a <c>saved</c> line.</item>
/// <item>On open, the lines up to the last <c>saved</c> line rebuild the timeline without applying anything: the files
/// already hold their effect. The lines after it are the unsaved edits of an editor that was killed: they are applied
/// again, so the data and the history (undo, redo, labels, times) come back as they were. A scene a save cut short had
/// already written starts again from its copy as last saved, under those same edits.</item>
/// <item>A file command copies the files it will change first (a <c>doing</c> line); an editor killed before the
/// command's entry has its files put back on the next open.</item>
/// <item>Each line reaches the disk itself once edits pause (a quarter second) (<see cref="Durable"/>).</item>
/// <item>A scene whose file changed outside Kettle since that save (a <c>git pull</c>, another program) gets one
/// undoable entry from its saved copy to the file as it is, so the seam is a step like any other.</item>
/// </list>
/// The file is compacted to a snapshot of the newest entries when it grows past a few thousand lines.
/// </summary>
public sealed class HistoryStore : IDisposable
{
    public const int KeepEntries = 2000;
    const int CompactLines = 6000;

    public readonly string Path;
    readonly string savedDir;
    int lines, sinceSave;
    bool loading, disposed;

    public HistoryStore(string kettleDir)
    {
        Path = System.IO.Path.Combine(kettleDir, "history.jsonl");
        savedDir = System.IO.Path.Combine(kettleDir, "history");
    }

    // ---- writing ----

    /// <summary>One line, appended and flushed; no handle stays open (a killed kernel leaves nothing to close, and
    /// another kernel on the project can read the file at once).</summary>
    void Write(Value v)
    {
        if (loading || disposed) return;   // after the kernel is closed, a late write (a session's last message) goes nowhere
        waiting.Add(v.ToJson());
        lines++; sinceSave++;
        Flush();
    }

    readonly List<string> waiting = new();   // lines not in the file yet: more than one only while it can't be written
    bool told;
    List<string> seam;                       // while a seam is made (CutTail): the lines the file keeps before it

    /// <summary>Writes the waiting lines. What they tell of has been done already, so a file that can't be written (a full
    /// disk) mustn't leave that half-done: it is said once, and the lines go with the next one that can.</summary>
    void Flush()
    {
        if (waiting.Count == 0 || seam != null) return;
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            using (var f = new FileStream(Path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0))
                CommandLog.AppendWhole(f, waiting);
            waiting.Clear();
            told = false;
            Durable.Soon(Path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (!told) Log.Error($"{Path} can't be written ({e.Message}): undo after reopening would miss the edits since");
            told = true;
        }
    }

    internal void Pushed(Entry e) { Write(Line("push", e)); Resolved(); }
    internal void Recorded(Entry e) { Write(Line("record", e)); Resolved(); }
    internal void Marked(string name, long seq) => Write(Value.Object(("op", Value.Of("mark")), ("name", Value.Of(name)), ("at", Value.Of(seq))));
    /// <summary>A shared edit applied without a timeline entry (a refused one taken back, another's under ours): not on
    /// the timeline, but its effect is in the data, so a recovery applies it again.</summary>
    internal void Applied(Command c) { Write(Value.Object(("op", Value.Of("apply")), ("fwd", c.ToValue()))); Resolved(); }

    // ---- file edits: written ahead ----
    //
    // A file command changes the disk at once, before its entry is on the history. So that a kill in between (or in
    // the middle of a group, whose entry comes at its end) leaves no file change without its entry, each file the
    // command will change is copied first (.kettle/doing/) and a "doing" line names the copies. The entry's line
    // resolves them; the next open puts back the files of any left unresolved (RollBackUnfinished), so the edit
    // didn't happen: nothing it was answered for is lost, since the answer comes after the entry.

    string DoingDir => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path)!, "doing");
    int copies;
    bool unresolved;

    /// <summary>Before a command with file parts is applied: copies of the files it will change, and the line.</summary>
    internal void Doing(Workspace w, Command c)
    {
        if (loading || disposed || w.Root == null) return;
        var touched = new List<string>();
        Touched(c.ToValue(), touched);
        if (touched.Count == 0) return;
        var files = new List<Value>();
        foreach (var path in touched)
        {
            string abs = w.Abs(path);
            string copy = null;
            if (File.Exists(abs))
            {
                copy = (++copies).ToString(CultureInfo.InvariantCulture) + ".bak";
                try { Disk.Retry(() => { Directory.CreateDirectory(DoingDir); File.Copy(abs, System.IO.Path.Combine(DoingDir, copy), overwrite: true); return true; }); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw Disk.Error(path, "changed (no copy of it could be kept first)", e); }
            }
            files.Add(Value.Object(("path", Value.Of(path)), ("copy", copy == null ? Value.Null : Value.Of(copy))));
        }
        Write(Value.Object(("op", Value.Of("doing")), ("files", Value.Array(files))));
        unresolved = true;
    }

    /// <summary>A group was dropped (its files put back by its own inverses): what it was doing is resolved.</summary>
    internal void Cancelled() { if (!unresolved) return; Write(Value.Object(("op", Value.Of("resolved")))); Resolved(); }

    void Resolved()
    {
        if (!unresolved) return;
        unresolved = false; copies = 0;
        try { if (Directory.Exists(DoingDir)) Directory.Delete(DoingDir, recursive: true); }
        catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>A line's (or command's) kind, or null for one that has none (damaged).</summary>
    static string OpOf(Value v) => v?.Get("op") is { Kind: ValueKind.String } op ? op.AsString : null;

    /// <summary>The project files a command's file parts change (a label changes only the index: none).</summary>
    internal static void Touched(Value v, List<string> into)
    {
        if (v == null) return;
        if (v.Kind == ValueKind.Array) { foreach (var x in v.Items) Touched(x, into); return; }
        if (v.Kind != ValueKind.Object) return;
        string op = OpOf(v);
        if (op == "group") { Touched(v.Get("commands"), into); return; }
        if (op == null || !op.StartsWith("file-", StringComparison.Ordinal) || op == "file-label") return;
        foreach (var key in op == "file-move" ? new[] { "from", "to" } : op == "file-duplicate" ? new[] { "to" } : new[] { "path" })
            if (v.Get(key) is { Kind: ValueKind.String } p && !into.Contains(p.AsString)) into.Add(p.AsString);
    }

    /// <summary>On open, before the file index is read: puts back the files of file edits a killed editor left
    /// unresolved (no entry followed their "doing" line), newest first. Returns how many edits were taken back.</summary>
    public static int RollBackUnfinished(string kettleDir, string root)
    {
        string path = System.IO.Path.Combine(kettleDir, "history.jsonl"), dir = System.IO.Path.Combine(kettleDir, "doing");
        if (!File.Exists(path)) return 0;
        var open = new List<Value>();
        var all = Disk.Retry(() => CommandLog.SharedLines(path));
        bool torn = false;
        for (int i = 0; i < all.Count; i++)
        {
            Value v;
            try { v = Value.ParseJson(all[i]); }
            catch (Exception)
            {
                if (i == all.Count - 1) { torn = true; break; }   // cut short by the kill: the entry never came
                open.Clear();   // damaged further up: what it said is unknown, and no file is changed on a guess
                continue;
            }
            switch (OpOf(v))
            {
                case "doing": open.Add(v); break;
                case "push" or "record" or "apply" or "state" or "resolved": open.Clear(); break;
            }
        }
        if (open.Count == 0) return 0;
        for (int i = open.Count - 1; i >= 0; i--)
        {
            var files = (open[i].Get("files") ?? Value.Null).Items.ToList();
            for (int j = files.Count - 1; j >= 0; j--)
            {
                if (files[j].Get("path") is not { Kind: ValueKind.String } p) continue;
                string rel = p.AsString, abs = System.IO.Path.Combine(root, rel);
                byte[] before = null;
                try
                {
                    if (files[j].Get("copy") is { Kind: ValueKind.String } c)
                    {
                        string copy = System.IO.Path.Combine(dir, c.AsString);
                        if (File.Exists(copy)) { before = Disk.Read(copy, rel); Disk.Write(abs, before, rel); }
                        else Log.Warn($"{rel}: the copy kept before an unfinished edit is gone; the file stays as it is");
                    }
                    else if (File.Exists(abs)) Disk.Delete(abs, rel);   // made by the unfinished edit
                }
                catch (CommandError e)
                {
                    // the copies go below: this one is the only one of the file as it was
                    string kept = before == null ? null : Disk.KeepAside(root, rel, before);
                    Log.Warn($"{rel}: an unfinished edit couldn't be taken back ({e.Message}){(kept == null ? "" : $"; the file as it was is {kept}")}");
                }
            }
        }
        // resolved: a line of its own. One the kill cut short is taken out first: reading stops at such a line, so this
        // one would never be seen, and the next open would take the same files back again
        string resolved = Value.Object(("op", Value.Of("resolved"))).ToJson();
        if (torn) Disk.Write(path, string.Join('\n', all.Take(all.Count - 1).Append(resolved)) + "\n", path);
        else
            using (var f = Disk.Retry(() => new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)))
            using (var w = new StreamWriter(f))
            {
                if (f.Length > 0 && !CommandLog.EndsWithNewline(path)) w.WriteLine();
                w.WriteLine(resolved);
            }
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        Log.Info($"{open.Count} file edit(s) a killed editor hadn't finished were taken back (their entries never came)");
        return open.Count;
    }

    /// <summary>A save, before it writes anything: each open scene's hash as it will be (<paramref name="written"/>: the
    /// scenes about to be written, with their text), a copy of each, and a <c>saving</c> line, flushed to the disk.
    /// <see cref="SaveDone"/> follows once the scenes are written. If the save is cut short in between, the open after it
    /// knows which scenes it wrote (their files match this line, not the last finished save).</summary>
    internal void Saving(Workspace w, IReadOnlyList<(string path, string text)> written)
    {
        savingLine = null;
        if (w.Root == null) return;
        var scenes = new List<(string, Value)>();
        bool changed = sinceSave > 0;
        foreach (var d in w.Scenes.Values)
        {
            byte[] bytes = null;
            foreach (var (path, text) in written) if (path == d.Path) bytes = System.Text.Encoding.UTF8.GetBytes(text);
            if (bytes == null && !File.Exists(w.Abs(d.Path))) continue;
            string hash = bytes != null ? Hash(bytes) : LastSaved.TryGetValue(d.Path, out var was) ? was : Hash(Disk.Read(w.Abs(d.Path), d.Path));
            scenes.Add((d.Path, Value.Of(hash)));
            changed |= !LastSaved.TryGetValue(d.Path, out var before) || before != hash;
            Keep(hash, bytes, w.Abs(d.Path));
        }
        if (!changed) return;
        savingLine = Value.Object(scenes.ToArray());
        Write(Value.Object(("op", Value.Of("saving")), ("scenes", savingLine)));
        Durable.Now(Path);   // on the disk before the files it vouches for change
    }

    Value savingLine;

    /// <summary>The save's scenes are written: the <c>saved</c> line, from which the next open starts.</summary>
    internal void SaveDone()
    {
        if (savingLine == null) return;
        Committed(savingLine);
        savingLine = null;
    }

    /// <summary>Whether the history has a save to start from (else the command log is all a recovery has).</summary>
    public bool HasBaseline { get; private set; }

    /// <summary>The files as they are now are a save: the open scenes' hashes, and a copy of each kept for spotting
    /// outside changes (the history's start, and after an outside change became a step).</summary>
    internal void Saved(Workspace w)
    {
        if (w.Root == null) return;
        var scenes = new List<(string, Value)>();
        bool changed = sinceSave > 0 || !HasBaseline;
        foreach (var d in w.Scenes.Values)
        {
            string abs = w.Abs(d.Path);
            if (!File.Exists(abs)) continue;
            byte[] bytes = Disk.Read(abs, d.Path);
            string hash = Hash(bytes);
            scenes.Add((d.Path, Value.Of(hash)));
            changed |= !LastSaved.TryGetValue(d.Path, out var was) || was != hash;
            Keep(hash, bytes, abs);
        }
        if (!changed) return;   // nothing new since the last save line
        Committed(Value.Object(scenes.ToArray()));
    }

    void Committed(Value scenes)
    {
        Write(Value.Object(("op", Value.Of("saved")), ("scenes", scenes)));
        sinceSave = 0;
        HasBaseline = true;
        LastSaved.Clear();
        foreach (var m in scenes.Members) LastSaved[m.Key] = m.Value.AsString;
        Durable.Soon(Path);
        // the copies kept are the last save's (and nothing else: one per scene)
        try
        {
            if (Directory.Exists(savedDir))
                foreach (var f in Directory.GetFiles(savedDir, "*.json"))
                    if (!LastSaved.ContainsValue(System.IO.Path.GetFileNameWithoutExtension(f))) File.Delete(f);
        }
        catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>A copy of a scene as saved, by its content's hash (kept once).</summary>
    void Keep(string hash, byte[] bytes, string abs)
    {
        string copy = SavedCopy(hash);
        if (File.Exists(copy)) return;
        // without it a later change outside Kettle can't be undone; that mustn't keep the scene itself from being saved
        try { Disk.Write(copy, bytes ?? Disk.Read(abs, abs), copy); }
        catch (CommandError e) { Log.Warn(e.Message); }
    }

    string SavedCopy(string hash) => System.IO.Path.Combine(savedDir, hash + ".json");

    static string Hash(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();

    static Value Line(string op, Entry e)
    {
        var m = new List<(string, Value)>
        {
            ("op", Value.Of(op)), ("seq", Value.Of(e.Seq)), ("kind", Value.Of(e.Kind.ToString())), ("who", Value.Of(e.Who.ToString())),
            ("label", Value.Of(e.Label)), ("time", Value.Of(e.Time.ToString("O", CultureInfo.InvariantCulture))), ("frame", Value.Of(e.Frame)),
        };
        if (e.Of != 0) m.Add(("of", Value.Of(e.Of)));
        if (e.Forward != null) m.Add(("fwd", e.Forward.ToValue()));
        if (e.Inverse != null) m.Add(("inv", e.Inverse.ToValue()));
        if (e.Reverse != null && !ReferenceEquals(e.Reverse, e.Inverse)) m.Add(("rev", e.Reverse.ToValue()));
        if (e.Undone) m.Add(("undone", Value.True));
        if (e.Reverted) m.Add(("reverted", Value.True));
        if (e.Keys is { Count: > 0 }) m.Add(("keys", Value.Array(e.Keys.Select(Value.Of))));
        if (e.Deltas is { Count: > 0 }) m.Add(("deltas", Value.Array(e.Deltas.Select(DeltaValue))));
        return Value.Object(m.ToArray());
    }

    static Value DeltaValue(Delta d)
    {
        var m = new List<(string, Value)> { ("k", Value.Of(d.Kind.ToString())) };
        if (d.Scene != null) m.Add(("s", Value.Of(d.Scene)));
        if (!d.Object.IsNone) m.Add(("o", Value.Of(d.Object.ToString())));
        if (!d.Component.IsNone) m.Add(("c", Value.Of(d.Component.ToString())));
        if (d.Field != null) m.Add(("f", Value.Of(d.Field)));
        if (d.Old != null) m.Add(("old", d.Old));
        if (d.New != null) m.Add(("new", d.New));
        if (d.Path != null) m.Add(("p", Value.Of(d.Path)));
        if (d.OldPath != null) m.Add(("op", Value.Of(d.OldPath)));
        return Value.Object(m.ToArray());
    }

    static Delta ReadDelta(Value v)
    {
        ObjectId Id(string k) => v.Get(k) is { Kind: ValueKind.String } x ? ObjectId.Parse(x.AsString) : ObjectId.None;
        return new Delta(Enum.Parse<DeltaKind>(v.Get("k").AsString), v.Get("s")?.AsString, Id("o"), Id("c"), v.Get("f")?.AsString,
            v.Get("old"), v.Get("new"), v.Get("p")?.AsString, v.Get("op")?.AsString);
    }

    static Entry ReadEntry(Value v)
    {
        Command Cmd(string k) => v.Get(k) is { Kind: ValueKind.Object } c ? Command.FromValue(c) : null;
        var e = new Entry
        {
            Seq = (long)v.Get("seq").AsNumber, Kind = Enum.Parse<EntryKind>(v.Get("kind").AsString), Who = Enum.Parse<Who>(v.Get("who").AsString),
            Label = v.Get("label")?.AsString, Time = DateTime.Parse(v.Get("time").AsString, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            Frame = v.Get("frame") is { Kind: ValueKind.Number } f ? (long)f.AsNumber : 0, Of = v.Get("of") is { Kind: ValueKind.Number } o ? (long)o.AsNumber : 0,
            Forward = Cmd("fwd"), Inverse = Cmd("inv"),
            Undone = v.Get("undone") is { Kind: ValueKind.Bool } u && u.AsBool, Reverted = v.Get("reverted") is { Kind: ValueKind.Bool } rv && rv.AsBool,
        };
        e.Reverse = v.Get("rev") is { Kind: ValueKind.Object } r ? Command.FromValue(r) : e.Inverse;
        e.Keys = v.Get("keys") is { Kind: ValueKind.Array } ks ? ks.Items.Select(x => x.AsString).ToHashSet() : new HashSet<string>();
        e.Deltas = v.Get("deltas") is { Kind: ValueKind.Array } ds ? ds.Items.Select(ReadDelta).ToList() : Array.Empty<Delta>();
        return e;
    }

    // ---- reading ----

    /// <summary>What the last save wrote: each scene's hash.</summary>
    public Dictionary<string, string> LastSaved { get; } = new();

    /// <summary>Rebuilds <paramref name="h"/> from the file, up to its last finished save (nothing is applied: the files
    /// hold it). Returns how many entries came back; the lines after that save wait for <see cref="Recover"/>. A line
    /// after it that can't be read (the last one, cut short by a kill) ends the reading there; one before it (the file
    /// was damaged) ends how far back undo goes, and the history after it stands.</summary>
    public int Load(History h)
    {
        tail.Clear();
        if (!File.Exists(Path)) return 0;
        var all = Disk.Retry(() => CommandLog.SharedLines(Path));
        var values = new List<Value>(all.Count);   // null: a line that can't be read
        foreach (var l in all)
        {
            Value v = null;
            try { v = Value.ParseJson(l); } catch (Exception) { }
            values.Add(v is { Kind: ValueKind.Object } ? v : null);
        }
        static bool IsSave(Value v) => OpOf(v) == "saved" && v.Get("scenes") is { Kind: ValueKind.Object };
        int baseline = values.FindLastIndex(IsSave);
        if (baseline < 0) { Reset(); return 0; }
        int cut = values.FindIndex(baseline, v => v == null);
        if (cut >= 0)
        {
            Log.Warn($"{Path}: line {cut + 1} can't be read (cut short by a kill?); the history before it stands");
            values.RemoveRange(cut, values.Count - cut);
        }
        // a save cut short after it: which scenes it had written (LoadHistory takes those back to the last save)
        pendingSave.Clear();
        for (int i = baseline + 1; i < values.Count; i++)
            if (OpOf(values[i]) == "saving" && values[i].Get("scenes") is { } half)
                foreach (var m in half.Members) if (m.Value.Kind == ValueKind.String) pendingSave.Add((m.Key, m.Value.AsString));
        loading = true;
        int n = 0, used = 0;
        bool damaged = false;
        try
        {
            for (int i = 0; i < values.Count; i++)
            {
                if (i > baseline)
                {
                    if (OpOf(values[i]) != "saving") tail.Add((all[i], values[i]));
                    used = i + 1;
                    continue;
                }
                used = i + 1;
                try
                {
                    if (values[i] == null) throw new FormatException("not JSON");
                    n += Apply(h, values[i], null);
                }
                catch (Exception x) when (Disk.Unreadable(x))
                {
                    // undo walks back from the newest edit, so what comes after this line can still be undone
                    Log.Warn($"{Path}: line {i + 1} can't be read ({x.Message}); undo reaches back to it");
                    h.Clear();
                    n = 0;
                    damaged = true;
                }
            }
        }
        finally { loading = false; }
        lines = used;
        baseLines = Math.Min(used, baseline + 1);
        HasBaseline = true;
        if (used < all.Count) Rewrite(all.Take(used));   // drop what can't be read: later lines go after a whole one
        if (tail.Count == 0 && (lines > CompactLines || damaged))
            try { Compact(h); }
            catch (CommandError e) { Log.Warn(e.Message); }   // longer than it need be, till the next open
        return n;
    }

    readonly List<(string raw, Value v)> tail = new();
    int baseLines;

    /// <summary>Unsaved edits the file holds after its baseline save (a killed editor's): see <see cref="Recover"/>.</summary>
    public int Unsaved => tail.Count(t => OpOf(t.v) is "push" or "record" or "apply");

    /// <summary>Takes the unsaved lines off the end of the history (a seam's step goes before them); <see cref="Recover"/>
    /// with <c>rewrite</c> puts them back after it. The file changes once, there: until then it holds the unsaved edits
    /// as they were, so a kill meanwhile loses none.</summary>
    internal void CutTail()
    {
        if (tail.Count == 0) return;
        seam = Disk.Retry(() => CommandLog.SharedLines(Path)).Take(baseLines).ToList();
    }

    /// <summary>Applies the unsaved edits after the baseline save again, in order (<paramref name="apply"/> changes the
    /// data; the history is put back as it was: the same entries, labels, times, undo and redo). Returns how many.</summary>
    public int Recover(History h, Action<Command> apply, bool rewrite)
    {
        int n = 0;
        loading = !rewrite;
        try
        {
            foreach (var (raw, v) in tail)
            {
                try { Apply(h, v, apply); }
                catch (Exception x) when (Disk.Unreadable(x))
                {
                    Log.Warn($"{Path}: an unsaved step couldn't be read back ({x.Message}); the ones before it stand");
                    break;
                }
                if (seam != null) waiting.Add(raw);
                if (OpOf(v) is "push" or "record" or "apply") n++;
            }
        }
        finally { loading = false; }
        if (seam != null)
        {
            seam.AddRange(waiting);
            Rewrite(seam);
            waiting.Clear();
            seam = null;
        }
        tail.Clear();
        return n;
    }

    /// <summary>One line into <paramref name="h"/>; with <paramref name="apply"/>, its change to the data too (the
    /// command it applied: a push's, the undone entry's inverse, the redone entry's forward, a shared edit's).</summary>
    int Apply(History h, Value v, Action<Command> apply)
    {
        switch (OpOf(v))
        {
            case "state":
                h.Clear();
                foreach (var x in v.Get("timeline").Items) h.Timeline.Add(ReadEntry(x));
                var bySeq = h.Timeline.ToDictionary(e => e.Seq);
                foreach (var s in v.Get("undo").Items) if (bySeq.TryGetValue((long)s.AsNumber, out var u)) h.LoadedUndo(u);
                foreach (var s in v.Get("redo").Items) if (bySeq.TryGetValue((long)s.AsNumber, out var r)) h.LoadedRedo(r);
                foreach (var m in v.Get("checkpoints").Members) h.LoadedMark(m.Key, (long)m.Value.AsNumber);
                h.NextSeq = (long)v.Get("next").AsNumber;
                return h.Timeline.Count;
            case "push":
            {
                var e = ReadEntry(v);
                e.Undone = false;
                apply?.Invoke(e.Forward);
                h.Pushed(e);
                if (e.Kind == EntryKind.Revert && h.Find(e.Of) is { } t) t.Reverted = true;
                h.NextSeq = Math.Max(h.NextSeq, e.Seq + 1);
                return 1;
            }
            case "record":
            {
                var e = ReadEntry(v);
                if (e.Kind == EntryKind.Undo && h.CanUndo && h.UndoStack[^1].Seq == e.Of) { apply?.Invoke(h.UndoStack[^1].Inverse); h.PopUndo().Forward = e.Reverse; }
                else if (e.Kind == EntryKind.Redo && h.CanRedo && h.RedoStack[^1].Seq == e.Of) { apply?.Invoke(h.RedoStack[^1].Forward); h.PopRedo().Inverse = e.Reverse; }
                else if (e.Kind == EntryKind.Shared) apply?.Invoke(e.Forward);
                h.Record(e);
                h.NextSeq = Math.Max(h.NextSeq, e.Seq + 1);
                return 1;
            }
            case "mark": h.LoadedMark(v.Get("name").AsString, (long)v.Get("at").AsNumber); return 0;
            case "apply": if (v.Get("fwd") is { Kind: ValueKind.Object } c) apply?.Invoke(Command.FromValue(c)); return 0;
            case "saved" when v.Get("scenes") is { } scenes:
                LastSaved.Clear();
                foreach (var m in scenes.Members) LastSaved[m.Key] = m.Value.AsString;
                return 0;
            default: return 0;
        }
    }

    /// <summary>How a scene's file stands against the last finished save: the same; written by a save that was cut
    /// short (its edits are in the history's unsaved lines, so the copy as last saved is what they go on); or changed
    /// outside Kettle. With the scene as last saved (null if no copy was kept).</summary>
    public (string saved, bool changed, bool halfSaved) Outside(Workspace w, string scene)
    {
        if (!LastSaved.TryGetValue(scene, out var hash) || !File.Exists(w.Abs(scene))) return (null, false, false);
        string now = Hash(Disk.Read(w.Abs(scene), scene));
        if (now == hash) return (null, false, false);
        string copy = SavedCopy(hash);
        string saved = File.Exists(copy) ? Disk.ReadText(copy, copy) : null;
        bool half = pendingSave.Contains((scene, now));
        return (saved, !half, half);
    }

    /// <summary>Saves cut short after their <c>saving</c> line (a kill, a scene that couldn't be written): each scene's
    /// hash as it was to be written.</summary>
    readonly HashSet<(string scene, string hash)> pendingSave = new();

    // ---- compacting ----

    /// <summary>Rewrites the file as one snapshot of the newest entries, then the last save line.</summary>
    public void Compact(History h)
    {
        var keep = h.Timeline.Skip(Math.Max(0, h.Timeline.Count - KeepEntries)).ToList();
        var kept = keep.Select(e => e.Seq).ToHashSet();
        var state = Value.Object(("op", Value.Of("state")), ("timeline", Value.Array(keep.Select(e => Line("entry", e)))),
            ("undo", Value.Array(h.UndoStack.Where(e => kept.Contains(e.Seq)).Select(e => Value.Of(e.Seq)))),
            ("redo", Value.Array(h.RedoStack.Where(e => kept.Contains(e.Seq)).Select(e => Value.Of(e.Seq)))),
            ("checkpoints", Value.Object(h.Checkpoints.Select(c => (c.Key, Value.Of(c.Value))).ToArray())), ("next", Value.Of(h.NextSeq)));
        var saved = Value.Object(("op", Value.Of("saved")), ("scenes", Value.Object(LastSaved.Select(s => (s.Key, Value.Of(s.Value))).ToArray())));
        Rewrite(new[] { state.ToJson(), saved.ToJson() });
        // the undo stack below what was kept can't be undone any more (its entries' records are gone)
        h.TrimTo(kept);
    }

    void Rewrite(IEnumerable<string> keep)
    {
        var all = keep.ToList();
        Disk.Write(Path, string.Join('\n', all) + "\n", Path);
        lines = all.Count;
    }

    void Reset() { if (File.Exists(Path)) Disk.Delete(Path, Path); lines = 0; }

    public void Dispose() { Flush(); disposed = true; }
}
