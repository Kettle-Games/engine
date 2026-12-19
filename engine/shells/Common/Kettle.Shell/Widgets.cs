using System.Numerics;
using Kettle.UI;

namespace Kettle.Shells;

// the shell's own rectangle, not Unity's Kettle.Rect
using Rect = Kettle.UI.Rect;

public static class Theme
{
    public static readonly Color Panel = new(0.118f, 0.129f, 0.149f, 1);
    public static readonly Color PanelEdge = new(0.22f, 0.24f, 0.28f, 1);
    public static readonly Color Button = new(0.18f, 0.20f, 0.235f, 1);
    public static readonly Color ButtonHover = new(0.24f, 0.265f, 0.31f, 1);
    public static readonly Color Accent = new(0.30f, 0.55f, 1.00f, 1);
    public static readonly Color Text = new(0.90f, 0.91f, 0.92f, 1);
    public static readonly Color Dim = new(0.60f, 0.64f, 0.68f, 1);
    public static readonly Color Good = new(0.45f, 0.82f, 0.50f, 1);
    public static readonly Color Warn = new(1.00f, 0.70f, 0.35f, 1);
    public static readonly Color Marker = new(1, 1, 1, 0.28f);
    public static readonly Color GridLine = new(1, 1, 1, 0.07f);
    public static readonly Color AxisX = new(1, 0.4f, 0.4f, 0.5f);
    public static readonly Color AxisZ = new(0.4f, 0.6f, 1, 0.5f);
    public const float Row = 26, Pad = 8, Gap = 4;
    /// <summary>Text sizes in points (baked at these times the UI scale).</summary>
    public const float TextNormal = 15, TextLarge = 22;
}

/// <summary>Immediate-mode widgets over a canvas: drawn and hit-tested in the same call, so nothing is kept between
/// frames except where each label was (for scripted clicks) and which widget the pointer went down on.</summary>
public sealed class Widgets
{
    readonly Dictionary<string, Rect> placed = new();
    UiCanvas canvas;
    ShellInput input;
    Vector2 downAt = new(-1, -1);
    public bool PointerOverUi { get; private set; }

    public void Begin(UiCanvas c, in ShellInput i)
    {
        canvas = c; input = i;
        placed.Clear();
        PointerOverUi = false;
        if (i.Pressed) downAt = i.Pointer;
    }

    public void End()
    {
        if (input.Released) downAt = new(-1, -1);
        if (focus != null && !focusSeen) focus = null;   // its field wasn't drawn this frame: the edit is dropped
        focusSeen = false;
    }

    public ShellInput Input => input;

    // ---- text fields: one has the keyboard at a time ----

    string focus;
    bool focusSeen, selectAll;
    readonly System.Text.StringBuilder buffer = new();

    /// <summary>Whether a text field has the keyboard (shells skip their key shortcuts then).</summary>
    public bool Typing => focus != null;

    /// <summary>A one-line text field. Clicking it takes the keyboard with all its text selected; Enter or clicking
    /// elsewhere commits (returns true with the text), Escape drops the edit.</summary>
    public bool TextField(Rect r, string id, string value, out string committed)
    {
        committed = null;
        placed[id] = r;
        bool mine = focus == id;
        if (!mine && Clicked(r)) { focus = id; mine = true; selectAll = true; buffer.Clear().Append(value); }
        if (r.Contains(input.Pointer)) PointerOverUi = true;
        canvas.Fill(r, mine ? new Color(0.08f, 0.09f, 0.11f, 1) : Theme.Button);
        if (!mine)
        {
            var was = canvas.ClipWithin(r);
            canvas.Text(r.X + 5, r.Y + (r.H - 16) / 2, value, Theme.Text);
            canvas.Clip(was);
            return false;
        }
        focusSeen = true;
        if (input.Typed != null)
        {
            if (selectAll) { buffer.Clear(); selectAll = false; }
            buffer.Append(input.Typed);
        }
        if (input.Key(ShellKeys.Backspace) && buffer.Length > 0) { if (selectAll) buffer.Clear(); else buffer.Length--; selectAll = false; }
        if (input.Key(ShellKeys.Ctrl | ShellKeys.A)) selectAll = true;
        bool commit = input.Key(ShellKeys.Enter) || input.Key(ShellKeys.Tab) || (input.Pressed && !r.Contains(input.Pointer));
        if (input.Key(ShellKeys.Escape)) { focus = null; return false; }
        canvas.Outline(r, Theme.Accent, 1);
        string text = buffer.ToString();
        var before = canvas.ClipWithin(r);
        float w = canvas.Text(r.X + 5, r.Y + (r.H - 16) / 2, text, Theme.Text);
        if (selectAll && text.Length > 0) canvas.Fill(new Rect(r.X + 4, r.Y + 3, w + 2, r.H - 6), new Color(Theme.Accent.r, Theme.Accent.g, Theme.Accent.b, 0.35f));
        else canvas.Fill(new Rect(r.X + 6 + w, r.Y + 4, 1.5f, r.H - 8), Theme.Text);
        canvas.Clip(before);
        if (!commit) return false;
        focus = null;
        committed = text;
        return text != value;
    }

    // ---- rows, tabs, toggles, scrolling ----

    /// <summary>A full-width row with left-aligned text (lists, trees): returns true when clicked.</summary>
    public bool Row(Rect r, string text, bool selected = false, string id = null, float indent = 0, Color? color = null)
    {
        placed[id ?? text] = r;
        bool hover = r.Contains(input.Pointer);
        if (selected) canvas.Fill(r, new Color(Theme.Accent.r, Theme.Accent.g, Theme.Accent.b, 0.45f));
        else if (hover) canvas.Fill(r, Theme.ButtonHover);
        canvas.Text(r.X + 6 + indent, r.Y + (r.H - 16) / 2, text, color ?? Theme.Text);
        return Clicked(r);
    }

    /// <summary>A tab strip: returns the active tab (changed when one is clicked).</summary>
    public int Tabs(Rect row, ReadOnlySpan<string> labels, int active, string idPrefix = "tab ")
    {
        float x = row.X;
        for (int i = 0; i < labels.Length; i++)
        {
            float w = canvas.Measure(labels[i]) + 22;
            var r = new Rect(x, row.Y, w, row.H);
            placed[idPrefix + labels[i]] = r;
            bool on = i == active;
            canvas.Fill(r, on ? Theme.Panel : Theme.Button);
            if (on) canvas.Fill(new Rect(r.X, r.Y, r.W, 2), Theme.Accent);
            canvas.Text(r.X + 11, r.Y + (r.H - 16) / 2, labels[i], on ? Theme.Text : Theme.Dim);
            if (Clicked(r)) active = i;
            x += w + 2;
        }
        return active;
    }

    public bool Toggle(Rect r, string id, bool on)
    {
        placed[id] = r;
        var box = new Rect(r.X, r.Y + (r.H - 14) / 2, 14, 14);
        canvas.Fill(box, on ? Theme.Accent : Theme.Button);
        canvas.Outline(box, Theme.PanelEdge, 1);
        return Clicked(r);
    }

    readonly Dictionary<string, float> scrolls = new();

    /// <summary>Starts a scrolling list in <paramref name="area"/>: clips to it and returns the first row's top.
    /// Call <see cref="EndScroll"/> with the list's full height.</summary>
    public float BeginScroll(Rect area, string id)
    {
        float y = scrolls.GetValueOrDefault(id);
        if (input.Wheel != 0 && area.Contains(input.Pointer)) y = Math.Max(0, y - input.Wheel * 3 * Theme.Row);
        scrolls[id] = y;
        canvas.ClipWithin(area);
        return area.Y - y;
    }

    public void EndScroll(Rect area, string id, float contentHeight)
    {
        float max = Math.Max(0, contentHeight - area.H);
        float y = Math.Min(scrolls.GetValueOrDefault(id), max);
        scrolls[id] = y;
        canvas.NoClip();
        if (max > 0)
        {
            float h = area.H * area.H / contentHeight;
            canvas.Fill(new Rect(area.Right - 4, area.Y + (area.H - h) * (y / max), 3, h), Theme.PanelEdge);
        }
    }

    public Rect? Find(string label) => placed.TryGetValue(label, out var r) ? r : null;

    /// <summary>Names a spot that isn't a widget (a gizmo handle), so scripts can click or drag it.</summary>
    public void Place(string id, Rect r) => placed[id] = r;
    public UiCanvas Canvas => canvas;

    /// <summary>Marks a rectangle as UI (the pointer over it isn't over the view).</summary>
    public void Panel(Rect r)
    {
        canvas.Fill(r, Theme.Panel);
        if (r.Contains(input.Pointer)) PointerOverUi = true;
    }

    /// <summary>A click is a release over the widget whose press also began over it.</summary>
    public bool Clicked(Rect r) => input.Released && r.Contains(input.Pointer) && r.Contains(downAt) && canvas.Clipped.Contains(input.Pointer);

    public bool Button(Rect r, string label, bool active = false, string id = null)
    {
        placed[id ?? label] = r;
        bool hover = r.Contains(input.Pointer);
        if (hover) PointerOverUi = true;
        canvas.Fill(r, active ? Theme.Accent : hover ? Theme.ButtonHover : Theme.Button);
        canvas.TextIn(r, label, active ? new Color(1, 1, 1) : Theme.Text);
        return Clicked(r);
    }

    public void Label(float x, float y, ReadOnlySpan<char> text, Color? color = null, TextSize size = TextSize.Normal)
        => canvas.Text(x, y, text, color ?? Theme.Text, size);

    public void Heading(ref Rect area, string text)
    {
        var (top, rest) = area.TakeTop(Theme.Row);
        canvas.Text(top.X + Theme.Pad, top.Y + 6, text, Theme.Dim);
        area = rest;
    }

    /// <summary>A row of buttons sharing the width: returns the index clicked, or -1.</summary>
    public int Buttons(Rect row, ReadOnlySpan<string> labels, int active = -1, string idPrefix = null)
    {
        int n = labels.Length, clicked = -1;
        float w = (row.W - Theme.Gap * (n - 1)) / n;
        for (int i = 0; i < n; i++)
        {
            var r = new Rect(row.X + i * (w + Theme.Gap), row.Y, w, row.H);
            if (Button(r, labels[i], i == active, idPrefix == null ? null : idPrefix + labels[i])) clicked = i;
        }
        return clicked;
    }
}
