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

/// <summary>The shell of docs/EditorLook.md "The shell (decided 2026-12-19)": the scene selector with search and
/// History at the top left, the mode pill at the top centre, the tool pill at the bottom centre and the panels' edge
/// tabs. Drawing and hit-testing only: the shell decides what a click does.</summary>
public sealed partial class FocusChrome
{
    /// <summary>A pill's height, its buttons' size and the padding round them (the mockups' 54, 44 and 5).</summary>
    public const float Bar = 54, Btn = 44, BarPad = 5, BarRadius = 22;
    /// <summary>A pressed (on) control: nearly white, with dark ink.</summary>
    public static readonly Color On = new(1, 1, 1, 0.92f);
    public static readonly Color OnInk = new(0x1d / 255f, 0x26 / 255f, 0x23 / 255f, 1);
    public static readonly Color Separator = new(1, 1, 1, 0.22f);
    static Color HoverFill => new(1, 1, 1, 0.12f);

    /// <summary>A square icon button: white with dark ink while <paramref name="on"/>, a faint fill under the pointer
    /// or while <paramref name="lit"/> (its menu is open).</summary>
    public static bool IconButton(Widgets ui, Rect r, Icon icon, string id, bool on = false, bool lit = false)
    {
        ui.Place(id, r);
        var c = ui.Canvas;
        bool hover = r.Contains(ui.Input.Pointer);
        if (hover) ui.Over(r);
        if (on) c.RoundFill(r, 16, On);
        else if (hover || lit) c.RoundFill(r, 16, HoverFill);
        Icons.Draw(c, icon, r.Center, 18, on ? OnInk : Theme.Text);
        return ui.Clicked(r);
    }

    /// <summary>A button with an icon and words (Play, Edit, Local), the same states as <see cref="IconButton"/>.</summary>
    public static bool WordButton(Widgets ui, Rect r, Icon icon, string label, string id, bool on = false, bool lit = false)
    {
        ui.Place(id, r);
        var c = ui.Canvas;
        bool hover = r.Contains(ui.Input.Pointer);
        if (hover) ui.Over(r);
        if (on) c.RoundFill(r, MathF.Min(16, r.H / 2), On);
        else if (hover || lit) c.RoundFill(r, MathF.Min(16, r.H / 2), HoverFill);
        var ink = on ? OnInk : Theme.Text;
        float w = WordWidth(c, icon, label), x = r.X + MathF.Round((r.W - w) / 2);
        if (icon != Icon.None) { Icons.Draw(c, icon, new Vector2(x + 7, r.Center.Y), 14, ink); x += 20; }
        var shadow = c.TextShadow;
        if (on) c.TextShadow = default;
        c.Text(x, ui.TextY(r), label, ink);
        c.TextShadow = shadow;
        return ui.Clicked(r);
    }

    public static float WordWidth(UiCanvas c, Icon icon, string label) => (icon != Icon.None ? 20 : 0) + MathF.Ceiling(c.Measure(label));

    static void Rule(UiCanvas c, float x, Rect pill) => c.Fill(new Rect(x, pill.Y + 15, 1, pill.H - 30), Separator);

    // ---- top left: the scene selector, search and History ----

    public enum SceneAction { None, Scenes, Search, History }

    string sceneShown, sceneName;

    /// <summary>A scene's name as a person says it: "scenes/Overworld.scene.json" → "Overworld".</summary>
    public static string SceneTitle(string path)
    {
        if (string.IsNullOrEmpty(path)) return "No scene";
        string name = path[(path.LastIndexOf('/') + 1)..];
        int dot = name.IndexOf(".scene", StringComparison.OrdinalIgnoreCase);
        return dot > 0 ? name[..dot] : name;
    }

    /// <summary>The scene selector at the top left: the open scene's name with a chevron (its list), then search and
    /// History. Returns what was clicked; <paramref name="pill"/> is where it went.</summary>
    public SceneAction ScenePill(Widgets ui, float m, bool scenesOpen, bool searchOpen, bool historyOpen, out Rect pill)
    {
        var c = ui.Canvas;
        if (!ReferenceEquals(sceneShown, k.ActiveScene)) { sceneShown = k.ActiveScene; sceneName = SceneTitle(k.ActiveScene); }
        float nameW = 12 + 16 + 10 + MathF.Ceiling(c.Measure(sceneName)) + 8 + 12 + 12;
        float w = BarPad + nameW + 9 + 1 + 9 + Btn + 2 + Btn + BarPad;
        pill = new Rect(m, m, w, Bar);
        ui.Panel(pill, BarRadius);
        var act = SceneAction.None;
        var name = new Rect(pill.X + BarPad, pill.Y + BarPad, nameW, Btn);
        ui.Place("scene selector", name);
        bool hover = name.Contains(ui.Input.Pointer);
        if (hover || scenesOpen) c.RoundFill(name, 16, HoverFill);
        if (hover) ui.Over(name);
        float x = name.X + 12;
        Icons.Draw(c, Icon.Layers, new Vector2(x + 8, name.Center.Y), 16, Theme.Text);
        x += 26;
        x += c.Text(x, ui.TextY(name), sceneName, Theme.Text) + 8;
        Icons.Draw(c, scenesOpen ? Icon.ChevronUp : Icon.ChevronDown, new Vector2(x + 6, name.Center.Y), 13, Theme.Text);
        if (ui.Clicked(name)) act = SceneAction.Scenes;
        x = name.Right + 9;
        Rule(c, x, pill);
        x += 10;
        if (IconButton(ui, new Rect(x, pill.Y + BarPad, Btn, Btn), Icon.Search, "search", lit: searchOpen)) act = SceneAction.Search;
        x += Btn + 2;
        if (IconButton(ui, new Rect(x, pill.Y + BarPad, Btn, Btn), Icon.Clock, "history", lit: historyOpen)) act = SceneAction.History;
        return act;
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

    // ---- top centre: Play | Edit, Pause, Restart ----

    public enum ModeAction { None, Play, Edit, Pause, Restart }

    /// <summary>The mode pill, centred at the top: Play | Edit, then Pause (Resume while paused) and Restart.</summary>
    public ModeAction ModePill(Widgets ui, float screenW, float m, bool playing, out Rect pill)
    {
        var c = ui.Canvas;
        bool paused = k.Live?.Runtime.Paused ?? true;
        float playW = WordWidth(c, Icon.Play, "Play") + 34, editW = WordWidth(c, Icon.Pencil, "Edit") + 34;
        float w = BarPad + 4 + playW + editW + 4 + 11 + 1 + 10 + Btn + 6 + Btn + BarPad;
        pill = new Rect(MathF.Round((screenW - w) / 2), m, w, Bar);
        ui.Panel(pill, BarRadius);
        var act = ModeAction.None;
        var seg = new Rect(pill.X + BarPad, pill.Y + BarPad, 4 + playW + editW + 4, Btn);
        c.RoundFill(seg, 18, new Color(1, 1, 1, 0.08f));
        if (WordButton(ui, new Rect(seg.X + 4, seg.Y + 3, playW, Btn - 6), Icon.Play, "Play", "mode play", playing)) act = ModeAction.Play;
        if (WordButton(ui, new Rect(seg.X + 4 + playW, seg.Y + 3, editW, Btn - 6), Icon.Pencil, "Edit", "mode edit", !playing)) act = ModeAction.Edit;
        float x = seg.Right + 11;
        Rule(c, x, pill);
        x += 11;
        if (IconButton(ui, new Rect(x, pill.Y + BarPad, Btn, Btn), paused ? Icon.Play : Icon.Pause, "mode pause", lit: paused && k.Live != null)) act = ModeAction.Pause;
        x += Btn + 6;
        if (IconButton(ui, new Rect(x, pill.Y + BarPad, Btn, Btn), Icon.Restart, "mode restart")) act = ModeAction.Restart;
        return act;
    }

    // ---- bottom centre: the tool pill ----

    /// <summary>A tool in the pill: its icon, name, key and what it is.</summary>
    public readonly record struct PillTool(string Id, string Name, Icon Icon, string Key)
    {
        public string WidgetId { get; } = "tool " + Id;
    }

    /// <summary>The tool pill, centred with its bottom at <paramref name="bottom"/>: the tools (the one in use on),
    /// then, while something is selected, the selection's (Local/World, Snap), then +. Returns the id clicked.</summary>
    public string ToolPill(Widgets ui, float screenW, float bottom, ReadOnlySpan<PillTool> tools, string current,
                           ReadOnlySpan<PillTool> selectionTools, bool local, bool snap, bool menuOpen, out Rect pill)
    {
        var c = ui.Canvas;
        float w = BarPad + tools.Length * (Btn + 2) - 2;
        float localW = 0;
        for (int i = 0; i < selectionTools.Length; i++)
            if (selectionTools[i].Id == "local") { localW = WordWidth(c, Icon.Globe, local ? "Local" : "World") + 28; w += localW + 2; }
            else w += Btn + 2;
        if (selectionTools.Length > 0) w += 9 + 1 + 9;
        w += 9 + 1 + 9 + Btn + BarPad;
        pill = new Rect(MathF.Round((screenW - w) / 2), bottom - Bar, w, Bar);
        ui.Panel(pill, BarRadius);
        string clicked = null;
        float x = pill.X + BarPad, y = pill.Y + BarPad;
        foreach (var t in tools)
        {
            if (IconButton(ui, new Rect(x, y, Btn, Btn), t.Icon, t.WidgetId, t.Id == current)) clicked = t.Id;
            x += Btn + 2;
        }
        if (selectionTools.Length > 0)
        {
            x += 7; Rule(c, x, pill); x += 10;
            foreach (var t in selectionTools)
            {
                if (t.Id == "local")
                {
                    if (WordButton(ui, new Rect(x, y, localW, Btn), Icon.Globe, local ? "Local" : "World", "tool local")) clicked = t.Id;
                    x += localW + 2;
                }
                else
                {
                    if (IconButton(ui, new Rect(x, y, Btn, Btn), t.Icon, t.WidgetId, lit: t.Id == "snap" && snap)) clicked = t.Id;
                    x += Btn + 2;
                }
            }
        }
        x += 7; Rule(c, x, pill); x += 10;
        if (IconButton(ui, new Rect(x, y, Btn, Btn), Icon.Plus, "tool more", lit: menuOpen)) clicked = "more";
        return clicked;
    }

    // ---- edge tabs ----

    /// <summary>A put-away panel's tab on its edge: icon, name and a chevron pointing in. True when clicked.</summary>
    public static bool EdgeTab(Widgets ui, Edge edge, float at, string label, Icon icon, string id)
    {
        var c = ui.Canvas;
        float textW = MathF.Ceiling(c.Measure(label)), lh = c.LineHeight();
        Rect r, shown;
        if (edge == Edge.Bottom)
        {
            float w = 14 + 16 + 8 + textW + 8 + 12 + 14;
            shown = new Rect(at, c.Height - 34, w, 34);
            r = new Rect(shown.X, shown.Y, shown.W, shown.H + 20);   // its bottom corners off the screen
        }
        else
        {
            float h = 14 + 16 + 10 + textW + 10 + 12 + 14;
            shown = edge == Edge.Left ? new Rect(0, at - h / 2, 36, h) : new Rect(c.Width - 36, at - h / 2, 36, h);
            r = edge == Edge.Left ? new Rect(-20, shown.Y, 56, h) : new Rect(shown.X, shown.Y, 56, h);
        }
        ui.Place(id, shown);
        bool hover = shown.Contains(ui.Input.Pointer);
        Theme.DrawPanel(c, r, 14);
        if (hover) { ui.Over(shown); c.RoundFill(r, 14, HoverFill); }
        var ink = Theme.Text;
        switch (edge)
        {
            case Edge.Left:
            {
                float cx = shown.X + 18, y = shown.Y + 14;
                Icons.Draw(c, icon, new Vector2(cx, y + 8), 14, ink);
                y += 26;
                c.TextTurned(cx - lh / 2, y + textW, label, ink, up: true);
                Icons.Draw(c, Icon.ChevronRight, new Vector2(cx, shown.Bottom - 20), 12, ink);
                break;
            }
            case Edge.Right:
            {
                float cx = shown.X + 18, y = shown.Y + 14;
                Icons.Draw(c, Icon.ChevronLeft, new Vector2(cx, y + 6), 12, ink);
                y += 22;
                c.TextTurned(cx - lh / 2, y, label, ink, up: false);
                Icons.Draw(c, icon, new Vector2(cx, shown.Bottom - 22), 14, ink);
                break;
            }
            default:
            {
                float x = shown.X + 14, cy = shown.Center.Y;
                Icons.Draw(c, icon, new Vector2(x + 7, cy), 14, ink);
                x += 24;
                x += c.Text(x, ui.TextY(shown), label, ink) + 8;
                Icons.Draw(c, Icon.ChevronUp, new Vector2(x + 6, cy), 12, ink);
                break;
            }
        }
        return ui.Clicked(shown);
    }

    /// <summary>A panel's header: its title, then (right to left) the chevron back to its edge and any extra button.
    /// Returns true when the chevron was clicked.</summary>
    public static bool PanelHeader(Widgets ui, Rect panel, string title, Edge edge, string id, out Rect header)
    {
        var c = ui.Canvas;
        header = new Rect(panel.X, panel.Y, panel.W, 50);
        c.Text(panel.X + 16, header.Y + MathF.Round((header.H - c.LineHeight(TextSize.Large)) / 2), title, Theme.Text, TextSize.Large);
        var chev = new Rect(panel.Right - 10 - 30, header.Y + 10, 30, 30);
        ui.Place(id, chev);
        bool hover = chev.Contains(ui.Input.Pointer);
        c.RoundFill(chev, 10, hover ? new Color(1, 1, 1, 0.2f) : new Color(1, 1, 1, 0.1f));
        Icons.Draw(c, edge switch { Edge.Left => Icon.ChevronLeft, Edge.Right => Icon.ChevronRight, _ => Icon.ChevronDown }, chev.Center, 13, Theme.Text);
        return ui.Clicked(chev);
    }

    /// <summary>The scene view's hints at the bottom right: how to look round, and the key back to play.</summary>
    public static void Hints(Widgets ui, float right, float bottom)
    {
        var c = ui.Canvas;
        const string look = "right-drag look · WASD fly · F frame", back = "back to play";
        float lh = c.LineHeight();
        float y2 = bottom - lh, y1 = y2 - lh - 6;
        c.Text(right - c.Measure(look), y1, look, Theme.Dim);
        float bw = c.Measure(back);
        c.Text(right - bw, y2, back, Theme.Dim);
        var key = new Rect(right - bw - 8 - 28, y2 - 2, 28, lh + 4);
        c.RoundFill(key, 6, new Color(1, 1, 1, 0.16f));
        c.TextIn(key, "F1", Theme.Dim);
    }
}
