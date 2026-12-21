using System.Globalization;
using System.Numerics;
using Kettle.Kernel;
using Kettle.UI;

namespace Kettle.Shells.Studio;

using Rect = Kettle.UI.Rect;

/// <summary>The kettle menu (docs/EditorLook.md round 4): the kettle at the far left of the scene corner opens the
/// project's menu: its name and size, Switch project…, Project settings, Build and publish…, Preferences, Theme,
/// Keyboard shortcuts, Help and docs, Quit. Keyboard shortcuts opens its own window over the game, like the library.</summary>
public sealed partial class StudioShell
{
    /// <summary>The host's Quit (the menu's last row); null: not offered.</summary>
    public Action Quit;
    /// <summary>The host keeps the theme chosen in the menu (a built-in name, or a theme file's in the theme folders).</summary>
    public event Action<string> ThemeChosen;
    /// <summary>The menu's New theme: the host writes a theme file from the one in use (a shell writes no files), uses
    /// it and says where it is, to edit live.</summary>
    public event Action NewThemeAsked;
    /// <summary>The host keeps the panels chosen in the menu: true for solid, false for glass.</summary>
    public event Action<bool> PanelsChosen;
    /// <summary>The host keeps the highlight chosen in the menu ("#2270E8").</summary>
    public event Action<string> HighlightChosen;
    static readonly string[] HighlightIds = Array.ConvertAll(Theme.Highlights, h => "highlight " + h.name.ToLowerInvariant());
    static readonly Color[] HighlightColours = Array.ConvertAll(Theme.Highlights, h => ThemeData.ParseColor(h.hex, "highlight"));
    /// <summary>The keyboard shortcuts window, open over the game.</summary>
    public bool ShortcutsOpen;
    string projectSize;

    // EditorSpec 4.13: three groups with rules between them; a key or › at the right
    static readonly (Icon icon, string label, string id, string key)[][] KettleGroups =
    {
        new[]
        {
            (Icon.SwitchProject, "Switch project…", "kettle switch project", "Ctrl O"),
            (Icon.Settings, "Project settings", "kettle project settings", "›"),
            (Icon.Build, "Build and publish…", "kettle build", "Ctrl B"),
        },
        new[]
        {
            (Icon.Profile, "Preferences", "kettle preferences", "Ctrl ,"),
            (Icon.Theme, "Theme", "kettle theme", "›"),
            (Icon.Keyboard, "Keyboard shortcuts", "kettle shortcuts", "Ctrl /"),
        },
        new[]
        {
            (Icon.Help, "Help and docs", "kettle help", "F12"),
            (Icon.Quit, "Quit Kettle", "kettle quit", "Ctrl Q"),
        },
    };
    /// <summary>The kettle menu's Theme › submenu is open.</summary>
    bool themeMenuOpen;
    /// <summary>The themes to choose (built in, then the theme folders' files), listed each time the menu opens.</summary>
    List<(string Name, string Label, string Source)> themeChoices;

    void OpenKettleMenu()
    {
        Showing = Showing == Menu.Kettle ? Menu.None : Menu.Kettle;
        if (Showing != Menu.Kettle) return;
        // the project's size, counted once on opening
        long bytes = 0;
        int files = 0;
        if (k.Workspace?.Root != null)
            foreach (var f in k.Workspace.Files.All)
            {
                files++;
                try { var info = new FileInfo(k.Workspace.Abs(f.Path)); if (info.Exists) bytes += info.Length; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
            }
        projectSize = $"Kettle project · {files.ToString("N0", CultureInfo.InvariantCulture)} assets";
        themeMenuOpen = false;
        themeChoices = null;
    }

    static string Bytes(long n) => n switch
    {
        < 1024 => $"{n} B",
        < 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{n / 1024.0:0.#} KB"),
        < 1024L * 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{n / (1024.0 * 1024):0.#} MB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{n / (1024.0 * 1024 * 1024):0.##} GB"),
    };

    /// <summary>The kettle menu (EditorSpec 4.13, R4Menu): 280 wide; the project's tile, name and size; three groups
    /// of rows 32 high (icon 15, key or › at the right); Theme › opens its submenu beside it.</summary>
    void KettleMenu(Rect under)
    {
        var c = ui.Canvas;
        const float w = 280, rowH = 32, pad = 6;
        float h = pad + 8 + 34 + 10 + 1 + pad + pad;
        foreach (var g in KettleGroups) h += g.Length * rowH;
        h += (KettleGroups.Length - 1) * 9;
        var panel = new Rect(under.X, under.Y, w, h);
        ui.Panel(panel, 14);
        ui.Place("kettle panel", panel);
        // the header: the project's tile (its colour, its initial), its name over "Kettle project · N assets"
        string name = k.Project?.Name ?? "Project";
        var tile = new Rect(panel.X + pad + 10, panel.Y + pad + 8, 34, 34);
        c.RoundFill(tile, 9, ProjectColour(name));
        var shadow = c.TextShadow;
        c.TextShadow = default;
        string initial = name.Length > 0 ? name[..1].ToUpperInvariant() : "?";
        c.Text(tile.X + MathF.Round((tile.W - c.Measure(initial, TextSize.LargeBold)) / 2), tile.Y + MathF.Round((tile.H - c.LineHeight(TextSize.LargeBold)) / 2), initial, Color.white, TextSize.LargeBold);
        c.TextShadow = shadow;
        float tx = tile.Right + 10, nameH = c.LineHeight(TextSize.Bold), subH = c.LineHeight(TextSize.Small);
        float ty = tile.Y + MathF.Round((tile.H - nameH - 1 - subH) / 2);
        c.Text(tx, ty, name, Theme.Text, TextSize.Bold);
        c.Text(tx, ty + nameH + 1, projectSize ?? "", Theme.Dim, TextSize.Small);
        float y = tile.Bottom + 10;
        c.Fill(new Rect(panel.X + 10, y, w - 20, 1), new Color(1, 1, 1, 0.16f));
        y += 1 + pad;
        Rect themeRow = default;
        for (int gi = 0; gi < KettleGroups.Length; gi++)
        {
            if (gi > 0) Separator(panel, ref y);
            foreach (var (icon, label, id, key) in KettleGroups[gi])
            {
                var row = new Rect(panel.X + pad, y, w - 2 * pad, rowH);
                bool theme = id == "kettle theme";
                if (theme) themeRow = row;
                if (theme && themeMenuOpen) c.RoundFill(row, 9, Theme.Accent);   // the row whose submenu is open (R4Menu)
                if (FocusChrome.ItemRow(ui, row, icon, label, key, id)) KettleAction(id);
                if (theme && row.Contains(ui.Input.Pointer)) themeMenuOpen = true;
                y += rowH;
            }
        }
        if (themeMenuOpen) ThemeMenu(new Rect(panel.Right + 4, themeRow.Y - pad, 0, 0));
    }

    /// <summary>A project's colour for its tile: one of the highlights, by its name.</summary>
    static Color ProjectColour(string name)
    {
        int hash = 0;
        foreach (char ch in name) hash = hash * 31 + ch;
        return HighlightColours[(int)((uint)hash % (uint)HighlightColours.Length)];
    }

    /// <summary>Theme › (EditorSpec 4.13): 250 wide; a check by the theme in use; a rule; Highlight with five 18 px
    /// swatches (the current one ringed 2 px white); Panels Glass · Solid.</summary>
    void ThemeMenu(Rect at)
    {
        var c = ui.Canvas;
        const float w = 250, rowH = 32, pad = 6;
        bool glass = Theme.Current.Glass < 1 || Theme.SolidPanels;
        themeChoices ??= ThemeData.Available();
        float h = pad + (themeChoices.Count + 1) * rowH + 9 + rowH + (glass ? rowH : 0) + pad;
        var panel = new Rect(at.X, at.Y, w, h);
        ui.Panel(panel, 14);
        ui.Place("kettle theme panel", panel);
        float y = panel.Y + pad;
        foreach (var (name, label, source) in themeChoices)
        {
            var row = new Rect(panel.X + pad, y, w - 2 * pad, rowH);
            bool current = Theme.Current.Source == source;
            ui.Place("theme " + name, row);
            bool hover = row.Contains(ui.Input.Pointer);
            if (hover) { ui.Over(row); c.RoundFill(row, 8, FocusChrome.HoverFill); }
            if (current) Icons.Draw(c, Icon.Check, new Vector2(row.X + 16, row.Center.Y), 13, Theme.Text);
            c.Text(row.X + 32, ui.TextY(row), label, Theme.Text);
            if (ui.Clicked(row) && !current)
            {
                try
                {
                    Theme.Use(ThemeData.Load(source.StartsWith("builtin:", StringComparison.Ordinal) ? name : source));
                    ThemeChosen?.Invoke(name);
                }
                catch (Exception e) when (e is FormatException or System.Text.Json.JsonException or IOException or InvalidOperationException)
                { Commands.LastRefusal($"{label} doesn't load: {e.Message}"); }
            }
            y += rowH;
        }
        // New theme: a file of your own from this one, to edit while you look
        {
            var row = new Rect(panel.X + pad, y, w - 2 * pad, rowH);
            ui.Place("theme new", row);
            bool hover = row.Contains(ui.Input.Pointer);
            if (hover) { ui.Over(row); c.RoundFill(row, 8, FocusChrome.HoverFill); }
            c.Text(row.X + 32, ui.TextY(row), NewThemeAsked != null ? "New theme from this one" : "New theme (not here)", NewThemeAsked != null ? Theme.Text : Theme.Dim);
            if (ui.Clicked(row) && NewThemeAsked != null) { NewThemeAsked(); themeChoices = null; }
            y += rowH;
        }
        Separator(panel, ref y);
        // Highlight: five colours, each with white on it at 4.5:1 or more
        var hl = new Rect(panel.X + pad, y, w - 2 * pad, rowH);
        c.Text(hl.X + 10, ui.TextY(hl), "Highlight", Theme.Text);
        float sx = hl.Right - 10 - HighlightColours.Length * 18 - (HighlightColours.Length - 1) * 8;
        for (int i = 0; i < HighlightColours.Length; i++)
        {
            var dot = new Rect(sx, hl.Center.Y - 9, 18, 18);
            var col = HighlightColours[i];
            bool current = Theme.Accent == col;
            ui.Place(HighlightIds[i], dot);
            if (current) c.RoundFill(new Rect(dot.X - 2, dot.Y - 2, dot.W + 4, dot.H + 4), 11, Color.white);
            c.RoundFill(dot, 9, col);
            if (ui.Clicked(dot) && !current)
            {
                Theme.HighlightChosen = col;
                HighlightChosen?.Invoke(Theme.Highlights[i].hex);
            }
            sx += 26;
        }
        y += rowH;
        // Panels: Glass · Solid (for a theme with glass), a choice
        if (glass)
        {
            var pr = new Rect(panel.X + pad, y, w - 2 * pad, rowH);
            c.Text(pr.X + 10, ui.TextY(pr), "Panels", Theme.Text);
            float cx = pr.Right - 4;
            for (int i = 1; i >= 0; i--)
            {
                bool solid = i == 1;
                string label = solid ? "Solid" : "Glass";
                float cw = MathF.Ceiling(c.Measure(label)) + 22;
                cx -= cw;
                var chip = new Rect(cx, pr.Center.Y - 13, cw, 26);
                cx -= 2;
                bool current = Theme.SolidPanels == solid;
                ui.Place(solid ? "panels solid" : "panels glass", chip);
                bool hover = chip.Contains(ui.Input.Pointer);
                if (hover) ui.Over(chip);
                if (current) c.RoundFill(chip, 9, FocusChrome.ControlOn);
                else if (hover) c.RoundFill(chip, 9, FocusChrome.HoverFill);
                c.Text(chip.X + 11, ui.TextY(chip), label, Theme.Text);
                if (ui.Clicked(chip) && !current)
                {
                    Theme.SolidPanels = solid;
                    PanelsChosen?.Invoke(solid);
                }
            }
        }
    }

    /// <summary>Preferences (from the kettle menu): yours, kept on this computer, not the project's. One so far:
    /// Save play mode edits, where every object starts each run (EditorSpec 4.6; off unless changed). No hints.</summary>
    void PreferencesPanel(Rect under)
    {
        var c = ui.Canvas;
        const float w = 300;
        var panel = new Rect(under.X, under.Y, w, 12 + 28 + 8 + 34 + 10);
        ui.Panel(panel, 20);
        ui.Place("preferences panel", panel);
        float x = panel.X + 18, y = panel.Y + 12;
        c.Text(x, y, "Preferences", Theme.Text, TextSize.Large);
        y += 28 + 8;
        var box = new Rect(panel.X + 8, y, w - 16, 34);
        bool on = SaveEditsByDefault, over = box.Contains(ui.Input.Pointer);
        ui.Place("preferences save edits", box);
        if (over) ui.Over(box);
        c.RoundFill(box, 11, new Color(1, 1, 1, over ? 0.14f : 0.08f));
        c.Text(box.X + 10, ui.TextY(box), "Save play mode edits", Theme.Text);
        var sw = new Rect(box.Right - 10 - 24, box.Center.Y - 7, 24, 14);
        if (FocusChrome.Switch(ui, sw, "preferences save edits switch", on) || ui.Clicked(box)) ChooseSaveEditsByDefault(!on);
    }

    void Separator(Rect panel, ref float y)
    {
        ui.Canvas.Fill(new Rect(panel.X + 14, y + 4, panel.W - 28, 1), new Color(1, 1, 1, 0.1f));
        y += 9;
    }

    void KettleAction(string id)
    {
        if (id == "kettle theme") { themeMenuOpen = !themeMenuOpen; return; }
        Showing = Menu.None;
        switch (id)
        {
            case "kettle shortcuts": ShortcutsOpen = true; break;
            case "kettle quit":
                if (Quit != null) Quit(); else NotYet("Quit from the menu");
                break;
            case "kettle switch project": NotYet("switching projects"); break;
            case "kettle project settings": NotYet("the project settings window"); break;
            case "kettle build": NotYet("build and publish"); break;
            case "kettle preferences": Showing = Menu.Preferences; break;
            case "kettle help": NotYet("help and docs"); break;
        }
    }

    // ---- the keyboard shortcuts window ----

    static readonly (string group, (string keys, string what)[] rows)[] ShortcutGroups =
    {
        ("Play and edit", new[] { ("Ctrl P", "Play or stop"), ("F2", "Pause or resume"), ("F3", "Step one frame"), ("F4", "Editor or Game view"), ("Ctrl Z", "Undo"), ("Ctrl Shift Z", "Redo") }),
        ("Panels", new[] { ("H", "Scene panel"), ("I", "Inspector"), ("P", "Library"), ("C", "Console"), ("Ctrl K", "Search everything"), ("Esc", "Close, then deselect") }),
        ("Tools", new[] { ("Q", "Select"), ("W", "Move"), ("E", "Rotate"), ("R", "Scale"), ("X", "Local or world"), ("Ctrl", "Snap while dragging") }),
        ("Objects", new[] { ("Ctrl Shift N", "Add an object"), ("F", "Frame the selection"), ("Shift click", "Add to the selection"), ("Delete", "Delete it"), ("Ctrl + / -", "Bigger or smaller UI") }),
    };

    void ShortcutsWindow()
    {
        var c = ui.Canvas;
        c.Fill(new Rect(0, 0, screenW, screenH), new Color(0, 0, 0, 0.18f));
        float w = MathF.Min(screenW - 40, 640), h = MathF.Min(screenH - 80, 420);
        var r = new Rect(MathF.Round((screenW - w) / 2), MathF.Round((screenH - h) / 2), w, h);
        ui.Panel(r, 22);
        ui.Place("shortcuts", r);
        c.Text(r.X + 22, r.Y + 16, "Keyboard shortcuts", Theme.Text, TextSize.Large);
        var close = new Rect(r.Right - 14 - 64, r.Y + 14, 64, 28);
        ui.Place("shortcuts close", close);
        if (close.Contains(ui.Input.Pointer)) c.RoundFill(close, 9, FocusChrome.HoverFill);
        Icons.Draw(c, Icon.Close, new Vector2(close.X + 14, close.Center.Y), 14, Theme.Text);
        FocusChrome.KeyChip(c, close.X + 28, close.Center.Y, "Esc", Theme.Text, new Color(1, 1, 1, 0.14f));
        if (ui.Clicked(close)) ShortcutsOpen = false;
        float colW = (w - 44 - 24) / 2;
        for (int g = 0; g < ShortcutGroups.Length; g++)
        {
            var (group, rows) = ShortcutGroups[g];
            float gx = r.X + 22 + (g % 2) * (colW + 24), gy = r.Y + 60 + (g / 2) * 178;
            c.Text(gx, gy, group.ToUpperInvariant(), Theme.Dim, TextSize.Small);
            gy += 22;
            foreach (var (keys, what) in rows)
            {
                c.Text(gx, gy, what, Theme.Text);
                float kw = FocusChrome.ChipW(c, keys);
                FocusChrome.KeyChip(c, gx + colW - kw, gy + MathF.Round(c.LineHeight() / 2), keys, Theme.Text, new Color(1, 1, 1, 0.14f));
                gy += 26;
            }
        }
    }
}
