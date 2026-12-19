using System.Numerics;
using Kettle.UI;

namespace Kettle.Shells;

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
    public const float Row = 26, Pad = 8, Gap = 4;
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

    public void End() { if (input.Released) downAt = new(-1, -1); }

    public Rect? Find(string label) => placed.TryGetValue(label, out var r) ? r : null;
    public UiCanvas Canvas => canvas;

    /// <summary>Marks a rectangle as UI (the pointer over it isn't over the view).</summary>
    public void Panel(Rect r)
    {
        canvas.Fill(r, Theme.Panel);
        if (r.Contains(input.Pointer)) PointerOverUi = true;
    }

    /// <summary>A click is a release over the widget whose press also began over it.</summary>
    public bool Clicked(Rect r) => input.Released && r.Contains(input.Pointer) && r.Contains(downAt);

    public bool Button(Rect r, string label, bool active = false, string id = null)
    {
        placed[id ?? label] = r;
        bool hover = r.Contains(input.Pointer);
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
