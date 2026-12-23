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

    public static string Quote(string s) => SimplePath().IsMatch(s.Replace(".", "")) ? s : Text(s);

    /// <summary>Text as a command line's "text": a double quote becomes a single one; a backslash, a tab or another
    /// control character is escaped (typed or pasted, they aren't JSON's); half a surrogate pair becomes U+FFFD.</summary>
    public static string Text(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length + 2).Append('"');
        for (int i = 0; i < s.Length; i++)
        {
            char ch = s[i];
            if (ch == '"') sb.Append('\'');
            else if (ch == '\\') sb.Append("\\\\");
            else if (char.IsControl(ch)) sb.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
            else if (char.IsHighSurrogate(ch) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) sb.Append(ch).Append(s[++i]);
            else sb.Append(char.IsSurrogate(ch) ? '\ufffd' : ch);
        }
        return sb.Append('"').ToString();
    }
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
    static readonly string[] HistoryLabels = { "Undo", "Redo", "Revert" };
    // the checkpoints, newest first, sorted again only when the timeline or their number changes
    readonly List<string> checkpointNames = new();
    int checkpointsAt = -1, checkpointsCount = -1;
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
        switch (ui.Buttons(new Rect(bar.X, bar.Y, Math.Min(bar.W, 260), bar.H), HistoryLabels, -1, "history "))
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
        if (checkpointsAt != k.History.Timeline.Count || checkpointsCount != k.History.Checkpoints.Count)
        {
            checkpointsAt = k.History.Timeline.Count; checkpointsCount = k.History.Checkpoints.Count;
            checkpointNames.Clear();
            foreach (var (name, _) in k.History.Checkpoints.OrderByDescending(p => p.Value)) checkpointNames.Add(name);
        }
        foreach (var name in checkpointNames)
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
    /// <summary>Whether the project is under source control (git); the counts below are read only then.</summary>
    public bool HasGit => error == null;
    public int ChangeCount => changes.Count;
    public int ConflictCount => conflicts.Count;

    /// <summary>Reads git again when something changed or a few seconds went by (the panel does this as it draws;
    /// a shell showing only the counts calls it).</summary>
    public void Poll()
    {
        if (seenTimeline != k.History.Timeline.Count || seenSent != send.Sent.Count || Environment.TickCount64 - refreshedAt > 5000) Refresh();
    }

    /// <summary>Closes the pictures.</summary>
    public void ClosePictures() { shown.Clear(); PicturesKind = null; PicturesNote = null; }

    // ---- pictures of what changed (goal 9): `changes pictures KIND` draws them; the panel shows each scene's pair ----

    sealed class Shown
    {
        public ChangeView View;
        public string Before, After, BeforeFull, AfterFull, Title;
        public bool Written;
        public int Looked;
        // the texts as drawn, made again only when the panel's width changes
        public int Fit = -1;
        public string ShortTitle;
        public string[] ShortLines;
    }
    string picturesHead;
    string picturesHeadFor;
    // the panel's texts, made again when the list or the width changes, not every frame
    List<string> headFor;
    string headBranch, headText;
    readonly List<string> changeTexts = new();
    static readonly string[] ButtonLabels = { "Get latest", "Share", "Refresh", "Pictures" };
    int changeTextsFit = -1;
    readonly List<Shown> shown = new();
    /// <summary>Which pictures are shown: since, incoming or conflicts (null: none asked for yet).</summary>
    public string PicturesKind { get; private set; }
    /// <summary>Why there are none (nothing changed, nothing incoming, git couldn't fetch); null when there are.</summary>
    public string PicturesNote { get; private set; }
    /// <summary>The scenes shown, by title.</summary>
    public IEnumerable<string> PictureTitles => shown.Select(x => x.Title);

    /// <summary>Asks for the pictures of one kind: the kernel says what changed (incoming fetches first), and the
    /// `changes pictures` command has the host draw them (after this frame).</summary>
    public void ShowPictures(string kind)
    {
        shown.Clear();
        PicturesKind = kind;
        PicturesNote = null;
        List<ChangeView> views;
        try
        {
            views = kind switch
            {
                "incoming" => ChangePictures.Incoming(k),
                "conflicts" => ChangePictures.Conflicts(k),
                _ => ChangePictures.Since(k),
            };
        }
        catch (Exception e) when (e is CommandError or InvalidOperationException or IOException) { PicturesNote = e.Message; return; }
        if (views.Count == 0)
        {
            PicturesNote = kind switch { "incoming" => "nothing incoming", "conflicts" => "no conflicts", _ => "nothing changed since the last checkpoint" };
            return;
        }
        string root = k.Workspace.Root;
        foreach (var v in views)
        {
            string name = System.IO.Path.GetFileName(v.Scene).Replace(".scene.json", "", StringComparison.Ordinal);
            string dir = "build/changes/" + v.Kind + "/" + name + "/";
            shown.Add(new Shown
            {
                View = v, Title = v.Title, Before = dir + "before.png", After = dir + "after.png",
                BeforeFull = root == null ? null : System.IO.Path.Combine(root, dir + "before.png"),
                AfterFull = root == null ? null : System.IO.Path.Combine(root, dir + "after.png"),
            });
        }
        // drawn files from an earlier ask would show until the new ones are written: they wait for this command's answer
        if (!send.Send("changes pictures " + kind)) { PicturesNote = "the pictures weren't drawn"; shown.Clear(); }
    }

    /// <summary>Each scene's title, its before and after side by side (16:9, labelled), and its first changes in words;
    /// the height used.</summary>
    /// <summary>The height the pictures want at <paramref name="width"/> (no heading): each scene's title, its pair at
    /// up to 512 wide, its first changes. A window sizes itself to this.</summary>
    public float PicturesHeight(float width)
    {
        float w = MathF.Min((width - 3 * Theme.Gap) / 2, 512), h = MathF.Round(w * 9 / 16);
        float total = PicturesNote != null ? 20 : 0;
        foreach (var x in shown) total += 20 + h + 4 + Math.Min(3, x.View.Lines.Count) * 18 + Theme.Gap;
        return total;
    }

    public float DrawPictures(Widgets ui, Rect area, bool closeButton = true, bool heading = true)
    {
        var c = ui.Canvas;
        float y = area.Y;
        if (!heading) goto pictures;
        if (!ReferenceEquals(picturesHeadFor, PicturesNote ?? PicturesKind))
        {
            picturesHeadFor = PicturesNote ?? PicturesKind;
            string head = PicturesKind switch { "incoming" => "Incoming", "conflicts" => "Conflicts, mine and theirs", _ => "Since the last checkpoint" };
            picturesHead = PicturesNote == null ? head : head + ": " + PicturesNote;
        }
        c.Text(area.X + 4, y + 2, picturesHead, Theme.Dim);
        y += 20;
        if (closeButton && ui.Button(new Rect(area.Right - 24, area.Y, 22, 18), "×", id: "pictures close")) { ClosePictures(); return 0; }
        pictures:
        if (!heading && PicturesNote != null) { c.Text(area.X + 4, y + 2, PicturesNote, Theme.Dim); y += 20; }
        // as big as the panel lets them be: two side by side, 16:9, the first scene's pair fitting under its title
        float h = Math.Clamp(area.Bottom - y - 20 - 4 - 18, 48, 288);
        if (!heading) h = 288;   // a window sized to PicturesHeight: as wide as it allows
        float w = Math.Min((area.W - 3 * Theme.Gap) / 2, MathF.Round(h * 16 / 9));
        if (!heading) w = MathF.Min((area.W - 3 * Theme.Gap) / 2, 512);
        h = MathF.Round(w * 9 / 16);
        foreach (var x in shown)
        {
            if (y + 20 + h > area.Bottom) break;
            int fit = (int)(area.W / 7);
            if (x.Fit != fit)
            {
                x.Fit = fit;
                x.ShortTitle = Lines.Short(x.Title, fit);
                x.ShortLines = x.View.Lines.Take(3).Select(l => Lines.Short("- " + l, (int)((area.W - 10) / 7))).ToArray();
            }
            c.Text(area.X + 4, y + 2, x.ShortTitle, Theme.Text);
            y += 20;
            // asked for only once written (a picture asked for before its file is there isn't made)
            if (!x.Written && x.BeforeFull != null && ++x.Looked % 15 == 1) x.Written = File.Exists(x.BeforeFull) && File.Exists(x.AfterFull);
            for (int side = 0; side < 2; side++)
            {
                var r = new Rect(area.X + Theme.Gap + side * (w + Theme.Gap), y, w, h);
                c.RoundFill(r, 6, UiOverlay.PictureBackdrop);
                // a wide slot (512 × 288): sharp at the panel's size, where a 128 px tile was soft
                if (!x.Written || !c.PictureWide(r, side == 0 ? x.Before : x.After, Color.white)) c.Text(r.X + 8, r.Y + 6, "drawing…", Theme.Dim);
                c.Text(r.X + 6, r.Bottom - 18, side == 0 ? x.View.BeforeName : x.View.AfterName, Theme.Text);
            }
            y += h + 4;
            foreach (var l in x.ShortLines)
            {
                if (y + 18 > area.Bottom) break;
                c.Text(area.X + 10, y, l, Theme.Dim);
                y += 18;
            }
            y += Theme.Gap;
        }
        return y - area.Y;
    }

    /// <summary>How many times the list was read from git (a few times a minute, and after each command).</summary>
    public int Refreshes { get; private set; }

    void Refresh()
    {
        Refreshes++;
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
        Poll();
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
        // wide, the pictures take the panel's right half from the top, beside everything else
        bool wide = PicturesKind != null && area.W >= 640;
        if (wide)
        {
            var (pictures, left) = area.TakeRight(MathF.Round(area.W * 0.5f));
            DrawPictures(ui, pictures);
            area = new Rect(left.X, left.Y, left.W - 2 * Theme.Gap, left.H);
        }
        var (head, rest) = area.TakeTop(20);
        area = rest;
        if (!ReferenceEquals(headFor, changes) || !ReferenceEquals(headBranch, branch))
        {
            headFor = changes; headBranch = branch;
            headText = $"on {branch ?? "?"}: {changes.Count} change{(changes.Count == 1 ? "" : "s")} since the last checkpoint";
            changeTexts.Clear(); changeTextsFit = -1;
        }
        c.Text(head.X + 4, head.Y + 2, headText, Theme.Dim);

        var (row, rest2) = area.TakeTop(Theme.Row);
        area = rest2.TakeTop(Theme.Gap).rest;
        message ??= changes.Count == 0 ? "" : k.Changes.Suggest();
        var (button, field) = row.TakeRight(120);
        if (ui.TextField(new Rect(field.X, field.Y, field.W - Theme.Gap, field.H), "checkpoint message", message, out var typed, "what changed")) message = typed;
        if (ui.Button(button, "Save checkpoint") && changes.Count > 0 && message.Length > 0) { send.Send("changes save " + Lines.Text(message)); message = null; }
        var (row2, rest3) = area.TakeTop(Theme.Row);
        area = rest3.TakeTop(Theme.Gap).rest;
        switch (ui.Buttons(new Rect(row2.X, row2.Y, Math.Min(row2.W, 400), row2.H), ButtonLabels, -1, "changes "))
        {
            case 0: send.Send("changes get"); break;
            case 1: send.Send("changes share"); break;
            // Refresh is where the network is asked: what getting the latest would bring, in pictures
            case 2: Refresh(); if (PicturesKind != null) ShowPictures("incoming"); break;
            case 3: ShowPictures(conflicts.Count > 0 ? "conflicts" : "since"); break;
        }
        if (PicturesKind != null && !wide)
        {
            float used = DrawPictures(ui, area);
            area = area.TakeTop(Math.Min(area.H, used + Theme.Gap)).rest;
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
        int lineFit = (int)((area.W - 6) / 7);
        if (lineFit != changeTextsFit) { changeTextsFit = lineFit; changeTexts.Clear(); foreach (var l in changes) changeTexts.Add("- " + Lines.Short(l, lineFit)); }
        foreach (var l in changeTexts)
        {
            var r = new Rect(area.X, y, area.W - 6, 20);
            y += 20;
            if (r.Bottom < area.Y || r.Y > area.Bottom) continue;
            c.Text(r.X + 6, r.Y + 2, l, Theme.Text);
        }
        ui.EndScroll(area, "changes", y - top);
    }
}
