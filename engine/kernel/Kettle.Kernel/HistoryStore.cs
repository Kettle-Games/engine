using System.Globalization;
using System.Security.Cryptography;

namespace Kettle.Kernel;

/// <summary>
/// The undo timeline on disk (<c>.kettle/history.jsonl</c>, one JSON line per change to it), so undo, redo, revert and
/// the History panel reach back past closing the editor, a restart or a crash: one history with no seam (goal 6).
/// <list type="bullet">
/// <item>Each push, undo, redo, revert, checkpoint and shared edit is a line, with its commands, keys and deltas.</item>
/// <item>A save writes a <c>saved</c> line with each saved scene's hash, and keeps a copy of the scene as saved.</item>
/// <item>On open, the lines up to the last save rebuild the timeline without applying anything: the files already
/// hold their effect. Lines after it are dropped, because the command log's recovery re-creates them.</item>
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
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        using (var f = new FileStream(Path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        using (var w = new StreamWriter(f))
            w.WriteLine(v.ToJson());
        lines++; sinceSave++;
    }

    internal void Pushed(Entry e) => Write(Line("push", e));
    internal void Recorded(Entry e) => Write(Line("record", e));
    internal void Marked(string name, long seq) => Write(Value.Object(("op", Value.Of("mark")), ("name", Value.Of(name)), ("at", Value.Of(seq))));

    /// <summary>After a save: the scenes' hashes as written, and a copy of each kept for spotting outside changes.</summary>
    internal void Saved(Workspace w)
    {
        if (w.Root == null) return;
        var scenes = new List<(string, Value)>();
        bool changed = sinceSave > 0;
        foreach (var d in w.Scenes.Values)
        {
            string abs = w.Abs(d.Path);
            if (!File.Exists(abs)) continue;
            byte[] bytes = File.ReadAllBytes(abs);
            string hash = Hash(bytes);
            scenes.Add((d.Path, Value.Of(hash)));
            if (LastSaved.TryGetValue(d.Path, out var was) && was == hash && File.Exists(SavedCopy(d.Path))) continue;
            Directory.CreateDirectory(savedDir);
            File.WriteAllBytes(SavedCopy(d.Path), bytes);
            LastSaved[d.Path] = hash;
            changed = true;
        }
        if (!changed) return;   // nothing new since the last save line
        Write(Value.Object(("op", Value.Of("saved")), ("scenes", Value.Object(scenes.ToArray()))));
        sinceSave = 0;
    }

    string SavedCopy(string scene) => System.IO.Path.Combine(savedDir, Hash(System.Text.Encoding.UTF8.GetBytes(scene))[..16] + ".json");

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

    /// <summary>Rebuilds <paramref name="h"/> from the file, up to its last save (nothing is applied). Returns how many
    /// entries came back. A line that can't be read ends the reading there: what came before it stands.</summary>
    public int Load(History h)
    {
        if (!File.Exists(Path)) return 0;
        var all = CommandLog.SharedLines(Path);
        int lastSave = all.FindLastIndex(l => l.Contains("\"op\": \"saved\"", StringComparison.Ordinal) || l.Contains("\"op\":\"saved\"", StringComparison.Ordinal));
        if (lastSave < 0) { Reset(); return 0; }
        loading = true;
        int n = 0, used = 0;
        try
        {
            for (int i = 0; i <= lastSave; i++)
            {
                Value v;
                try { v = Value.ParseJson(all[i]); }
                catch (Exception) { Log.Warn($"{Path}: line {i + 1} can't be read; the history before it stands"); break; }
                try { n += Apply(h, v); }
                catch (Exception x) when (x is FormatException or ArgumentException or CommandError or KeyNotFoundException)
                {
                    Log.Warn($"{Path}: line {i + 1} ({x.Message}); the history before it stands");
                    break;
                }
                used = i + 1;
            }
        }
        finally { loading = false; }
        lines = used;
        // the lines after the last save (or after an unreadable one) go: recovery from the command log re-creates them
        if (used < all.Count) Rewrite(all.Take(used));
        if (lines > CompactLines) Compact(h);
        return n;
    }

    int Apply(History h, Value v)
    {
        switch (v.Get("op").AsString)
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
                h.Pushed(e);
                if (e.Kind == EntryKind.Revert && h.Find(e.Of) is { } t) t.Reverted = true;
                h.NextSeq = Math.Max(h.NextSeq, e.Seq + 1);
                return 1;
            }
            case "record":
            {
                var e = ReadEntry(v);
                if (e.Kind == EntryKind.Undo && h.CanUndo && h.UndoStack[^1].Seq == e.Of) { h.PopUndo().Forward = e.Reverse; }
                else if (e.Kind == EntryKind.Redo && h.CanRedo && h.RedoStack[^1].Seq == e.Of) { h.PopRedo().Inverse = e.Reverse; }
                h.Record(e);
                h.NextSeq = Math.Max(h.NextSeq, e.Seq + 1);
                return 1;
            }
            case "mark": h.LoadedMark(v.Get("name").AsString, (long)v.Get("at").AsNumber); return 0;
            case "saved":
                LastSaved.Clear();
                foreach (var m in v.Get("scenes").Members) LastSaved[m.Key] = m.Value.AsString;
                return 0;
            default: return 0;
        }
    }

    /// <summary>The scene as the last save wrote it (null if no copy was kept), and whether the file differs now.</summary>
    public (string saved, bool changed) Outside(Workspace w, string scene)
    {
        if (!LastSaved.TryGetValue(scene, out var hash) || !File.Exists(w.Abs(scene))) return (null, false);
        if (Hash(File.ReadAllBytes(w.Abs(scene))) == hash) return (null, false);
        string copy = SavedCopy(scene);
        return (File.Exists(copy) ? File.ReadAllText(copy) : null, true);
    }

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
        string tmp = Path + ".tmp";
        File.WriteAllLines(tmp, keep);
        File.Move(tmp, Path, overwrite: true);
        lines = File.ReadAllLines(Path).Length;
    }

    void Reset() { if (File.Exists(Path)) File.Delete(Path); lines = 0; }

    public void Dispose() => disposed = true;
}
