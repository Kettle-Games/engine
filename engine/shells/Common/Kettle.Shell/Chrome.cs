using System.Numerics;
using Kettle.Kernel;
using Kettle.UI;
using K = Kettle.Kernel.Kernel;

namespace Kettle.Shells;

using Rect = Kettle.UI.Rect;

/// <summary>Where a panel lives when it's put away: a labelled tab on that edge of the screen.</summary>
public enum Edge { Left, Right, Bottom }

/// <summary>What the search (Ctrl K) found: an object in the open scene, a file, or something to do.</summary>
public enum FoundKind { Object, Asset, Do }

public struct Found
{
    public FoundKind Kind;
    public string Label, Detail;
    public ObjectId Object;
    /// <summary>An asset's path, or a Do's command line (or a shell action starting with '!').</summary>
    public string Target;
    public Icon Icon;
}

/// <summary>The shell of docs/EditorLook.md "The shell (decided 2026-12-19, third round)": two anchored corners (the
/// scene corner at the top left, the session corner at the top right) that grow down into the scene panel and the
/// inspector, and the tool pill at the bottom centre. In Play only the session corner stays, as a compact pill.
/// Drawing and hit-testing only: the shell decides what a click does.</summary>
public sealed partial class FocusChrome
{
    /// <summary>A corner: 256 wide, its one-line header 48 high (40 of buttons and 4 round them), rounded 16; its
    /// buttons 30 square, rounded 9.</summary>
    public const float Corner = 256, Head = 48, CornerPad = 4, CornerRadius = 16, Btn = 30, BtnRadius = 9;
    /// <summary>The tool pill: 48 high, its buttons 38 square (rounded 11) with 5 round them.</summary>
    public const float Bar = 48, ToolBtn = 38, BarPad = 5, BarRadius = 16;
    /// <summary>The tool pill's widest; past it, tools go to a second row.</summary>
    public const float PillMaxW = 520;
    /// <summary>A pressed (on) control: nearly white, with dark ink.</summary>
    public static readonly Color On = new(1, 1, 1, 0.92f);
    public static readonly Color OnInk = new(0x1d / 255f, 0x26 / 255f, 0x23 / 255f, 1);
    public static readonly Color Separator = new(1, 1, 1, 0.28f);
    public static Color HoverFill => new(1, 1, 1, 0.12f);

    static float RadiusOf(Rect r) => r.H >= 36 ? 11 : BtnRadius;

    /// <summary>A square icon button: the highlight (blue, white ink) while <paramref name="active"/>, white with dark
    /// ink while <paramref name="on"/>, a faint fill under the pointer or while <paramref name="lit"/> (its menu or
    /// panel is open).</summary>
    public static bool IconButton(Widgets ui, Rect r, Icon icon, string id, bool on = false, bool lit = false, bool active = false)
    {
        ui.Place(id, r);
        var c = ui.Canvas;
        bool hover = r.Contains(ui.Input.Pointer);
        if (hover) ui.Over(r);
        float radius = RadiusOf(r);
        if (active) c.RoundFill(r, radius, Theme.Accent);
        else if (on) c.RoundFill(r, radius, On);
        else if (hover || lit) c.RoundFill(r, radius, HoverFill);
        Icons.Draw(c, icon, r.Center, r.H >= 36 ? 17 : 15, active ? Theme.OnAccent : on ? OnInk : Theme.Text);
        return ui.Clicked(r);
    }

    /// <summary>A button with an icon and words (Library, Local), the same states as <see cref="IconButton"/>.</summary>
    public static bool WordButton(Widgets ui, Rect r, Icon icon, string label, string id, bool on = false, bool lit = false, bool active = false)
    {
        ui.Place(id, r);
        var c = ui.Canvas;
        bool hover = r.Contains(ui.Input.Pointer);
        if (hover) ui.Over(r);
        float radius = RadiusOf(r);
        if (active) c.RoundFill(r, radius, Theme.Accent);
        else if (on) c.RoundFill(r, radius, On);
        else if (hover || lit) c.RoundFill(r, radius, HoverFill);
        var ink = active ? Theme.OnAccent : on ? OnInk : Theme.Text;
        float w = WordWidth(c, icon, label), x = r.X + MathF.Round((r.W - w) / 2);
        if (icon != Icon.None) { Icons.Draw(c, icon, new Vector2(x + 7, r.Center.Y), 14, ink); x += 20; }
        var shadow = c.TextShadow;
        if (on || active) c.TextShadow = default;
        c.Text(x, ui.TextY(r), label, ink);
        c.TextShadow = shadow;
        return ui.Clicked(r);
    }

    public static float WordWidth(UiCanvas c, Icon icon, string label) => (icon != Icon.None ? 20 : 0) + MathF.Ceiling(c.Measure(label));

    /// <summary>A key's name on a small chip ("F2", "Ctrl R", "F1").</summary>
    public static float KeyChip(UiCanvas c, float x, float cy, string key, Color ink, Color fill)
    {
        float w = ChipW(c, key);
        var r = new Rect(x, cy - 8, w, 16);
        c.RoundFill(r, 4, fill);
        var shadow = c.TextShadow;
        c.TextShadow = default;
        c.Text(r.X + 5, r.Y + MathF.Round((r.H - c.LineHeight(TextSize.Small)) / 2), key, ink, TextSize.Small);
        c.TextShadow = shadow;
        return w;
    }

    static void Rule(UiCanvas c, float x, Rect pill, float inset = 14) => c.Fill(new Rect(x, pill.Y + inset, 1, pill.H - 2 * inset), Separator);

    // ---- top left: the scene corner ----

    public enum SceneAction { None, Menu, Scenes, Search, History, Panel }

    string sceneShown, sceneName;

    /// <summary>A scene's name as a person says it: "scenes/Overworld.scene.json" → "Overworld".</summary>
    public static string SceneTitle(string path)
    {
        if (string.IsNullOrEmpty(path)) return "No scene";
        string name = path[(path.LastIndexOf('/') + 1)..];
        int dot = name.IndexOf(".scene", StringComparison.OrdinalIgnoreCase);
        return dot > 0 ? name[..dot] : name;
    }

    /// <summary>The scene corner at the top left, drawn as <paramref name="panel"/> (its header alone, or grown into
    /// the scene panel): the Kettle menu, the open scene's name with a chevron (its list), search, History and the
    /// panel's toggle. Returns what was clicked; <paramref name="head"/> is its header row.</summary>
    public SceneAction SceneCorner(Widgets ui, Rect panel, bool open, bool menuOpen, bool scenesOpen, bool searchOpen, bool historyOpen, out Rect head)
    {
        var c = ui.Canvas;
        if (!ReferenceEquals(sceneShown, k.ActiveScene)) { sceneShown = k.ActiveScene; sceneName = SceneTitle(k.ActiveScene); }
        ui.Panel(panel, CornerRadius);
        head = new Rect(panel.X, panel.Y, panel.W, Head);
        var act = SceneAction.None;
        float y = head.Y + CornerPad + 5, x = head.X + CornerPad + 4;
        // the Kettle menu
        var kettle = new Rect(x, y, 40, Btn);
        ui.Place("kettle menu", kettle);
        bool hover = kettle.Contains(ui.Input.Pointer);
        if (hover) ui.Over(kettle);
        if (hover || menuOpen) c.RoundFill(kettle, BtnRadius, HoverFill);
        Icons.Draw(c, Icon.Kettle, new Vector2(kettle.X + 14, kettle.Center.Y), 15, Theme.Text);
        Icons.Draw(c, Icon.ChevronDown, new Vector2(kettle.X + 30, kettle.Center.Y), 10, Theme.Dim);
        if (ui.Clicked(kettle)) act = SceneAction.Menu;
        // the right end: search, History, the panel's toggle
        float right = head.Right - CornerPad - 5;
        var toggle = new Rect(right - Btn, y, Btn, Btn);
        var clock = new Rect(toggle.X - 2 - Btn, y, Btn, Btn);
        var find = new Rect(clock.X - 2 - Btn, y, Btn, Btn);
        // the scene's name between them
        var name = new Rect(kettle.Right + 4, y, MathF.Max(0, find.X - 4 - kettle.Right - 4), Btn);
        ui.Place("scene selector", name);
        hover = name.Contains(ui.Input.Pointer);
        if (hover || scenesOpen) c.RoundFill(name, BtnRadius, HoverFill);
        if (hover) ui.Over(name);
        var was = c.ClipWithin(name);
        float tx = name.X + 8;
        tx += c.Text(tx, ui.TextY(name), sceneName, Theme.Text) + 6;
        Icons.Draw(c, scenesOpen ? Icon.ChevronUp : Icon.ChevronDown, new Vector2(MathF.Min(tx + 4, name.Right - 8), name.Center.Y), 10, Theme.Dim);
        c.Clip(was);
        if (ui.Clicked(name)) act = SceneAction.Scenes;
        if (IconButton(ui, find, Icon.Search, "search", lit: searchOpen)) act = SceneAction.Search;
        if (IconButton(ui, clock, Icon.Clock, "history", lit: historyOpen)) act = SceneAction.History;
        if (IconButton(ui, toggle, Icon.PanelLeft, "scene panel", lit: open)) act = SceneAction.Panel;
        return act;
    }

    // ---- top right: the session corner, and in Play its compact pill ----

    public enum SessionAction { None, Panel, People, Invite, Pause, Play, Stop, Edit, RunMenu }

    /// <summary>Whether your edits while running are kept (Live edit, Ctrl L): the shell's; off shows a crossed pen in
    /// the run control.</summary>
    public bool Live = true;

    /// <summary>Running (Play) or stopped: the kernel's, no live game counting as stopped.</summary>
    bool Running => k.Live?.Running ?? false;

    // the run's time ("02:14"), made once a second
    int runShown = -1;
    string runText = "00:00";
    string RunTime()
    {
        int secs = (int)(k.Live?.RunSeconds ?? 0);
        if (secs != runShown) { runShown = secs; runText = secs >= 3600 ? $"{secs / 3600}:{secs / 60 % 60:00}:{secs % 60:00}" : $"{secs / 60:00}:{secs % 60:00}"; }
        return runText;
    }

    /// <summary>The session corner at the top right, drawn as <paramref name="panel"/> (its header alone, or grown into
    /// the inspector): the panel's toggle, the people here (an invite circle while you're alone), then (option A of
    /// the fifth round, made lighter in round 6) a blue Play while stopped; while running the joined run control
    /// (Pause · Stop with the run's time · ▾).</summary>
    public SessionAction SessionCorner(Widgets ui, Rect panel, People people, bool open, bool peopleOpen, bool menuOpen, out Rect head)
    {
        var c = ui.Canvas;
        bool paused = k.Live?.Runtime.Paused ?? true;
        ui.Panel(panel, CornerRadius);
        head = new Rect(panel.X, panel.Y, panel.W, Head);
        var act = SessionAction.None;
        float y = head.Y + CornerPad + 5, x = head.X + CornerPad + 4;
        if (IconButton(ui, new Rect(x, y, Btn, Btn), Icon.PanelRight, "session panel", lit: open)) act = SessionAction.Panel;
        x += Btn + 6;
        act = Faces(ui, x, head.Center.Y, people, peopleOpen, act);
        if (Running) RunControl(ui, head.Right - CornerPad - 4, y, menuOpen, ref act);
        else
        {
            // stopped: a blue Play
            float playW = 9 + 12 + 5 + MathF.Ceiling(c.Measure("Play")) + 10;
            var play = new Rect(head.Right - CornerPad - 4 - playW, y, playW, Btn);
            ui.Place("play", play);
            bool hover = play.Contains(ui.Input.Pointer);
            if (hover) ui.Over(play);
            c.RoundFill(play, BtnRadius, hover ? Theme.Accent with { a = 0.85f } : Theme.Accent);
            Icons.Draw(c, Icon.Play, new Vector2(play.X + 9 + 6, play.Center.Y), 10, Theme.OnAccent);
            var shadow = c.TextShadow;
            c.TextShadow = default;
            c.Text(play.X + 9 + 12 + 5, ui.TextY(play), "Play", Theme.OnAccent);
            c.TextShadow = shadow;
            if (ui.Clicked(play)) act = SessionAction.Play;
        }
        return act;
    }

    const float RunSeg = 30, RunMore = 24, CrossedPen = 18;

    /// <summary>The run control while running (round 6), right-aligned to <paramref name="right"/>: one joined blue
    /// control, Pause (Play while paused) · Stop with the run's time (a crossed pen in it while Live edit is off) · ▾
    /// for the run settings. Returns its rect.</summary>
    Rect RunControl(Widgets ui, float right, float y, bool menuOpen, ref SessionAction act)
    {
        var c = ui.Canvas;
        bool paused = k.Live?.Runtime.Paused ?? false;
        float stopW = 9 + 12 + 5 + MathF.Ceiling(c.Measure("00:00")) + (Live ? 0 : CrossedPen) + 10;
        var run = new Rect(right - (RunSeg + stopW + RunMore), y, RunSeg + stopW + RunMore, Btn);
        var pause = new Rect(run.X, y, RunSeg, Btn);
        var stop = new Rect(pause.Right, y, stopW, Btn);
        var more = new Rect(stop.Right, y, RunMore, Btn);
        ui.Place("run", run);
        ui.Place("pause", pause);
        ui.Place("stop", stop);
        ui.Place("run menu", more);
        c.RoundFill(run, BtnRadius, Theme.Accent);
        var lift = new Color(1, 1, 1, 0.16f);
        var at = ui.Input.Pointer;
        var under = pause.Contains(at) ? pause : stop.Contains(at) ? stop : more.Contains(at) ? more : default;
        if (under.W > 0) { ui.Over(under); c.RoundFill(under, BtnRadius, lift); }
        if (menuOpen) c.RoundFill(more, BtnRadius, lift);
        var line = Theme.OnAccent with { a = 0.35f };
        c.Fill(new Rect(stop.X, y + 8, 1, Btn - 16), line);
        c.Fill(new Rect(more.X, y + 8, 1, Btn - 16), line);
        Icons.Draw(c, paused ? Icon.Play : Icon.Pause, pause.Center, 13, Theme.OnAccent);
        Icons.Draw(c, Icon.Stop, new Vector2(stop.X + 9 + 6, stop.Center.Y), 10, Theme.OnAccent);
        var shadow = c.TextShadow;
        c.TextShadow = default;
        float tx = stop.X + 9 + 12 + 5;
        tx += c.Text(tx, ui.TextY(stop), RunTime(), Theme.OnAccent);
        c.TextShadow = shadow;
        if (!Live)
        {
            // Live edit off: a small crossed pen, the only sign
            var pen = new Vector2(stop.Right - 10 - CrossedPen / 2 + 2, stop.Center.Y);
            ui.Place("live off", new Rect(pen.X - 8, pen.Y - 8, 16, 16));
            Icons.Draw(c, Icon.Pencil, pen, 12, Theme.OnAccent);
            c.Line(pen + new Vector2(-7, -7), pen + new Vector2(7, 7), Theme.Accent, 3.5f);
            c.Line(pen + new Vector2(-7, -7), pen + new Vector2(7, 7), Theme.OnAccent, 1.5f);
        }
        Icons.Draw(c, Icon.ChevronDown, more.Center, 12, Theme.OnAccent);
        if (ui.Clicked(pause)) act = SessionAction.Pause;
        if (ui.Clicked(stop)) act = SessionAction.Stop;
        if (ui.Clicked(more)) act = SessionAction.RunMenu;
        return run;
    }

    public enum RunAction { None, Live, PauseOnErrors, Hide, Pause, Stop }

    /// <summary>The run settings under the corner (the run control's ▾): Live edit (Ctrl L) and Pause on errors, each a
    /// switch with a line under it; then Hide the editor F1, Pause F2, Stop Ctrl P.</summary>
    public RunAction RunMenu(Widgets ui, Rect head, bool pauseOnErrors)
    {
        var c = ui.Canvas;
        bool paused = k.Live?.Runtime.Paused ?? false;
        const float w = 300, switchH = 50, rowH = 34;
        var panel = new Rect(head.Right - w, head.Bottom + 10, w, 10 + 2 * switchH + 9 + 3 * rowH + 10);
        ui.Panel(panel, 20);
        ui.Place("run settings", panel);
        var act = RunAction.None;
        float y = panel.Y + 10;
        if (SwitchRow(ui, new Rect(panel.X + 10, y, w - 20, switchH), "live edit", "Live edit", Live ? LiveOnLine : LiveOffLine, "Ctrl L", Live)) act = RunAction.Live;
        y += switchH;
        if (SwitchRow(ui, new Rect(panel.X + 10, y, w - 20, switchH), "pause on errors", "Pause on errors", "An error in the game pauses it", null, pauseOnErrors)) act = RunAction.PauseOnErrors;
        y += switchH + 4;
        c.Fill(new Rect(panel.X + 18, y, w - 36, 1), Separator);
        y += 5;
        if (MenuRow(ui, new Rect(panel.X + 10, y, w - 20, rowH), Icon.PanelRight, "Hide the editor", "F1", "run hide")) act = RunAction.Hide;
        y += rowH;
        if (MenuRow(ui, new Rect(panel.X + 10, y, w - 20, rowH), paused ? Icon.Play : Icon.Pause, paused ? "Resume" : "Pause", "F2", "run pause")) act = RunAction.Pause;
        y += rowH;
        if (MenuRow(ui, new Rect(panel.X + 10, y, w - 20, rowH), Icon.Stop, "Stop", "Ctrl P", "run stop")) act = RunAction.Stop;
        return act;
    }
    const string LiveOnLine = "Your changes are kept in the scene", LiveOffLine = "Changes last until Stop";

    static bool SwitchRow(Widgets ui, Rect r, string id, string label, string line, string key, bool on)
    {
        var c = ui.Canvas;
        var tick = new Rect(r.X + 8, r.Y + 9, 26, 15);
        bool hover = r.Contains(ui.Input.Pointer);
        if (hover) { ui.Over(r); c.RoundFill(r, 12, HoverFill); }
        Switch(ui, tick, id, on);
        ui.Place(id + " row", r);
        c.Text(tick.Right + 10, tick.Center.Y - c.LineHeight() / 2, label, Theme.Text);
        c.Text(tick.Right + 10, tick.Center.Y - c.LineHeight() / 2 + 19, line, Theme.Dim, TextSize.Small);
        if (key != null) KeyChip(c, r.Right - 10 - ChipW(c, key), tick.Center.Y, key, Theme.Text, new Color(1, 1, 1, 0.14f));
        return ui.Clicked(r);
    }

    static bool MenuRow(Widgets ui, Rect r, Icon icon, string label, string key, string id)
    {
        var c = ui.Canvas;
        ui.Place(id, r);
        bool hover = r.Contains(ui.Input.Pointer);
        if (hover) { ui.Over(r); c.RoundFill(r, 10, HoverFill); }
        Icons.Draw(c, icon, new Vector2(r.X + 8 + 13, r.Center.Y), 14, Theme.Text);
        c.Text(r.X + 8 + 26 + 10, ui.TextY(r), label, Theme.Text);
        KeyChip(c, r.Right - 10 - ChipW(c, key), r.Center.Y, key, Theme.Text, new Color(1, 1, 1, 0.14f));
        return ui.Clicked(r);
    }

    /// <summary>The people here as overlapping avatars from <paramref name="x"/> (up to four), then, while you're
    /// alone, a dashed invite circle. Returns People (a face clicked) or Invite.</summary>
    SessionAction Faces(Widgets ui, float x, float cy, People people, bool menuOpen, SessionAction act, bool invite = true)
    {
        var c = ui.Canvas;
        int shown = Math.Min(4, people.All.Count);
        // four faces sit a little smaller, so the corner keeps its gap before Pause
        float r = shown >= 3 ? 10.5f : 12, step = shown >= 3 ? 15 : 17;
        var group = new Rect(x - 2, cy - r - 2, 2 * r + (shown - 1) * step + 4, 2 * r + 4);
        ui.Place("people", group);
        bool hover = group.Contains(ui.Input.Pointer);
        if (hover) ui.Over(group);
        if (menuOpen) c.RoundFill(group.Inset(-3), r + 5, HoverFill);
        // while you're alone, the invite circle tucked under the last face
        var circle = new Rect(group.Right - 9, cy - r, 2 * r, 2 * r);
        bool alone = invite && !people.Shared;
        if (alone)
        {
            ui.Place("invite", circle);
            bool over = circle.Contains(ui.Input.Pointer);
            if (over) ui.Over(circle);
            c.RoundFill(circle, r, new Color(1, 1, 1, over ? 0.3f : 0.2f));
            DashedCircle(c, circle.Center, r - 0.5f, new Color(1, 1, 1, 0.55f));
            Icons.Draw(c, Icon.Plus, circle.Center + new Vector2(2, 0), 11, Theme.Text);
        }
        for (int i = shown - 1; i >= 0; i--)
        {
            var p = people.All[i];
            Avatar(c, new Vector2(x + r + i * step, cy), p, r, ReferenceEquals(p, people.Following));
        }
        if (ui.Clicked(group)) act = SessionAction.People;
        if (alone && ui.Clicked(circle) && !group.Contains(ui.Input.Pointer)) act = SessionAction.Invite;
        return act;
    }

    static void DashedCircle(UiCanvas c, Vector2 centre, float r, Color colour)
    {
        const int dashes = 12;
        for (int i = 0; i < dashes; i++)
        {
            float a0 = i * MathF.Tau / dashes, a1 = a0 + MathF.Tau / dashes * 0.55f;
            c.Line(centre + new Vector2(MathF.Cos(a0), MathF.Sin(a0)) * r, centre + new Vector2(MathF.Cos(a1), MathF.Sin(a1)) * r, colour, 1.2f);
        }
    }

    /// <summary>The editor hidden (round 6): only a small pill at the top right, Pause F2, the blue Stop with the run's
    /// time and Ctrl P, and Editor F1; no avatars. The game owns the mouse and keys, so it's for reading the keys: F1
    /// brings the editor back over the same running frame.</summary>
    public SessionAction PlayPill(Widgets ui, float screenW, float m, out Rect pill)
    {
        var c = ui.Canvas;
        bool running = Running, paused = running && (k.Live?.Runtime.Paused ?? true);
        float pauseW = 8 + 14 + 6 + ChipW(c, "F2") + 8;
        float stopW = 9 + 12 + 5 + MathF.Ceiling(c.Measure(running ? "00:00" : "Play")) + 8 + ChipW(c, "Ctrl P") + 8;
        float editW = 10 + 14 + 6 + MathF.Ceiling(c.Measure("Editor")) + 8 + ChipW(c, "F1") + 8;
        float w = CornerPad + 4 + (running ? pauseW + 6 : 0) + stopW + 6 + editW + CornerPad + 4;
        pill = new Rect(screenW - m - w, m, w, Head);
        ui.Panel(pill, CornerRadius);
        var act = SessionAction.None;
        float cy = pill.Center.Y, x = pill.X + CornerPad + 4, by = pill.Y + CornerPad + 5;
        if (running)
        {
            if (KeyButton(ui, new Rect(x, by, pauseW, Btn), paused ? Icon.Play : Icon.Pause, null, "F2", "pause", new Color(1, 1, 1, 0.2f))) act = SessionAction.Pause;
            x += pauseW + 6;
        }
        // the blue Stop with the run's time (Play while stopped), its key on it
        var stop = new Rect(x, by, stopW, Btn);
        ui.Place(running ? "stop" : "play", stop);
        bool over = stop.Contains(ui.Input.Pointer);
        if (over) ui.Over(stop);
        c.RoundFill(stop, BtnRadius, over ? Theme.Accent with { a = 0.85f } : Theme.Accent);
        Icons.Draw(c, running ? Icon.Stop : Icon.Play, new Vector2(stop.X + 9 + 6, cy), 10, Theme.OnAccent);
        var shadow = c.TextShadow;
        c.TextShadow = default;
        float sx = stop.X + 9 + 12 + 5;
        sx += c.Text(sx, ui.TextY(stop), running ? RunTime() : "Play", Theme.OnAccent) + 8;
        KeyChip(c, sx, cy, "Ctrl P", Theme.OnAccent, new Color(1, 1, 1, 0.2f));
        c.TextShadow = shadow;
        if (ui.Clicked(stop)) act = running ? SessionAction.Stop : SessionAction.Play;
        x += stopW + 6;
        var edit = new Rect(x, by, editW, Btn);
        ui.Place("edit", edit);
        bool hover = edit.Contains(ui.Input.Pointer);
        if (hover) ui.Over(edit);
        c.RoundFill(edit, BtnRadius, hover ? new Color(1, 1, 1, 1) : On);
        Icons.Draw(c, Icon.Pencil, new Vector2(edit.X + 10 + 7, cy), 12, OnInk);
        c.TextShadow = default;
        float ex = edit.X + 10 + 14 + 6;
        ex += c.Text(ex, ui.TextY(edit), "Editor", OnInk) + 8;
        KeyChip(c, ex, cy, "F1", OnInk, new Color(0, 0, 0, 0.12f));
        c.TextShadow = shadow;
        if (ui.Clicked(edit)) act = SessionAction.Edit;
        return act;
    }

    public static float ChipW(UiCanvas c, string key) => MathF.Ceiling(c.Measure(key, TextSize.Small)) + 10;

    /// <summary>An icon (and words) with its key on a chip after it.</summary>
    static bool KeyButton(Widgets ui, Rect r, Icon icon, string label, string key, string id, Color chip)
    {
        ui.Place(id, r);
        var c = ui.Canvas;
        bool hover = r.Contains(ui.Input.Pointer);
        if (hover) { ui.Over(r); c.RoundFill(r, BtnRadius, HoverFill); }
        float x = r.X + 8;
        Icons.Draw(c, icon, new Vector2(x + 7, r.Center.Y), 13, Theme.Text);
        x += 14 + 6;
        if (label != null) x += c.Text(x, ui.TextY(r), label, Theme.Text) + 6;
        KeyChip(c, x, r.Center.Y, key, Theme.Text, chip);
        return ui.Clicked(r);
    }

    // ---- the scene list ----

    readonly List<(string path, string name, bool build)> sceneList = new();
    string sceneFilter = "", sceneListFor;
    int sceneListFiles = -1;

    /// <summary>The scene list under the selector: a filter, the build list, the other scenes, then New scene….
    /// Returns the scene picked, "+new" for a new one, or null.</summary>
    public string SceneMenu(Widgets ui, Rect under)
    {
        var c = ui.Canvas;
        string query = ui.Focused == "scenes filter" ? ui.Draft : sceneFilter;
        int files = k.Workspace?.Files.All.Count() ?? 0;   // only while the menu's open
        if (!ReferenceEquals(query, sceneListFor) || files != sceneListFiles)
        {
            sceneListFor = query; sceneListFiles = files;
            sceneList.Clear();
            var build = k.Project?.Scenes ?? (IReadOnlyList<string>)Array.Empty<string>();
            foreach (var s in build)
                if (Matches(s, query)) sceneList.Add((s, SceneTitle(s), true));
            if (k.Workspace != null)
                foreach (var f in k.Workspace.Files.All.Where(f => f.Type == "scene").OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
                    if (!build.Contains(f.Path) && Matches(f.Path, query)) sceneList.Add((f.Path, SceneTitle(f.Path), false));
        }
        const float rowH = 34, w = 300;
        int builds = 0;
        foreach (var s in sceneList) if (s.build) builds++;
        int others = sceneList.Count - builds;
        float h = 10 + 36 + 8 + (builds > 0 ? 24 + builds * rowH : 0) + (others > 0 ? 24 + others * rowH : 0) + 9 + rowH + 8;
        h = MathF.Min(h, c.Height - under.Y - 12);
        var panel = new Rect(under.X, under.Y, w, h);
        ui.Panel(panel, 20);
        if (ui.TextField(new Rect(panel.X + 10, panel.Y + 10, w - 20, 36), "scenes filter", sceneFilter, out var typed, "Find a scene..."))
            sceneFilter = typed ?? "";
        float y = panel.Y + 10 + 36 + 8;
        string picked = null;
        var was = c.ClipWithin(panel);
        for (int group = 0; group < 2; group++)
        {
            bool wantBuild = group == 0;
            if ((wantBuild ? builds : others) == 0) continue;
            c.Text(panel.X + 16, y + 5, wantBuild ? "IN THE BUILD" : "OTHER SCENES", Theme.Dim);
            y += 24;
            foreach (var s in sceneList)
            {
                if (s.build != wantBuild) continue;
                var row = new Rect(panel.X + 6, y, w - 12, rowH - 2);
                bool open = s.path == k.ActiveScene;
                if (ItemRow(ui, row, Icon.Layers, s.name, open ? "open" : null, "scenes " + s.name, open)) picked = s.path;
                y += rowH;
            }
        }
        c.Fill(new Rect(panel.X + 14, y + 4, w - 28, 1), Separator);
        y += 9;
        if (ItemRow(ui, new Rect(panel.X + 6, y, w - 12, rowH - 2), Icon.Plus, "New scene...", null, "scenes new")) picked = "+new";
        c.Clip(was);
        return picked;
    }

    static bool Matches(string text, string query) => string.IsNullOrEmpty(query) || text.Contains(query, StringComparison.OrdinalIgnoreCase);

    /// <summary>A menu row: icon, words, a dim note on the right; marked with the accent bar while
    /// <paramref name="current"/>.</summary>
    public static bool ItemRow(Widgets ui, Rect r, Icon icon, string label, string note, string id, bool current = false)
    {
        ui.Place(id, r);
        var c = ui.Canvas;
        bool hover = r.Contains(ui.Input.Pointer);
        if (hover) ui.Over(r);
        if (current) { c.RoundFill(r, 10, new Color(1, 1, 1, 0.14f)); c.RoundFill(new Rect(r.X, r.Y + 4, 3, r.H - 8), 1.5f, Theme.Accent); }
        else if (hover) c.RoundFill(r, 10, HoverFill);
        if (icon != Icon.None) Icons.Draw(c, icon, new Vector2(r.X + 18, r.Center.Y), 15, Theme.Text);
        c.Text(r.X + (icon != Icon.None ? 36 : 12), ui.TextY(r), label, Theme.Text);
        if (note != null) c.Text(r.Right - 10 - c.Measure(note), ui.TextY(r), note, Theme.Dim);
        return ui.Clicked(r);
    }

    // ---- search (Ctrl K): objects in this scene, assets, things to do ----

    readonly List<Found> found = new();
    string foundFor;
    int foundTimeline = -1;
    string search = "";
    public int SearchPick;
    /// <summary>What the search shows now (checks read it).</summary>
    public IReadOnlyList<Found> Results => found;

    /// <summary>The search panel under the selector. Typing narrows it; Up and Down move the pick; Enter (or a click)
    /// returns a result, or runs the words as a command when nothing matches. <paramref name="actions"/> are the
    /// shell's own things to do (label, then a command line or a '!' action).</summary>
    public Found? Search(Widgets ui, Rect under, ReadOnlySpan<(string label, string line, Icon icon)> actions)
    {
        var c = ui.Canvas;
        string query = ui.Focused == "search field" ? ui.Draft : search;
        if (!ReferenceEquals(query, foundFor) || k.History.Timeline.Count != foundTimeline)
        {
            foundFor = query; foundTimeline = k.History.Timeline.Count;
            Find(query, actions);
            SearchPick = 0;
        }
        var input = ui.Input;
        if (found.Count > 0)
        {
            if (input.Key(ShellKeys.Down)) SearchPick = (SearchPick + 1) % found.Count;
            if (input.Key(ShellKeys.Up)) SearchPick = (SearchPick + found.Count - 1) % found.Count;
        }
        const float rowH = 34, w = 440;
        int groups = 0;
        for (int i = 0; i < found.Count; i++) if (i == 0 || found[i].Kind != found[i - 1].Kind) groups++;
        float h = 10 + 38 + 6 + groups * 24 + found.Count * rowH + (found.Count == 0 ? 30 : 0) + 8;
        h = MathF.Min(h, c.Height - under.Y - 12);
        var panel = new Rect(under.X, under.Y, w, h);
        ui.Panel(panel, 20);
        bool enter = input.Key(ShellKeys.Enter) && ui.Focused == "search field";
        if (ui.TextField(new Rect(panel.X + 10, panel.Y + 10, w - 20, 38), "search field", search, out var typed, "Search objects, assets and commands..."))
            search = typed ?? "";
        else if (typed != null) search = typed;
        float y = panel.Y + 10 + 38 + 6;
        Found? picked = null;
        var was = c.ClipWithin(panel);
        if (found.Count == 0)
            c.Text(panel.X + 16, y + 6, query.Length == 0 ? "Type to search" : "Nothing found", Theme.Dim);
        for (int i = 0; i < found.Count; i++)
        {
            var f = found[i];
            if (i == 0 || f.Kind != found[i - 1].Kind)
            {
                c.Text(panel.X + 16, y + 5, f.Kind switch { FoundKind.Object => "OBJECTS IN THIS SCENE", FoundKind.Asset => "ASSETS", _ => "DO" }, Theme.Dim);
                y += 24;
            }
            var row = new Rect(panel.X + 6, y, w - 12, rowH - 2);
            if (ItemRow(ui, row, f.Icon, f.Label, f.Detail, SearchIds(i), i == SearchPick)) picked = f;
            y += rowH;
        }
        c.Clip(was);
        if (enter && picked == null)
        {
            if (found.Count > 0) picked = found[Math.Clamp(SearchPick, 0, found.Count - 1)];
            else if (query.Trim().Length > 0) picked = new Found { Kind = FoundKind.Do, Label = query, Target = query };
        }
        if (picked != null) { search = ""; ui.Unfocus(); }
        return picked;
    }

    static readonly string[] searchIds = Enumerable.Range(0, 32).Select(i => "found " + i).ToArray();
    static string SearchIds(int i) => i < searchIds.Length ? searchIds[i] : "found " + i;

    /// <summary>Opens the search with the keyboard in its field.</summary>
    public void OpenSearch(Widgets ui) { search = ""; foundFor = null; ui.Focus("search field"); }

    void Find(string query, ReadOnlySpan<(string label, string line, Icon icon)> actions)
    {
        found.Clear();
        string q = query.Trim();
        if (q.Length > 0 && k.ActiveScene != null)
        {
            int n = 0;
            foreach (var o in k.Scene.DepthFirst())
            {
                if (!o.Name.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
                string where = o.Parent.IsNone ? SceneTitle(k.ActiveScene) : k.Scene.Get(o.Parent).Name;
                found.Add(new Found { Kind = FoundKind.Object, Label = o.Name, Detail = where, Object = o.Id, Icon = Icon.Cube });
                if (++n == 5) break;
            }
        }
        if (q.Length > 0 && k.Workspace != null)
        {
            int n = 0;
            foreach (var f in k.Workspace.Files.All)
            {
                if (!f.Path.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
                int slash = f.Path.LastIndexOf('/');
                found.Add(new Found { Kind = FoundKind.Asset, Label = f.Path[(slash + 1)..], Detail = f.Type, Target = f.Path, Icon = f.Type == "scene" ? Icon.Layers : Icon.Project });
                if (++n == 5) break;
            }
        }
        int done = 0;
        foreach (var a in actions)
        {
            if (q.Length > 0 && !a.label.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
            found.Add(new Found { Kind = FoundKind.Do, Label = a.label, Target = a.line, Icon = a.icon });
            if (++done == (q.Length == 0 ? 6 : 5)) break;
        }
        // words that look like a command run as one
        if (q.Length > 0 && q.Contains(' '))
            found.Add(new Found { Kind = FoundKind.Do, Label = "Run: " + q, Target = q, Icon = Icon.ChevronRight });
    }

    // ---- bottom centre: the tool pill ----

    int badgeOf;
    string badgeText;

    /// <summary>The tool pill, centred with its bottom at <paramref name="bottom"/>: Library, then the tools (the one
    /// in use in the highlight), then, while something is selected, the selection's (Local/World, Snap), then the ones
    /// always there (the console, with its red count of <paramref name="errors"/>), then ▾ (Tools in the pill).
    /// Returns the id clicked ("library", a tool's id, or "more").</summary>
    public string ToolPill(Widgets ui, float screenW, float bottom, PillTools.Tool[] tools, string current,
                           PillTools.Tool[] selectionTools, bool local, bool snap, bool menuOpen, bool libraryOpen, out Rect pill,
                           PillTools.Tool[] alwaysTools = null, int errors = 0, bool consoleOpen = false,
                           Func<string, string> words = null, Func<string, bool> lit = null)
    {
        var c = ui.Canvas;
        float libraryW = WordWidth(c, Icon.Library, "Library") + 24;
        float localW = WordWidth(c, Icon.Globe, local ? "Local" : "World") + 24;
        // a tool with a word (Camera speed's "6 m/s") is as wide as it; the rest are square
        float Width(PillTools.Tool t) => words?.Invoke(t.Id) is { } word ? WordWidth(c, t.Icon, word) + 24 : ToolBtn;
        float toolsW = 0, transformW = 0;
        int overflow = 0;
        foreach (var t in tools)
        {
            float tw = Width(t) + 2;
            toolsW += tw;
            if (t.Group == PillTools.Group.Transform) transformW += tw; else overflow++;
        }
        float lead = BarPad + libraryW + 6 + 1 + 6;
        float tail = 0;
        for (int i = 0; i < selectionTools.Length; i++) tail += (selectionTools[i].Id == "local" ? localW : ToolBtn) + 2;
        if (selectionTools.Length > 0) tail += 6 + 1 + 6 - 2;
        alwaysTools ??= Array.Empty<PillTools.Tool>();
        if (alwaysTools.Length > 0) tail += 4 + 7 + alwaysTools.Length * (ToolBtn + 2);
        tail += 6 + 1 + 6 + 30 + BarPad;
        float w = lead + toolsW - 2 + tail;
        // past the maximum width, the tools after Transform's (View, From this game) go to a second row above
        bool twoRows = w > PillMaxW && overflow > 0;
        float rowTwoW = 0;
        if (twoRows)
        {
            foreach (var t in tools) if (t.Group != PillTools.Group.Transform) rowTwoW += Width(t) + 2;
            w = MathF.Max(lead + transformW - 2 + tail, lead + rowTwoW - 2 + BarPad);
        }
        float h = twoRows ? Bar + ToolBtn + 2 : Bar;
        pill = new Rect(MathF.Round((screenW - w) / 2), bottom - h, w, h);
        ui.Panel(pill, BarRadius);
        var row = new Rect(pill.X, pill.Bottom - Bar, pill.W, Bar);   // the first row (the rules' height)
        string clicked = null;
        float x = pill.X + BarPad, y = row.Y + BarPad;
        if (WordButton(ui, new Rect(x, y, libraryW, ToolBtn), Icon.Library, "Library", "library", active: libraryOpen)) clicked = "library";
        x += libraryW + 6; Rule(c, x, row); x += 7;
        float x2 = x, y2 = pill.Y + BarPad;
        foreach (var t in tools)
        {
            bool second = twoRows && t.Group != PillTools.Group.Transform;
            float tw = Width(t);
            var r = new Rect(second ? x2 : x, second ? y2 : y, tw, ToolBtn);
            bool on = t.Id == current, glow = lit?.Invoke(t.Id) ?? false;
            if (tw > ToolBtn ? WordButton(ui, r, t.Icon, words(t.Id), t.WidgetId, lit: glow, active: on)
                             : IconButton(ui, r, t.Icon, t.WidgetId, lit: glow, active: on)) clicked = t.Id;
            if (second) x2 += tw + 2; else x += tw + 2;
        }
        if (selectionTools.Length > 0)
        {
            x += 4; Rule(c, x, row); x += 7;
            foreach (var t in selectionTools)
            {
                if (t.Id == "local")
                {
                    if (WordButton(ui, new Rect(x, y, localW, ToolBtn), Icon.Globe, local ? "Local" : "World", t.WidgetId)) clicked = t.Id;
                    x += localW + 2;
                }
                else
                {
                    if (IconButton(ui, new Rect(x, y, ToolBtn, ToolBtn), t.Icon, t.WidgetId, lit: t.Id == "snap" && snap)) clicked = t.Id;
                    x += ToolBtn + 2;
                }
            }
        }
        if (alwaysTools.Length > 0)
        {
            x += 4; Rule(c, x, row); x += 7;
            foreach (var t in alwaysTools)
            {
                var b = new Rect(x, y, ToolBtn, ToolBtn);
                bool console = t.Id == "console";
                if (IconButton(ui, b, t.Icon, t.WidgetId, active: console && consoleOpen)) clicked = t.Id;
                // the console's red count of errors since the last look
                if (console && errors > 0)
                {
                    if (badgeOf != errors) { badgeOf = errors; badgeText = errors > 99 ? "99+" : errors.ToString(System.Globalization.CultureInfo.InvariantCulture); }
                    string n = badgeText;
                    float bw = MathF.Max(16, MathF.Ceiling(c.Measure(n, TextSize.Small)) + 8);
                    var badge = new Rect(b.Right - bw + 5, b.Y - 3, bw, 16);
                    c.RoundFill(badge, 8, Theme.Error);
                    c.Text(badge.X + MathF.Round((bw - c.Measure(n, TextSize.Small)) / 2), ui.TextY(badge, TextSize.Small), n, Color.white, TextSize.Small);
                }
                x += ToolBtn + 2;
            }
        }
        x += 4; Rule(c, x, row); x += 7;
        if (IconButton(ui, new Rect(x, y, 30, ToolBtn), menuOpen ? Icon.ChevronUp : Icon.ChevronDown, "tool more", lit: menuOpen)) clicked = "more";
        return clicked;
    }

    /// <summary>A section's title inside a panel ("Scenes", "Hierarchy", "Transform"), with an optional + at its
    /// right. Returns true when the + is clicked.</summary>
    public static bool Section(Widgets ui, Rect row, string title, string plusId = null, bool plusLit = false)
    {
        var c = ui.Canvas;
        c.Text(row.X + 10, ui.TextY(row), title, Theme.Text);
        return plusId != null && IconButton(ui, new Rect(row.Right - 4 - 26, row.Center.Y - 13, 26, 26), Icon.Plus, plusId, lit: plusLit);
    }
}
