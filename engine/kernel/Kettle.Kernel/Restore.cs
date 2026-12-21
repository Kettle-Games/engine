using System.Globalization;

namespace Kettle.Kernel;

/// <summary>
/// The scene as it was at an earlier point in the timeline, and going back to it as one forward change.
/// <see cref="ViewAt"/> rebuilds the scene just after entry #seq by taking back, in the workspace and only for a
/// moment, every later entry that touched it (nothing reaches the feed, the game or the history), then copies it.
/// <see cref="Restore"/> makes the open scene equal to that copy as one new undoable entry ("restored to …"), so in a
/// shared session it is one edit by the person who restored, whoever made the changes in between.
/// </summary>
public static class TimeTravel
{
    /// <summary>The timeline entry a restore point names: "#12" or a checkpoint's name.</summary>
    public static Entry Point(Kernel k, string point)
    {
        var t = k.History.Timeline;
        if (point.StartsWith('#'))
        {
            if (!long.TryParse(point.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out long seq)) throw new CommandError($"\"{point}\" isn't an entry's number (#12)");
            return k.History.Find(seq) ?? throw new CommandError($"#{seq} isn't in this session's history (see `history`)");
        }
        string label = $"checkpoint \"{point}\"";
        for (int i = t.Count - 1; i >= 0; i--)
            if (t[i].Kind == EntryKind.Checkpoint && t[i].Label == label) return t[i];
        throw new CommandError($"no version called \"{point}\"");
    }

    /// <summary>A copy of scene <paramref name="scene"/> (the open one if null) as it was just after entry
    /// <paramref name="seq"/>. Read-only: the workspace is the same afterwards. Null if nothing has touched the scene
    /// since (it's the scene as it is). Throws when a later entry can't be taken back here (it changed files).</summary>
    public static SceneData ViewAt(Kernel k, long seq, string scene = null)
    {
        scene ??= k.ActiveScene ?? throw new CommandError("no scene open");
        var back = Reverses(k, seq, scene);
        if (back.Count == 0) return null;
        var w = k.Workspace;
        var discard = new List<Delta>();
        var undo = new Group("view at #" + seq, back).Apply(w, discard);
        try { return SceneFormat.Read(SceneFormat.Write(w.Scene(scene).Data, w.Files.PathOf), scene); }
        finally { undo.Apply(w, discard); }
    }

    /// <summary>What changed in the scene since entry <paramref name="seq"/> (no entries: nothing).</summary>
    public static List<Entry> Since(Kernel k, long seq, string scene = null)
    {
        scene ??= k.ActiveScene;
        var list = new List<Entry>();
        var t = k.History.Timeline;
        for (int i = t.Count - 1; i >= 0 && t[i].Seq > seq; i--)
            if (t[i].Reverse != null && Touches(t[i], scene)) list.Add(t[i]);
        return list;
    }

    /// <summary>Makes the open scene what it was just after <paramref name="point"/>'s entry, as one new entry.</summary>
    public static Entry Restore(Kernel k, string point, Who who)
    {
        var at = Point(k, point);
        string scene = k.ActiveScene ?? throw new CommandError("no scene open");
        var past = ViewAt(k, at.Seq, scene) ?? throw new CommandError("nothing has changed since then");
        string label = at.Kind == EntryKind.Checkpoint
            ? "restored to " + at.Label["checkpoint ".Length..]
            : $"restored to #{at.Seq} ({at.Time.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)}, {at.Label})";
        return SceneDiff.Apply(k, scene, past, who, label) ?? throw new CommandError("nothing has changed since then");
    }

    /// <summary>The later entries' reverses, newest first: applied in order, they take the scene back to #seq.</summary>
    static List<Command> Reverses(Kernel k, long seq, string scene)
    {
        if (seq != 0 && k.History.Find(seq) == null) throw new CommandError($"#{seq} isn't in this session's history");   // 0: before it starts
        var list = new List<Command>();
        foreach (var e in Since(k, seq, scene))
        {
            foreach (var d in e.Deltas)
                if (d.Kind is DeltaKind.FileCreated or DeltaKind.FileDeleted or DeltaKind.FileMoved)
                    throw new CommandError($"can't go back past #{e.Seq} ({e.Label}): it changed files");
            list.Add(e.Reverse);
        }
        return list;
    }

    static bool Touches(Entry e, string scene)
    {
        foreach (var d in e.Deltas) if (d.Scene == scene) return true;
        return false;
    }
}

public sealed partial class CommandText
{
    /// <summary><c>restore #12</c> · <c>restore "Before the move"</c>: the open scene back to how it was then, as one
    /// change (undo takes it back).</summary>
    Answer Restore(Scanner s, Who who)
    {
        string point = s.Rest().Trim();
        if (point.StartsWith('"')) point = Unquote(point);
        var e = TimeTravel.Restore(k, point, who);
        return Answer.Yes($"#{e.Seq} {e.Label} ({e.Deltas.Count} change{(e.Deltas.Count == 1 ? "" : "s")})");
    }
}
