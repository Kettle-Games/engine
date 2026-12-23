using System.Globalization;
using System.Numerics;
using Kettle.Kernel;
using Kettle.UI;

namespace Kettle.Shells.Studio;

using Rect = Kettle.UI.Rect;

/// <summary>One line in the console: a log line, a script's fault (with where it happened), or a change. Repeats of
/// the same line fold into one with a count.</summary>
public sealed class ConsoleEntry
{
    public enum Kinds { Error, Warning, Message, Change }
    public enum Sources { Game, Engine, Agent, People }
    public Kinds Kind;
    public Sources Source;
    public string Text;
    /// <summary>A script's fault: the exception's type, the script, the phase (Update…), the object's name, the file and
    /// line of the game's innermost frame; null when not known.</summary>
    public string Exception, Script, Phase, Object, File, Message;
    public int Line;
    /// <summary>The stack, innermost first, one frame a line.</summary>
    public string[] Stack;
    /// <summary>On the first of a line's repeats: how many there are; each repeat points at its first.</summary>
    public int Count = 1;
    public ConsoleEntry First;
    public string Key;
    public long Seq;
    public DateTime Time;

    /// <summary>A fault's one-line summary: "NullReferenceException in HorseGait.Update · line 88 · Horse 2".</summary>
    public string Summary => summary ??= Exception == null ? Text.Replace('\n', ' ')
        : $"{Exception} in {Script}.{Phase}{(Line > 0 ? $" · line {Line}" : "")}{(Object != null ? $" · {Object}" : "")}";
    string summary;
    internal void Changed() => summary = null;

    // what the window drew last (remade when the width or the count changes, not per frame)
    internal string TimeText, FitText, CountText, PaneText;
    internal float FitW;
    internal int CountOf, PaneChars;
    internal List<string> Wrapped;
    internal string[] Frames;
    internal string Where, OpenText, SelectText, ToastText, ToastBold, ToastMono, RowWhere;

    public bool IsError => Kind == Kinds.Error;
}

/// <summary>The console (docs/EditorLook.md round 4): a button in the tool pill (C) with a red count of errors since the
/// last look; one toast above the pill for an error while running (repeats make none); and the console window over the
/// game, like the library: kinds and sources on the left, search, Pause on errors, Group repeats, Clear, the lines in
/// the middle and the chosen one on the right (message, stack with the game's frames first, Open, Select, Ask).</summary>
public sealed partial class StudioShell
{
    /// <summary>The console window, open over the game.</summary>
    public bool ConsoleOpen;
    /// <summary>Errors since the console was last looked at (the pill's red count).</summary>
    public int ConsoleErrors { get { lock (consoleGate) return unseenErrors; } }
    /// <summary>Pause the game when a script throws while it runs.</summary>
    public bool PauseOnErrors;
    /// <summary>Fold repeats of a line into one, with a count.</summary>
    public bool GroupRepeats = true;
    /// <summary>The window's filters: a kind (-1 everything) and a source (-1 any).</summary>
    public int ConsoleKind = -1, ConsoleSource = -1;
    /// <summary>The chosen line, in the window's right pane.</summary>
    public ConsoleEntry ConsoleChosen;
    /// <summary>The error toast above the pill, or null.</summary>
    public ConsoleEntry ConsoleToast => errorToast;

    const int ConsoleKeep = 500;
    readonly List<ConsoleEntry> consoleLog = new();
    readonly Dictionary<string, ConsoleEntry> consoleByText = new();
    readonly HashSet<string> toasted = new();
    int unseenErrors, consoleVersion, consoleShownVersion = -1;
    long consoleSeq;
    bool pauseWanted, stackOpen;
    ConsoleEntry lastFault, errorToast;
    float toastLeft;
    string consoleQuery = "", consoleShownKey;
    readonly List<ConsoleEntry> consoleShown = new();
    readonly HashSet<ConsoleEntry> groupSeen = new();
    int shownKind, shownSource;
    bool shownGroup;
    readonly int[] kindCounts = new int[4], sourceCounts = new int[4];

    static readonly string[] KindNames = { "Errors", "Warnings", "Messages", "Changes" };
    static readonly string[] SourceNames = { "This game", "Engine", "Agents", "People" };
    // ids and counts made once (not per frame)
    static readonly string[] KindIds = KindNames.Select(n => "console kind " + n).ToArray();
    static readonly string[] SourceIds = SourceNames.Select(n => "console from " + n).ToArray();
    static readonly string[] LineIds = Enumerable.Range(0, ConsoleKeep).Select(i => "console line " + i.ToString(CultureInfo.InvariantCulture)).ToArray();
    readonly string[] countTexts = new string[9];
    readonly int[] countOf = new int[9];

    /// <summary>A log line (any thread).</summary>
    void ConsoleLogged(string level, string text)
    {
        lock (consoleGate)
        {
            // a fault's stack comes as the next info line, each frame indented
            if (level == "info" && text.StartsWith("  ", StringComparison.Ordinal) && lastFault is { Stack: null } f)
            {
                var stack = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).ToArray();
                f.Frames = stack.Select(Frame).ToArray();
                f.Stack = stack;   // last: the window reads both from the frame's own thread, by the stack's length
                FindLine(f);
                f.Changed();
                lastFault = null;
                consoleVersion++;
                return;
            }
            var e = new ConsoleEntry
            {
                Kind = level == "error" ? ConsoleEntry.Kinds.Error : level == "warn" ? ConsoleEntry.Kinds.Warning : ConsoleEntry.Kinds.Message,
                Source = ConsoleEntry.Sources.Engine,
                Text = text,
            };
            if (text.StartsWith("> ", StringComparison.Ordinal)) e.Source = ConsoleEntry.Sources.People;
            // the compiler on the game's scripts: "HorseGait.cs(5,15): CS0649: …"
            else if (text.Contains(".cs(", StringComparison.Ordinal) && text.Contains("): CS", StringComparison.Ordinal)) e.Source = ConsoleEntry.Sources.Game;
            ParseFault(e);
            Add(e);
            lastFault = e.Exception != null ? e : null;
        }
    }

    /// <summary>A change from anyone (the kernel's feed): the Changes kind.</summary>
    void FeedChanged(Entry change)
    {
        if (change.Kind is not (EntryKind.Do or EntryKind.Undo or EntryKind.Redo or EntryKind.Revert)) return;
        var source = change.Who switch
        {
            Who.Agent => ConsoleEntry.Sources.Agent,
            Who.Disk or Who.Kernel => ConsoleEntry.Sources.Engine,
            _ => ConsoleEntry.Sources.People,
        };
        string verb = change.Kind switch { EntryKind.Undo => "undo: ", EntryKind.Redo => "redo: ", EntryKind.Revert => "revert: ", _ => "" };
        lock (consoleGate) Add(new ConsoleEntry { Kind = ConsoleEntry.Kinds.Change, Source = source, Text = verb + change.Label });
    }

    void Add(ConsoleEntry e)
    {
        e.Time = DateTime.Now;
        e.TimeText = e.Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        e.Seq = ++consoleSeq;
        e.Key = (int)e.Kind + e.Text;
        // a repeat is its own line, counted on the first (Group repeats shows only the newest, with the count)
        bool repeat = consoleByText.TryGetValue(e.Key, out var first);
        if (repeat)
        {
            e.First = first;
            first.Count++;
            // the runtime gives the stack only the first time: the repeat shows the first's
            (e.Stack, e.Frames, e.File, e.Line) = (first.Stack, first.Frames, first.File, first.Line);
        }
        else { e.First = e; consoleByText[e.Key] = e; }
        consoleLog.Add(e);
        if (consoleLog.Count > ConsoleKeep)
        {
            var old = consoleLog[0];
            consoleLog.RemoveAt(0);
            if (old.First == old && consoleByText.TryGetValue(old.Key, out var o) && o == old)
            {
                // the next one along becomes the first
                var next = consoleLog.Find(x => x.First == old);
                if (next == null) consoleByText.Remove(old.Key);
                else { consoleByText[old.Key] = next; next.Count = old.Count - 1; foreach (var x in consoleLog) if (x.First == old) x.First = next; }
            }
            else if (old.First != old) old.First.Count--;
        }
        if (e.IsError)
        {
            unseenErrors++;
            if (e.Exception != null)
            {
                pauseWanted |= PauseOnErrors;
                // one toast per distinct error (repeats make none)
                if (!repeat && toasted.Add(e.Key)) { errorToast = e; toastLeft = 8; }
            }
        }
        consoleVersion++;
    }

    /// <summary>"Horse 2.HorseGait threw in Update: NullReferenceException: Object reference…; switched off, the game
    /// keeps running" (Runtime.Fault) into its parts.</summary>
    static void ParseFault(ConsoleEntry e)
    {
        string t = e.Text;
        int threw = t.IndexOf(" threw in ", StringComparison.Ordinal);
        if (threw < 0) return;
        string who = t[..threw];
        int dot = who.LastIndexOf('.');
        string rest = t[(threw + 10)..];
        int colon = rest.IndexOf(": ", StringComparison.Ordinal);
        if (dot <= 0 || colon < 0) return;
        string phase = rest[..colon];
        rest = rest[(colon + 2)..];
        int colon2 = rest.IndexOf(": ", StringComparison.Ordinal);
        if (colon2 < 0) return;
        e.Object = who[..dot];
        e.Script = who[(dot + 1)..];
        e.Phase = phase;
        e.Exception = rest[..colon2];
        string message = rest[(colon2 + 2)..];
        int tail = message.LastIndexOf("; switched off", StringComparison.Ordinal);
        e.Message = tail >= 0 ? message[..tail] : message;
        e.Source = ConsoleEntry.Sources.Game;
        e.Kind = ConsoleEntry.Kinds.Error;   // logged as a warning (the game keeps running), shown as the error it is
    }

    /// <summary>The game's innermost frame with a file: "at Game.HorseGait.Update() in /p/HorseGait.cs:line 88".</summary>
    static void FindLine(ConsoleEntry e)
    {
        foreach (var frame in e.Stack)
        {
            if (IsEngineFrame(frame)) continue;
            int at = frame.LastIndexOf(" in ", StringComparison.Ordinal), line = frame.LastIndexOf(":line ", StringComparison.Ordinal);
            if (at < 0 || line < at) continue;
            e.File = Path.GetFileName(frame[(at + 4)..line]);
            int.TryParse(frame.AsSpan(line + 6), NumberStyles.Integer, CultureInfo.InvariantCulture, out e.Line);
            return;
        }
    }

    static bool IsEngineFrame(string frame)
    {
        var f = frame.StartsWith("at ", StringComparison.Ordinal) ? frame.AsSpan(3) : frame.AsSpan();
        return f.StartsWith("Kettle.") || f.StartsWith("System.") || f.StartsWith("Microsoft.");
    }

    /// <summary>Opens or closes the window; opening it is the look that clears the pill's count.</summary>
    public void ToggleConsole(bool? open = null)
    {
        ConsoleOpen = open ?? !ConsoleOpen;
        if (ConsoleOpen && ChangesOpen) CloseChanges();
        if (ConsoleOpen)
        {
            Showing = Menu.None;
            PinBottom = false;
            lock (consoleGate) unseenErrors = 0;
        }
        else if (ui.Focused is "console search" or "console command") ui.Unfocus();
    }

    /// <summary>Clears the console (and the count).</summary>
    public void ClearConsole()
    {
        lock (consoleGate)
        {
            consoleLog.Clear();
            consoleByText.Clear();
            unseenErrors = 0;
            ConsoleChosen = null;
            errorToast = null;
            consoleVersion++;
        }
    }

    /// <summary>The lines the window shows, newest last: remade when a line comes or a filter changes, not per frame.</summary>
    IReadOnlyList<ConsoleEntry> ConsoleLines(string query)
    {
        lock (consoleGate)
        {
            if (consoleShownVersion == consoleVersion && shownKind == ConsoleKind && shownSource == ConsoleSource && shownGroup == GroupRepeats
                && query == consoleShownKey) return consoleShown;
            consoleShownVersion = consoleVersion;
            consoleShownKey = query;
            (shownKind, shownSource, shownGroup) = (ConsoleKind, ConsoleSource, GroupRepeats);
            consoleShown.Clear();
            Array.Clear(kindCounts);
            Array.Clear(sourceCounts);
            groupSeen.Clear();
            // newest first, so Group repeats keeps each line's newest; then turned back, newest last
            for (int i = consoleLog.Count - 1; i >= 0; i--)
            {
                var e = consoleLog[i];
                kindCounts[(int)e.Kind]++;
                sourceCounts[(int)e.Source]++;
                if (ConsoleKind >= 0 && (int)e.Kind != ConsoleKind) continue;
                if (ConsoleSource >= 0 && (int)e.Source != ConsoleSource) continue;
                if (query.Length > 0 && !e.Text.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                if (GroupRepeats && !groupSeen.Add(e.First)) continue;
                consoleShown.Add(e);
            }
            consoleShown.Reverse();
            return consoleShown;
        }
    }

    /// <summary>The frame's console work: Pause on errors, C, the window.</summary>
    void ConsoleFrame(in ShellInput input, bool keys)
    {
        bool pause;
        lock (consoleGate) { pause = pauseWanted; pauseWanted = false; }
        if (pause && k.Live is { Paused: false }) { Commands.Send("pause"); Toasts.Say("Paused on an error"); }
        if (keys && input.Tapped(ViewKeys.C) && !input.Is(ViewKeys.Ctrl)) ToggleConsole();
        if (ConsoleOpen) ConsoleWindow(input);
        else if (ChangesOpen) ChangesWindow(input);
    }

    /// <summary>One toast for the newest new error, above the pill (EditorSpec 4.10, R4Error): an error icon in a 22 × 22
    /// danger tile, "**NullReferenceException** in `HorseGait.Update` · line 88 · Horse 2", then Open and Pause on errors
    /// (26 high, radius 8, 11). It goes after 8 s unless the pointer is on it; a click on its icon puts it away.</summary>
    void ErrorToast(in ShellInput input, float bottom)
    {
        var e = errorToast;
        if (e == null || ConsoleOpen) return;
        var c = ui.Canvas;
        // the words, made once: the exception bold, where in mono, the rest plain (a plain error: its text alone)
        if (e.ToastText == null)
        {
            if (e.Exception != null)
            {
                e.ToastBold = e.Exception;
                e.ToastMono = e.Script + "." + e.Phase;
                e.ToastText = (e.Line > 0 ? $" · line {e.Line}" : "") + (e.Object != null ? $" · {e.Object}" : "");
            }
            else { e.ToastBold = e.ToastMono = null; e.ToastText = Lines.Short(e.Summary, 80); }
        }
        float boldW = e.ToastBold != null ? MathF.Ceiling(c.Measure(e.ToastBold, TextSize.Bold)) : 0;
        float inW = e.ToastMono != null ? MathF.Ceiling(c.Measure(" in ")) : 0;
        float monoW = e.ToastMono != null ? MathF.Ceiling(c.Measure(e.ToastMono, TextSize.Mono)) : 0;
        float restW = MathF.Ceiling(c.Measure(e.ToastText));
        float openW = MathF.Ceiling(c.Measure("Open", TextSize.Small)) + 18, pauseW = MathF.Ceiling(c.Measure("Pause on errors", TextSize.Small)) + 18;
        const float h = 38, pad = 6;
        float textW = boldW + inW + monoW + restW;
        float w = pad + 22 + 10 + textW + 10 + openW + 6 + pauseW + pad;
        var r = new Rect(MathF.Round((screenW - w) / 2), bottom - h, w, h);
        bool over = r.Contains(input.Pointer);
        if (!over) toastLeft -= input.Dt;
        if (toastLeft <= 0) { errorToast = null; return; }
        ui.Place("console toast", r);
        ui.Panel(r, 14);
        ui.Over(r);
        var tile = new Rect(r.X + pad + 2, r.Center.Y - 11, 22, 22);
        c.RoundFill(tile, 7, Theme.Error);
        Icons.Draw(c, Icon.Error, tile.Center, 14, Color.white);
        ui.Place("console toast close", tile);
        if (ui.Clicked(tile)) { errorToast = null; return; }
        float x = tile.Right + 10, ty = ui.TextY(r);
        if (e.ToastBold != null) { c.Text(x, ui.TextY(r, TextSize.Bold), e.ToastBold, Theme.Text, TextSize.Bold); x += boldW; }
        if (e.ToastMono != null)
        {
            c.Text(x, ty, " in ", Theme.Text); x += inW;
            c.Text(x, ui.TextY(r, TextSize.Mono), e.ToastMono, Theme.Text, TextSize.Mono); x += monoW;
        }
        c.Text(x, ty, e.ToastText, Theme.Text);
        x += restW + 10;
        var open = new Rect(x, r.Center.Y - 13, openW, 26);
        if (ToastButton(open, "Open", "console toast open", false, input))
        {
            ToggleConsole(true);
            ConsoleChosen = e;
            errorToast = null;
        }
        var pauseB = new Rect(open.Right + 6, open.Y, pauseW, 26);
        if (ToastButton(pauseB, "Pause on errors", "console toast pause", PauseOnErrors, input)) PauseOnErrors = !PauseOnErrors;
    }

    /// <summary>A toast's plain button: 26 high, radius 8, white .14 (.22 under the pointer, the accent when on), 11.</summary>
    bool ToastButton(Rect r, string label, string id, bool on, in ShellInput input)
    {
        var c = ui.Canvas;
        ui.Place(id, r);
        bool hover = r.Contains(input.Pointer);
        c.RoundFill(r, 8, on ? Theme.Accent : new Color(1, 1, 1, hover ? 0.22f : 0.14f));
        float tw = c.Measure(label, TextSize.Small);
        c.Text(MathF.Round(r.Center.X - tw / 2), ui.TextY(r, TextSize.Small), label, on ? Theme.OnAccent : Theme.Text, TextSize.Small);
        return ui.Clicked(r);
    }

    /// <summary>The console window over the middle, the game dimmed behind it.</summary>
    void ConsoleWindow(in ShellInput input)
    {
        var c = ui.Canvas;
        float w = MathF.Round(screenW * 0.675f), h = MathF.Round(screenH * 0.787f);
        var r = new Rect(MathF.Round((screenW - w) / 2), MathF.Round(screenH * 0.063f), w, h);
        c.Fill(new Rect(0, 0, screenW, screenH), new Color(0, 0, 0, 0.18f));
        ui.Panel(r, 22);
        ui.Place("console", r);
        ui.Over(r);
        var was = c.ClipWithin(r);

        // the top: Console, search, Pause on errors, Group repeats, Clear, close
        const float pad = 14, headH = 34;
        var head = new Rect(r.X + pad, r.Y + 12, r.W - 2 * pad, headH);
        Icons.Draw(c, Icon.Console, new Vector2(head.X + 12, head.Center.Y), 16, Theme.Text);
        c.Text(head.X + 26, ui.TextY(head, TextSize.LargeBold), "Console", Theme.Text, TextSize.LargeBold);
        var close = new Rect(head.Right - 64, head.Y + 3, 64, headH - 6);
        ui.Place("console close", close);
        if (close.Contains(input.Pointer)) c.RoundFill(close, 9, FocusChrome.HoverFill);
        Icons.Draw(c, Icon.Close, new Vector2(close.X + 14, close.Center.Y), 14, Theme.Text);
        FocusChrome.KeyChip(c, close.X + 28, close.Center.Y, "Esc", Theme.Text, new Color(1, 1, 1, 0.14f));
        if (ui.Clicked(close)) ToggleConsole(false);
        float right = close.X - 10;
        float clearW = FocusChrome.WordWidth(c, Icon.None, "Clear") + 24;
        var clear = new Rect(right - clearW, head.Y + 2, clearW, headH - 4);
        c.RoundFill(clear, 10, new Color(1, 1, 1, 0.12f));
        if (FocusChrome.WordButton(ui, clear, Icon.None, "Clear", "console clear")) ClearConsole();
        right = clear.X - 8;
        right = Toggle(right, head, "Group repeats", "console group", "console group switch", ref GroupRepeats);
        right = Toggle(right, head, "Pause on errors", "console pause", "console pause switch", ref PauseOnErrors);
        var searchR = new Rect(head.X + 118, head.Y, right - 2 - (head.X + 118), headH);
        c.RoundFill(searchR, 10, new Color(1, 1, 1, 0.08f));
        Icons.Draw(c, Icon.Search, new Vector2(searchR.X + 16, searchR.Center.Y), 14, Theme.Dim);
        if (ui.TextField(new Rect(searchR.X + 28, searchR.Y, searchR.W - 30, searchR.H), "console search", consoleQuery, out var typed, "Filter messages…"))
            consoleQuery = typed ?? "";
        else if (typed != null) consoleQuery = typed;
        string query = ui.Focused == "console search" ? ui.Draft : consoleQuery;

        // the body: filters, the lines, the chosen line; the command field under the lines
        float top = head.Bottom + 14, bottom = r.Bottom - 14;
        var lines = ConsoleLines(query ?? "");
        var filters = new Rect(r.X + pad, top, 172, bottom - top);
        ConsoleFilters(filters);
        c.Fill(new Rect(filters.Right + 10, top, 1, bottom - top), new Color(1, 1, 1, 0.10f));
        float paneW = MathF.Min(320, MathF.Round(r.W * 0.36f));
        bool pane = ConsoleChosen != null;
        var middle = new Rect(filters.Right + 24, top, (pane ? r.Right - pad - paneW - 24 : r.Right - pad) - (filters.Right + 24), bottom - top);
        var (command, list) = middle.TakeBottom(34);
        ConsoleList(new Rect(list.X, list.Y, list.W, list.H - 10), lines, input);
        c.RoundFill(command, 10, new Color(1, 1, 1, 0.08f));
        c.Text(command.X + 12, ui.TextY(command), ">", Theme.Dim);
        if (ui.TextField(new Rect(command.X + 26, command.Y, command.W - 28, command.H), "console command", bar, out var line, "type a command (help lists them)"))
        {
            bar = "";
            if (line.Trim().Length > 0)
            {
                Log.Info("> " + line.Trim());
                Commands.Send(line.Trim(), Who.Bar);
                Log.Info(Commands.LastAnswer);
            }
        }
        if (pane && ConsoleChosen is { } shown)   // the list's click may just have let go of it
        {
            var p = new Rect(r.Right - pad - paneW, top, paneW, bottom - top);
            c.Fill(new Rect(p.X - 12, top, 1, bottom - top), new Color(1, 1, 1, 0.10f));
            ConsolePane(p, shown);
        }
        c.Clip(was);
    }

    /// <summary>A switch with its label, right-aligned at <paramref name="right"/>; returns the left edge.</summary>
    float Toggle(float right, Rect head, string label, string id, string switchId, ref bool on)
    {
        var c = ui.Canvas;
        float w = 30 + 8 + MathF.Ceiling(c.Measure(label)) + 16;
        var r = new Rect(right - w, head.Y, w, head.H);
        ui.Place(id, r);
        if (r.Contains(ui.Input.Pointer)) c.RoundFill(r, 10, FocusChrome.HoverFill);
        c.Text(r.X + 8, ui.TextY(r), label, Theme.Text);   // the label, then its switch (R4Console)
        FocusChrome.Switch(ui, new Rect(r.Right - 8 - 30, r.Center.Y - 9, 30, 18), switchId, on);
        if (ui.Clicked(r)) on = !on;
        return r.X - 6;
    }

    void ConsoleFilters(Rect r)
    {
        var c = ui.Canvas;
        const float rowH = 28;
        float y = r.Y;
        int all;
        lock (consoleGate) all = kindCounts[0] + kindCounts[1] + kindCounts[2] + kindCounts[3];
        if (LibRow(new Rect(r.X, y, r.W, rowH - 2), Icon.None, "Everything", Count(8, all), "console kind Everything", ConsoleKind < 0)) ConsoleKind = -1;
        y += rowH;
        for (int i = 0; i < KindNames.Length; i++, y += rowH)
            if (LibRow(new Rect(r.X, y, r.W, rowH - 2), Icon.None, KindNames[i], Count(i, kindCounts[i]), KindIds[i], ConsoleKind == i))
                ConsoleKind = ConsoleKind == i ? -1 : i;
        y += 8;
        c.Text(r.X + 10, y, "FROM", Theme.Dim, TextSize.Small);
        y += 20;
        for (int i = 0; i < SourceNames.Length; i++, y += rowH)
            if (LibRow(new Rect(r.X, y, r.W, rowH - 2), Icon.None, SourceNames[i], Count(4 + i, sourceCounts[i]), SourceIds[i], ConsoleSource == i))
                ConsoleSource = ConsoleSource == i ? -1 : i;
    }

    /// <summary>A filter's count as text, remade when it changes.</summary>
    string Count(int slot, int n)
    {
        if (countOf[slot] != n || (n != 0 && countTexts[slot] == null)) { countOf[slot] = n; countTexts[slot] = n == 0 ? null : n.ToString(CultureInfo.InvariantCulture); }
        return countTexts[slot];
    }

    const float ConsoleRow = 30;

    void ConsoleList(Rect area, IReadOnlyList<ConsoleEntry> lines, in ShellInput input)
    {
        var c = ui.Canvas;
        if (lines.Count == 0)
        {
            c.Text(area.X + 4, area.Y + 8, ConsoleKind >= 0 || ConsoleSource >= 0 || consoleQuery.Length > 0 ? "Nothing matches" : "Nothing yet: errors, warnings, messages and changes land here", Theme.Dim);
            return;
        }
        float y = ui.BeginScroll(area, "console lines");
        float top = y;
        for (int i = 0; i < lines.Count; i++, y += ConsoleRow)
        {
            if (y + ConsoleRow < area.Y || y > area.Bottom) continue;
            var e = lines[i];
            var row = new Rect(area.X, y, area.W - 8, ConsoleRow - 2);
            ui.Place(LineIds[i], row);
            bool chosen = e == ConsoleChosen, hover = row.Contains(input.Pointer);
            if (chosen) c.RoundFill(row, 8, Theme.Accent);
            else if (hover) c.RoundFill(row, 8, FocusChrome.HoverFill);
            var ink = chosen ? Theme.OnAccent : Theme.Text;
            // EditorSpec 4.12: a 20 × 20 icon tile (danger for errors, white .22 warnings, .12 the rest; icon 12), the
            // text, where (11, .85), a repeat count chip (10/700), the time (mono, 52 wide, right)
            var (icon, tile) = e.IsError ? (Icon.Error, Theme.Error) : e.Kind == ConsoleEntry.Kinds.Warning ? (Icon.Warning, new Color(1, 1, 1, 0.22f))
                             : e.Kind == ConsoleEntry.Kinds.Change ? (Icon.LiveEdit, new Color(1, 1, 1, 0.12f)) : (Icon.Info, new Color(1, 1, 1, 0.12f));
            var tileR = new Rect(row.X + 6, row.Center.Y - 10, 20, 20);
            c.RoundFill(tileR, 6, tile);
            Icons.Draw(c, icon, tileR.Center, 12, Color.white);
            int n = e.First.Count;
            if (e.CountOf != n) { e.CountOf = n; e.CountText = n > 1 ? n.ToString(CultureInfo.InvariantCulture) + "×" : null; }
            e.RowWhere ??= e.Script != null ? (e.Line > 0 ? $"{e.Script}.cs:{e.Line}" : e.Script) : e.Object ?? SourceNames[(int)e.Source];
            string repeat = GroupRepeats ? e.CountText : null, time = e.TimeText, where = e.RowWhere;
            const float timeW = 52;
            float repeatW = repeat != null ? MathF.Ceiling(c.Measure(repeat, TextSize.Small)) + 10 : 0;
            float whereW = MathF.Min(MathF.Ceiling(c.Measure(where, TextSize.Small)), row.W * 0.3f);
            float right = row.Right - 8 - timeW - 8;
            if (repeat != null)
            {
                var chip = new Rect(right - repeatW, row.Center.Y - 8, repeatW, 16);
                c.RoundFill(chip, 6, chosen ? new Color(1, 1, 1, 0.25f) : new Color(1, 1, 1, 0.14f));
                c.Text(chip.X + 5, ui.TextY(chip, TextSize.Small), repeat, ink, TextSize.Small);
                right = chip.X - 8;
            }
            c.TextFit(right - whereW, ui.TextY(row, TextSize.Small), whereW, where, chosen ? ink : Theme.Dim, TextSize.Small);
            right -= whereW + 12;
            float textX = row.X + 36, textW = right - textX;
            if (e.FitW != textW || e.FitText == null) { e.FitW = textW; e.FitText = Fit(c, e.Summary, textW); }
            c.Text(textX, ui.TextY(row), e.FitText, ink);
            c.Text(row.Right - 8 - timeW + MathF.Max(0, timeW - c.Measure(time, TextSize.Mono)), ui.TextY(row, TextSize.Mono), time, chosen ? ink : Theme.Dim, TextSize.Mono);
            if (ui.Clicked(row)) { ConsoleChosen = chosen ? null : e; stackOpen = false; }
        }
        ui.EndScroll(area, "console lines", lines.Count * ConsoleRow);
    }

    /// <summary>The chosen line: the message in full, the stack (the game's frames first, the engine's folded), Open,
    /// Select, Ask the agent.</summary>
    void ConsolePane(Rect r, ConsoleEntry e)
    {
        var c = ui.Canvas;
        float y = r.Y;
        int chars = Math.Max(16, (int)(r.W * 0.9f / Math.Max(1, c.Measure("abcdefghij") / 10)));   // a margin: real words run wider than the alphabet
        if (e.PaneText == null || e.PaneChars != chars || e.CountOf != e.First.Count)
        {
            string kind = e.IsError ? "ERROR" : e.Kind switch { ConsoleEntry.Kinds.Warning => "WARNING", ConsoleEntry.Kinds.Change => "CHANGE", _ => "MESSAGE" };
            e.CountOf = e.First.Count;
            e.CountText = e.CountOf > 1 ? e.CountOf.ToString(CultureInfo.InvariantCulture) + "×" : null;
            e.PaneText = $"{kind} · {SourceNames[(int)e.Source].ToUpperInvariant()}{(e.CountOf > 1 ? " · " + e.CountText : "")}";
            e.PaneChars = chars;
            e.Wrapped = Lines.Wrap(e.Exception != null ? e.Message : e.Text, chars);
        }
        c.Text(r.X, y, e.PaneText, e.IsError ? Theme.Error : Theme.Dim, TextSize.Small);
        y += 22;
        if (e.Exception != null)
        {
            c.Text(r.X, y, e.Exception, Theme.Text, TextSize.Large);
            y += c.LineHeight(TextSize.Large) + 4;
        }
        foreach (var l in e.Wrapped)
        {
            if (y > r.Bottom - 140) break;
            c.Text(r.X, y, l, Theme.Text);
            y += c.LineHeight() + 2;
        }
        if (e.Exception != null)
        {
            y += 6;
            c.Text(r.X, y, e.Where ??= $"in {e.Script}.{e.Phase} on {e.Object}", Theme.Dim);
            y += c.LineHeight() + 10;
        }
        // the stack: the game's frames, then the engine's folded into one line
        if (e.Stack is { Length: > 0 } stack)
        {
            c.Text(r.X, y, "STACK", Theme.Dim, TextSize.Small);
            y += 20;
            int engine = 0;
            for (int i = 0; i < stack.Length; i++)
            {
                if (IsEngineFrame(stack[i])) { engine++; continue; }
                c.Text(r.X, y, e.Frames[i], Theme.Text, TextSize.Small);
                y += c.LineHeight(TextSize.Small) + 4;
            }
            if (engine > 0)
            {
                var fold = new Rect(r.X - 4, y - 2, r.W + 4, c.LineHeight(TextSize.Small) + 6);
                ui.Place("console stack fold", fold);
                if (fold.Contains(ui.Input.Pointer)) c.RoundFill(fold, 6, FocusChrome.HoverFill);
                c.Text(r.X, y, stackOpen ? "- engine frames" : "+ engine frames", Theme.Dim, TextSize.Small);
                if (ui.Clicked(fold)) stackOpen = !stackOpen;
                y += fold.H + 2;
                if (stackOpen)
                    for (int i = 0; i < stack.Length; i++)
                    {
                        if (!IsEngineFrame(stack[i])) continue;
                        c.Text(r.X + 10, y, e.Frames[i], Theme.Dim, TextSize.Small);
                        y += c.LineHeight(TextSize.Small) + 4;
                    }
            }
        }
        // the actions, at the pane's foot
        float by = r.Bottom - 3 * 36;
        if (e.File != null)
        {
            e.OpenText ??= $"Open {e.File}{(e.Line > 0 ? ":" + e.Line.ToString(CultureInfo.InvariantCulture) : "")}";
            if (PaneButton(new Rect(r.X, by, r.W, 30), Icon.Script, e.OpenText, "console open")) NotYet("code editor");
        }
        by += 36;
        if (e.Object != null && PaneButton(new Rect(r.X, by, r.W, 30), Icon.Select, e.SelectText ??= "Select " + e.Object, "console select")) SelectNamed(e.Object);
        by += 36;
        if (e.Kind is ConsoleEntry.Kinds.Error or ConsoleEntry.Kinds.Warning && PaneButton(new Rect(r.X, by, r.W, 30), Icon.LiveEdit, "Ask the agent", "console ask"))
            NotYet("agent from the console");
    }

    bool PaneButton(Rect r, Icon icon, string label, string id)
    {
        ui.Canvas.RoundFill(r, 10, new Color(1, 1, 1, 0.08f));
        return FocusChrome.WordButton(ui, r, icon, label, id);
    }

    /// <summary>"at Game.HorseGait.Update() in /p/Scripts/HorseGait.cs:line 88" → "HorseGait.Update()  HorseGait.cs:88".</summary>
    static string Frame(string f)
    {
        if (f.StartsWith("at ", StringComparison.Ordinal)) f = f[3..];
        int at = f.LastIndexOf(" in ", StringComparison.Ordinal), line = f.LastIndexOf(":line ", StringComparison.Ordinal);
        string where = at >= 0 && line > at ? $"  {Path.GetFileName(f[(at + 4)..line])}:{f[(line + 6)..]}" : "";
        string method = at >= 0 ? f[..at] : f;
        int paren = method.IndexOf('(');
        int dot = paren > 0 ? method.LastIndexOf('.', paren) : method.LastIndexOf('.');
        if (dot > 0) { int dot2 = method.LastIndexOf('.', dot - 1); if (dot2 >= 0) method = method[(dot2 + 1)..]; }
        return method + where;
    }

    /// <summary>Selects the object a fault names (by name in the open scene).</summary>
    void SelectNamed(string name)
    {
        if (k.ActiveScene == null) return;
        foreach (var o in k.Scene.Objects)
        {
            if (o.Name != name) continue;
            Commands.Send($"select \"{k.Scene.PathOf(o.Id)}\"");
            ToggleConsole(false);
            return;
        }
        Toasts.Say($"{name} isn't in the scene (made while playing?)");
    }
}
