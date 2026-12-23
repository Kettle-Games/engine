using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kettle.Shells;

/// <summary>The editor's per-user settings: a small JSON file, <c>editor.json</c> in the user's Kettle folder
/// (%APPDATA%\Kettle on Windows, ~/.config/Kettle on Linux, ~/Library/Application Support/Kettle on macOS), or the
/// file KETTLE_EDITOR_SETTINGS names. A missing file or field means the default. Read at start; the editor writes it
/// back (the host, through <see cref="ToJson"/>) only when you change a setting in the editor.</summary>
/// <example><code>{ "uiScale": 1.25, "theme": "frost", "panels": "focus" }</code> ("uiScale": "auto" follows the display.)</example>
public sealed class EditorSettings
{
    /// <summary>The UI scale (points to pixels); null follows the display's scale.</summary>
    public float? UiScale;
    /// <summary>The theme's name (a file in the editor's themes, or a path to one); null is the default (Frost).</summary>
    public string Theme;
    /// <summary>Solid panels instead of the theme's glass (Kettle menu > Theme > Panels); null is the theme's own.</summary>
    public bool? SolidPanels;
    /// <summary>The highlight colour chosen in the kettle menu ("#2270E8"); null is the theme's own.</summary>
    public string Highlight;
    /// <summary>"focus" (only what's needed) or "all" (every panel up); null is the default (focus in the window).</summary>
    public PanelMode? Panels;
    /// <summary>The tool pill's tools per workspace (see <see cref="PillTools.Save"/>); a missing one is the default.</summary>
    public Dictionary<string, List<string>> Pills = new();
    /// <summary>Preferences › Save play mode edits: where each run's objects start (null: off).</summary>
    public bool? SaveEdits;
    /// <summary>F11: the editor's window as borderless fullscreen (null: never toggled).</summary>
    public bool? Fullscreen;
    public string Path { get; private set; }

    public static string DefaultPath()
    {
        string env = Environment.GetEnvironmentVariable("KETTLE_EDITOR_SETTINGS");
        if (!string.IsNullOrEmpty(env)) return env;
        string dir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrEmpty(dir)) dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return System.IO.Path.Combine(dir, "Kettle", "editor.json");
    }

    public static EditorSettings Load(string path = null)
    {
        path ??= DefaultPath();
        var s = new EditorSettings { Path = path };
        if (!File.Exists(path)) return s;
        try
        {
            var o = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            if (o == null) return s;
            s.UiScale = ParseScale(o["uiScale"]?.ToString());
            if (o["theme"] is JsonValue t && t.TryGetValue(out string theme) && theme.Length > 0) s.Theme = theme;
            if (o["highlight"] is JsonValue hv && hv.TryGetValue(out string hl) && hl.Length > 0) s.Highlight = hl;
            if (o["panelLook"] is JsonValue lv && lv.TryGetValue(out string look)) s.SolidPanels = look == "solid";
            if (o["savePlayModeEdits"] is JsonValue se && se.TryGetValue(out bool saveEdits)) s.SaveEdits = saveEdits;
            if (o["fullscreen"] is JsonValue fv && fv.TryGetValue(out bool full)) s.Fullscreen = full;
            if (o["panels"] is JsonValue pv && pv.TryGetValue(out string panels)) s.Panels = ParsePanels(panels);
            if (o["pill"] is JsonObject pills)
                foreach (var (workspace, list) in pills)
                    if (list is JsonArray a) s.Pills[workspace] = a.Select(x => x?.ToString()).Where(x => !string.IsNullOrEmpty(x)).ToList();
        }
        catch (Exception e) when (e is JsonException or IOException or FormatException or InvalidOperationException)
        {
            Log.Warn($"{path}: {e.Message} (using the defaults)");
        }
        return s;
    }

    /// <summary>"auto" (or nothing) → null; "150%" or "1.5" → 1.5. Kept between 0.5 and 4.</summary>
    public static float? ParseScale(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase)) return null;
        text = text.Trim();
        bool percent = text.EndsWith('%');
        if (!float.TryParse(percent ? text[..^1] : text, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) || v <= 0)
            throw new FormatException($"\"{text}\" isn't a UI scale (auto, 1.5 or 150%)");
        if (percent) v /= 100;
        return Math.Clamp(v, 0.5f, 4);
    }

    /// <summary>"focus" or "all" (any case).</summary>
    public static PanelMode ParsePanels(string text) => text?.Trim().ToLowerInvariant() switch
    {
        "focus" => PanelMode.Focus,
        "all" => PanelMode.All,
        _ => throw new FormatException($"\"{text}\" isn't a panel mode (focus or all)"),
    };

    /// <summary>The settings as editor.json's text, over the file's own text when there is one (fields this editor
    /// doesn't know are kept). The host writes it: a shell writes no files (docs/Shells.md).</summary>
    public string ToJson(string existing)
    {
        var o = existing != null ? (JsonNode.Parse(existing) as JsonObject ?? new JsonObject()) : new JsonObject();
        o["uiScale"] = UiScale is { } v ? JsonValue.Create(v) : JsonValue.Create("auto");
        if (Theme != null) o["theme"] = Theme; else o.Remove("theme");
        if (Highlight != null) o["highlight"] = Highlight; else o.Remove("highlight");
        if (SolidPanels is { } solid) o["panelLook"] = solid ? "solid" : "glass"; else o.Remove("panelLook");
        o.Remove("liveEdit");   // round 10 replaced it with Save play mode edits (a different default: off)
        if (SaveEdits is { } save) o["savePlayModeEdits"] = save; else o.Remove("savePlayModeEdits");
        if (Fullscreen is { } full) o["fullscreen"] = full; else o.Remove("fullscreen");
        if (Panels is { } pm) o["panels"] = pm == PanelMode.Focus ? "focus" : "all"; else o.Remove("panels");
        if (Pills.Count > 0)
        {
            var pills = new JsonObject();
            foreach (var (workspace, list) in Pills) pills[workspace] = new JsonArray(list.Select(x => (JsonNode)JsonValue.Create(x)).ToArray());
            o["pill"] = pills;
        }
        else o.Remove("pill");
        return o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
    }
}
