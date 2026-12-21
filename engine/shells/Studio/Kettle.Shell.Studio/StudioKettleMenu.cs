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
    /// <summary>The host keeps the theme chosen in the menu (a built-in name).</summary>
    public event Action<string> ThemeChosen;
    /// <summary>The host keeps the panels chosen in the menu: true for solid, false for glass.</summary>
    public event Action<bool> PanelsChosen;
    /// <summary>The host keeps the highlight chosen in the menu ("#2270E8").</summary>
    public event Action<string> HighlightChosen;
    static readonly string[] HighlightIds = Array.ConvertAll(Theme.Highlights, h => "highlight " + h.name.ToLowerInvariant());
    static readonly Color[] HighlightColours = Array.ConvertAll(Theme.Highlights, h => ThemeData.ParseColor(h.hex, "highlight"));
    /// <summary>The keyboard shortcuts window, open over the game.</summary>
    public bool ShortcutsOpen;
    string projectSize;

    static readonly (Icon icon, string label, string id, string key)[] KettleRows =
    {
        (Icon.SwitchProject, "Switch project...", "kettle switch project", null),
        (Icon.Settings, "Project settings", "kettle project settings", null),
        (Icon.Build, "Build and publish...", "kettle build", null),
        (Icon.Profile, "Preferences", "kettle preferences", null),
    };
    static readonly (Icon icon, string label, string id, string key)[] KettleRowsAfter =
    {
        (Icon.Keyboard, "Keyboard shortcuts", "kettle shortcuts", null),
        (Icon.Help, "Help and docs", "kettle help", null),
    };
    static readonly (string name, string label)[] ThemeChoices = { ("frost", "Frost"), ("dark", "Solid dark") };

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
        projectSize = $"{files.ToString("N0", CultureInfo.InvariantCulture)} files · {Bytes(bytes)}";
    }

    static string Bytes(long n) => n switch
    {
        < 1024 => $"{n} B",
        < 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{n / 1024.0:0.#} KB"),
        < 1024L * 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{n / (1024.0 * 1024):0.#} MB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{n / (1024.0 * 1024 * 1024):0.##} GB"),
    };

    void KettleMenu(Rect under)
    {
        var c = ui.Canvas;
        const float w = 300, rowH = 34;
        float h = 12 + 28 + 20 + 10 + KettleRows.Length * rowH + 9 + 30 + 34 + 34 + (Theme.Current.Glass < 1 ? 34 : 0) + 9 + KettleRowsAfter.Length * rowH + 9 + rowH + 10;
        var panel = new Rect(under.X, under.Y, w, h);
        ui.Panel(panel, 20);
        ui.Place("kettle panel", panel);
        float x = panel.X + 18, y = panel.Y + 12;
        c.Text(x, y, k.Project?.Name ?? "Project", Theme.Text, TextSize.Large);
        y += 28;
        c.Text(x, y, projectSize ?? "", Theme.Dim, TextSize.Small);
        y += 20 + 10;
        foreach (var (icon, label, id, key) in KettleRows)
        {
            if (FocusChrome.ItemRow(ui, new Rect(panel.X + 8, y, w - 16, rowH - 2), icon, label, key, id)) KettleAction(id);
            y += rowH;
        }
        Separator(panel, ref y);
        // Theme: the built-in looks, the one in use lit
        c.Text(x, y + 6, "Theme", Theme.Text);
        y += 30;
        float tx = x;
        foreach (var (name, label) in ThemeChoices)
        {
            float tw = c.Measure(label, TextSize.Small) + 22;
            var chip = new Rect(tx, y, tw, 26);
            bool current = Theme.Current.Source == "builtin:" + name;
            ui.Place("theme " + name, chip);
            bool hover = chip.Contains(ui.Input.Pointer);
            c.RoundFill(chip, 9, current ? Theme.Accent : new Color(1, 1, 1, hover ? 0.16f : 0.08f));
            c.Text(chip.X + 11, ui.TextY(chip, TextSize.Small), label, current ? Theme.OnAccent : Theme.Text, TextSize.Small);
            if (ui.Clicked(chip) && !current)
            {
                Theme.Use(ThemeData.Load(name));
                ThemeChosen?.Invoke(name);
            }
            tx += tw + 6;
        }
        y += 34;
        // Highlight: five colours, each with white on it at 4.5:1 or more
        c.Text(x, ui.TextY(new Rect(x, y, 0, 26), TextSize.Small), "Highlight", Theme.Dim, TextSize.Small);
        tx = x + 64;
        for (int i = 0; i < HighlightColours.Length; i++)
        {
            var dot = new Rect(tx, y + 1, 24, 24);
            var col = HighlightColours[i];
            bool current = Theme.Accent == col;
            ui.Place(HighlightIds[i], dot);
            if (current) c.RoundFill(new Rect(dot.X - 3, dot.Y - 3, dot.W + 6, dot.H + 6), 15, Theme.Text with { a = 0.9f });
            c.RoundFill(dot, 12, col);
            if (ui.Clicked(dot) && !current)
            {
                Theme.HighlightChosen = col;
                HighlightChosen?.Invoke(Theme.Highlights[i].hex);
            }
            tx += 32;
        }
        y += 34;
        // Panels: Glass · Solid (for a theme with glass)
        if (Theme.Current.Glass < 1)
        {
            c.Text(x, ui.TextY(new Rect(x, y, 0, 26), TextSize.Small), "Panels", Theme.Dim, TextSize.Small);
            tx = x + 64;
            for (int i = 0; i < 2; i++)
            {
                bool solid = i == 1;
                string label = solid ? "Solid" : "Glass";
                float tw = c.Measure(label, TextSize.Small) + 22;
                var chip = new Rect(tx, y, tw, 26);
                bool current = Theme.SolidPanels == solid;
                ui.Place(solid ? "panels solid" : "panels glass", chip);
                bool hover = chip.Contains(ui.Input.Pointer);
                c.RoundFill(chip, 9, current ? Theme.Accent : new Color(1, 1, 1, hover ? 0.16f : 0.08f));
                c.Text(chip.X + 11, ui.TextY(chip, TextSize.Small), label, current ? Theme.OnAccent : Theme.Text, TextSize.Small);
                if (ui.Clicked(chip) && !current)
                {
                    Theme.SolidPanels = solid;
                    PanelsChosen?.Invoke(solid);
                }
                tx += tw + 6;
            }
            y += 34;
        }
        Separator(panel, ref y);
        foreach (var (icon, label, id, key) in KettleRowsAfter)
        {
            if (FocusChrome.ItemRow(ui, new Rect(panel.X + 8, y, w - 16, rowH - 2), icon, label, key, id)) KettleAction(id);
            y += rowH;
        }
        Separator(panel, ref y);
        if (FocusChrome.ItemRow(ui, new Rect(panel.X + 8, y, w - 16, rowH - 2), Icon.Quit, "Quit", "Ctrl Q", "kettle quit")) KettleAction("kettle quit");
    }

    /// <summary>Preferences (from the kettle menu): yours, kept on this computer, not the project's. One so far:
    /// Save play mode edits, where every object starts each run (EditorSpec 4.6; off unless changed).</summary>
    void PreferencesPanel(Rect under)
    {
        var c = ui.Canvas;
        const float w = 300;
        var panel = new Rect(under.X, under.Y, w, 12 + 28 + 8 + 34 + 4 + 34 + 12);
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
        y = box.Bottom + 4;
        var note = new Rect(x, y, w - 36, 34);
        c.Text(note.X, note.Y + 2, on ? "Each run starts keeping your edits at Stop." : "Each run's edits last until Stop.", Theme.Dim, TextSize.Small);
        c.Text(note.X, note.Y + 17, "Ctrl L changes it for one object.", Theme.Dim, TextSize.Small);
    }

    void Separator(Rect panel, ref float y)
    {
        ui.Canvas.Fill(new Rect(panel.X + 14, y + 4, panel.W - 28, 1), new Color(1, 1, 1, 0.1f));
        y += 9;
    }

    void KettleAction(string id)
    {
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
