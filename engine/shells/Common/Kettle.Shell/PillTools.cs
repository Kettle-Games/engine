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
        public Tool(string id, string name, Icon icon, string key, Group group, bool on)
        {
            Id = id; Name = name; Icon = icon; Key = key; Group = group; On = on;
            WidgetId = "tool " + id; SwitchId = "pill switch " + id; HandleId = "pill handle " + id;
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

    /// <summary>Tools in the pill: a switch per tool, drag the handle to reorder within its group, Reset. Drawn
    /// above <paramref name="pill"/>.</summary>
    public void ToolsMenu(Widgets ui, PillTools set, Rect pill)
    {
        var c = ui.Canvas;
        var input = ui.Input;
        const float w = 380, head = 26;
        int groups = 0;
        for (int i = 0; i < set.All.Count; i++) if (i == 0 || set.All[i].Group != set.All[i - 1].Group) groups++;
        // rows as tall as fit above the pill (34 at most, 26 at least)
        float bottom = pill.Y - 12;
        float rowH = MathF.Round(Math.Clamp((bottom - 12 - 52 - groups * head - 34) / Math.Max(1, set.All.Count), 26, 34));
        float h = 52 + groups * head + set.All.Count * rowH + 34;
        float top = MathF.Max(12, bottom - h);
        var panel = new Rect(MathF.Round(pill.Center.X - w / 2), top, w, bottom - top);
        ui.Panel(panel, 20);
        c.Text(panel.X + 20, panel.Y + 18, "Tools in the pill", Theme.Text);
        var reset = new Rect(panel.Right - 20 - 52, panel.Y + 12, 52, 28);
        ui.Place("pill reset", reset);
        c.RoundFill(reset, 10, reset.Contains(input.Pointer) ? new Color(1, 1, 1, 0.2f) : new Color(1, 1, 1, 0.1f));
        c.TextIn(reset, "Reset", Theme.Text);
        if (ui.Clicked(reset)) set.Reset();
        float y = panel.Y + 52;
        var was = c.ClipWithin(panel);
        // a drag: where the row would land among its group's rows
        PillTools.Tool dragged = null;
        for (int i = 0; i < set.All.Count; i++) if (set.All[i].Id == dragging) dragged = set.All[i];
        int landAt = -1, groupIndex = 0;
        float landY = 0;
        for (int i = 0; i < set.All.Count; i++)
        {
            var t = set.All[i];
            if (i == 0 || t.Group != set.All[i - 1].Group)
            {
                c.Text(panel.X + 20, y + 6, PillTools.GroupNames[(int)t.Group], Theme.Dim);
                y += head;
                groupIndex = 0;
            }
            var row = new Rect(panel.X + 10, y, w - 20, rowH - 2);
            bool hover = row.Contains(input.Pointer);
            if (hover) ui.Over(row);
            if (t == dragged) c.RoundFill(row, 10, new Color(1, 1, 1, 0.16f));
            else if (hover && dragging == null) c.RoundFill(row, 10, new Color(1, 1, 1, 0.06f));
            if (dragged != null && t.Group == dragged.Group && input.Pointer.Y >= y - 2 && input.Pointer.Y < y + rowH)
            {
                landAt = groupIndex + (input.Pointer.Y > y + rowH / 2 ? 1 : 0);
                landY = input.Pointer.Y > y + rowH / 2 ? y + rowH - 1 : y - 1;
            }
            // the handle (only on tools that are on: they're the ones in the pill)
            var handle = new Rect(row.X, row.Y, 22, row.H);
            if (t.On)
            {
                ui.Place(t.HandleId, handle);
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = 0; dx <= 1; dx++)
                        c.RoundFill(new Rect(handle.X + 9 + dx * 4, row.Center.Y + dy * 4 - 1, 2, 2), 1, Theme.Dim);
                if (input.Pressed && handle.Contains(input.Pointer)) { dragging = t.Id; dragFromY = input.Pointer.Y; }
            }
            Icons.Draw(c, t.Icon, new Vector2(row.X + 36, row.Center.Y), 15, Theme.Text);
            c.Text(row.X + 54, ui.TextY(row), t.Name, Theme.Text);
            // the key and the switch
            var sw = new Rect(row.Right - 10 - 30, row.Center.Y - 9, 30, 18);
            if (t.Key != null)
            {
                float kw = MathF.Max(20, MathF.Ceiling(c.Measure(t.Key)) + 10);
                var cap = new Rect(sw.X - 12 - kw, row.Center.Y - 10, kw, 20);
                c.RoundFill(cap, 5, new Color(1, 1, 1, 0.14f));
                c.RoundFill(cap.Inset(1), 4, Theme.Panel with { a = 0.9f });
                c.TextIn(cap, t.Key, Theme.Dim);
            }
            if (Switch(ui, sw, t.SwitchId, t.On)) set.Toggle(t.Id);
            y += rowH;
            groupIndex++;
        }
        if (landAt >= 0) c.Fill(new Rect(panel.X + 20, landY, w - 40, 2), Theme.Accent);
        c.Text(panel.X + 20, panel.Bottom - 28, "Drag to reorder · saved per workspace", Theme.Dim);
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
