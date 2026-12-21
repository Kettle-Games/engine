namespace Kettle.Kernel;

public enum EntryKind { Do, Undo, Redo, Revert, Back, Checkpoint, Context, Playback, Shared }

/// <summary>One step in the timeline: who did what, the command, and the command that undoes it.</summary>
public sealed class Entry
{
    public long Seq;
    public EntryKind Kind;
    public Who Who;
    public string Label;
    public Command Forward, Inverse;
    /// <summary>The command that takes back this entry's own effect, captured when it was applied (null: it changed
    /// nothing itself). Unlike <see cref="Inverse"/> it never changes later; <see cref="Kernel.ViewAt"/> walks these.</summary>
    public Command Reverse;
    public IReadOnlyList<Delta> Deltas = Array.Empty<Delta>();
    public long Of;                  // for Undo/Redo/Revert: the entry it acts on
    public DateTime Time;
    public long Frame;
    public bool Undone, Reverted;
    public HashSet<string> Keys;     // what it touched (see Delta.Key)

    public override string ToString() => $"#{Seq} {Kind.ToString().ToLowerInvariant()} {Who.ToString().ToLowerInvariant()}: {Label}{(Undone ? " (undone)" : "")}{(Reverted ? " (reverted)" : "")}";
}

/// <summary>
/// The undo timeline. Every applied command is an entry; undo and redo walk the stack; named checkpoints mark a place
/// to go back to; revert undoes one entry while keeping later ones, refused when a later entry touched what it touched.
/// </summary>
public sealed class History
{
    public readonly List<Entry> Timeline = new();
    readonly List<Entry> undo = new(), redo = new();
    readonly Dictionary<string, long> checkpoints = new();   // name → seq of the entry on top of the stack (0 = empty)
    long nextSeq = 1;
    /// <summary>Where the timeline is kept on disk (null: nowhere, as for an in-memory kernel).</summary>
    internal HistoryStore Store;
    internal long NextSeq { get => nextSeq; set => nextSeq = value; }

    public IReadOnlyList<Entry> UndoStack => undo;
    public IReadOnlyList<Entry> RedoStack => redo;
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public IReadOnlyDictionary<string, long> Checkpoints => checkpoints;

    internal Entry NewEntry(EntryKind kind, Who who, string label) => new() { Seq = nextSeq++, Kind = kind, Who = who, Label = label, Time = DateTime.UtcNow };

    internal void Pushed(Entry e) { undo.Add(e); redo.Clear(); Timeline.Add(e); Store?.Pushed(e); }
    internal Entry PopUndo() { var e = undo[^1]; undo.RemoveAt(undo.Count - 1); e.Undone = true; redo.Add(e); return e; }
    internal Entry PopRedo() { var e = redo[^1]; redo.RemoveAt(redo.Count - 1); e.Undone = false; undo.Add(e); return e; }
    internal void Record(Entry e) { Timeline.Add(e); Store?.Recorded(e); }

    // a timeline read back from disk (HistoryStore): put in place as it was, nothing applied or written
    internal void Clear() { Timeline.Clear(); undo.Clear(); redo.Clear(); checkpoints.Clear(); }
    internal void LoadedUndo(Entry e) { e.Undone = false; undo.Add(e); }
    internal void LoadedRedo(Entry e) { e.Undone = true; redo.Add(e); }
    internal void LoadedMark(string name, long seq) => checkpoints[name] = seq;
    /// <summary>Keeps only the entries <paramref name="seqs"/> names (the newest, after compacting the file).</summary>
    internal void TrimTo(HashSet<long> seqs)
    {
        Timeline.RemoveAll(e => !seqs.Contains(e.Seq));
        undo.RemoveAll(e => !seqs.Contains(e.Seq));
        redo.RemoveAll(e => !seqs.Contains(e.Seq));
    }

    public Entry Find(long seq) => Timeline.FirstOrDefault(e => e.Seq == seq);

    public void Mark(string name) { checkpoints[name] = undo.Count == 0 ? 0 : undo[^1].Seq; Store?.Marked(name, checkpoints[name]); }

    /// <summary>How many undos reach checkpoint <paramref name="name"/>, or -1 with the reason.</summary>
    public int StepsBackTo(string name, out string why)
    {
        why = null;
        if (!checkpoints.TryGetValue(name, out long seq)) { why = $"no checkpoint \"{name}\""; return -1; }
        if (seq == 0) return undo.Count;
        int i = undo.FindLastIndex(e => e.Seq == seq);
        if (i < 0) { why = $"checkpoint \"{name}\" is no longer on the undo stack (its entry was undone)"; return -1; }
        return undo.Count - 1 - i;
    }

    /// <summary>The later entries that touched what <paramref name="e"/> touched (reverting it alone would break them).</summary>
    public List<Entry> Dependents(Entry e)
    {
        var list = new List<Entry>();
        int i = undo.IndexOf(e);
        for (int j = i + 1; j < undo.Count; j++)
        {
            var later = undo[j];
            if (later.Keys.Any(k => e.Keys.Any(k2 => Delta.Overlaps(k, k2)))) list.Add(later);
        }
        return list;
    }
}

/// <summary>A live stream of everything that changed, by whom: the shared truth between the user, every shell and every
/// agent. Keeps the most recent entries for clients that join late.</summary>
public sealed class ChangeFeed
{
    public const int Keep = 1000;
    readonly Queue<Entry> recent = new();
    public event Action<Entry> Changed;

    public IEnumerable<Entry> Recent => recent;

    internal void Publish(Entry e)
    {
        recent.Enqueue(e);
        while (recent.Count > Keep) recent.Dequeue();
        Changed?.Invoke(e);
    }

    /// <summary>Raised when entries were folded into one (a grouped burst in a session): the one, and the entries it
    /// replaced. A shell that lists changes swaps those lines for the one.</summary>
    public event Action<Entry, IReadOnlyList<Entry>> Folded;

    /// <summary>Replaces the kept entries <paramref name="parts"/> picks with <paramref name="into"/>, in the place of
    /// the last of them (the feed's order otherwise stays); returns the entries replaced (none: nothing changes).</summary>
    public IReadOnlyList<Entry> Fold(Func<Entry, bool> parts, Func<IReadOnlyList<Entry>, Entry> into)
    {
        var all = recent.ToList();
        var taken = all.Where(parts).ToList();
        if (taken.Count == 0) return taken;
        var one = into(taken);
        recent.Clear();
        foreach (var e in all)
        {
            if (e == taken[^1]) recent.Enqueue(one);
            else if (!taken.Contains(e)) recent.Enqueue(e);
        }
        Folded?.Invoke(one, taken);
        return taken;
    }
}

/// <summary>What is selected, hovered and pointed at, in the kernel (never in a shell), so every client resolves
/// "this", "that one" and "over there", and switching shells loses nothing.</summary>
public sealed class Selection
{
    public readonly List<ObjectId> Selected = new();
    public ObjectId Hovered;
    public System.Numerics.Vector3? Pointed;
    public string Scene;

    public override string ToString()
        => $"selected [{string.Join(", ", Selected)}], hovered {(Hovered.IsNone ? "none" : Hovered.ToString())}, pointed {(Pointed is { } p ? $"({p.X}, {p.Y}, {p.Z})" : "none")}";
}
