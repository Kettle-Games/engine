using System.Numerics;
using Kettle.Kernel;
using Kettle.Shells;
using Kettle.Shells.Level;
using Kettle.Shells.Studio;
using Kettle.UI;

namespace Kettle.Checks;

// the shell's own rectangle, not Unity's Kettle.Rect
using Rect = Kettle.UI.Rect;

/// <summary>The editor lane: UI scale, the scene view's camera controls, themes. Both shells run in-process on a
/// copy of Meadow with a canvas and no GPU.</summary>
static class EditorChecks
{
    sealed class Rig : IDisposable
    {
        public readonly Kernel.Kernel K;
        public Rig(string name)
        {
            string dir = Paths.Scratch(name);
            KernelChecks.CopyMeadow(dir);
            K = Kernel.Kernel.Open(dir);
            new LiveBridge(K, new Runtime { Deterministic = true }).Start();
        }
        public void Dispose() => K.Dispose();
    }

    static readonly ShellInput Idle = new() { Pointer = new(-1, -1) };

    static UiCanvas CanvasAt(float scale, out UiFont font)
    {
        font = UiFont.LoadSystem(Theme.TextNormal, Theme.TextLarge, scale);
        var c = new UiCanvas(font, scale) { RecordOverflows = true };
        c.Begin((int)MathF.Round(1280 * scale), (int)MathF.Round(720 * scale));
        return c;
    }

    [Check("ui-scale", Order = 52)]
    static void UiScale()
    {
        using var rig = new Rig("ui-scale");
        var k = rig.K;
        Expect.That(k.Run("select World/Oak", Who.Check).Ok, "select the oak");
        string[] levelLabels = { "Select", "Pine", "Undo", "Save", "tab Inspector", "tab History", "x +", "turn -", "grid 2", "Delete" };
        string[] studioLabels = { "Save", "Step", "new object", "hierarchy World/Oak", "tab Console", "inspector name", "inspector parent", "add component", "inspector delete" };
        Dictionary<string, Rect> levelAt1 = null, studioAt1 = null;
        float measureAt1 = 0;
        foreach (float scale in new[] { 1f, 1.5f, 2f })
        {
            var c = CanvasAt(scale, out var font);
            Expect.Equal(1280f, c.Width, $"{scale}x: the canvas is 1280 points wide");
            if (font != null)
            {
                Expect.Equal(Theme.TextNormal, font.Size(TextSize.Normal), $"{scale}x: text is {Theme.TextNormal} pt");
                Expect.That(MathF.Abs(font.Size(TextSize.Normal) * font.Scale - Theme.TextNormal * scale) < 0.01f, $"{scale}x: baked at {Theme.TextNormal * scale} px");
                // the same word is the same width in points (to a pixel), so its pixels grow with the scale
                float m = c.Measure("Hierarchy and Inspector");
                if (scale == 1) measureAt1 = m;
                else Expect.That(MathF.Abs(m - measureAt1) <= 2, $"{scale}x: a line measures {m} pt, {measureAt1} at 1x");
            }

            var level = new LevelShell(k);
            var levelRects = Layout(level, c, levelLabels, scale, () => { for (int t = 0; t < 3; t++) { level.RightTab = t; level.Frame(Idle, c, null); Fits(c, $"level {scale}x tab {t}"); } level.RightTab = 0; });
            var studio = new StudioShell(k);
            var studioRects = Layout(studio, c, studioLabels, scale, () => { for (int t = 0; t < 4; t++) { studio.BottomTab = t; studio.Frame(Idle, c, null); Fits(c, $"studio {scale}x tab {t}"); } studio.BottomTab = 0; });
            studio.Dispose();

            // laid out in points: every widget is where it was at 1x (to a point: text widths round to pixels); in pixels,
            // it is scale times as big
            if (scale == 1) { levelAt1 = levelRects; studioAt1 = studioRects; }
            else
            {
                Same(levelAt1, levelRects, $"level {scale}x");
                Same(studioAt1, studioRects, $"studio {scale}x");
            }
            // clips are in points, inside the canvas (the overlay scales them to pixels)
            foreach (var b in c.Batches)
                Expect.That(b.Clip.X >= -0.01f && b.Clip.Y >= -0.01f && b.Clip.Right <= c.Width + 0.01f && b.Clip.Bottom <= c.Height + 0.01f,
                    $"{scale}x: a clip {b.Clip} leaves the {c.Width}x{c.Height} pt canvas");
            Expect.Equal((int)MathF.Round(1280 * scale), c.PixelWidth, $"{scale}x: pixel width");
        }

        // the clip test itself: a label too wide for its button counts
        var probe = CanvasAt(1, out var probeFont);
        if (probeFont != null)
        {
            probe.TextIn(new Rect(0, 0, 20, 20), "Much too long", Color.white);
            Expect.Equal(1, probe.Overflows, "a label wider than its rectangle is counted as clipped");
        }

        // the settings file: auto, a number or a percentage
        Expect.Equal<float?>(null, EditorSettings.ParseScale("auto"), "auto follows the display");
        Expect.Equal<float?>(1.5f, EditorSettings.ParseScale("150%"), "150%");
        Expect.Equal<float?>(2f, EditorSettings.ParseScale("2"), "2");
        string file = Path.Combine(Paths.Scratch("ui-scale-settings"), "editor.json");
        var settings = EditorSettings.Load(file);
        settings.UiScale = 1.25f;
        settings.Save();
        Expect.Equal<float?>(1.25f, EditorSettings.Load(file).UiScale, "a saved scale reads back");
        Note.Add($"both shells at 1x, 1.5x and 2x: {levelLabels.Length + studioLabels.Length} widgets in the same place in points, nothing clipped");
    }

    static Dictionary<string, Rect> Layout(IShell shell, UiCanvas c, string[] labels, float scale, Action allTabs)
    {
        shell.Frame(Idle, c, null);
        shell.Frame(Idle, c, null);
        var rects = new Dictionary<string, Rect>();
        foreach (var l in labels)
            rects[l] = shell.Find(l) ?? throw new CheckFailed($"{shell.Name} {scale}x: no \"{l}\"");
        Fits(c, $"{shell.Name} {scale}x");
        allTabs();
        return rects;
    }

    static void Fits(UiCanvas c, string what)
    {
        if (c.Font == null) return;
        Expect.That(c.Overflows == 0, $"{what}: {c.Overflows} text runs don't fit, the first \"{c.FirstOverflow}\"");
    }

    static void Same(Dictionary<string, Rect> a, Dictionary<string, Rect> b, string what)
    {
        foreach (var (label, r) in a)
        {
            var o = b[label];
            Expect.That(MathF.Abs(r.X - o.X) <= 1 && MathF.Abs(r.Y - o.Y) <= 1 && MathF.Abs(r.W - o.W) <= 1 && MathF.Abs(r.H - o.H) <= 1,
                $"{what}: \"{label}\" moved in points: {r} at 1x, {o}");
        }
    }
}
