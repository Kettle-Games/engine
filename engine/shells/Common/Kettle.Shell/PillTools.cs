using System.Numerics;
using Kettle.UI;

namespace Kettle.Shells;

using Rect = Kettle.UI.Rect;

/// <summary>Which tools the tool pill holds, in what order: Transform (Select, Move, Rotate, Scale, Rect), With a
/// selection (Local/World, Snap), View (Frame selection, Measure, Colliders, Navmesh, Wireframe, Gizmos, Camera speed,
/// Field of view), From this game (the host's own tools) and Always
/// (the console). Each has a
/// switch; the order within a group is the user's (dragged in the Tools menu), kept per workspace in editor.json as a
/// list of ids, "-" before one that's off.</summary>
public sealed class PillTools
{
    public enum Group { Transform, Selection, View, Game, Always }
    public static readonly string[] GroupNames = { "TRANSFORM", "WITH A SELECTION", "VIEW", "FROM THIS GAME", "ALWAYS" };

    public sealed class Tool
    {
        public string Id, Name, Key;
        public Icon Icon;
        public Group Group;
        public bool On;
        public string WidgetId, SwitchId, HandleId;
        /// <summary>"Select · Q": the name and its key, as Tools in the pill lists it.</summary>
        public readonly string KeyLabel;
        public Tool(string id, string name, Icon icon, string key, Group group, bool on)
        {
            Id = id; Name = name; Icon = icon; Key = key; Group = group; On = on;
            WidgetId = "tool " + id; SwitchId = "pill switch " + id; HandleId = "pill handle " + id;
            KeyLabel = key != null ? name + " · " + key : name;
        }
    }

    readonly List<Tool> tools = new();
    /// <summary>Every tool in the menu's order (grouped).</summary>
    public IReadOnlyList<Tool> All => tools;
    /// <summary>The tools the pill shows: always, and while something is selected (remade on a change, not per frame).</summary>
    public Tool[] Main { get; private set; } = Array.Empty<Tool>();
    public Tool[] WithSelection { get; private set; } = Array.Empty<Tool>();
    /// <summary>The tools at the pill's right end whatever is selected (the console).</summary>
    public Tool[] Always { get; private set; } = Array.Empty<Tool>();
    /// <summary>Goes up on every change (the host saves then).</summary>
    public int Version { get; private set; }
    public event Action Changed;

    public PillTools(IEnumerable<(string id, string name, Icon icon)> gameTools = null)
    {
        Defaults(gameTools);
        Rebuild(false);
    }

    readonly List<(string id, string name, Icon icon)> game = new();

    void Defaults(IEnumerable<(string id, string name, Icon icon)> gameTools)
    {
        tools.Clear();
        tools.Add(new Tool("select", "Select", Icon.Select, "Q", Group.Transform, true));
        tools.Add(new Tool("move", "Move", Icon.Move, "W", Group.Transform, true));
        tools.Add(new Tool("rotate", "Rotate", Icon.Rotate, "E", Group.Transform, true));
        tools.Add(new Tool("scale", "Scale", Icon.Scale, "R", Group.Transform, true));
        tools.Add(new Tool("rect", "Rect", Icon.Scale, null, Group.Transform, false));
        tools.Add(new Tool("local", "Local / World", Icon.SpaceLocalWorld, "X", Group.Selection, true));
        tools.Add(new Tool("snap", "Snap", Icon.Snap, "Ctrl", Group.Selection, true));
        tools.Add(new Tool("frame", "Frame selection", Icon.FieldOfView, "F", Group.View, false));
        tools.Add(new Tool("measure", "Measure", Icon.Snap, null, Group.View, false));
        tools.Add(new Tool("colliders", "Colliders", Icon.Colliders, null, Group.View, false));
        tools.Add(new Tool("navmesh", "Navmesh", Icon.Navmesh, null, Group.View, false));
        tools.Add(new Tool("wireframe", "Wireframe", Icon.Wireframe, null, Group.View, false));
        tools.Add(new Tool("gizmos", "Gizmos", Icon.Gizmos, null, Group.View, false));
        tools.Add(new Tool("speed", "Camera speed", Icon.CameraSpeed, null, Group.View, false));
        tools.Add(new Tool("fov", "Field of view", Icon.FieldOfView, null, Group.View, false));
        tools.Add(new Tool("game cost", "Measure without the editor", Icon.History, null, Group.View, false));
        if (gameTools != null) { game.Clear(); game.AddRange(gameTools); }
        foreach (var (id, name, icon) in game) tools.Add(new Tool(id, name, icon, id == "terrain" ? "T" : null, Group.Game, true));
        tools.Add(new Tool("camera", "Camera", Icon.Camera, null, Group.Always, false));
        tools.Add(new Tool("console", "Console", Icon.Console, "C", Group.Always, true));
    }

    /// <summary>Back to the defaults (the menu's Reset).</summary>
    public void Reset() { Defaults(null); Rebuild(true); }

    public void Toggle(string id)
    {
        foreach (var t in tools) if (t.Id == id) t.On = !t.On;
        Rebuild(true);
    }

    /// <summary>Moves a tool to <paramref name="index"/> among its group's tools.</summary>
    public void MoveTo(string id, int index)
    {
        int from = tools.FindIndex(t => t.Id == id);
        if (from < 0) return;
        var tool = tools[from];
        tools.RemoveAt(from);
        int first = tools.FindIndex(t => t.Group == tool.Group);
        if (first < 0) first = tools.FindLastIndex(t => t.Group < tool.Group) + 1;
        int count = tools.Count(t => t.Group == tool.Group);
        tools.Insert(first + Math.Clamp(index, 0, count), tool);
        Rebuild(true);
    }

    /// <summary>The saved form: ids in order, "-" before one that's off.</summary>
    public List<string> Save() => tools.Select(t => (t.On ? "" : "-") + t.Id).ToList();

    /// <summary>A saved order (ids it doesn't know are dropped; tools it doesn't name keep their default place).</summary>
    public void Load(IEnumerable<string> saved)
    {
        if (saved == null) return;
        var known = tools.ToDictionary(t => t.Id);
        var order = new List<Tool>();
        foreach (var s in saved)
        {
            bool on = !s.StartsWith('-');
            if (known.Remove(on ? s : s[1..], out var t)) { t.On = on; order.Add(t); }
        }
        // the rest where they were, then group by group in the saved order
        order.AddRange(tools.Where(t => known.ContainsKey(t.Id)));
        tools.Clear();
        tools.AddRange(order.OrderBy(t => (int)t.Group));   // a stable sort: the order within a group stays
        Rebuild(false);
    }

    void Rebuild(bool changed)
    {
        Main = tools.Where(t => t.On && t.Group is not (Group.Selection or Group.Always)).ToArray();
        WithSelection = tools.Where(t => t.On && t.Group == Group.Selection).ToArray();
        Always = tools.Where(t => t.On && t.Group == Group.Always).ToArray();
        Version++;
        if (changed) Changed?.Invoke();
    }
}

public sealed partial class FocusChrome
{
    string dragging;
    float dragFromY;

    /// <summary>Tools in the pill (EditorSpec 4.9, R4Tools): 520 wide, its bottom 112 from the screen's, two columns
    /// of small-caps groups (Transform, With a selection, Always | View, From this game), a row per tool (30 high, icon
    /// 15, "Select · Q", a switch); drag a row to reorder it within its group; a footer with Reset.</summary>
    public void ToolsMenu(Widgets ui, PillTools set, Rect pill)
    {
        var c = ui.Canvas;
        var input = ui.Input;
        const float w = 520, head = 24, rowH = 30, pad = 18, footH = 44;
        // rows per column: the left holds Transform, With a selection and Always; the right View and From this game
        int leftRows = 0, rightRows = 0, leftHeads = 0, rightHeads = 0;
        for (int i = 0; i < set.All.Count; i++)
        {
            bool right = RightColumn(set.All[i].Group), first = i == 0 || set.All[i].Group != set.All[i - 1].Group;
            if (right) { rightRows++; if (first) rightHeads++; } else { leftRows++; if (first) leftHeads++; }
        }
        float colH = MathF.Max(leftRows * rowH + leftHeads * head, rightRows * rowH + rightHeads * head);
        float h = pad - 6 + colH + 8 + footH;
        float bottom = pill.Bottom + 16 - 112;   // pill.Bottom is 16 above the screen's
        var panel = new Rect(MathF.Round(pill.Center.X - w / 2), MathF.Max(12, bottom - h), w, h);
        ui.Panel(panel, 18);
        ui.Place("pill tools", panel);
        var was = c.ClipWithin(panel);
        PillTools.Tool dragged = null;
        for (int i = 0; i < set.All.Count; i++) if (set.All[i].Id == dragging) dragged = set.All[i];
        int landAt = -1;
        Rect landRow = default;
        float colW = (w - 2 * pad - 24) / 2;
        for (int column = 0; column < 2; column++)
        {
            float x = panel.X + pad + column * (colW + 24), y = panel.Y + pad - 6;
            int groupIndex = 0;
            for (int i = 0; i < set.All.Count; i++)
            {
                var t = set.All[i];
                if (RightColumn(t.Group) != (column == 1)) continue;
                if (i == 0 || t.Group != set.All[i - 1].Group)
                {
                    c.Text(x, y + MathF.Round((head - c.LineHeight(TextSize.Small)) / 2) + 2, PillTools.GroupNames[(int)t.Group], Theme.Dim, TextSize.Small);
                    y += head;
                    groupIndex = 0;
                }
                var row = new Rect(x - 6, y, colW + 12, rowH);
                bool hover = row.Contains(input.Pointer);
                if (hover) ui.Over(row);
                if (t == dragged) c.RoundFill(row, 9, new Color(1, 1, 1, 0.16f));
                else if (hover && dragging == null) c.RoundFill(row, 9, new Color(1, 1, 1, 0.06f));
                if (dragged != null && t.Group == dragged.Group && row.Contains(new Vector2(row.X + 1, input.Pointer.Y)))
                {
                    landAt = groupIndex + (input.Pointer.Y > row.Center.Y ? 1 : 0);
                    landRow = new Rect(row.X, input.Pointer.Y > row.Center.Y ? row.Bottom - 1 : row.Y - 1, row.W, 2);
                }
                Icons.Draw(c, t.Icon, new Vector2(x + 8, row.Center.Y), 15, Theme.Text);
                string label = t.Key != null ? t.KeyLabel : t.Name;
                float lx = x + 26;
                c.Text(lx, ui.TextY(row), label, Theme.Text);
                var sw = new Rect(row.Right - 6 - 30, row.Center.Y - 9, 30, 18);
                // the row (not its switch) is what you drag; only tools that are on are in the pill to reorder
                var handle = new Rect(row.X, row.Y, sw.X - 4 - row.X, row.H);
                if (t.On)
                {
                    ui.Place(t.HandleId, handle);
                    if (input.Pressed && handle.Contains(input.Pointer)) { dragging = t.Id; dragFromY = input.Pointer.Y; }
                }
                if (Switch(ui, sw, t.SwitchId, t.On)) set.Toggle(t.Id);
                y += rowH;
                groupIndex++;
            }
        }
        if (landAt >= 0) c.Fill(landRow, Theme.Accent);
        // the footer: a rule, the note, Reset
        float fy = panel.Bottom - footH;
        c.Fill(new Rect(panel.X + 8, fy, w - 16, 1), new Color(1, 1, 1, 0.16f));
        var foot = new Rect(panel.X + pad, fy + 1, w - 2 * pad, footH - 1);
        c.Text(foot.X, ui.TextY(foot, TextSize.Small), "Drag to reorder · past its width the pill grows a row · saved per workspace", Theme.Dim, TextSize.Small);
        var reset = new Rect(foot.Right - 48, foot.Center.Y - 13, 48, 26);
        ui.Place("pill reset", reset);
        c.RoundFill(reset, 8, reset.Contains(input.Pointer) ? new Color(1, 1, 1, 0.2f) : new Color(1, 1, 1, 0.12f));
        c.TextIn(reset, "Reset", Theme.Text, TextSize.Small);
        if (ui.Clicked(reset)) set.Reset();
        c.Clip(was);
        if (dragging != null && input.Released)
        {
            if (dragged != null && landAt >= 0 && MathF.Abs(input.Pointer.Y - dragFromY) > 3)
            {
                int now = 0;
                for (int i = 0; i < set.All.Count && set.All[i] != dragged; i++) if (set.All[i].Group == dragged.Group) now++;
                set.MoveTo(dragged.Id, landAt > now ? landAt - 1 : landAt);
            }
            dragging = null;
        }
        if (dragging != null && !input.Held && !input.Pressed) dragging = null;
    }

    static bool RightColumn(PillTools.Group g) => g is PillTools.Group.View or PillTools.Group.Game;

    /// <summary>Whether a tool's handle is being dragged in the Tools menu.</summary>
    public bool DraggingTool => dragging != null;

    /// <summary>An on/off switch, monochrome so a card full of them stays quiet: on, a near-white track with a dark
    /// knob at the right; off, a faint outlined track with a dim knob at the left.</summary>
    public static bool Switch(Widgets ui, Rect r, string id, bool on)
    {
        ui.Place(id, r);
        var c = ui.Canvas;
        // one size everywhere (EditorSpec 4.6): 24 × 14, monochrome and quiet, centred in r (r is what takes the click)
        var t = new Rect(MathF.Round(r.Center.X - 12), MathF.Round(r.Center.Y - 7), 24, 14);
        c.RoundFill(t, 7, new Color(1, 1, 1, on ? 0.34f : 0.12f));
        var knob = new Rect(on ? t.Right - 12 : t.X + 2, t.Y + 2, 10, 10);
        if (on) c.RoundFill(new Rect(knob.X, knob.Y + 1, 10, 10), 5, new Color(0, 0, 0, 0.25f));
        c.RoundFill(knob, 5, on ? Color.white : new Color(1, 1, 1, 0.5f));
        if (r.Contains(ui.Input.Pointer)) ui.Over(r);
        return ui.Clicked(r);
    }
}
