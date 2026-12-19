namespace Kettle.Kernel;

/// <summary>Undo your own changes (docs/EditorLook.md, "Undo when editing together"). <c>undo mine</c> takes back the
/// newest change made by the person at this machine (the mouse, the command bar, VR, the shell), skipping an agent's
/// or a script's changes made since, as in Figma. When it is on top it is a plain undo; when others changed things
/// after it, it is taken back on its own and the later changes stay. If one of them changed the same thing, yours is
/// put back all the same and the answer says who had changed it since; <c>redo mine</c> brings yours (and so the
/// value it had) back.</summary>
public sealed partial class Kernel
{
    /// <summary>Whether a change was made by the person at this machine (theirs to undo with Ctrl Z).</summary>
    public static bool Yours(Who who) => who is Who.Mouse or Who.Bar or Who.Vr or Who.Shell;

    /// <summary>What <c>undo mine</c> took back, newest last, for <c>redo mine</c>: the change and the entry that undid it.</summary>
    readonly List<(Entry target, Entry by)> redoMine = new();
    /// <summary>Entries made by <c>undo mine</c> out of order (reverts on the undo stack): not "yours" to undo next.</summary>
    readonly HashSet<long> mineUndoes = new();

    /// <summary>Whether <paramref name="made"/> is the same party as <paramref name="asking"/>: the person at this
    /// machine for any of their inputs, else the same source (a script replaying recorded lines undoes its own).</summary>
    public static bool SameParty(Who asking, Who made) => Yours(asking) ? Yours(made) : made == asking;

    /// <summary>The newest change of yours (the person at this machine) that undo mine would take back, or null.</summary>
    public Entry NewestMine() => NewestOf(Who.Mouse);

    /// <summary>The newest change by <paramref name="who"/>'s party that undo mine would take back, or null.</summary>
    public Entry NewestOf(Who who)
    {
        var stack = History.UndoStack;
        for (int i = stack.Count - 1; i >= 0; i--)
            if (SameParty(who, stack[i].Who) && !stack[i].Reverted && !mineUndoes.Contains(stack[i].Seq)) return stack[i];
        return null;
    }

    /// <summary>Takes back your newest change. <paramref name="since"/> is the others' later changes that touched the
    /// same thing (yours is put back over them).</summary>
    public Entry UndoMine(Who who, out List<Entry> since)
    {
        NotInGroup();
        since = new List<Entry>();
        var target = NewestOf(who) ?? throw new CommandError("nothing of yours to undo");
        var stack = History.UndoStack;
        Entry e;
        if (stack[^1] == target) e = Undo(who);
        else
        {
            foreach (var later in History.Dependents(target))
                if (!later.Reverted && !mineUndoes.Contains(later.Seq)) since.Add(later);
            e = Apply(target.Inverse, who, "undo " + target.Label, EntryKind.Revert, target.Seq, log: true);
            target.Reverted = true;
            mineUndoes.Add(e.Seq);
        }
        redoMine.Add((target, e));
        return e;
    }

    /// <summary>Brings back the change undo mine last took back (until you make a new change of your own).</summary>
    public Entry RedoMine(Who who)
    {
        NotInGroup();
        if (redoMine.Count == 0) throw new CommandError("nothing of yours to redo");
        var (target, by) = redoMine[^1];
        foreach (var later in History.Timeline)
            if (later.Seq > by.Seq && later.Kind == EntryKind.Do && SameParty(who, later.Who))
            {
                redoMine.Clear();   // a new change of yours since: as in any editor, nothing to redo
                throw new CommandError("nothing of yours to redo");
            }
        redoMine.RemoveAt(redoMine.Count - 1);
        if (History.RedoStack.Count > 0 && History.RedoStack[^1] == target) return Redo(who);
        // undone out of order (or the redo stack has moved on): its effect again, as a change of yours
        var command = by.Kind == EntryKind.Undo ? target.Forward : by.Inverse;
        var e = Apply(command, who, "redo " + target.Label, EntryKind.Revert, by.Seq, log: true);
        by.Reverted = true;
        target.Reverted = false;
        return e;
    }
}

public sealed partial class CommandText
{
    Answer UndoMine(Who who)
    {
        var e = k.UndoMine(who, out var since);
        if (since.Count == 0) return Answer.Yes(e.Label);
        var names = since.Select(x => Named(x.Who)).Distinct();
        return Answer.Yes($"{e.Label} · {string.Join(" and ", names)} had changed it since");
    }

    Answer RedoMine(Who who) => Answer.Yes(k.RedoMine(who).Label);

    /// <summary>Who made a change, in words.</summary>
    public static string Named(Who who) => who switch
    {
        Who.Agent => "the agent",
        Who.Script => "a script",
        Who.Peer => "someone else",
        Who.Disk => "a file on disk",
        Who.Check => "a check",
        _ => "you",
    };
}
