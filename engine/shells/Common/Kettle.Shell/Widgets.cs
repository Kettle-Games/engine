using System.Numerics;
using Kettle.UI;

namespace Kettle.Shells;

// the shell's own rectangle, not Unity's Kettle.Rect
using Rect = Kettle.UI.Rect;

/// <summary>Immediate-mode widgets over a canvas: drawn and hit-tested in the same call, so nothing is kept between
/// frames except where each label was (for scripted clicks) and which widget the pointer went down on.</summary>
public sealed class Widgets
{
    readonly Dictionary<string, Rect> placed = new();
    UiCanvas canvas;
    ShellInput input;
    Vector2 downAt = new(-1, -1);
    public bool PointerOverUi { get; private set; }
    /// <summary>Where a window drawn later this frame lies over what's drawn now: no clicks get through it.</summary>
    public Rect Covered;
    /// <summary>The frame before this one ended in an exception: nothing it left half done is carried on.</summary>
    public bool Recovering { get; private set; }
    bool open;

    public void Begin(UiCanvas c, in ShellInput i)
    {
        canvas = c; input = i;
        c.TextShadow = Theme.Current.TextShadow;
        placed.Clear();
        PointerOverUi = false;
        Covered = default;
        Recovering = open;   // End never came
        open = true;
        if (Recovering) { focus = null; focusSeen = focusedNow = false; downAt = new(-1, -1); }
        if (i.Pressed) downAt = i.Pointer;
    }

    public void End()
    {
        open = false;
        if (input.Released) downAt = new(-1, -1);
        if (focus != null && !focusSeen) focus = null;   // its field wasn't drawn this frame: the edit is dropped
        focusSeen = false;
        focusedNow = false;
    }

    public ShellInput Input => input;

    /// <summary>Marks <paramref name="r"/> as UI under the pointer (clicks there aren't the scene's).</summary>
    public void Over(Rect r) { if (r.Contains(input.Pointer)) PointerOverUi = true; }

    // ---- text fields: one has the keyboard at a time ----

    string focus;
    bool focusSeen, selectAll;
    readonly System.Text.StringBuilder buffer = new();

    /// <summary>Whether a text field has the keyboard (shells skip their key shortcuts then).</summary>
    public bool Typing => focus != null;

    /// <summary>The field that has the keyboard (null: none).</summary>
    public string Focused => focus;

    /// <summary>Gives field <paramref name="id"/> the keyboard (Ctrl K's search), starting from
    /// <paramref name="value"/>, all of it selected so typing replaces it.</summary>
    public void Focus(string id, string value = "")
    {
        focus = id; focusSeen = true; selectAll = true; focusedNow = true;
        buffer.Clear().Append(value);
        draft = value;
    }

    /// <summary>Takes the keyboard back from whichever field has it (the edit is dropped).</summary>
    public void Unfocus() => focus = null;

    string draft = "";
    bool focusedNow;   // given the keyboard this frame (by a click elsewhere: that press doesn't commit it)
    /// <summary>The focused field's text as typed so far (search as you type); made again only when it changes.</summary>
    public string Draft => focus == null ? "" : draft;

    /// <summary>A one-line text field. Clicking it takes the keyboard with all its text selected; Enter or clicking
    /// elsewhere commits (returns true with the text), Escape drops the edit. An empty field shows the dim hint; an
    /// <paramref name="icon"/> (a filter's search glass) leads it.</summary>
    /// <param name="lead">Room kept before the text, for something the caller draws there (a vector chip's axis letter).</param>
    public bool TextField(Rect r, string id, string value, out string committed, string hint = null, Icon icon = Icon.None, TextSize size = TextSize.Normal, float lead = 0)
    {
        committed = null;
        placed[id] = r;
        bool mine = focus == id;
        if (!mine && Clicked(r)) { focus = id; mine = true; selectAll = true; buffer.Clear().Append(value); draft = value ?? ""; }
        if (r.Contains(input.Pointer)) PointerOverUi = true;
        Theme.DrawControl(canvas, r, mine ? Theme.Field : Theme.Button);
        float inset = MathF.Max(5, Theme.Current.ControlRadius * 0.7f) + lead;
        if (icon != Icon.None)
        {
            Icons.Draw(canvas, icon, new Vector2(r.X + inset + 6, r.Center.Y), 12, Theme.Dim);
            inset += 18;
        }
        if (!mine)
        {
            var was = canvas.ClipWithin(r);
            if (string.IsNullOrEmpty(value) && hint != null) canvas.Text(r.X + inset, TextY(r, size), hint, Theme.Dim, size);
            else canvas.Text(r.X + inset, TextY(r, size), value, Theme.Text, size);
            canvas.Clip(was);
            return false;
        }
        focusSeen = true;
        if (input.Typed != null)
        {
            if (selectAll) { buffer.Clear(); selectAll = false; }
            foreach (var rune in input.Typed.EnumerateRunes()) buffer.Append(rune.ToString());   // half a surrogate pair becomes U+FFFD: no file holds one
        }
        if (input.Key(ShellKeys.Backspace) && buffer.Length > 0) { if (selectAll) buffer.Clear(); else buffer.Length -= buffer.Length > 1 && char.IsLowSurrogate(buffer[^1]) && char.IsHighSurrogate(buffer[^2]) ? 2 : 1; selectAll = false; }
        if (input.Key(ShellKeys.Ctrl | ShellKeys.A)) selectAll = true;
        if (input.Typed != null || input.Key(ShellKeys.Backspace)) draft = buffer.ToString();
        bool commit = input.Key(ShellKeys.Enter) || input.Key(ShellKeys.Tab) || (input.Pressed && !r.Contains(input.Pointer) && !focusedNow);
        if (input.Key(ShellKeys.Escape)) { focus = null; return false; }
        if (Theme.Current.ControlRadius <= 0) canvas.Outline(r, Theme.Accent, 1);
        else canvas.Fill(new Rect(r.X + inset, r.Bottom - 2, r.W - 2 * inset, 1.5f), Theme.Accent);
        string text = draft;
        var before = canvas.ClipWithin(r);
        float w = canvas.Text(r.X + inset, TextY(r, size), text, Theme.Text, size);
        if (text.Length == 0 && hint != null) canvas.Text(r.X + inset + 4, TextY(r, size), hint, Theme.Dim with { a = Theme.Dim.a * 0.7f }, size);
        if (selectAll && text.Length > 0) canvas.Fill(new Rect(r.X + inset - 1, r.Y + 3, w + 2, r.H - 6), Theme.Accent with { a = 0.35f });
        else canvas.Fill(new Rect(r.X + inset + 1 + w, r.Y + 4, 1.5f, r.H - 8), Theme.Text);
        canvas.Clip(before);
        if (!commit) return false;
        focus = null;
        committed = text;
        return text != value;
    }

    /// <summary>The top of a line of text centred in a row.</summary>
    public float TextY(Rect r, TextSize size = TextSize.Normal) => r.Y + MathF.Round((r.H - canvas.LineHeight(size)) / 2);

    // ---- rows, tabs, toggles, scrolling ----

    /// <summary>A full-width row with left-aligned text (lists, trees): returns true when clicked.</summary>
    public bool Row(Rect r, string text, bool selected = false, string id = null, float indent = 0, Color? color = null)
    {
        placed[id ?? text] = r;
        bool hover = r.Contains(input.Pointer);
        if (selected) Theme.DrawControl(canvas, r, Theme.Selection);
        else if (hover) Theme.DrawControl(canvas, r, Theme.ButtonHover);
        canvas.Text(r.X + 6 + indent, TextY(r), text, color ?? Theme.Text);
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
            if (Theme.Current.ControlRadius > 0)
            {
                // Frost: the active tab is a soft pill, the others just text
                if (on) Theme.DrawControl(canvas, r.Inset(2), Theme.Button);
                else if (r.Contains(input.Pointer)) Theme.DrawControl(canvas, r.Inset(2), Theme.Button with { a = Theme.Button.a * 0.5f });
            }
            else
            {
                canvas.Fill(r, on ? Theme.Panel : Theme.Button);
                if (on) canvas.Fill(new Rect(r.X, r.Y, r.W, 2), Theme.Accent);
            }
            canvas.Text(r.X + 11, TextY(r), labels[i], on ? Theme.Text : Theme.Dim);
            if (Clicked(r)) active = i;
            x += w + 2;
        }
        return active;
    }

    public bool Toggle(Rect r, string id, bool on)
    {
        placed[id] = r;
        var box = new Rect(r.X, r.Y + (r.H - 14) / 2, 14, 14);
        if (Theme.Current.ControlRadius > 0) canvas.RoundFill(box, 4, on ? Theme.Accent : Theme.Button);
        else
        {
            canvas.Fill(box, on ? Theme.Accent : Theme.Button);
            canvas.Outline(box, Theme.PanelEdge, 1);
        }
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

    /// <summary>A list's scroll offset (points from its top), to read or to bring a row into view.</summary>
    public float ScrollOf(string id) => scrolls.GetValueOrDefault(id);
    public void ScrollTo(string id, float offset) => scrolls[id] = Math.Max(0, offset);

    public void EndScroll(Rect area, string id, float contentHeight)
    {
        float max = Math.Max(0, contentHeight - area.H);
        float y = Math.Min(scrolls.GetValueOrDefault(id), max);
        scrolls[id] = y;
        canvas.NoClip();
        if (max > 0)
        {
            float h = area.H * area.H / contentHeight;
            var bar = new Rect(area.Right - 4, area.Y + (area.H - h) * (y / max), 3, h);
            if (Theme.Current.ControlRadius > 0) canvas.RoundFill(bar, 1.5f, Theme.PanelEdge); else canvas.Fill(bar, Theme.PanelEdge);
        }
    }

    public Rect? Find(string label) => placed.TryGetValue(label, out var r) ? r : null;

    /// <summary>Names a spot that isn't a widget (a gizmo handle), so scripts can click or drag it.</summary>
    public UiCanvas Canvas => canvas;
    public void Place(string id, Rect r) => placed[id] = r;

    /// <summary>Marks a rectangle as UI (the pointer over it isn't over the view).</summary>
    public void Panel(Rect r)
    {
        Theme.DrawPanel(canvas, r);
        if (r.Contains(input.Pointer)) PointerOverUi = true;
    }

    /// <summary>A panel with its own corner radius (a pill).</summary>
    public void Panel(Rect r, float radius)
    {
        Theme.DrawPanel(canvas, r, radius);
        if (r.Contains(input.Pointer)) PointerOverUi = true;
    }

    /// <summary>A click is a release over the widget whose press also began over it.</summary>
    public bool Clicked(Rect r) => input.Released && r.Contains(input.Pointer) && r.Contains(downAt) && canvas.Clipped.Contains(input.Pointer) && !Covered.Contains(input.Pointer);

    public bool Button(Rect r, string label, bool active = false, string id = null)
    {
        placed[id ?? label] = r;
        bool hover = r.Contains(input.Pointer);
        if (hover) PointerOverUi = true;
        Theme.DrawControl(canvas, r, active ? Theme.Accent : hover ? Theme.ButtonHover : Theme.Button);
        canvas.TextIn(r, label, active ? Theme.OnAccent : Theme.Text);
        return Clicked(r);
    }

    public void Label(float x, float y, ReadOnlySpan<char> text, Color? color = null, TextSize size = TextSize.Normal)
        => canvas.Text(x, y, text, color ?? Theme.Text, size);

    public void Heading(ref Rect area, string text)
    {
        var (top, rest) = area.TakeTop(Theme.Row);
        canvas.Text(top.X + Theme.Pad, TextY(top), text, Theme.Dim);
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
