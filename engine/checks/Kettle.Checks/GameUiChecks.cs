using Kettle.GameUI;

namespace Kettle.Checks;

/// <summary>Milestone 12b's game UI: a menu declared in code each frame, laid out, driven by a pad, a mouse and the
/// keyboard (gameui-menu); text shaped, wrapped and turned into glyphs (gameui-text); and the canvas drawn by the
/// GPU over a scene (gameui-picture).</summary>
static class GameUiChecks
{
    static UiTextEngine text;

    internal static UiTextEngine Text()
    {
        if (text != null) return text;
        try { text = new UiTextEngine(UiFontFamily.SystemSans()); }
        catch (FileNotFoundException e) { throw new SkipCheck("no system font: " + e.Message); }
        return text;
    }

    internal static readonly UiStyle Panel = new()
    {
        Name = "panel", Width = UiSize.Px(320), Padding = new UiEdges(20), Gap = 10, AlignItems = UiAlign.Stretch,
        Position = UiPosition.Anchored, Anchor = new(0.5f, 0.5f), Pivot = new(0.5f, 0.5f),
        Background = new UiColor(24, 28, 40, 230), Radius = new UiCorners(14), ShadowColor = new UiColor(0, 0, 0, 120), ShadowBlur = 24,
    };
    internal static readonly UiStyle Title = new() { Name = "title", Text = new UiTextStyle { Size = 30, Color = new UiColor(255, 236, 200) } };
    internal static readonly UiStyle Button = new()
    {
        Name = "button", Height = UiSize.Px(44), Padding = new UiEdges(12, 0), Justify = UiJustify.Center, Focusable = true,
        Background = new UiColor(60, 70, 96), Radius = new UiCorners(8), Text = new UiTextStyle { Size = 18 },
        Focus = new UiStateStyle { Background = new UiColor(232, 137, 74), Scale = 1.04f },
        Hover = new UiStateStyle { Background = new UiColor(80, 92, 124) },
    };
    internal static readonly UiStyle Field = new()
    {
        Name = "field", Height = UiSize.Px(40), Padding = new UiEdges(10, 0), Justify = UiJustify.Center, Focusable = true,
        Background = new UiColor(12, 14, 20), BorderWidth = 1, BorderColor = new UiColor(120, 130, 160), Radius = new UiCorners(6),
        Text = new UiTextStyle { Size = 17 },
    };

    internal sealed class Menu
    {
        public readonly UiTextBuffer Name = new() { Hint = "Your name" };
        public int Plays, Options, Quits;
        public string Typed;

        public void Declare(Ui ui)
        {
            ui.Begin("menu", Panel);
            ui.Label("title", "Meadow", Title);
            if (ui.Button("play", "Play", Button)) Plays++;
            ui.DefaultFocus();
            if (ui.Button("options", "Options", Button)) Options++;
            var f = ui.TextField("name", Name, Field);
            if (f.Submitted) Typed = Name.Text;
            if (ui.Button("quit", "Quit", Button)) Quits++;
            ui.End();
        }
    }

    static UiNodeView Find(Ui ui, string name)
    {
        UiNodeView Walk(UiNodeView v)
        {
            if (v.IsNull) return v;
            if (v.Name == name) return v;
            for (var c = v.FirstChild; !c.IsNull; c = c.Next) { var f = Walk(c); if (!f.IsNull) return f; }
            return default;
        }
        return Walk(ui.RootView);
    }

    [Check("gameui-menu", Order = 81)]
    static void MenuCheck()
    {
        var ui = new Ui(Text());
        var input = new UiInput();
        var menu = new Menu();
        const float W = 1280, H = 720, dt = 1 / 60f;
        void Frame() { ui.BeginFrame(W, H, dt, input); menu.Declare(ui); ui.EndFrame(); }

        Frame();
        var panel = Find(ui, "menu");
        Expect.That(!panel.IsNull, "the menu panel exists");
        Expect.That(MathF.Abs(panel.X + panel.Width / 2 - W / 2) < 1 && MathF.Abs(panel.Y + panel.Height / 2 - H / 2) < 1,
            $"the panel is centred, at ({panel.X}, {panel.Y}) {panel.Width}×{panel.Height}");
        var play = Find(ui, "play"); var options = Find(ui, "options"); var quit = Find(ui, "quit"); var name = Find(ui, "name");
        Expect.That(play.Width == 280 && play.Height == 44, $"buttons stretch to the panel's inner width (280×44), got {play.Width}×{play.Height}");
        Expect.That(MathF.Abs(options.Y - (play.Y + 44 + 10)) < 0.5f && name.Y > options.Y && quit.Y > name.Y, "the column stacks them with a 10 px gap");
        var title = Find(ui, "title");
        Expect.That(title.Height > 30 && title.Height < 45 && title.Width > 60, $"the title is measured from its font ({title.Width}×{title.Height})");

        // a pad: down moves focus from Play (the default) to Options; submit presses it
        input.NavDevice = true;
        Frame();
        Expect.Equal("play", ui.FocusedName, "Play has focus at first");
        input.Down = true; Frame(); input.Down = false; Frame();
        Expect.Equal("options", ui.FocusedName, "down moves focus to Options");
        input.Submit = true; Frame(); input.Submit = false; Frame(); Frame();
        Expect.Equal(1, menu.Options, "submit presses the focused button once");
        input.Up = true; Frame(); input.Up = false; Frame();
        Expect.Equal("play", ui.FocusedName, "up comes back to Play");

        // the mouse: press and release on Quit
        input.NavDevice = false;
        // node positions are relative to their parent; the panel is the root's child
        float qx = panel.X + quit.X + quit.Width / 2, qy = panel.Y + quit.Y + quit.Height / 2;
        input.AddPointer(0, qx, qy, false); Frame();
        input.ClearPointers(); input.AddPointer(0, qx, qy, true); Frame();
        input.ClearPointers(); input.AddPointer(0, qx, qy, false); Frame();
        Expect.Equal(1, menu.Quits, "a click on Quit presses it");
        Expect.Equal(0, menu.Plays, "and nothing else");

        // the keyboard: click into the field, type, fix a letter, press enter
        float nx = panel.X + name.X + 20, ny = panel.Y + name.Y + name.Height / 2;
        input.ClearPointers(); input.AddPointer(0, nx, ny, true); Frame();
        input.ClearPointers(); input.AddPointer(0, nx, ny, false); Frame();
        Expect.Equal("name", ui.FocusedName, "a click focuses the text field");
        input.AddText("Bardx"); Frame(); input.TextLength = 0;
        input.KeysDown[(int)UiKey.Backspace] = true; Frame(); input.KeysDown[(int)UiKey.Backspace] = false; Frame();
        input.KeysDown[(int)UiKey.Enter] = true; Frame(); input.KeysDown[(int)UiKey.Enter] = false; Frame();
        Expect.Equal("Bard", menu.Name.Text, "typing and backspace edit the field");
        Expect.Equal("Bard", menu.Typed, "enter submits it");

        // steady frames skip layout and allocate nothing
        input.ClearPointers();
        for (int i = 0; i < 60; i++) Frame();
        int runs = ui.LayoutRuns;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 300; i++) Frame();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Expect.Equal(runs, ui.LayoutRuns, "steady frames don't lay out again");
        Expect.Equal(0L, bytes, "bytes allocated over 300 steady frames");
        Expect.That(ui.Canvas.ShapeCount > 6, $"the canvas holds the menu's shapes ({ui.Canvas.ShapeCount})");
        // styles from a sheet: extends, colours, edges, enums by name, state styles
        var sheet = UiStyleSheet.Parse("""
            { "button": { "padding": [16, 8], "radius": 8, "background": "#2a3142", "direction": "row", "width": "grow", "focus": { "borderColor": "#5ac8fa" } },
              "danger": { "extends": "button", "background": "#7a2030" } }
            """);
        var danger = sheet["danger"];
        Expect.That(danger.Padding.L == 16 && danger.Padding.T == 8 && danger.Radius.TL == 8, "a sheet's edges and radii");
        Expect.That(danger.Background.R == 0x7a && danger.Direction == UiDirection.Row && danger.Width.Mode == UiSizeMode.Grow, "extends, then overrides; enums and sizes by name");
        Expect.That((danger.Focus?.BorderColor?.Packed >> 16 & 0xff) == 0xfa, "state styles come along");
        Note.Add($"menu: centred panel, column layout, pad focus and submit, mouse click, typing; {ui.Canvas.ShapeCount} shapes; 300 steady frames allocate {bytes} B, no layout");
    }

    [Check("gameui-text", Order = 82)]
    static void TextCheck()
    {
        var t = Text();
        var style = new UiTextStyle { Size = 20 };
        var one = t.Shape("Hello, meadow", style, 0);
        var two = t.Shape("Hello, meadow", style, 0);
        Expect.That(ReferenceEquals(one, two), "the same text and style is shaped once and cached");
        Expect.That(one.Width > 80 && one.Width < 200, $"\"Hello, meadow\" at 20 px is a sensible width ({one.Width})");
        var av = t.Shape("AV", style, 0); var a = t.Shape("A", style, 0); var v = t.Shape("V", style, 0);
        Note.Add($"kerning: AV {av.Width:F1} vs A+V {a.Width + v.Width:F1}");
        var wrapped = t.Shape("The bard walked out across the meadow and sang to the hills", style, 160);
        Expect.That(wrapped.LineCount >= 3 && wrapped.Width <= 160.5f, $"wrapping at 160 px gives several lines ({wrapped.LineCount}, {wrapped.Width})");
        var cut = t.Shape("A very long title that cannot fit", new UiTextStyle { Size = 20, Wrap = false }, 120);
        Expect.That(cut.Width <= 120.5f, $"a line too long is cut with an ellipsis ({cut.Width})");
        Note.Add($"text: cached shaping, {wrapped.LineCount} wrapped lines, ellipsis; atlas {t.Atlas.Size}²");
    }
}
