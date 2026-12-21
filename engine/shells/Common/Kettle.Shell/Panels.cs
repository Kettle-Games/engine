using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Kettle.Kernel;
using Kettle.UI;
using K = Kettle.Kernel.Kernel;

namespace Kettle.Shells;

// the shell's own rectangle, not Unity's Kettle.Rect
using Rect = Kettle.UI.Rect;

/// <summary>How shells write command lines: object references, values, quoting.</summary>
/// <summary>What changed in the saved data since a cache was made (see <see cref="Lines.Changes"/>).</summary>
public enum SceneChange { Nothing, Moves, Other }

public static partial class Lines
{
    /// <summary>An object as a command names it: its path when that's plain, else #id.</summary>
    public static string Ref(SceneData scene, ObjectId id)
    {
        string path = scene.PathOf(id);
        return SimplePath().IsMatch(path) ? path : "#" + id;
    }

    public static string Quote(string s) => SimplePath().IsMatch(s.Replace(".", "")) ? s : "\"" + s.Replace("\"", "'") + "\"";
    public static string V(Vector3 v) => $"({N(v.X)}, {N(v.Y)}, {N(v.Z)})";
    public static string N(float f) => (MathF.Abs(f) < 1e-5f ? 0 : f).ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>A saved value as a person reads it: text without quotes, numbers tidied, vectors as "x, y, z", on/off.</summary>
    public static string Plain(Value v)
    {
        if (v == null) return "";
        if (v.Kind == ValueKind.String) return v.AsString;
        if (v.Kind == ValueKind.Number) return N((float)v.AsNumber);
        if (v.Kind == ValueKind.Bool) return v.AsBool ? "on" : "off";
        if (v.TryVector3(out var p) && v.Kind == ValueKind.Array) return $"{N(p.X)}, {N(p.Y)}, {N(p.Z)}";
        if (v.IsRef) return "-> " + (v.RefPath ?? v.RefId.ToString());
        return Short(v.ToJson(), 20);
    }

    [GeneratedRegex("^[A-Za-z0-9_/]+$")]
    private static partial Regex SimplePath();

    /// <summary>A value shortened to fit a panel (the UI font is ASCII).</summary>
    /// <summary>Splits <paramref name="s"/> at spaces into lines of at most <paramref name="max"/> characters (a word
    /// longer than that is cut).</summary>
    public static List<string> Wrap(string s, int max)
    {
        var lines = new List<string>();
        max = Math.Max(8, max);
        var line = new System.Text.StringBuilder();
        foreach (var word in s.Replace('\n', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Length > 0 && line.Length + 1 + word.Length > max) { lines.Add(line.ToString()); line.Clear(); }
            if (line.Length > 0) line.Append(' ');
            line.Append(word.Length > max ? Short(word, max) : word);
        }
        if (line.Length > 0) lines.Add(line.ToString());
        return lines;
    }

    /// <summary>Whether the saved data changed since <paramref name="seen"/> (a timeline length; updated): an entry with
    /// deltas. Selecting and hovering add entries too, so caches of the scene keyed on the timeline's length alone
    /// would be rebuilt on every click; this skips them. Allocates nothing.</summary>
    public static bool Edited(Kettle.Kernel.Kernel k, ref int seen)
    {
        var t = k.History.Timeline;
        bool edited = seen < 0 || seen > t.Count;
        for (int i = Math.Max(0, seen); !edited && i < t.Count; i++) if (t[i].Deltas.Count > 0) edited = true;
        seen = t.Count;
        return edited;
    }

    /// <summary>The saved data's changes since <paramref name="seen"/> (a timeline length; updated), for caches that can
    /// follow a move without starting over: Nothing (selection, hovering), Moves (only Transform fields of objects
    /// in <paramref name="scene"/>, listed in <paramref name="moved"/>) or Other. Allocates nothing.</summary>
    public static SceneChange Changes(Kettle.Kernel.Kernel k, string scene, ref int seen, List<ObjectId> moved)
    {
        var t = k.History.Timeline;
        moved.Clear();
        if (seen < 0 || seen > t.Count) { seen = t.Count; return SceneChange.Other; }
        var change = SceneChange.Nothing;
        for (int i = seen; i < t.Count && change != SceneChange.Other; i++)
        {
            var deltas = t[i].Deltas;
            for (int j = 0; j < deltas.Count; j++)
            {
                var d = deltas[j];
                if (d.Kind == DeltaKind.FieldSet && d.Scene == scene && d.Field is "localPosition" or "localRotation" or "localScale")
                {
                    if (!moved.Contains(d.Object)) moved.Add(d.Object);
                    change = SceneChange.Moves;
                }
                else { change = SceneChange.Other; break; }
            }
        }
        seen = t.Count;
        return change;
    }

    public static string Short(string s, int max) => s.Length <= max ? s : s[..Math.Max(0, max - 3)] + "...";

    /// <summary>The ID of whoever holds a lock on this object in the session, other than me; or null.</summary>
    public static string LockedBy(K k, ObjectId id)
    {
        var s = k.Session;
        if (s == null || !s.Locks.TryGetValue(id, out var who) || who == s.Name) return null;
        return who;
    }
}

/// <summary>The timeline: undo and redo, named checkpoints and going back to them, reverting one entry, the people
/// in a shared session and what they've locked, and (with git) the selection's history across checkpoints. Used
/// by both shells. Reads the kernel; changes only through command lines.</summary>
public sealed class HistoryPanel
{
    readonly K k;
    readonly CommandSender send;
    long picked;
    string checkpointName = "";
    ObjectId historyOf;
    int historyAt = -1;
    List<string> objectHistory;

    /// <summary>Whether a checkpoint line ("rev date author: what — subject") is one Kettle made by itself.</summary>
    public static bool IsAuto(string line) => line.IndexOf(" — auto (", StringComparison.Ordinal) >= 0;
    // the rows in plain words, made when the timeline moves (not every frame)
    readonly List<(long Seq, string Text, Color Color)> rows = new();
    int rowsAt = -1;
    long rowsUndone = -1;
    float rowsWidth = -1;

    readonly Dictionary<long, string> entryIds = new();
    string EntryId(long seq)
    {
        if (!entryIds.TryGetValue(seq, out var id)) entryIds[seq] = id = "entry #" + seq.ToString(CultureInfo.InvariantCulture);
        return id;
    }

    /// <summary>The row the panel shows for entry <paramref name="seq"/> as of its last draw, or null.</summary>
    public string RowText(long seq)
    {
        foreach (var (s, text, _) in rows) if (s == seq) return text;
        return null;
    }

    public HistoryPanel(K kernel, CommandSender sender) { k = kernel; send = sender; }

    public void Draw(Widgets ui, Rect area)
    {
        var c = ui.Canvas;
        var (bar, rest) = area.TakeTop(Theme.Row);
        string[] labels = { "Undo", "Redo", "Revert" };
        switch (ui.Buttons(new Rect(bar.X, bar.Y, Math.Min(bar.W, 260), bar.H), labels, -1, "history "))
        {
            case 0: send.Send("undo mine"); break;
            case 1: send.Send("redo mine"); break;
            case 2: if (picked > 0) send.Send("revert #" + picked.ToString(CultureInfo.InvariantCulture)); break;
        }
        area = rest.TakeTop(Theme.Gap).rest;

        // checkpoints: name one, go back to one
        var (row, rest2) = area.TakeTop(Theme.Row);
        area = rest2.TakeTop(Theme.Gap).rest;
        var (button, field) = row.TakeRight(90);
        if (ui.TextField(new Rect(field.X, field.Y, field.W - Theme.Gap, field.H), "checkpoint name", checkpointName, out var typed, "name a checkpoint")) checkpointName = typed.Trim();
        if (ui.Button(button, "Checkpoint", id: "history checkpoint") && checkpointName.Length > 0) { send.Send("checkpoint " + Lines.Quote(checkpointName)); checkpointName = ""; }
        foreach (var (name, _) in k.History.Checkpoints.OrderByDescending(p => p.Value).ToList())
        {
            if (area.H < Theme.Row * 3) break;
            var (r, more) = area.TakeTop(22);
            area = more;
            c.Text(r.X + 4, r.Y + 3, "* " + name, Theme.Accent);
            if (ui.Button(new Rect(r.Right - 60, r.Y, 60, r.H), "Back", id: "back " + name)) send.Send("back " + Lines.Quote(name));
        }

        // people and locks (in a shared session)
        var session = k.Session;
        if (session != null)
        {
            var (head, more) = area.TakeTop(20);
            area = more;
            c.Text(head.X + 4, head.Y + 2, $"Session: {session.People.Count(p => p.Value.online)} here, {session.Locks.Count} locked", Theme.Dim);
            foreach (var (name, (role, online, edits)) in session.People.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (area.H < Theme.Row * 3) break;
                var (r, m) = area.TakeTop(18);
                area = m;
                c.Text(r.X + 10, r.Y + 1, $"{(online ? "+" : "-")} {name} ({role.ToString().ToLowerInvariant()}), {edits} edit{(edits == 1 ? "" : "s")}", name == session.Name ? Theme.Accent : Theme.Text);
            }
            foreach (var (obj, by) in session.Locks)
            {
                if (area.H < Theme.Row * 3) break;
                var (r, m) = area.TakeTop(18);
                area = m;
                string what = k.ActiveScene != null && k.Scene.Contains(obj) ? k.Scene.PathOf(obj) : obj.ToString();
                c.Text(r.X + 10, r.Y + 1, $"locked {what}: {by}", by == session.Name ? Theme.Dim : Theme.Warn);
            }
        }

        // the selection's history across checkpoints (git)
        var sel = k.Selection.Selected;
        var id = sel.Count == 1 && k.ActiveScene != null && k.Scene.Contains(sel[0]) ? sel[0] : ObjectId.None;
        if (!id.IsNone && (id != historyOf || historyAt != k.History.Timeline.Count))
        {
            historyOf = id;
            historyAt = k.History.Timeline.Count;
            try { objectHistory = k.Changes.ObjectHistory(k.ActiveScene, id, ObjectId.None, null); }
            catch (Exception e) when (e is CommandError or InvalidOperationException) { objectHistory = null; }
        }
        if (!id.IsNone && objectHistory is { Count: > 0 } && area.H > Theme.Row * 4)
        {
            var (head, more) = area.TakeBottom(Math.Min(area.H / 3, 20 + 18 * objectHistory.Count));
            area = more;
            c.Text(head.X + 4, head.Y + 2, k.Scene.Get(id).Name + " in checkpoints", Theme.Dim);
            float y = head.Y + 20;
            foreach (var l in objectHistory)
            {
                if (y + 18 > head.Bottom) break;
                // an automatic checkpoint (idle, closing, before a restore or a merge: "auto (why): …") is quieter
                // than one a person named
                c.Text(head.X + 10, y, Lines.Short(l, (int)(head.W / 7)), IsAuto(l) ? Theme.Dim : Theme.Text);
                y += 18;
            }
        }

        // the timeline, newest first, in plain words
        var t = k.History.Timeline;
        long undone = 0;
        for (int i = t.Count - 1, n = 0; i >= 0 && n < 64; i--, n++) if (t[i].Undone || t[i].Reverted) undone += t[i].Seq;
        int fit = (int)((area.W - 6) / 7);
        if (rowsAt != t.Count || rowsUndone != undone || rowsWidth != fit)
        {
            rowsAt = t.Count;
            rowsUndone = undone;
            rowsWidth = fit;
            rows.Clear();
            for (int i = t.Count - 1; i >= 0; i--)
            {
                var e = t[i];
                string words = Toasts.Describe(k, e);
                if (words == null) continue;
                string tail = e.Undone ? " (undone)" : e.Reverted ? " (reverted)" : "";
                // someone else's change says so first, so it survives the cut in a narrow panel
                string who = e.Who is Who.Peer or Who.Agent ? e.Who.ToString().ToLowerInvariant() + ": " : "";
                var color = e.Undone || e.Reverted ? Theme.Dim : e.Kind == EntryKind.Checkpoint ? Theme.Text : e.Kind == EntryKind.Shared ? Theme.Accent : Theme.Text;
                rows.Add((e.Seq, Lines.Short(who + words + tail, fit), color));
            }
        }
        float top = ui.BeginScroll(area, "timeline");
        float yy = top;
        if (rows.Count == 0) c.Text(area.X + 6, top + 3, "No changes yet.", Theme.Dim);
        foreach (var (seq, text, color) in rows)
        {
            var r = new Rect(area.X, yy, area.W - 6, 20);
            yy += 20;
            if (r.Bottom < area.Y || r.Y > area.Bottom) continue;
            if (ui.Row(r, text, picked == seq, EntryId(seq), 0, color))
                picked = seq;
        }
        ui.EndScroll(area, "timeline", yy - top);
    }
}

/// <summary>The Changes panel: what changed since the last checkpoint in plain words, saving a checkpoint with a
/// suggested message, getting the latest and sharing, the branch, and merge conflicts side by side with a choice of
/// mine or theirs. Used by both shells. Git runs as a separate program, so the list refreshes when the timeline
/// moves or a save happens, not every frame.</summary>
public sealed class ChangesPanel
{
    readonly K k;
    readonly CommandSender send;
    List<string> changes = new();
    List<Conflict> conflicts = new();
    string errorWrapped;
    int errorFit;
    List<string> errorLines;
    string branch, error, message;
    int seenTimeline = -1, seenSent = -1;
    long refreshedAt;

    public ChangesPanel(K kernel, CommandSender sender) { k = kernel; send = sender; }

    public IReadOnlyList<string> Listed => changes;

    void Refresh()
    {
        refreshedAt = Environment.TickCount64;
        seenTimeline = k.History.Timeline.Count;
        seenSent = send.Sent.Count;
        try
        {
            changes = k.Changes.List();
            conflicts = k.Changes.Conflicts();
            branch = k.Changes.Git.Branch;
            error = null;
            message = null;
        }
        catch (Exception e) when (e is CommandError or InvalidOperationException or IOException)
        {
            error = e.Message; changes = new(); conflicts = new();
        }
    }

    public void Draw(Widgets ui, Rect area)
    {
        if (seenTimeline != k.History.Timeline.Count || seenSent != send.Sent.Count || Environment.TickCount64 - refreshedAt > 5000) Refresh();
        var c = ui.Canvas;
        if (error != null)
        {
            c.Text(area.X + 4, area.Y + 4, "No source control here:", Theme.Dim);
            int fit = (int)((area.W - 8) / 7);
            if (!ReferenceEquals(errorWrapped, error) || errorFit != fit) { errorWrapped = error; errorFit = fit; errorLines = Lines.Wrap(error, fit); }
            float ey = area.Y + 24;
            foreach (var l in errorLines) { if (ey + 18 > area.Bottom) break; c.Text(area.X + 4, ey, l, Theme.Dim); ey += 18; }
            return;
        }
        var (head, rest) = area.TakeTop(20);
        area = rest;
        c.Text(head.X + 4, head.Y + 2, $"on {branch ?? "?"}: {changes.Count} change{(changes.Count == 1 ? "" : "s")} since the last checkpoint", Theme.Dim);

        var (row, rest2) = area.TakeTop(Theme.Row);
        area = rest2.TakeTop(Theme.Gap).rest;
        message ??= changes.Count == 0 ? "" : k.Changes.Suggest();
        var (button, field) = row.TakeRight(120);
        if (ui.TextField(new Rect(field.X, field.Y, field.W - Theme.Gap, field.H), "checkpoint message", message, out var typed, "what changed")) message = typed;
        if (ui.Button(button, "Save checkpoint") && changes.Count > 0 && message.Length > 0) { send.Send("changes save " + "\"" + message.Replace("\"", "'") + "\""); message = null; }
        var (row2, rest3) = area.TakeTop(Theme.Row);
        area = rest3.TakeTop(Theme.Gap).rest;
        string[] labels = { "Get latest", "Share", "Refresh" };
        switch (ui.Buttons(new Rect(row2.X, row2.Y, Math.Min(row2.W, 300), row2.H), labels, -1, "changes "))
        {
            case 0: send.Send("changes get"); break;
            case 1: send.Send("changes share"); break;
            case 2: Refresh(); break;
        }

        if (conflicts.Count > 0)
        {
            var (h, m) = area.TakeTop(20);
            area = m;
            c.Text(h.X + 4, h.Y + 2, $"{conflicts.Count} conflict{(conflicts.Count == 1 ? "" : "s")}: pick a side for each", Theme.Warn);
            foreach (var x in conflicts.ToList())
            {
                if (area.H < 3 * Theme.Row) break;
                var (r, more) = area.TakeTop(3 * 20 + Theme.Gap);
                area = more;
                c.Text(r.X + 4, r.Y, x.Where, Theme.Text);
                c.Text(r.X + 14, r.Y + 20, "mine: " + Lines.Short(x.Ours?.ToJson() ?? "(gone)", 40), Theme.Text);
                c.Text(r.X + 14, r.Y + 40, "theirs: " + Lines.Short(x.Theirs?.ToJson() ?? "(gone)", 40), Theme.Text);
                if (ui.Button(new Rect(r.Right - 140, r.Y + 18, 66, 22), "Mine", id: "mine " + x.Where)) send.Send($"changes resolve {x.Where} ours");
                if (ui.Button(new Rect(r.Right - 70, r.Y + 18, 66, 22), "Theirs", id: "theirs " + x.Where)) send.Send($"changes resolve {x.Where} theirs");
            }
        }

        float top = ui.BeginScroll(area, "changes");
        float y = top;
        foreach (var l in changes)
        {
            var r = new Rect(area.X, y, area.W - 6, 20);
            y += 20;
            if (r.Bottom < area.Y || r.Y > area.Bottom) continue;
            c.Text(r.X + 6, r.Y + 2, "- " + Lines.Short(l, (int)(r.W / 7)), Theme.Text);
        }
        ui.EndScroll(area, "changes", y - top);
    }
}
