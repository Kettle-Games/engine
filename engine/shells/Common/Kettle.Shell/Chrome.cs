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
    // EditorSpec §3: every pill is 40 high (the run pill's two rows 83), padding 5 on every side, its buttons 30 high;
    // a filled button at either end of a pill is rounded 11 (the pill's 16 less its padding). The sizes live here only.
    /// <summary>A corner: 256 wide, its one-line header 40 high (30 of buttons and 5 round them), rounded 16.</summary>
    public const float Corner = 256, Head = 40, CornerPad = 5, CornerRadius = 16, Btn = 30, BtnRadius = 9, EndRadius = 11;
    /// <summary>The tool pill: 40 high, its buttons 30 square (rounded 9) with 5 round them.</summary>
    public const float Bar = 40, ToolBtn = 30, BarPad = 5, BarRadius = 16;
    /// <summary>The run pill (§4.2): 232 wide, two rows (the run; Editor | Game) with a rule between, 83 high.</summary>
    public const float RunW = 232, RunH = 83;
    /// <summary>The tool pill's widest; past it, tools go to a second row.</summary>
    public const float PillMaxW = 720;
    /// <summary>The tool pill's camera button (camera 17 + chevron 11, padding 0 6 0 8).</summary>
    public const float CameraBtnW = 8 + 17 + 4 + 11 + 6;
    /// <summary>Where the camera button was drawn this frame (its list opens above it), and whether its list is open.</summary>
    public Rect CameraButton;
    public bool CameraOpen;
    /// <summary>A pressed (on) control: nearly white, with dark ink.</summary>
    public static readonly Color On = new(1, 1, 1, 0.92f);
    public static readonly Color OnInk = new(0x1d / 255f, 0x26 / 255f, 0x23 / 255f, 1);
    public static readonly Color Separator = new(1, 1, 1, 0.28f);
    public static Color HoverFill => new(1, 1, 1, 0.12f);

    static float RadiusOf(Rect r) => r.H >= 36 ? EndRadius : BtnRadius;
    /// <summary>A pressed toggle or the current choice (an open panel, Editor or Game): a soft white fill.</summary>
    public static readonly Color ControlOn = new(1, 1, 1, 0.2f);

    /// <summary>A twisty: a small filled triangle, ▾ open or ▸ folded (EditorSpec 4.1: "▸/▾ at 10 px"), centred on
    /// <paramref name="at"/>.</summary>
    public static void Twisty(UiCanvas c, Vector2 at, bool open, Color color)
    {
        at = new Vector2(MathF.Round(at.X), MathF.Round(at.Y));
        if (open) c.FillQuad(at + new Vector2(-4, -2.5f), at + new Vector2(4, -2.5f), at + new Vector2(0, 3), at + new Vector2(0, 3), color);
        else c.FillQuad(at + new Vector2(-2.5f, -4), at + new Vector2(3, 0), at + new Vector2(3, 0), at + new Vector2(-2.5f, 4), color);
    }

    /// <summary>A square icon button: the highlight (blue, white ink) while <paramref name="active"/>, white with dark
    /// ink while <paramref name="on"/>, a faint fill under the pointer or while <paramref name="lit"/> (its menu or
    /// panel is open).</summary>
    public static bool IconButton(Widgets ui, Rect r, Icon icon, string id, bool on = false, bool lit = false, bool active = false,
                                  float radius = 0, float iconSize = 0)
    {
        ui.Place(id, r);
        var c = ui.Canvas;
        bool hover = r.Contains(ui.Input.Pointer);
        if (hover) ui.Over(r);
        if (radius <= 0) radius = RadiusOf(r);
        if (active) c.RoundFill(r, radius, Theme.Accent);
        else if (on) c.RoundFill(r, radius, On);
        else if (lit) c.RoundFill(r, radius, hover ? new Color(1, 1, 1, 0.26f) : ControlOn);
        else if (hover) c.RoundFill(r, radius, HoverFill);
        Icons.Draw(c, icon, r.Center, iconSize > 0 ? iconSize : r.H >= 36 ? 17 : 15, active ? Theme.OnAccent : on ? OnInk : Theme.Text);
        return ui.Clicked(r);
    }

    /// <summary>A button with an icon and words (Library, Local), the same states as <see cref="IconButton"/>.</summary>
    public static bool WordButton(Widgets ui, Rect r, Icon icon, string label, string id, bool on = false, bool lit = false, bool active = false,
                                  float radius = 0)
    {
        ui.Place(id, r);
        var c = ui.Canvas;
        bool hover = r.Contains(ui.Input.Pointer);
        if (hover) ui.Over(r);
        if (radius <= 0) radius = RadiusOf(r);
        if (active) c.RoundFill(r, radius, Theme.Accent);
        else if (on) c.RoundFill(r, radius, On);
        else if (lit) c.RoundFill(r, radius, hover ? new Color(1, 1, 1, 0.26f) : ControlOn);
        else if (hover) c.RoundFill(r, radius, HoverFill);
        var ink = active ? Theme.OnAccent : on ? OnInk : Theme.Text;
        float w = WordWidth(c, icon, label), x = r.X + MathF.Round((r.W - w) / 2);
        if (icon != Icon.None) { Icons.Draw(c, icon, new Vector2(x + 7, r.Center.Y), 14, ink); x += 20; }
        var shadow = c.TextShadow;
        if (on || active) c.TextShadow = default;
        c.Text(x, ui.TextY(r, TextSize.Bold), label, ink, TextSize.Bold);   // 12/600 (Library, Local, Terrain): our nearest is the bold face
        c.TextShadow = shadow;
        return ui.Clicked(r);
    }

    public static float WordWidth(UiCanvas c, Icon icon, string label) => (icon != Icon.None ? 20 : 0) + MathF.Ceiling(c.Measure(label, TextSize.Bold));

    /// <summary>A key's name on a small chip ("F2", "Ctrl R", "F1").</summary>
    public static float KeyChip(UiCanvas c, float x, float cy, string key, Color ink, Color fill)
    {
        float w = ChipW(c, key);
        var r = new Rect(x, cy - 8, w, 16);
        c.RoundFill(r, 5, fill);
        var shadow = c.TextShadow;
        c.TextShadow = default;
        c.Text(r.X + 5, r.Y + MathF.Round((r.H - c.LineHeight(TextSize.Mono)) / 2), key, ink, TextSize.Mono);
        c.TextShadow = shadow;
        return w;
    }

    static void Rule(UiCanvas c, float x, Rect pill, float inset = 14) => c.Fill(new Rect(x, pill.Y + inset, 1, pill.H - 2 * inset), Separator);

    // ---- top left: the scene corner ----

    public enum SceneAction { None, Menu, Scenes, Panel }

    /// <summary>A scene's name as a person says it: "scenes/Overworld.scene.json" → "Overworld".</summary>
    public static string SceneTitle(string path)
    {
        if (string.IsNullOrEmpty(path)) return "No scene";
        string name = path[(path.LastIndexOf('/') + 1)..];
        int dot = name.IndexOf(".scene", StringComparison.OrdinalIgnoreCase);
        return dot > 0 ? name[..dot] : name;
    }

    /// <summary>The scene corner at the top left (EditorSpec 4.1), drawn as <paramref name="panel"/> (its header alone,
    /// or grown into the scene panel): the Kettle menu, Scenes ▾ (the Scenes window) and the panel's toggle. Returns
    /// what was clicked; <paramref name="head"/> is its header row.</summary>
    public SceneAction SceneCorner(Widgets ui, Rect panel, bool open, bool menuOpen, bool scenesOpen, out Rect head)
    {
        var c = ui.Canvas;
        ui.Panel(panel, CornerRadius);
        head = new Rect(panel.X, panel.Y, panel.W, Head);
        var act = SceneAction.None;
        float y = head.Y + CornerPad, x = head.X + CornerPad;
        // the Kettle menu
        var kettle = new Rect(x, y, 40, Btn);
        ui.Place("kettle menu", kettle);
        bool hover = kettle.Contains(ui.Input.Pointer);
        if (hover) ui.Over(kettle);
        if (menuOpen) c.RoundFill(kettle, EndRadius, ControlOn);
        else if (hover) c.RoundFill(kettle, EndRadius, HoverFill);
        Icons.Draw(c, Icon.Kettle, new Vector2(kettle.X + 6 + 9, kettle.Center.Y), 18, Theme.Text);
        Icons.Draw(c, Icon.ChevronDown, new Vector2(kettle.X + 6 + 18 + 4 + 5.5f, kettle.Center.Y), 11, Theme.Dim);
        if (hover) Tip(kettle, "Kettle menu");
        if (ui.Clicked(kettle)) act = SceneAction.Menu;
        // the panel's toggle at the right end
        var toggle = new Rect(head.Right - CornerPad - Btn, y, Btn, Btn);
        // Scenes ▾ between them
        var name = new Rect(kettle.Right + 2, y, MathF.Max(0, toggle.X - 2 - kettle.Right - 2), Btn);
        ui.Place("scene selector", name);
        hover = name.Contains(ui.Input.Pointer);
        if (hover && !scenesOpen) c.RoundFill(name, BtnRadius, HoverFill);
        if (hover) ui.Over(name);
        float tx = name.X + 8;
        tx += c.Text(tx, ui.TextY(name), "Scenes", Theme.Text, TextSize.Bold) + 6;   // 700
        Icons.Draw(c, Icon.ChevronDown, new Vector2(tx + 5.5f, name.Center.Y), 11, Theme.Text);
        if (ui.Clicked(name)) act = SceneAction.Scenes;
        if (IconButton(ui, toggle, Icon.PanelLeft, "scene panel", lit: open, radius: EndRadius, iconSize: 16)) act = SceneAction.Panel;
        if (toggle.Contains(ui.Input.Pointer)) Tip(toggle, "Scene panel", "H");
        Key(toggle, "H");
        return act;
    }

    // ---- top right: the people corner; top centre: the run pill ----

    public enum SessionAction { None, Panel, People, Invite, Pause, Play, Stop, Step, Editor, Game, History, Share }

    /// <summary>Running (Play) or stopped: the kernel's, no live game counting as stopped.</summary>
    bool Running => k.Live?.Running ?? false;

    // the run's time ("02:14"), written into one buffer once a second (a new string each second would be garbage)
    int runShown = -1, runLength;
    readonly char[] runText = new char[16];
    ReadOnlySpan<char> RunTime()
    {
        int secs = (int)(k.Live?.RunSeconds ?? 0);
        if (secs != runShown)
        {
            runShown = secs;
            // by hand: number formatting into a span still allocates now and then
            int n = 0, hours = Math.Min(secs / 3600, 9999);
            if (hours > 0)
            {
                if (hours >= 1000) runText[n++] = (char)('0' + hours / 1000);
                if (hours >= 100) runText[n++] = (char)('0' + hours / 100 % 10);
                if (hours >= 10) runText[n++] = (char)('0' + hours / 10 % 10);
                runText[n++] = (char)('0' + hours % 10);
                runText[n++] = ':';
            }
            int mins = secs / 60 % 60, sec = secs % 60;
            runText[n++] = (char)('0' + mins / 10);
            runText[n++] = (char)('0' + mins % 10);
            runText[n++] = ':';
            runText[n++] = (char)('0' + sec / 10);
            runText[n++] = (char)('0' + sec % 10);
            runLength = n;
        }
        return runText.AsSpan(0, runLength);
    }

    /// <summary>The people corner at the top right (EditorSpec 4.3b), drawn as <paramref name="panel"/> (its header
    /// alone, or grown into the inspector): the inspector's toggle, the people here (an invite circle while you're
    /// alone), then History and Share at the right end.</summary>
    public SessionAction SessionCorner(Widgets ui, Rect panel, People people, bool open, bool peopleOpen, bool historyOpen, out Rect head)
    {
        var c = ui.Canvas;
        ui.Panel(panel, CornerRadius);
        head = new Rect(panel.X, panel.Y, panel.W, Head);
        var act = SessionAction.None;
        float y = head.Y + CornerPad, x = head.X + CornerPad;
        var toggle = new Rect(x, y, Btn, Btn);
        if (IconButton(ui, toggle, Icon.PanelRight, "session panel", lit: open, radius: EndRadius, iconSize: 16)) act = SessionAction.Panel;
        if (toggle.Contains(ui.Input.Pointer)) Tip(toggle, "Inspector", "I");
        Key(toggle, "I");
        x += Btn + 6;
        act = Faces(ui, x, head.Center.Y, people, peopleOpen, act);
        // Share: a plain filled button at the corner's end; History before it
        float shareW = 11 + MathF.Ceiling(c.Measure("Share")) + 11;
        var share = new Rect(head.Right - CornerPad - shareW, y, shareW, Btn);
        ui.Place("share", share);
        bool over = share.Contains(ui.Input.Pointer);
        if (over) { ui.Over(share); Tip(share, "Share and invite"); }
        c.RoundFill(share, BtnRadius, new Color(1, 1, 1, over ? 0.2f : 0.14f));
        c.Text(share.X + 11, ui.TextY(share), "Share", Theme.Text);
        if (ui.Clicked(share)) act = SessionAction.Share;
        var clock = new Rect(share.X - 2 - Btn, y, Btn, Btn);
        if (IconButton(ui, clock, Icon.History, "history", lit: historyOpen)) act = SessionAction.History;
        if (clock.Contains(ui.Input.Pointer)) Tip(clock, "History");
        return act;
    }

    const string PlayTip = "Play", StopTip = "Stop", PauseTip = "Pause", ResumeTip = "Resume", StepTip = "Step one frame",
                 StartsPausedTip = "Starts paused · Step to advance a frame",
                 EditorTip = "Editor · the free camera, your keys and the panels", GameTip = "Game view · the game takes the camera and your keys";

    /// <summary>The run pill (EditorSpec 4.2), centred at the top, 232 × 83. Row 1, three equal buttons: Pause (it
    /// works before Play too: the run starts paused), Play (Stop and the run's time while running), Step. A rule, then
    /// row 2, the choice Editor | Game (<paramref name="game"/>): in Game only this pill shows.</summary>
    public SessionAction RunPill(Widgets ui, float screenW, float m, bool game, out Rect pill)
    {
        var c = ui.Canvas;
        bool running = Running, paused = k.Live?.Paused ?? false;
        pill = new Rect(MathF.Round((screenW - RunW) / 2), m, RunW, RunH);
        ui.Panel(pill, BarRadius);
        ui.Place("run", pill);
        var act = SessionAction.None;
        float inner = RunW - 2 * BarPad, third = (inner - 2 * 2) / 3, half = (inner - 2) / 2;
        float x = pill.X + BarPad, y = pill.Y + BarPad;
        var pause = new Rect(x, y, third, Btn);
        var main = new Rect(x + third + 2, y, third, Btn);
        var step = new Rect(x + 2 * (third + 2), y, third, Btn);
        // tooltips sit under the pill (top 101)
        float pillBottom = pill.Bottom;
        Rect Under(Rect r) => new(r.X, r.Y, r.W, pillBottom - 2 - r.Y);

        // Pause: pressed (the soft fill) while paused, or before Play while the next run starts paused
        ui.Place("pause", pause);
        bool over = pause.Contains(ui.Input.Pointer);
        if (over) ui.Over(pause);
        if (paused) c.RoundFill(pause, EndRadius, over ? new Color(1, 1, 1, 0.26f) : ControlOn);
        else if (over) c.RoundFill(pause, EndRadius, HoverFill);
        Icons.Draw(c, Icon.Pause, pause.Center, 14, Theme.Text);
        // the long "starts paused" tip is centred under the whole pill (R10StartPaused)
        if (over) Tip(Under(!running && paused ? new Rect(pill.X, pause.Y, pill.W, pause.H) : pause),
                      running ? (paused ? ResumeTip : PauseTip) : paused ? StartsPausedTip : PauseTip, "F2");
        if (ui.Clicked(pause)) act = SessionAction.Pause;
        Key(pause, "F2");

        // Play / Stop: the one blue part; the same width either way
        ui.Place(running ? "stop" : "play", main);
        over = main.Contains(ui.Input.Pointer);
        if (over) ui.Over(main);
        c.RoundFill(main, BtnRadius, Theme.Accent);
        if (over) c.RoundFill(main, BtnRadius, new Color(1, 1, 1, 0.16f));
        var shadow = c.TextShadow;
        c.TextShadow = default;
        ReadOnlySpan<char> word = running ? RunTime() : "Play";
        float ww = MathF.Ceiling(c.Measure(word)), cw = (running ? 11 : 14) + 7 + ww, cx = MathF.Round(main.Center.X - cw / 2);
        if (running) c.RoundFill(new Rect(cx, main.Center.Y - 5.5f, 11, 11), 2.5f, Theme.OnAccent);
        else Icons.Draw(c, Icon.Play, new Vector2(cx + 7, main.Center.Y), 14, Theme.OnAccent);
        c.Text(cx + (running ? 11 : 14) + 7, ui.TextY(main), word, Theme.OnAccent);
        c.TextShadow = shadow;
        if (over) Tip(Under(main), running ? StopTip : PlayTip, "Ctrl P");
        if (ui.Clicked(main)) act = running ? SessionAction.Stop : SessionAction.Play;
        Key(main, "Ctrl P");

        if (IconButton(ui, step, Icon.Step, "step", radius: EndRadius, iconSize: 14)) act = SessionAction.Step;
        if (step.Contains(ui.Input.Pointer)) Tip(Under(step), StepTip, "F3");
        Key(step, "F3");

        // the rule, then Editor | Game
        c.Fill(new Rect(pill.X + BarPad, y + Btn + 6, inner, 1), Separator with { a = 0.16f });
        float y2 = y + Btn + 6 + 1 + 6;
        var editor = new Rect(x, y2, half, Btn);
        var gameR = new Rect(x + half + 2, y2, half, Btn);
        if (Choice(ui, editor, Icon.EditorView, "Editor", "editor", !game)) act = SessionAction.Editor;
        if (editor.Contains(ui.Input.Pointer)) Tip(Under(editor), EditorTip, "F4");
        if (Choice(ui, gameR, Icon.GameView, "Game", "game", game)) act = SessionAction.Game;
        if (gameR.Contains(ui.Input.Pointer)) Tip(Under(gameR), GameTip, "F4");
        // a choice shows its key only on the option the key switches to
        Key(game ? editor : gameR, "F4");
        return act;
    }

    /// <summary>One option of a choice (Editor | Game; Place | Erase; EditorSpec 4.2): the current one on the soft
    /// fill, the other plain. Returns true when clicked.</summary>
    public static bool Choice(Widgets ui, Rect r, Icon icon, string label, string id, bool current)
    {
        var c = ui.Canvas;
        ui.Place(id, r);
        bool hover = r.Contains(ui.Input.Pointer);
        if (hover) ui.Over(r);
        if (current) c.RoundFill(r, EndRadius, ControlOn);
        else if (hover) c.RoundFill(r, EndRadius, new Color(1, 1, 1, 0.14f));
        float w = 14 + 6 + MathF.Ceiling(c.Measure(label, TextSize.Bold)), x = MathF.Round(r.Center.X - w / 2);   // 12/600: our nearest is the bold face
        Icons.Draw(c, icon, new Vector2(x + 7, r.Center.Y), 14, Theme.Text);
        c.Text(x + 20, ui.TextY(r, TextSize.Bold), label, Theme.Text, TextSize.Bold);
        return ui.Clicked(r);
    }

    // ---- keys on the controls (EditorSpec 4.3): only while Alt is held, a badge on each control's bottom-right ----

    /// <summary>Set by the shell while Alt has been held 0.4 s: every control with a key shows its badge.</summary>
    public bool ShowKeys;

    readonly Rect[] keyAt = new Rect[48];
    readonly string[] keyName = new string[48];
    int keys;

    /// <summary>Asks for <paramref name="key"/>'s badge on <paramref name="control"/> (drawn last, while Alt is held).</summary>
    public void Key(Rect control, string key)
    {
        if (!ShowKeys || keys >= keyAt.Length || control.W <= 0) return;
        keyAt[keys] = control; keyName[keys] = key; keys++;
    }

    void DrawKeys(Widgets ui)
    {
        var c = ui.Canvas;
        var shadow = c.TextShadow;
        c.TextShadow = default;
        for (int i = 0; i < keys; i++)
        {
            var r = keyAt[i];
            float w = MathF.Ceiling(c.Measure(keyName[i], TextSize.Mono)) + 8;
            var b = new Rect(r.Right + 3 - w, r.Bottom + 5 - 14, w, 14);
            c.RoundFill(new Rect(b.X, b.Y + 1, b.W, b.H), 4, new Color(0, 0, 0, 0.3f));
            c.RoundFill(b, 4, new Color(22 / 255f, 28 / 255f, 26 / 255f, 0.94f));
            c.Text(b.X + 4, b.Y + MathF.Round((b.H - c.LineHeight(TextSize.Mono)) / 2), keyName[i], Color.white, TextSize.Mono);
        }
        c.TextShadow = shadow;
        keys = 0;
    }

    // ---- tooltips (EditorSpec 4.3): keys are never printed on buttons; hovering one shows its name and key under it ----

    Rect tipUnder;
    string tipText, tipKey, tipShown;

    /// <summary>Asks for a tooltip under <paramref name="r"/> this frame (drawn last, by <see cref="DrawTip"/>).</summary>
    public void Tip(Rect r, string text, string key = null) { tipUnder = r; tipText = text; tipKey = key; }

    /// <summary>Draws this frame's tooltip, if one was asked for, over everything else; then forgets it.</summary>
    public void DrawTip(Widgets ui, float screenW)
    {
        DrawKeys(ui);
        tipShown = tipText;
        if (tipText == null) return;
        var c = ui.Canvas;
        float w = 10 + MathF.Ceiling(c.Measure(tipText)) + (tipKey != null ? 8 + ChipW(c, tipKey) : 0) + 6;
        float x = MathF.Max(4, MathF.Min(tipUnder.Center.X - w / 2, screenW - 4 - w));
        var r = new Rect(x, tipUnder.Bottom + 8, w, 28);
        ui.Panel(r, 9);
        ui.Place("tooltip", r);
        c.Text(r.X + 10, ui.TextY(r), tipText, Theme.Text);
        if (tipKey != null) KeyChip(c, r.Right - 6 - ChipW(c, tipKey), r.Center.Y, tipKey, Theme.Text, new Color(1, 1, 1, 0.2f));
        tipText = null; tipKey = null;
    }

    /// <summary>Drops what a frame that never ended had asked for.</summary>
    public void Forget() { tipText = tipKey = null; keys = 0; }

    /// <summary>The tooltip drawn last frame (checks read it), or null.</summary>
    public string TipShown => tipShown;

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
            Icons.Draw(c, Icon.Add, circle.Center + new Vector2(2, 0), 11, Theme.Text);
        }
        for (int i = shown - 1; i >= 0; i--)
        {
            var p = people.All[i];
            Avatar(c, new Vector2(x + r + i * step, cy), p, r, ReferenceEquals(p, people.Following));
        }
        if (hover) Tip(group, "People and sharing");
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

    public static float ChipW(UiCanvas c, string key) => MathF.Ceiling(c.Measure(key, TextSize.Mono)) + 10;   // EditorSpec 4.3: mono, padding 0 5

    // ---- the Scenes window (EditorSpec 4.1, R10ScenePick) ----

    public enum ScenePick { None, GoTo, Add, Remove, New }

    readonly List<string> sceneList = new();
    readonly List<string> sceneNames = new();
    int sceneListFiles = -1, sceneListOpen = -1;
    string sceneListActive;

    /// <summary>The Scenes window under the corner's Scenes button: a row per scene in the project, the open ones first
    /// (soft fill, −), the others with +; a rule, then New scene. A click on a name goes to the scene (alone).</summary>
    public ScenePick SceneMenu(Widgets ui, Rect under, IReadOnlyList<string> open, out string path)
    {
        var c = ui.Canvas;
        path = null;
        int files = k.Workspace?.Files.All.Count() ?? 0;   // only while the window's open
        int openHash = open.Count;
        foreach (var o in open) openHash = openHash * 31 + o.GetHashCode();
        if (files != sceneListFiles || openHash != sceneListOpen || sceneListActive != k.ActiveScene)
        {
            sceneListFiles = files; sceneListOpen = openHash; sceneListActive = k.ActiveScene;
            sceneList.Clear();
            foreach (var o in open) sceneList.Add(o);
            var build = k.Project?.Scenes ?? (IReadOnlyList<string>)Array.Empty<string>();
            foreach (var b in build) if (!sceneList.Contains(b)) sceneList.Add(b);
            if (k.Workspace != null)
                foreach (var f in k.Workspace.Files.All.Where(f => f.Type == "scene").OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
                    if (!sceneList.Contains(f.Path)) sceneList.Add(f.Path);
            sceneNames.Clear();
            foreach (var sc in sceneList) sceneNames.Add(SceneTitle(sc));
        }
        const float rowH = 30, gap = 2, w = 230, pad = 6;
        float h = pad + sceneList.Count * (rowH + gap) + 4 + 1 + 4 + rowH + pad;
        h = MathF.Min(h, c.Height - under.Y - 12);
        var panel = new Rect(under.X, under.Y, w, h);
        ui.Panel(panel, 14);
        var was = c.ClipWithin(panel);
        var pick = ScenePick.None;
        float y = panel.Y + pad;
        for (int i = 0; i < sceneList.Count; i++, y += rowH + gap)
        {
            string sc = sceneList[i];
            bool isOpen = i < open.Count;
            var row = new Rect(panel.X + pad, y, w - 2 * pad, rowH);
            var btn = new Rect(row.Right - 3 - 24, row.Center.Y - 12, 24, 24);
            ui.Place("scenes " + sceneNames[i], row);
            bool over = row.Contains(ui.Input.Pointer), overBtn = btn.Contains(ui.Input.Pointer);
            if (over) ui.Over(row);
            if (isOpen) c.RoundFill(row, BtnRadius, new Color(1, 1, 1, over ? 0.2f : 0.14f));
            else if (over) c.RoundFill(row, BtnRadius, new Color(1, 1, 1, 0.08f));
            Icons.Draw(c, Icon.Scene, new Vector2(row.X + 10 + 7, row.Center.Y), 14, Theme.Text);
            var clip = c.ClipWithin(new Rect(row.X + 33, row.Y, btn.X - 4 - row.X - 33, row.H));
            c.Text(row.X + 33, ui.TextY(row), sceneNames[i], Theme.Text);
            if (isOpen) c.Text(row.X + 33.6f, ui.TextY(row), sceneNames[i], Theme.Text);   // 600: drawn twice, a hair apart
            c.Clip(clip);
            ui.Place((isOpen ? "scenes remove " : "scenes add ") + sceneNames[i], btn);
            if (overBtn) c.RoundFill(btn, 7, new Color(1, 1, 1, 0.16f));
            Icons.Draw(c, isOpen ? Icon.Remove : Icon.Add, btn.Center, 13, Theme.Text);
            if (ui.Clicked(btn)) { pick = isOpen ? ScenePick.Remove : ScenePick.Add; path = sc; }
            else if (ui.Clicked(row)) { pick = ScenePick.GoTo; path = sc; }
        }
        c.Fill(new Rect(panel.X + pad + 4, y + 2, w - 2 * pad - 8, 1), Separator);
        y += 2 + 1 + 4;
        var add = new Rect(panel.X + pad, y, w - 2 * pad, rowH);
        ui.Place("scenes new", add);
        bool overNew = add.Contains(ui.Input.Pointer);
        if (overNew) { ui.Over(add); c.RoundFill(add, BtnRadius, new Color(1, 1, 1, 0.08f)); }
        Icons.Draw(c, Icon.Add, new Vector2(add.X + 17, add.Center.Y), 14, Theme.Text);
        c.Text(add.X + 33, ui.TextY(add), "New scene", Theme.Text);
        if (ui.Clicked(add)) pick = ScenePick.New;
        c.Clip(was);
        return pick;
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
        if (note != null) c.Text(r.Right - 10 - c.Measure(note, TextSize.Small), ui.TextY(r, TextSize.Small), note, Theme.Dim, TextSize.Small);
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
                found.Add(new Found { Kind = FoundKind.Object, Label = o.Name, Detail = where, Object = o.Id, Icon = Icon.Object });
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
                found.Add(new Found { Kind = FoundKind.Asset, Label = f.Path[(slash + 1)..], Detail = f.Type, Target = f.Path, Icon = f.Type == "scene" ? Icon.Scene : Icon.Library });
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
    /// <summary>Set before <see cref="ToolPill"/>: the width a tool's own second row needs (the terrain's brushes),
    /// 0 for none. The pill then has two rows and <see cref="ExtraRow"/> is where the second one is.</summary>
    public float ExtraRowW;
    public Rect ExtraRow { get; private set; }

    public string ToolPill(Widgets ui, float screenW, float bottom, PillTools.Tool[] tools, string current,
                           PillTools.Tool[] selectionTools, bool local, bool snap, bool menuOpen, bool libraryOpen, out Rect pill,
                           PillTools.Tool[] alwaysTools = null, int errors = 0, bool consoleOpen = false,
                           Func<string, string> words = null, Func<string, bool> lit = null)
    {
        var c = ui.Canvas;
        float libraryW = WordWidth(c, Icon.Library, "Library") + 24;
        float localW = WordWidth(c, Icon.SpaceLocalWorld, local ? "Local" : "World") + 24;
        // a tool with a word (Camera speed's "6 m/s") is as wide as it; the rest are square
        float Width(PillTools.Tool t) => words?.Invoke(t.Id) is { } word ? WordWidth(c, t.Icon, word) + 24 : ToolBtn;
        float toolsW = 0, transformW = 0;
        int overflow = 0;
        bool gameRule = false;
        foreach (var t in tools)
        {
            float tw = Width(t) + 2;
            toolsW += tw;
            if (t.Group != PillTools.Group.View) transformW += tw; else overflow++;
            if (t.Group == PillTools.Group.Game && !gameRule) { gameRule = true; toolsW += 11; transformW += 11; }
        }
        float lead = BarPad + libraryW + 6 + 1 + 6;
        float tail = 0;
        for (int i = 0; i < selectionTools.Length; i++) tail += (selectionTools[i].Id == "local" ? localW : ToolBtn) + 2;
        if (selectionTools.Length > 0) tail += 6 + 1 + 6 - 2;
        alwaysTools ??= Array.Empty<PillTools.Tool>();
        if (alwaysTools.Length > 0) tail += 4 + 7 + alwaysTools.Length * (ToolBtn + 2);
        foreach (var t in alwaysTools) if (t.Id == "camera") tail += CameraBtnW - ToolBtn + 4 + 7;
        tail += 24 + BarPad;   // ▾ right after the last tool: no divider before it (EditorSpec 4.9)
        float w = lead + toolsW - 2 + tail;
        // the View tools, when added, take a second row above (EditorSpec 4.9)
        bool extra = ExtraRowW > 0;
        bool twoRows = !extra && overflow > 0;
        float rowTwoW = 0;
        if (extra) w = MathF.Max(w, ExtraRowW + 2 * BarPad + 16);
        if (twoRows)
        {
            foreach (var t in tools) if (t.Group == PillTools.Group.View) rowTwoW += Width(t) + 2;
            w = MathF.Max(lead + transformW - 2 + tail, lead + rowTwoW - 2 + BarPad);
        }
        // a tool's own row goes under the tools (the terrain's brushes, R7Sculpt), past a rule
        float h = extra ? Bar + 1 + ToolBtn + BarPad : twoRows ? Bar + ToolBtn + 2 : Bar;
        pill = new Rect(MathF.Round((screenW - w) / 2), bottom - h, w, h);
        CameraButton = default;
        ExtraRow = extra ? new Rect(pill.X + BarPad, pill.Y + Bar + 1, pill.W - 2 * BarPad, ToolBtn) : default;
        ui.Panel(pill, BarRadius);
        var row = extra ? new Rect(pill.X, pill.Y, pill.W, Bar) : new Rect(pill.X, pill.Bottom - Bar, pill.W, Bar);   // the first row (the rules' height)
        if (extra) c.Fill(new Rect(pill.X + 12, pill.Y + Bar, pill.W - 24, 1), Separator with { a = 0.16f });
        string clicked = null;
        float x = pill.X + BarPad, y = row.Y + BarPad;
        if (WordButton(ui, new Rect(x, y, libraryW, ToolBtn), Icon.Library, "Library", "library", active: libraryOpen)) clicked = "library";
        Key(new Rect(x, y, libraryW, ToolBtn), "P");
        x += libraryW + 6; Rule(c, x, row); x += 7;
        float x2 = x, y2 = pill.Y + BarPad;
        bool ruled = false;
        foreach (var t in tools)
        {
            bool second = twoRows && t.Group == PillTools.Group.View;
            // a rule before the game's own tools (Terrain)
            if (t.Group == PillTools.Group.Game && !ruled)
            {
                ruled = true;
                if (!second) { x += 4; Rule(c, x, row); x += 7; }
            }
            float tw = Width(t);
            var r = new Rect(second ? x2 : x, second ? y2 : y, tw, ToolBtn);
            bool on = t.Id == current, glow = lit?.Invoke(t.Id) ?? false;
            if (tw > ToolBtn ? WordButton(ui, r, t.Icon, words(t.Id), t.WidgetId, lit: glow, active: on)
                             : IconButton(ui, r, t.Icon, t.WidgetId, lit: glow, active: on)) clicked = t.Id;
            if (!string.IsNullOrEmpty(t.Key)) Key(r, t.Key);
            if (second) x2 += tw + 2; else x += tw + 2;
        }
        if (selectionTools.Length > 0)
        {
            x += 4; Rule(c, x, row); x += 7;
            foreach (var t in selectionTools)
            {
                if (t.Id == "local")
                {
                    if (WordButton(ui, new Rect(x, y, localW, ToolBtn), Icon.SpaceLocalWorld, local ? "Local" : "World", t.WidgetId)) clicked = t.Id;
                    if (!string.IsNullOrEmpty(t.Key)) Key(new Rect(x, y, localW, ToolBtn), t.Key);
                    x += localW + 2;
                }
                else
                {
                    if (IconButton(ui, new Rect(x, y, ToolBtn, ToolBtn), t.Icon, t.WidgetId, lit: t.Id == "snap" && snap)) clicked = t.Id;
                    if (!string.IsNullOrEmpty(t.Key)) Key(new Rect(x, y, ToolBtn, ToolBtn), t.Key);
                    x += ToolBtn + 2;
                }
            }
        }
        if (alwaysTools.Length > 0)
        {
            x += 4; Rule(c, x, row); x += 7;
            foreach (var t in alwaysTools)
            {
                if (t.Id == "camera")
                {
                    // the camera to look through (EditorSpec 4.9, R10Cameras): camera 17 + chevron 11, then a divider
                    var cb = new Rect(x, y, CameraBtnW, ToolBtn);
                    CameraButton = cb;
                    ui.Place(t.WidgetId, cb);
                    bool over = cb.Contains(ui.Input.Pointer);
                    if (over) ui.Over(cb);
                    if (CameraOpen) c.RoundFill(cb, EndRadius, ControlOn);
                    else if (over) c.RoundFill(cb, EndRadius, HoverFill);
                    Icons.Draw(c, Icon.Camera, new Vector2(cb.X + 8 + 8.5f, cb.Center.Y), 17, Theme.Text);
                    Icons.Draw(c, Icon.ChevronDown, new Vector2(cb.X + 8 + 17 + 4 + 5.5f, cb.Center.Y), 11, Theme.Text);
                    if (over) Tip(cb, "Camera");
                    if (ui.Clicked(cb)) clicked = t.Id;
                    x += CameraBtnW + 4; Rule(c, x, row); x += 7;
                    continue;
                }
                var b = new Rect(x, y, ToolBtn, ToolBtn);
                bool console = t.Id == "console";
                if (IconButton(ui, b, t.Icon, t.WidgetId, active: console && consoleOpen)) clicked = t.Id;
                if (!string.IsNullOrEmpty(t.Key)) Key(b, t.Key);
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
        if (IconButton(ui, new Rect(x, y, 24, ToolBtn), menuOpen ? Icon.ChevronUp : Icon.ChevronDown, "tool more", lit: menuOpen)) clicked = "more";
        return clicked;
    }

    /// <summary>A section's title inside a panel ("Scenes", "Hierarchy", "Transform"), with an optional + at its
    /// right. Returns true when the + is clicked.</summary>
    public static bool Section(Widgets ui, Rect row, string title, string plusId = null, bool plusLit = false)
    {
        var c = ui.Canvas;
        c.Text(row.X + 10, ui.TextY(row), title, Theme.Text, TextSize.Bold);
        return plusId != null && IconButton(ui, new Rect(row.Right - 4 - 26, row.Center.Y - 13, 26, 26), Icon.Add, plusId, lit: plusLit);
    }
}
