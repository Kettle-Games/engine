using System.Globalization;
using System.Numerics;
using Kettle.Kernel;
using Kettle.UI;
using K = Kettle.Kernel.Kernel;

namespace Kettle.Shells;

// the shell's own rectangle, not Unity's Kettle.Rect
using Rect = Kettle.UI.Rect;

/// <summary>How much of a shell is on screen. <see cref="Focus"/> is docs/EditorLook.md's "only what you need": a
/// small top pill and the tools, the inspector sliding in when something is selected, the rest on demand, changes as
/// toasts. <see cref="All"/> (the default for a shell made in code) keeps every panel up (what scripts written
/// before Focus click through).</summary>
public enum PanelMode { All, Focus }

/// <summary>A panel's way in and out: 0 (gone) to 1 (fully in), eased, over the theme's motion time (at once when
/// the theme's motion is 0). Advanced once a frame by the frame's seconds.</summary>
public struct Slide
{
    public float T;
    public bool Target;

    public void Step(float dt)
    {
        float time = Theme.Current.Motion;
        float to = Target ? 1 : 0;
        T = time <= 0 ? to : T < to ? MathF.Min(to, T + dt / time) : MathF.Max(to, T - dt / time);
    }

    /// <summary>Eased (out cubic going in, in cubic going out).</summary>
    public readonly float Eased => 1 - (1 - T) * (1 - T) * (1 - T);
    public readonly bool Visible => T > 0;
    public readonly bool Settled => T is 0 or 1;
}

/// <summary>Each change as a brief toast at the bottom of the screen ("Oak - position 3, 0, 2 -> 4, 0, 2 - Undo"),
/// coloured by who made it, fading after a few seconds. Fed by the kernel's change feed (whatever made the change:
/// the mouse, the command bar, a script, an agent, a file on disk, a peer); refusals the shell got show in amber.
/// The text is written when the change happens, so drawing allocates nothing.</summary>
public sealed class Toasts : IDisposable
{
    public struct Toast
    {
        public string Text;
        public Who Who;
        public long Seq;          // the entry, for its Undo button (0: none)
        public bool Refusal;
        public float Age;
        public Action Action; public string ActionLabel;   // a button of its own (Keep them)
        public string Key;        // toasts with one key update one another (edits in quick succession)
        public string Bold;       // the key words in Text, drawn 700 ("3 changes": EditorSpec 4.10)
        public Icon Icon;         // its kind's icon (Stop, Live edit off: EditorSpec 4.10); None: the dot of whoever made it
        public float Hold;        // seconds it stays at full strength before it starts to age (the last session's crash)
    }

    public const float Life = 4f;   // EditorSpec 4.10: a toast fades after 4 s
    public const int Shown = 2;
    readonly K k;
    readonly Toast[] ring = new Toast[8];
    int next, count;
    readonly Action<Entry> listen;
    readonly object gate = new();

    public Toasts(K kernel)
    {
        k = kernel;
        listen = e =>
        {
            if (Quiet?.Invoke(e) == true || SessionEcho(e, k.Session?.Name)) return;
            string text = Describe(k, e);
            // edits in a row (by the same hand) update one toast
            if (text != null) Keyed(new Toast { Text = text, Who = e.Who, Seq = e.Kind is EntryKind.Do or EntryKind.Redo ? e.Seq : 0,
                                                Key = e.Kind == EntryKind.Do ? EditKey(e.Who) : null });
        };
        k.Feed.Changed += listen;
    }

    /// <summary>A shared session's own bookkeeping, not a change to tell: a file edit taken back until its place in the
    /// session's order comes ("(waits) …"), this person's pending edits taken off and put back under another's
    /// ("(under) …", "(over) …"), and this person's own edit coming back in its place ("Bo: …"). Without this, Bo's
    /// one Day Cycle edit showed three times (10 → 18, 18 → 10, 10 → 18).</summary>
    public static bool SessionEcho(Entry e, string me)
    {
        if (e.Kind != EntryKind.Shared || e.Who != Who.Peer || e.Label == null) return false;
        if (e.Label.StartsWith("(waits) ", StringComparison.Ordinal) || e.Label.StartsWith("(under) ", StringComparison.Ordinal)
            || e.Label.StartsWith("(over) ", StringComparison.Ordinal)) return true;
        return me != null && e.Label.Length > me.Length + 1 && e.Label.StartsWith(me, StringComparison.Ordinal)
               && e.Label[me.Length] == ':' && e.Label[me.Length + 1] == ' ';
    }

    /// <summary>When it answers true for a change, no toast says it (the Studio: your own edits while running with Live
    /// edit on, which the game shows).</summary>
    public Func<Entry, bool> Quiet;

    static readonly Dictionary<Who, string> editKeys = new();
    static string EditKey(Who who)
    {
        lock (editKeys) { if (!editKeys.TryGetValue(who, out var key)) editKeys[who] = key = "edit " + who; return key; }
    }

    public int Count { get { lock (gate) return count; } }

    /// <summary>The newest toast's text (checks read it), or null.</summary>
    public string Latest
    {
        get
        {
            lock (gate)
                for (int i = 0; i < count; i++)
                {
                    ref var t = ref ring[(next - 1 - i + ring.Length * 2) % ring.Length];
                    if (t.Age <= Life) return t.Text;   // not one already gone (a toast whose button was used)
                }
            return null;
        }
    }

    public void Refused(string why) => Add(new Toast { Text = Lines.Short(why.Replace('\n', ' '), 90), Who = Who.Mouse, Refusal = true });

    /// <summary>A plain answer (a query from the command field), in the neutral colour.</summary>
    public void Say(string text) => Add(new Toast { Text = Lines.Short(text.Replace('\n', ' '), 90), Who = Who.Kernel });

    /// <summary>A toast with a button of its own: <paramref name="label"/> runs <paramref name="act"/> (while it's
    /// the newest).</summary>
    public void Offer(string text, string label, Action act, Who who = Who.Mouse, Icon icon = Icon.None, string bold = null, float hold = 0) =>
        Add(new Toast { Text = Lines.Short(text.Replace('\n', ' '), 90), Who = who, Action = act, ActionLabel = label, Icon = icon, Bold = bold, Hold = hold });

    /// <summary>Like <see cref="Offer"/>, but while the newest toast has the same <paramref name="key"/> it is updated
    /// in place (edits in quick succession update one toast) and starts its life again.</summary>
    public void OfferOnce(string key, string text, string label, Action act, Who who = Who.Mouse, Icon icon = Icon.None)
    {
        Keyed(new Toast { Text = Lines.Short(text.Replace('\n', ' '), 90), Who = who, Action = act, ActionLabel = label, Key = key, Icon = icon });
    }

    void Keyed(Toast t)
    {
        string key = t.Key;
        if (key == null) { Add(t); return; }
        lock (gate)
        {
            if (count > 0)
            {
                ref var newest = ref ring[(next - 1 + ring.Length) % ring.Length];
                if (newest.Key == key && newest.Age < Life) { t.Age = MathF.Min(newest.Age, 0.12f); newest = t; return; }
            }
        }
        Add(t);
    }

    /// <summary>Drops the toasts saying <paramref name="text"/> (one that's no longer true: "Playing" once it stops).</summary>
    public void Expire(string text)
    {
        lock (gate)
            for (int i = 0; i < count; i++)
            {
                ref var t = ref ring[(next - 1 - i + ring.Length * 2) % ring.Length];
                if (ReferenceEquals(t.Text, text) || t.Text == text) t.Age = Life + 1;
            }
        Step(0);
    }

    /// <summary>Drops the toasts with this key (the run's "For this run only" once it stops).</summary>
    public void ExpireKey(string key)
    {
        lock (gate)
            for (int i = 0; i < count; i++)
            {
                ref var t = ref ring[(next - 1 - i + ring.Length * 2) % ring.Length];
                if (t.Key == key) t.Age = Life + 1;
            }
        Step(0);
    }

    /// <summary>The toast button clicked in the last <see cref="Draw"/>, or null.</summary>
    public Action Chosen { get; private set; }

    void Add(Toast t)
    {
        lock (gate)
        {
            ring[next] = t;
            next = (next + 1) % ring.Length;
            count = Math.Min(count + 1, ring.Length);
        }
    }

    /// <summary>Ages the toasts; the oldest drop off after <see cref="Life"/> seconds.</summary>
    public void Step(float dt)
    {
        lock (gate)
        {
            for (int i = 0; i < count; i++)
            {
                ref var t = ref ring[(next - 1 - i + ring.Length * 2) % ring.Length];
                if (t.Hold > 0 && t.Age >= 0.12f && t.Age <= Life) t.Hold -= dt;   // faded in, held a while
                else t.Age += dt;
            }
            while (count > 0 && ring[(next - count + ring.Length) % ring.Length].Age > Life) count--;
        }
    }

    /// <summary>Draws the newest few, centred above <paramref name="bottom"/>; the newest has an Undo button while
    /// it's the change undo would take back. Returns true if Undo was clicked.</summary>
    public bool Draw(Widgets ui, float centreX, float bottom)
    {
        var c = ui.Canvas;
        bool undo = false;
        Chosen = null;
        float y = bottom;
        lock (gate)
        {
            int n = Math.Min(count, Shown);
            for (int i = 0; i < n; i++)
            {
                ref var t = ref ring[(next - 1 - i + ring.Length * 2) % ring.Length];
                // fade in quickly, out over the last half second
                float alpha = Math.Clamp(MathF.Min(t.Age / 0.12f, (Life - t.Age) / 0.5f), 0, 1);
                if (alpha <= 0) continue;
                bool canUndo = i == 0 && t.Seq != 0 && k.History.UndoStack.Count > 0 && k.History.UndoStack[^1].Seq == t.Seq;
                // EditorSpec 4.10: padding 8 8 8 12, an icon 13 (or the dot), gap 10, the text, 26-high buttons
                float actionW = i == 0 && t.Action != null ? MathF.Ceiling(c.Measure(t.ActionLabel, TextSize.Bold)) + 18 : 0;
                int bold = string.IsNullOrEmpty(t.Bold) ? -1 : t.Text.IndexOf(t.Bold, StringComparison.Ordinal);
                float lead = t.Icon != Icon.None ? 35 : 26;
                float textW = bold < 0 ? c.Measure(t.Text)
                    : c.Measure(t.Text.AsSpan(0, bold)) + c.Measure(t.Bold, TextSize.Bold) + c.Measure(t.Text.AsSpan(bold + t.Bold.Length));
                float w = lead + textW + 12 + (canUndo ? 62 : 0) + (actionW > 0 ? actionW + 2 : 0);
                float h = MathF.Max(Theme.Row + 6, 26 + 2 * 5);
                y -= h;
                var r = new Rect(MathF.Round(centreX - w / 2), y, w, h);
                y -= Theme.Gap + 2;
                var panel = Theme.Panel;
                if (Theme.Current.Radius > 0) c.RoundFill(r, h / 2, panel with { a = panel.a * alpha }, backdrop: Theme.Current.Glassy);
                else if (Theme.Current.Glassy) c.GlassFill(r, panel with { a = panel.a * alpha });
                else c.Fill(r, panel with { a = panel.a * alpha });
                if (t.Icon != Icon.None) Icons.Draw(c, t.Icon, new Vector2(r.X + 18.5f, r.Center.Y), 13, Theme.Text with { a = alpha });
                else
                {
                    var dot = t.Refusal ? Theme.Warn : Source(t.Who);
                    c.RoundFill(new Rect(r.X + 12, r.Y + h / 2 - 4, 8, 8), 4, dot with { a = dot.a * alpha });
                }
                var ink = (t.Refusal ? Theme.Warn : Theme.Text) with { a = alpha };
                if (bold < 0) c.Text(r.X + lead, ui.TextY(r), t.Text, ink);
                else
                {
                    float tx = r.X + lead, ty = ui.TextY(r);
                    tx += c.Text(tx, ty, t.Text.AsSpan(0, bold), ink);
                    tx += c.Text(tx, ty, t.Bold, ink, TextSize.Bold);
                    c.Text(tx, ty, t.Text.AsSpan(bold + t.Bold.Length), ink);
                }
                var bar = new Rect(0, MathF.Round(r.Center.Y - 13), 0, 26);
                if (canUndo && ui.Button(new Rect(r.Right - 8 - 56 - (actionW > 0 ? actionW + 6 : 0), bar.Y, 56, 26), "Undo", id: "toast undo")) undo = true;
                if (actionW > 0)
                {
                    // the toast's own action is the strong button: near-white with dark text (Keep, Keep them)
                    var b = new Rect(r.Right - 8 - actionW, bar.Y, actionW, 26);
                    ui.Place("toast action", b);
                    bool over = b.Contains(ui.Input.Pointer);
                    c.RoundFill(b, 8, new Color(1, 1, 1, (over ? 1f : 0.92f) * alpha));
                    c.Text(b.X + 9, ui.TextY(b, TextSize.Bold), t.ActionLabel, new Color(0.08f, 0.09f, 0.1f, alpha), TextSize.Bold);
                    if (ui.Clicked(b)) { Chosen = t.Action; t.Age = Life + 1; }   // done: it goes (Keep them kept them)
                }
                ui.Over(r);
            }
        }
        return undo;
    }

    /// <summary>The colour of whoever made a change: yours (the mouse, your command bar) in the accent, an agent in
    /// blue, a script or the disk in the dim colour, a peer in white.</summary>
    public static Color Source(Who who) => who switch
    {
        Who.Mouse or Who.Bar or Who.Vr or Who.Shell => Theme.Accent,
        Who.Agent => Theme.Agent,
        Who.Peer => Theme.Text,
        _ => Theme.Dim,
    };

    /// <summary>A change in plain words, or null for what isn't one (selection, hovering, playback).</summary>
    public static string Describe(K k, Entry e)
    {
        switch (e.Kind)
        {
            case EntryKind.Context or EntryKind.Playback: return null;
            case EntryKind.Checkpoint: return "Checkpoint: " + e.Label;
            case EntryKind.Undo or EntryKind.Redo or EntryKind.Revert or EntryKind.Back:
            {
                string what = k.History.Find(e.Of) is { } of ? Words(k, of) : e.Label;
                string verb = e.Kind switch
                {
                    EntryKind.Undo => "Undid", EntryKind.Redo => "Redid",
                    // undo mine / redo mine out of order are reverts labelled as what they are
                    EntryKind.Revert when e.Label.StartsWith("undo ", StringComparison.Ordinal) => "Undid",
                    EntryKind.Revert when e.Label.StartsWith("redo ", StringComparison.Ordinal) => "Redid",
                    EntryKind.Revert => "Reverted", _ => "Back",
                };
                return Lines.Short($"{verb}: {what}", 90);
            }
            default: return Lines.Short(Words(k, e), 90);
        }
    }

    static string Words(K k, Entry e)
    {
        var d = e.Deltas;
        if (d.Count == 0) return e.Label;
        var first = d[0];
        string name = Name(k, first);
        if (d.Count == 1 || d.All(x => x.Kind == DeltaKind.FieldSet && x.Object == first.Object && x.Field == first.Field))
            switch (first.Kind)
            {
                case DeltaKind.FieldSet when ListWords.Applies(first.Old, d[^1].New):   // a list or a nested class, in words
                    return $"{name} · {ListWords.Title(first.Field)}: {ListWords.Change(first.Old, d[^1].New)}";
                // a field the file didn't set yet (its default until now): "set to", not "nothing ->"
                case DeltaKind.FieldSet when first.Old == null && d[^1].New != null: return $"{name} · {Field(first.Field)} set to {Show(d[^1].New)}";
                case DeltaKind.FieldSet: return $"{name} · {Change(Field(first.Field), first.Old, d[^1].New)}";
                case DeltaKind.ObjectRenamed: return $"Renamed {Show(first.Old)} → {Show(first.New)}";
                case DeltaKind.ObjectMoved: return $"{name} moved in the hierarchy";
                case DeltaKind.ComponentAdded: return $"{name} · added a component";
                case DeltaKind.ComponentRemoved: return $"{name} · removed a component";
                case DeltaKind.FileCreated: return "New file " + first.Path;
                case DeltaKind.FileDeleted: return "Deleted " + first.Path;
                // a terrain brush stroke: "Terrain · Raise" (not the file's name and "set to 3 fields")
                case DeltaKind.FileMoved when first.Field == "terrain stroke":
                    return "Terrain · " + TerrainToolWord((first.New ?? first.Old)?.Get("stroke")?.Get("tool")?.AsString);
                case DeltaKind.FileMoved when first.Field is "terrain paint" or "terrain detail":
                    return first.Field == "terrain paint" ? "Terrain · ground layers" : "Terrain · grass maps";
                case DeltaKind.FileMoved when first.Field != null && ListWords.Applies(first.Old, d[^1].New):   // an asset's list, in words
                    return $"{FileName(first.Path)} · {ListWords.Title(first.Field[(first.Field.LastIndexOf('.') + 1)..])}: {ListWords.Change(first.Old, d[^1].New)}";
                case DeltaKind.FileMoved when first.Field != null:   // file set: one field of an asset
                    return $"{FileName(first.Path)} · {Change(Field(first.Field[(first.Field.LastIndexOf('.') + 1)..]), first.Old, first.New)}";
                case DeltaKind.FileMoved: return $"Moved {first.OldPath} → {first.Path}";
            }
        int made = d.Count(x => x.Kind == DeltaKind.ObjectCreated), gone = d.Count(x => x.Kind == DeltaKind.ObjectDeleted);
        if (made > 0 && gone == 0) return $"Placed {name}" + (made > 1 ? $" ({made} objects)" : "");
        if (gone > 0 && made == 0) return e.Label.StartsWith("delete ", StringComparison.Ordinal) ? "Deleted " + e.Label[7..] : e.Label;
        return e.Label;
    }

    /// <summary>A brush's name as the pill says it: "Set" → "Set height", "Detail" → "Grass".</summary>
    static string TerrainToolWord(string tool) => tool switch
    {
        null or "" => "stroke",
        "Set" => "Set height",
        "Detail" => "Grass",
        "Erase" => "Erase props",
        _ => tool,
    };

    static string Name(K k, Delta d)
    {
        if (d.Object.IsNone) return d.Path ?? "";
        try { return k.ActiveScene != null && k.Scene.Get(d.Object) is { } o ? o.Name : d.Object.ToString(); }
        catch (InvalidOperationException) { return d.Object.ToString(); }
    }

    /// <summary>"localPosition" -> "position": the words a person uses.</summary>
    static string Field(string f) => ListWords.Words(f);

    /// <summary>A file by its name: "Noon", not "Assets/Settings/Atmosphere/Noon.asset" (a prefab keeps its kind).</summary>
    static string FileName(string path)
    {
        string name = System.IO.Path.GetFileName(path);
        return name.EndsWith(".asset", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".mat.json", StringComparison.OrdinalIgnoreCase)
            ? name[..name.IndexOf('.')] : name;
    }

    /// <summary>"back speed 1.2 → 2.5"; a vector says only the axes that changed, as the inspector rounds them
    /// ("X 148.49 → 99").</summary>
    static string Change(string field, Value old, Value now)
    {
        if (old != null && now != null && old.Kind == ValueKind.Array && now.Kind == ValueKind.Array
            && old.TryVector3(out var a) && now.TryVector3(out var b))
        {
            var sb = new System.Text.StringBuilder();
            void Axis(string n, float x, float y)
            {
                string from = Round(x), to = Round(y);
                if (from == to) return;
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(n).Append(' ').Append(from).Append(" → ").Append(to);
            }
            Axis("X", a.X, b.X); Axis("Y", a.Y, b.Y); Axis("Z", a.Z, b.Z);
            if (sb.Length > 0) return field + " " + sb;
        }
        return $"{field} {Show(old)} → {Show(now)}";
    }

    static string Round(float f) => (MathF.Abs(f) < 1e-5f ? 0 : f).ToString("0.##", CultureInfo.InvariantCulture);

    static string Show(Value v)
    {
        if (v == null) return "nothing";
        if (v.Kind == ValueKind.String) return v.AsString;
        if (v.Kind == ValueKind.Number) return v.AsNumber.ToString("0.###", CultureInfo.InvariantCulture);
        if (v.TryVector3(out var p) && v.Kind == ValueKind.Array) return $"{Lines.N(p.X)}, {Lines.N(p.Y)}, {Lines.N(p.Z)}";
        return Lines.Short(v.ToJson(), 24);
    }

    public void Dispose() => k.Feed.Changed -= listen;
}

/// <summary>What a shell in <see cref="PanelMode.Focus"/> shares: the resting top pill (the live dot, the shell's
/// buttons, a command field and the panel switches), the panels' slides and the change toasts.</summary>
public sealed partial class FocusChrome : IDisposable
{
    readonly K k;
    readonly CommandSender commands;
    public readonly Toasts Toasts;
    string bar = "";
    readonly Action<string> refused;
    readonly Dictionary<string, string> switchIds = new();   // "Hierarchy" → "pill hierarchy", made once

    public FocusChrome(K kernel, CommandSender sender)
    {
        k = kernel;
        commands = sender;
        Toasts = new Toasts(kernel);
        refused = Toasts.Refused;
        sender.Refused += refused;
    }

    /// <summary>The gap between the screen's edge and the floating panels: the theme's margin, at least 8 points (a
    /// docked theme floats too when panels come and go).</summary>
    public static float Margin => MathF.Max(Theme.Margin, 8);
    public const float PillHeight = 40;

    /// <summary>The top pill, centred: the live dot (Live, Paused), <paramref name="buttons"/>, a command field, then
    /// <paramref name="switches"/> (panel toggles, lit while <paramref name="lit"/> has their bit). Returns the
    /// button clicked (switches follow the buttons), or -1. <paramref name="pill"/> is where it was drawn.</summary>
    public int Pill(Widgets ui, float screenW, string mode, ReadOnlySpan<string> buttons, ReadOnlySpan<string> switches, int lit, out Rect pill)
    {
        var c = ui.Canvas;
        float pad = 8, gap = Theme.Gap, h = PillHeight;
        bool paused = k.Live?.Runtime.Paused ?? true;
        string state = k.Live == null ? "Edit" : paused ? "Paused" : "Live";
        float w = pad + 14 + c.Measure(state) + 10 + c.Measure(mode) + 14;
        for (int i = 0; i < buttons.Length; i++) w += ButtonWidth(c, buttons[i]) + gap;
        const float field = 170;
        w += 6 + field + 6;
        for (int i = 0; i < switches.Length; i++) w += ButtonWidth(c, switches[i]) + gap;
        w += pad - gap;
        float m = Margin;
        w = MathF.Min(w, screenW - 2 * m);
        pill = new Rect(MathF.Round((screenW - w) / 2), m, w, h);
        ui.Panel(pill);
        float x = pill.X + pad + 2, cy = pill.Y + h / 2;
        var dot = k.Live == null || paused ? Theme.Dim : Theme.Text;
        c.RoundFill(new Rect(x, cy - 4, 8, 8), 4, dot);
        x += 14;
        x += c.Text(x, ui.TextY(pill), state, Theme.Text) + 10;
        x += c.Text(x, ui.TextY(pill), mode, Theme.Dim) + 14;
        int clicked = -1;
        var row = new Rect(0, pill.Y + 7, 0, h - 14);
        for (int i = 0; i < buttons.Length; i++)
        {
            float bw = ButtonWidth(c, buttons[i]);
            if (ui.Button(new Rect(x, row.Y, bw, row.H), buttons[i])) clicked = i;
            x += bw + gap;
        }
        x += 6;
        if (ui.TextField(new Rect(x, row.Y, field, row.H), "pill command", bar, out var line, "command..."))
        {
            bar = "";
            Run(line);
        }
        x += field + 6 + gap;
        for (int i = 0; i < switches.Length; i++)
        {
            float bw = ButtonWidth(c, switches[i]);
            if (!switchIds.TryGetValue(switches[i], out var id)) switchIds[switches[i]] = id = "pill " + switches[i].ToLowerInvariant();
            if (ui.Button(new Rect(x, row.Y, bw, row.H), switches[i], (lit & (1 << i)) != 0, id)) clicked = buttons.Length + i;
            x += bw + gap;
        }
        return clicked;
    }

    static float ButtonWidth(UiCanvas c, string label) => MathF.Ceiling(c.Measure(label)) + 20;

    /// <summary>A line from the pill's command field, as the command bar's: a change shows as its toast, an answer
    /// that changed nothing (a query) as a toast of its own, a refusal in amber.</summary>
    public void Run(string line)
    {
        line = line.Trim();
        if (line.Length == 0) return;
        int before = k.History.Timeline.Count;
        if (commands.Send(line, Who.Bar) && k.History.Timeline.Count == before && commands.LastAnswer.Length > 0)
            Toasts.Say(commands.LastAnswer);
    }

    /// <summary>Ages and draws the toasts above the bottom edge; the newest one's Undo sends undo.</summary>
    public void DrawToasts(Widgets ui, float dt, float screenW, float screenH)
    {
        Toasts.Step(dt);
        if (Toasts.Draw(ui, screenW / 2, screenH - Margin)) commands.Send("undo");
        Toasts.Chosen?.Invoke();
    }

    public void Dispose()
    {
        commands.Refused -= refused;
        Toasts.Dispose();
    }
}
