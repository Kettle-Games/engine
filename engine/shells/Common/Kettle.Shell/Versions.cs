using System.Globalization;
using System.Numerics;
using Kettle.Kernel;
using Kettle.UI;
using K = Kettle.Kernel.Kernel;

namespace Kettle.Shells;

using Rect = Kettle.UI.Rect;

/// <summary>History with nothing to save (docs/EditorLook.md, "No saving"): every change to the scene, newest first, by
/// whom; earlier days folded into one row each; named versions pinned. Choosing a row shows what changed since it (the
/// shell outlines those objects); Restore goes back to it as one new change (the kernel's `restore`). It sits on
/// the kernel's timeline and checkpoints and holds nothing of its own but the rows it shows.</summary>
public sealed class Versions
{
    readonly K k;
    readonly CommandSender send;

    public enum RowKind { Change, Named, Day }

    public sealed class Row
    {
        public RowKind Kind;
        public long Seq;              // the entry (for a day: its newest)
        public Who Who;
        public string Who1, What, Where, When, Id;
        public Color Colour;
        public DateTime Time;
        public int Count;             // a day: its changes
    }

    readonly List<Row> rows = new();
    /// <summary>The rows as last drawn (checks read them).</summary>
    public IReadOnlyList<Row> Rows => rows;
    int rowsAt = -1, undoneAt = -1, checkpointsAt = -1;
    long minuteAt = -1;
    /// <summary>The chosen row's entry (0: none): the scene since then is what Restore takes back.</summary>
    public long Chosen { get; private set; }
    /// <summary>Objects changed after the chosen row (the shell outlines them).</summary>
    public readonly HashSet<ObjectId> Since = new();
    bool naming;
    string name = "";
    /// <summary>The clock rows are timed against (checks set it).</summary>
    public Func<DateTime> Now = () => DateTime.UtcNow;

    public Versions(K kernel, CommandSender sender) { k = kernel; send = sender; }

    /// <summary>The project's line since its last checkpoint ("3 changes since the last checkpoint"), shown at the top
    /// with a Pictures button; null hides it (no source control). The shell gives it, from git.</summary>
    public Func<string> CheckpointLine;
    /// <summary>The Pictures button: the shell opens the before and after of what changed.</summary>
    public Action OpenPictures;

    // the people's colours: you copper, agents blue, others green
    /// <summary>You: the theme's highlight (blue).</summary>
    public static Color You => Theme.Accent;
    /// <summary>Agents: violet (#7C4DEB, white on it 5.4:1).</summary>
    public static readonly Color AgentBlue = new(0x7C / 255f, 0x4D / 255f, 0xEB / 255f, 1);
    public static readonly Color Other = new(0xD0 / 255f, 0x3A / 255f, 0x70 / 255f, 1);

    /// <summary>The session's people, for a peer's name and colour (null outside a session).</summary>
    public People People;

    /// <summary>Who made an entry: a peer's comes in labelled "Mira: set …".</summary>
    (string name, Color colour) Person(Entry e)
    {
        if (People?.MadeBy(e) is { } by) return (by.You ? "You" : by.Name, by.Colour);
        if (e.Who == Who.Peer && e.Label is { } l && l.IndexOf(": ", StringComparison.Ordinal) is > 0 and var colon)
        {
            string name = l[..colon];
            if (People?.Find(name) is { } p) return (p.Name, p.Colour);
            return (name, Other);
        }
        return Person(e.Who);
    }

    static (string name, Color colour) Person(Who who) => who switch
    {
        Who.Agent => ("Agent", AgentBlue),
        Who.Peer => ("Someone", Other),
        Who.Disk => ("A file", Other),
        _ => ("You", You),
    };

    void Refresh()
    {
        var t = k.History.Timeline;
        int undone = k.History.RedoStack.Count;
        long minute = (long)(Now() - DateTime.UnixEpoch).TotalMinutes;
        if (t.Count == rowsAt && undone == undoneAt && minute == minuteAt && k.History.Checkpoints.Count == checkpointsAt) return;
        rowsAt = t.Count; undoneAt = undone; minuteAt = minute; checkpointsAt = k.History.Checkpoints.Count;
        rows.Clear();
        var now = Now();
        var today = now.ToLocalTime().Date;
        Row day = null;
        var dayPeople = new HashSet<Who>();
        for (int i = t.Count - 1; i >= 0; i--)
        {
            var e = t[i];
            bool named = e.Kind == EntryKind.Checkpoint;
            bool change = e.Kind is EntryKind.Do or EntryKind.Revert or EntryKind.Back or EntryKind.Shared && e.Deltas.Count > 0 && !e.Undone;
            if (!named && !change) continue;
            var local = e.Time.ToLocalTime();
            if (local.Date < today && !named)
            {
                // an earlier day: one row for all of it
                if (day == null || day.Time.Date != local.Date)
                {
                    day = new Row { Kind = RowKind.Day, Seq = e.Seq, Time = local, When = local.ToString("HH:mm", CultureInfo.InvariantCulture), Id = "version day " + local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) };
                    dayPeople.Clear();
                    rows.Add(day);
                }
                day.Count++;
                dayPeople.Add(PersonKey(e.Who));
                var (who1, colour) = Person(e);
                day.Who = e.Who; day.Colour = dayPeople.Count == 1 ? colour : You;
                if (dayPeople.Count == 1) day.Who1 = who1;
                else day.Who1 = (dayPeople.Contains(Who.Mouse) ? "You" : who1) + $" and {dayPeople.Count - 1} other{(dayPeople.Count == 2 ? "" : "s")}";
                day.What = $"made {day.Count} change{(day.Count == 1 ? "" : "s")}";
                if (day.Count <= 3) day.Where = day.Where == null ? Plain(e).what : day.Where + ", " + Plain(e).what;
                continue;
            }
            var row = new Row { Seq = e.Seq, Who = e.Who, Time = local, When = Ago(now - e.Time), Id = "version #" + e.Seq.ToString(CultureInfo.InvariantCulture) };
            (row.Who1, row.Colour) = Person(e);
            if (named)
            {
                row.Kind = RowKind.Named;
                int q = e.Label.IndexOf('"');
                row.What = q >= 0 ? e.Label[(q + 1)..].TrimEnd('"') : e.Label;
                row.Where = $"named by {row.Who1.ToLowerInvariant()} · {row.When}";
            }
            else (row.What, row.Where) = Plain(e);
            rows.Add(row);
        }
        if (Chosen != 0 && !rows.Exists(r => r.Seq == Chosen)) Choose(0);
    }

    /// <summary>One entry as a line: "Mira moved Horse 2.4 m", with the person's name and colour.</summary>
    public (string who, Color colour, string line) Describe(Entry e)
    {
        var (who, colour) = Person(e);
        return (who, colour, who + " " + Plain(e).what);
    }

    static Who PersonKey(Who w) => w is Who.Agent or Who.Peer or Who.Disk ? w : Who.Mouse;

    static string Ago(TimeSpan t) => t.TotalSeconds < 60 ? "just now" : t.TotalMinutes < 60 ? $"{(int)t.TotalMinutes} min" : $"{(int)t.TotalHours} h";

    /// <summary>An entry in plain words: what happened ("changed speed 3 → 4") and to what ("Oak › Walker").</summary>
    (string what, string where) Plain(Entry e)
    {
        var d = e.Deltas;
        if (d.Count == 0) return (e.Label, null);
        var first = d[0];
        string obj = Name(first.Object);
        if (e.Kind == EntryKind.Back) return (e.Label, null);
        bool oneField = true;
        foreach (var x in d) if (x.Kind != DeltaKind.FieldSet || x.Object != first.Object || x.Field != first.Field) { oneField = false; break; }
        if (oneField && first.Kind == DeltaKind.FieldSet)
        {
            if (first.Field == "localPosition" && first.Old != null && first.Old.TryVector3(out var a) && d[^1].New is { } nv && nv.TryVector3(out var b))
                return ($"moved {obj} {Lines.N(Vector3.Distance(a, b))} m", null);
            string comp = Component(first);
            if (ListWords.Applies(first.Old, d[^1].New))
                return ($"{ListWords.Title(first.Field)}: {ListWords.Change(first.Old, d[^1].New)}", comp == null ? obj : $"{obj} › {comp}");
            // a field set for the first time (an object just added keeps its defaults until then): no "nothing → "
            if (first.Old == null) return ($"set {Field(first.Field)} to {Show(d[^1].New)}", comp == null ? obj : $"{obj} › {comp}");
            return ($"changed {Field(first.Field)} {Show(first.Old)} → {Show(d[^1].New)}", comp == null ? obj : $"{obj} › {comp}");
        }
        int made = 0, gone = 0;
        foreach (var x in d) { if (x.Kind == DeltaKind.ObjectCreated) made++; if (x.Kind == DeltaKind.ObjectDeleted) gone++; }
        if (made > 0 && gone == 0) return (made == 1 ? $"added {obj}" : $"added {obj} ({made} objects)", null);
        if (gone > 0 && made == 0) return (e.Label.StartsWith("delete ", StringComparison.Ordinal) ? "deleted " + e.Label[7..] : e.Label, null);
        return first.Kind switch
        {
            DeltaKind.ObjectRenamed => ($"renamed {Show(first.Old)} → {Show(first.New)}", null),
            DeltaKind.ObjectMoved => ($"moved {obj} in the hierarchy", null),
            DeltaKind.ComponentAdded => ($"added a component to {obj}", null),
            DeltaKind.ComponentRemoved => ($"removed a component from {obj}", null),
            DeltaKind.FileCreated => ("made " + first.Path, null),
            DeltaKind.FileDeleted => ("deleted " + first.Path, null),
            // file set: one field of an asset ("Noon › changed fog end 120 → 90", a list in words)
            DeltaKind.FileMoved when first.Field != null => (FileField(first.Field) is var f && ListWords.Applies(first.Old, first.New)
                ? $"{ListWords.Title(f)}: {ListWords.Change(first.Old, first.New)}"
                : $"changed {Field(f)} {Show(first.Old)} → {Show(first.New)}", AssetTitle(first.Path)),
            _ => (e.Label, null),
        };
    }

    static readonly string[] AssetExtensions = { ".mat.json", ".asset", ".json" };
    static string FileField(string f) => f[(f.LastIndexOf('.') + 1)..];

    /// <summary>An asset by its name ("Noon"), without its folder or extension.</summary>
    static string AssetTitle(string path)
    {
        string name = System.IO.Path.GetFileName(path ?? "");
        foreach (var ext in AssetExtensions)
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return name[..^ext.Length];
        return name;
    }

    string Name(ObjectId id)
    {
        if (id.IsNone) return "";
        try { return k.ActiveScene != null && k.Scene.Contains(id) ? k.Scene.Get(id).Name : "something"; }
        catch (InvalidOperationException) { return "something"; }
    }

    string Component(Delta d)
    {
        try
        {
            if (k.ActiveScene == null || !k.Scene.Contains(d.Object)) return null;
            foreach (var c in k.Scene.Get(d.Object).Components) if (c.Id == d.Component) return c.Type == "Transform" ? null : c.Type;
        }
        catch (InvalidOperationException) { }
        return null;
    }

    static string Field(string f) => ListWords.Words(f);

    static string Show(Value v)
    {
        if (v == null) return "nothing";
        if (v.Kind == ValueKind.String) return Lines.Short(v.AsString, 18);
        if (v.Kind == ValueKind.Number) return v.AsNumber.ToString("0.###", CultureInfo.InvariantCulture);
        if (v.Kind == ValueKind.Bool) return v.AsBool ? "on" : "off";
        if (v.TryVector3(out var p) && v.Kind == ValueKind.Array) return $"{Lines.N(p.X)}, {Lines.N(p.Y)}, {Lines.N(p.Z)}";
        return Lines.Short(v.ToJson(), 18);
    }

    /// <summary>Chooses a row (0: none): <see cref="Since"/> becomes what changed after it.</summary>
    public void Choose(long seq)
    {
        Chosen = seq;
        Since.Clear();
        Past = null; PastWhy = null; steps = 0;
        if (seq == 0 || k.ActiveScene == null) return;
        var since = TimeTravel.Since(k, seq);
        steps = since.Count;
        foreach (var e in since)
            foreach (var d in e.Deltas)
                if (!d.Object.IsNone) Since.Add(d.Object);
        try { Past = TimeTravel.ViewAt(k, seq); }
        catch (CommandError e) { PastWhy = e.Message; }
    }

    int steps;
    /// <summary>The scene as it was at the chosen row (null: none chosen, or nothing has changed since).</summary>
    public SceneData Past { get; private set; }
    /// <summary>Why the past can't be shown, if it can't (a later change touched files).</summary>
    public string PastWhy { get; private set; }

    /// <summary>How many changes Restore takes back: those made to the scene after the chosen row, by anyone.</summary>
    public int StepsBack => Chosen == 0 ? 0 : steps;

    /// <summary>Goes back to the chosen row as one new change ("restored to …"), which undo takes back.</summary>
    public void Restore()
    {
        if (Chosen == 0) return;
        var row = RowOf(Chosen);
        send.Send(row?.Kind == RowKind.Named ? "restore " + Lines.Quote(row.What) : "restore #" + Chosen.ToString(CultureInfo.InvariantCulture));
        Choose(0);
    }

    static float RowH(Row r) => r.Where != null ? 48 : 40;

    /// <summary>The popover's width (it opens under the people corner, aligned to its outer edge).</summary>
    public const float Width = 420;

    /// <summary>The History panel at <paramref name="at"/> (its top left), as tall as its rows up to
    /// <paramref name="maxH"/>. Returns where it was drawn.</summary>
    public Rect Draw(Widgets ui, Rect at, float maxH, string sceneTitle)
    {
        Refresh();
        var c = ui.Canvas;
        var input = ui.Input;
        const float w = Width, namedH = 32, dayHead = 24;
        float body = 0;
        int heads = 0;
        for (int i = 0; i < rows.Count; i++)
        {
            body += rows[i].Kind == RowKind.Named ? namedH + 4 : RowH(rows[i]);
            if (i == 0 || DayOf(rows[i]) != DayOf(rows[i - 1])) heads++;
        }
        string sinceLine = CheckpointLine?.Invoke();
        float sinceH = sinceLine != null ? 42 : 0;
        float h = MathF.Min(maxH, 82 + sinceH + heads * dayHead + body + (rows.Count == 0 ? 30 : 0) + 56);
        var panel = new Rect(at.X, at.Y, w, h);
        ui.Panel(panel, 20);
        // the title, and Name this version
        c.Text(panel.X + 20, panel.Y + 18, title ??= "History · " + sceneTitle, Theme.Text);
        if (!title.EndsWith(sceneTitle, StringComparison.Ordinal)) title = "History · " + sceneTitle;
        var nameButton = new Rect(panel.Right - 16 - 150, panel.Y + 12, 150, 30);
        if (naming)
        {
            if (ui.TextField(nameButton, "version name", name, out var typed, "Name this version") && typed?.Trim().Length > 0)
            {
                send.Send("checkpoint " + Lines.Quote(typed.Trim()));
                naming = false; name = "";
            }
            else if (typed != null || ui.Focused != "version name") naming = false;
        }
        else
        {
            ui.Place("name version", nameButton);
            bool hover = nameButton.Contains(input.Pointer);
            c.RoundFill(nameButton, 10, new Color(1, 1, 1, hover ? 0.2f : 0.12f));
            Icons.Draw(c, Icon.History, new Vector2(nameButton.X + 18, nameButton.Center.Y), 13, Theme.Text);
            c.Text(nameButton.X + 32, ui.TextY(nameButton), "Name this version", Theme.Text);
            if (ui.Clicked(nameButton)) { naming = true; ui.Focus("version name"); }
        }
        c.RoundFill(new Rect(panel.X + 20, panel.Y + 52, 6, 6), 3, Theme.Dim);
        c.Text(panel.X + 32, panel.Y + 46, "Every change is kept as you make it. Nothing to save.", Theme.Dim);
        float y = panel.Y + 74, bottom = panel.Bottom - 52;
        if (sinceLine != null)
        {
            // what changed since the last checkpoint (git), and its pictures: before and after, scene by scene
            var band = new Rect(panel.X + 20, y, w - 40, 34);
            c.RoundFill(band, 10, new Color(1, 1, 1, 0.07f));
            var pictures = new Rect(band.Right - 4 - 84, band.Y + 4, 84, 26);
            var cut = c.ClipWithin(new Rect(band.X, band.Y, pictures.X - 8 - band.X, band.H));
            c.Text(band.X + 12, ui.TextY(band), sinceLine, Theme.Text);
            c.Clip(cut);
            ui.Place("history pictures", pictures);
            c.RoundFill(pictures, 8, new Color(1, 1, 1, pictures.Contains(input.Pointer) ? 0.22f : 0.14f));
            c.TextIn(pictures, "Pictures", Theme.Text);
            if (ui.Clicked(pictures)) OpenPictures?.Invoke();
            y += sinceH;
        }
        var list = new Rect(panel.X, y, w, bottom - y);
        var was = c.ClipWithin(list);
        if (rows.Count == 0) c.Text(panel.X + 20, y + 6, "No changes yet.", Theme.Dim);
        for (int i = 0; i < rows.Count && y < bottom; i++)
        {
            var r = rows[i];
            if (i == 0 || DayOf(r) != DayOf(rows[i - 1]))
            {
                c.Text(panel.X + 20, y + 4, DayName(r.Time), Theme.Dim);
                y += dayHead;
            }
            if (r.Kind == RowKind.Named)
            {
                var band = new Rect(panel.X + 20, y, w - 40, namedH);
                ui.Place(r.Id, band);
                bool chosen = r.Seq == Chosen;
                c.RoundFill(band, 10, (chosen ? You : new Color(0.85f, 0.6f, 0.3f, 1)) with { a = chosen ? 0.55f : 0.32f });
                Icons.Draw(c, Icon.History, new Vector2(band.X + 16, band.Center.Y), 12, Theme.Text);
                c.Text(band.X + 32, ui.TextY(band), r.What, Theme.Text);
                c.Text(band.Right - 10 - c.Measure(r.Where), ui.TextY(band), r.Where, Theme.Dim);
                if (ui.Clicked(band)) Choose(chosen ? 0 : r.Seq);
                y += namedH + 4;
                continue;
            }
            float rowH = RowH(r);
            var row = new Rect(panel.X + 10, y, w - 20, rowH - 4);
            ui.Place(r.Id, row);
            bool on = r.Seq == Chosen;
            if (on) c.RoundFill(row, 12, new Color(1, 1, 1, 0.16f));
            else if (row.Contains(input.Pointer)) c.RoundFill(row, 12, new Color(1, 1, 1, 0.07f));
            Avatar(c, new Vector2(row.X + 22, row.Y + 16), r.Who1, r.Colour);
            float tx = row.X + 44, ty = row.Y + 6;
            float whenX = row.Right - 10 - c.Measure(r.When);
            // what happened stops short of when (a long change is cut, not drawn under the time)
            var cut = c.ClipWithin(new Rect(tx, row.Y, whenX - 8 - tx, row.H));
            float ww = c.Text(tx, ty, r.Who1, Theme.Text);
            c.Text(tx + ww + 5, ty, r.What, Theme.Text);
            c.Clip(cut);
            if (r.Where != null) c.Text(tx, ty + 17, r.Where, Theme.Dim);
            c.Text(whenX, ty, r.When, Theme.Dim);
            if (ui.Clicked(row)) Choose(on ? 0 : r.Kind == RowKind.Day ? r.Seq : r.Seq);
            y += rowH;
        }
        c.Clip(was);
        // the foot: what a click does, and Restore
        c.Fill(new Rect(panel.X + 20, panel.Bottom - 52, w - 40, 1), FocusChrome.Separator);
        int steps = StepsBack;
        string foot = Chosen == 0 ? "Click one to see the scene as it was" : steps == 0 ? "This is the scene now" : $"Restore takes back {steps} change{(steps == 1 ? "" : "s")}";
        c.Text(panel.X + 20, panel.Bottom - 34, foot, Theme.Dim);
        var restore = new Rect(panel.Right - 20 - 72, panel.Bottom - 42, 72, 32);
        ui.Place("restore", restore);
        bool can = Chosen != 0 && (steps > 0 || RowOf(Chosen)?.Kind == RowKind.Named);
        c.RoundFill(restore, 10, can ? FocusChrome.On : new Color(1, 1, 1, 0.12f));
        var shadow = c.TextShadow;
        if (can) c.TextShadow = default;
        c.TextIn(restore, "Restore", can ? FocusChrome.OnInk : Theme.Dim);
        c.TextShadow = shadow;
        if (can && ui.Clicked(restore)) Restore();
        return panel;
    }

    string title;

    Row RowOf(long seq)
    {
        for (int i = 0; i < rows.Count; i++) if (rows[i].Seq == seq) return rows[i];
        return null;
    }

    static DateTime DayOf(Row r) => r.Time.Date;

    string DayName(DateTime local)
    {
        var today = Now().ToLocalTime().Date;
        if (local.Date == today) return "TODAY";
        if (local.Date == today.AddDays(-1)) return "YESTERDAY";
        return local.ToString("ddd d MMM", CultureInfo.InvariantCulture).ToUpperInvariant();
    }

    /// <summary>A person's round badge: their initials on their colour.</summary>
    public static void Avatar(UiCanvas c, Vector2 centre, string who, Color colour)
    {
        const float r = 12;
        c.RoundFill(new Rect(centre.X - r - 1.5f, centre.Y - r - 1.5f, 2 * r + 3, 2 * r + 3), r + 1.5f, new Color(1, 1, 1, 0.85f));
        c.RoundFill(new Rect(centre.X - r, centre.Y - r, 2 * r, 2 * r), r, colour);
        var initials = Initials(who);
        var shadow = c.TextShadow;
        c.TextShadow = default;
        c.Text(centre.X - c.Measure(initials) / 2, centre.Y - c.LineHeight() / 2, initials, new Color(0.08f, 0.1f, 0.09f, 0.9f));
        c.TextShadow = shadow;
    }

    static readonly Dictionary<string, string> initials = new();
    static string Initials(string who)
    {
        if (initials.TryGetValue(who, out var s)) return s;
        s = who == "You" || who.StartsWith("You ", StringComparison.Ordinal) ? "ME" : who == "Agent" ? "AI" : who.Length >= 2 ? who[..2].ToUpperInvariant() : who.ToUpperInvariant();
        initials[who] = s;
        return s;
    }
}
