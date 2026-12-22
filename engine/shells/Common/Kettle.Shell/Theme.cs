using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kettle.UI;

namespace Kettle.Shells;

/// <summary>A theme: the editor's colours, type, spacing, radii, glass and motion, read from a theme file
/// (<c>*.theme.json</c>). Kettle ships Frost (the default: light glass floating over the game) and Dark (the solid
/// panels the shells had before). A theme names its base and changes only what differs, so a user theme can be
/// three lines. Every size is in points.</summary>
/// <example><code>
/// { "kettle": "theme", "version": 1, "name": "Mine", "base": "frost", "colors": { "accent": "#6AA8FF" } }
/// </code></example>
public sealed class ThemeData
{
    public string Name = "Dark";
    /// <summary>Where it was read from (a file path, or <c>builtin:frost</c>).</summary>
    public string Source = "builtin:dark";

    // colours
    public Color Panel = new(0.118f, 0.129f, 0.149f, 1);
    public Color PanelEdge = new(0.22f, 0.24f, 0.28f, 1);
    /// <summary>A faint line along a panel's top edge (glass catching the light); clear for none.</summary>
    public Color Highlight;
    public Color Shadow;
    public Color Button = new(0.18f, 0.20f, 0.235f, 1);
    public Color ButtonHover = new(0.24f, 0.265f, 0.31f, 1);
    public Color Field = new(0.08f, 0.09f, 0.11f, 1);
    public Color TabStrip = new(0.09f, 0.1f, 0.115f, 1);
    public Color Accent = new(0.30f, 0.55f, 1.00f, 1);
    /// <summary>Text on the accent colour.</summary>
    public Color OnAccent = new(1, 1, 1, 1);
    public Color Selection = new(0.30f, 0.55f, 1.00f, 0.45f);
    public Color Text = new(0.90f, 0.91f, 0.92f, 1);
    public Color Dim = new(0.60f, 0.64f, 0.68f, 1);
    public Color Good = new(0.45f, 0.82f, 0.50f, 1);
    public Color Warn = new(1.00f, 0.70f, 0.35f, 1);
    public Color Error = new(1, 0.45f, 0.45f, 1);
    public Color Agent = new(0.42f, 0.66f, 1, 1);
    public Color TextShadow;
    public Color GridLine = new(1, 1, 1, 0.07f);
    public Color AxisX = new(1, 0.4f, 0.4f, 0.5f);
    public Color AxisZ = new(0.4f, 0.6f, 1, 0.5f);
    public Color Marker = new(1, 1, 1, 0.28f);
    public Color Hover = new(1, 1, 1, 0.35f);

    // type: font files tried in order (then the system's usual UI fonts), sizes in points
    public string[] Fonts = Array.Empty<string>();
    public float TextNormal = 13, TextLarge = 19, TextSmall;   // TextSmall 0: three quarters of normal

    // spacing and shape
    public float Row = 26, Pad = 8, Gap = 4;
    /// <summary>Room between floating panels and the window's edge (0: panels are docked edge to edge).</summary>
    public float Margin;
    public float Radius, ControlRadius;
    /// <summary>How solid panels are, 0 (clear) to 1: their colour's alpha is multiplied by it.</summary>
    public float Glass = 1;
    /// <summary>The shadow's soft edge in points (0: none).</summary>
    public float ShadowSize;
    /// <summary>Seconds a UI motion takes (0: none, as under reduced motion).</summary>
    public float Motion = 0.15f;

    /// <summary>Panel colour as drawn: see-through by <see cref="Glass"/>, or opaque when the person chose solid panels
    /// (<see cref="Theme.SolidPanels"/>).</summary>
    public Color PanelFill => Glassy ? Panel with { a = Panel.a * Glass } : Glass < 1 && PanelSolid.a > 0 ? PanelSolid : Panel;
    /// <summary>A glass theme's panel when solid panels are chosen (Frost: #1E2422); unset, the panel colour opaque.</summary>
    public Color PanelSolid;
    /// <summary>Whether panels are see-through glass over the blurred scene: the theme's glass, unless solid was chosen.</summary>
    public bool Glassy => Glass < 1 && !Theme.SolidPanels;

    public static readonly string[] BuiltIn = { "frost", "dark" };

    /// <summary>A built-in theme by name ("frost", "dark"), or a theme file; its base first.</summary>
    public static ThemeData Load(string nameOrPath)
    {
        string key = (nameOrPath ?? "frost").Trim();
        var text = ReadSource(key, out string source);
        var o = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
            ?? throw new FormatException($"{source}: not a theme (a JSON object)");
        if (o["kettle"]?.GetValue<string>() != "theme") throw new FormatException($"{source}: not a theme (\"kettle\": \"theme\" is missing)");
        string baseName = o["base"]?.GetValue<string>();
        if (baseName != null && baseName.Equals(key, StringComparison.OrdinalIgnoreCase)) throw new FormatException($"{source}: a theme can't be its own base");
        var t = baseName != null ? Load(baseName) : new ThemeData();
        t.Apply(o, source);
        t.Source = source;
        return t;
    }

    static string ReadSource(string key, out string source)
    {
        if (BuiltIn.Contains(key.ToLowerInvariant()))
        {
            source = "builtin:" + key.ToLowerInvariant();
            using var stream = typeof(ThemeData).Assembly.GetManifestResourceStream($"Kettle.Shells.Themes.{key.ToLowerInvariant()}.theme.json")
                ?? throw new FileNotFoundException("no built-in theme " + key);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        source = Path.GetFullPath(key);
        if (!File.Exists(source) && Named(key) is { } found) source = found;
        if (!File.Exists(source)) throw new FileNotFoundException($"no theme \"{key}\" (built in: {string.Join(", ", BuiltIn)}; yours: {string.Join(", ", Available().Skip(BuiltIn.Length).Select(a => a.Name))}; or a .theme.json file)");
        return File.ReadAllText(source);
    }

    /// <summary>Folders whose <c>*.theme.json</c> files are themes by name (the host adds the user's
    /// <c>Kettle/themes</c>, beside editor.json): skins a person or an agent writes and edits live.</summary>
    public static readonly List<string> Folders = new();

    /// <summary>The file of a theme in <see cref="Folders"/> by its name (the file's, without .theme.json), or null.</summary>
    static string Named(string name)
    {
        foreach (var dir in Folders)
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.GetFiles(dir, "*.theme.json"))
                if (Stem(f).Equals(name, StringComparison.OrdinalIgnoreCase)) return f;
        }
        return null;
    }

    static string Stem(string file) => Path.GetFileName(file)[..^".theme.json".Length];

    /// <summary>Every theme there is to choose: the built-in ones, then the files in <see cref="Folders"/> (a file that
    /// doesn't load is left out, with a warning). Name is what <see cref="Load"/> takes; Label its own name.</summary>
    public static List<(string Name, string Label, string Source)> Available()
    {
        var list = new List<(string, string, string)> { ("frost", "Frost", "builtin:frost"), ("dark", "Solid dark", "builtin:dark") };
        foreach (var dir in Folders)
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.GetFiles(dir, "*.theme.json").Order(StringComparer.OrdinalIgnoreCase))
            {
                try { var t = Load(f); list.Add((Stem(f), t.Name, t.Source)); }
                catch (Exception e) when (e is FormatException or JsonException or IOException or InvalidOperationException)
                { Log.Warn($"theme {f} left out: {e.Message}"); }
            }
        }
        return list;
    }

    /// <summary>A new theme file's text: the theme <paramref name="from"/> as its base, its own name, the highlight in
    /// use, and a note of everything it can change. Saved in a theme folder, it can be chosen and edited live.</summary>
    public static string Starter(string name, ThemeData from)
    {
        string baseName = from.Source.StartsWith("builtin:", StringComparison.Ordinal) ? from.Source["builtin:".Length..] : from.Source.Replace('\\', '/');
        return $$"""
            // {{name}}: a Kettle editor theme. Save this file and the editor changes as you do (a mistake keeps the
            // last good look and says why in the log). It starts as {{baseName}} and changes only what it names.
            // colors ("#RRGGBB" or "#RRGGBBAA"): panel panelSolid panelEdge highlight shadow button buttonHover field
            //   tabStrip accent onAccent selection text dim good warn error agent textShadow grid axisX axisZ marker hover
            // type: fonts (a list of font files), size, large, small
            // sizes in points: row pad gap margin radius controlRadius shadowSize · glass 0 (clear) to 1 (solid) · motion (seconds)
            {
              "kettle": "theme",
              "version": 1,
              "name": "{{name}}",
              "base": "{{baseName}}",
              "colors": {
                "accent": "{{Hex(Theme.Accent)}}"
              },
              "radius": {{from.Radius.ToString(CultureInfo.InvariantCulture)}}
            }

            """;
    }

    /// <summary>"#RRGGBBAA" (or "#RRGGBB" when opaque).</summary>
    public static string Hex(Color c)
    {
        static int B(float f) => (int)MathF.Round(Math.Clamp(f, 0, 1) * 255);
        string rgb = $"#{B(c.r):X2}{B(c.g):X2}{B(c.b):X2}";
        return B(c.a) == 255 ? rgb : rgb + $"{B(c.a):X2}";
    }

    void Apply(JsonObject o, string source)
    {
        if (o["name"] is JsonValue n) Name = n.GetValue<string>();
        if (o["colors"] is JsonObject colors)
            foreach (var (key, value) in colors)
            {
                var c = ParseColor(value?.GetValue<string>(), $"{source}: colors.{key}");
                switch (key)
                {
                    case "panel": Panel = c; break;
                    case "panelEdge": PanelEdge = c; break;
                    case "panelSolid": PanelSolid = c; break;
                    case "highlight": Highlight = c; break;
                    case "shadow": Shadow = c; break;
                    case "button": Button = c; break;
                    case "buttonHover": ButtonHover = c; break;
                    case "field": Field = c; break;
                    case "tabStrip": TabStrip = c; break;
                    case "accent": Accent = c; break;
                    case "onAccent": OnAccent = c; break;
                    case "selection": Selection = c; break;
                    case "text": Text = c; break;
                    case "dim": Dim = c; break;
                    case "good": Good = c; break;
                    case "warn": Warn = c; break;
                    case "error": Error = c; break;
                    case "agent": Agent = c; break;
                    case "textShadow": TextShadow = c; break;
                    case "grid": GridLine = c; break;
                    case "axisX": AxisX = c; break;
                    case "axisZ": AxisZ = c; break;
                    case "marker": Marker = c; break;
                    case "hover": Hover = c; break;
                    default: Log.Warn($"{source}: no colour \"{key}\" in a theme (ignored)"); break;
                }
            }
        if (o["type"] is JsonObject type)
        {
            if (type["fonts"] is JsonArray fonts) Fonts = fonts.Select(f => f!.GetValue<string>()).ToArray();
            if (type["size"] is JsonValue size) TextNormal = Number(size, source, "type.size", 6, 48);
            if (type["large"] is JsonValue large) TextLarge = Number(large, source, "type.large", 6, 64);
            if (type["small"] is JsonValue small) TextSmall = Number(small, source, "type.small", 6, 48);
        }
        float Get(string name, float was, float min, float max) => o[name] is JsonValue v ? Number(v, source, name, min, max) : was;
        Row = Get("row", Row, 12, 64);
        Pad = Get("pad", Pad, 0, 40);
        Gap = Get("gap", Gap, 0, 40);
        Margin = Get("margin", Margin, 0, 64);
        Radius = Get("radius", Radius, 0, 40);
        ControlRadius = Get("controlRadius", ControlRadius, 0, 32);
        Glass = Get("glass", Glass, 0, 1);
        ShadowSize = Get("shadowSize", ShadowSize, 0, 64);
        Motion = Get("motion", Motion, 0, 2);
    }

    static float Number(JsonValue v, string source, string name, float min, float max)
    {
        float f = v.GetValue<float>();
        if (float.IsNaN(f) || f < min || f > max) throw new FormatException($"{source}: {name} {f} is outside {min}..{max}");
        return f;
    }

    /// <summary>"#RRGGBB" or "#RRGGBBAA" (sRGB, as written).</summary>
    public static Color ParseColor(string s, string what)
    {
        if (s == null || s.Length is not (7 or 9) || s[0] != '#' || !uint.TryParse(s.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint v))
            throw new FormatException($"{what}: \"{s}\" isn't a colour (#RRGGBB or #RRGGBBAA)");
        if (s.Length == 7) v = (v << 8) | 0xFF;
        return new Color((v >> 24) / 255f, ((v >> 16) & 0xFF) / 255f, ((v >> 8) & 0xFF) / 255f, (v & 0xFF) / 255f);
    }
}

/// <summary>The theme in force, for the shells and widgets to draw with. Set it with <see cref="Use"/> (the editor
/// does, at start and when the theme or its file changes).</summary>
public static class Theme
{
    public static ThemeData Current { get; private set; } = ThemeData.Load("frost");
    /// <summary>Counts theme changes, so a host knows to bake its font again.</summary>
    public static int Version { get; private set; }

    public static void Use(ThemeData t) { Current = t ?? new ThemeData(); Version++; }

    /// <summary>Kettle menu > Theme > Panels: Solid (docs/EditorLook.md): the theme's glass panels drawn opaque, for
    /// very busy scenes, slow machines (no blur passes) or taste. Kept across theme changes.</summary>
    public static bool SolidPanels { get; set; }

    /// <summary>Kettle menu > Theme > Highlight (docs/EditorLook.md): the one highlight colour, chosen over the theme's
    /// accent and kept across theme changes; null is the theme's own.</summary>
    public static Color? HighlightChosen { get; set; }

    /// <summary>The highlights offered, each with white text on it at 4.5:1 or more (blue is Frost's own).</summary>
    public static readonly (string name, string hex)[] Highlights =
    {
        ("Blue", "#2270E8"), ("Violet", "#7C4DEB"), ("Pink", "#D03A70"), ("Teal", "#0B7F6F"), ("Rust", "#B4541F"),
    };

    /// <summary>White text's contrast on a colour (WCAG), 1 to 21.</summary>
    public static float ContrastWithWhite(Color c)
    {
        static float Lin(float s) => s <= 0.04045f ? s / 12.92f : MathF.Pow((s + 0.055f) / 1.055f, 2.4f);
        float l = 0.2126f * Lin(c.r) + 0.7152f * Lin(c.g) + 0.0722f * Lin(c.b);
        return 1.05f / (l + 0.05f);
    }

    public static Color Panel => Current.PanelFill;
    public static Color PanelEdge => Current.PanelEdge;
    public static Color Button => Current.Button;
    public static Color ButtonHover => Current.ButtonHover;
    public static Color Field => Current.Field;
    public static Color TabStrip => Current.TabStrip;
    public static Color Accent => HighlightChosen ?? Current.Accent;
    public static Color OnAccent => Current.OnAccent;
    public static Color Selection => HighlightChosen is { } h ? h with { a = Current.Selection.a } : Current.Selection;
    public static Color Text => Current.Text;
    public static Color Dim => Current.Dim;
    public static Color Good => Current.Good;
    public static Color Warn => Current.Warn;
    public static Color Error => Current.Error;
    public static Color Agent => Current.Agent;
    public static Color GridLine => Current.GridLine;
    public static Color AxisX => Current.AxisX;
    public static Color AxisZ => Current.AxisZ;
    public static Color Marker => Current.Marker;
    public static Color Hover => Current.Hover;
    public static float Row => Current.Row;
    public static float Pad => Current.Pad;
    public static float Gap => Current.Gap;
    public static float Margin => Current.Margin;
    public static float TextNormal => Current.TextNormal;
    public static float TextLarge => Current.TextLarge;

    /// <summary>Bakes the theme's font (its files first, then the system's) at a UI scale.</summary>
    public static UiFont BakeFont(float scale) => UiFont.LoadSystem(Current.TextNormal, Current.TextLarge, scale, Current.Fonts.SelectMany(FontPaths), Current.TextSmall, Icons.Sprites,
                                                                    editorFaces: true, mono: MonoFont());

    static byte[] mono;

    /// <summary>Roboto Mono (Apache-2.0), shipped beside the editor (Fonts/RobotoMono-Regular.ttf): numbers, paths and
    /// key caps (the boards' JetBrains Mono is OFL), the same on every machine. Null without it (the regular face stands in).</summary>
    public static byte[] MonoFont()
    {
        if (mono != null) return mono;
        string path = Path.Combine(AppContext.BaseDirectory, "Fonts", "RobotoMono-Regular.ttf");
        try { return mono = File.Exists(path) ? File.ReadAllBytes(path) : null; }
        catch (IOException) { return null; }
    }

    /// <summary>Where a font file named in a theme might be: as given, then in the system's and the user's font folders,
    /// then beside the editor (Fonts/: Roboto, shipped).</summary>
    static IEnumerable<string> FontPaths(string file)
    {
        if (Path.IsPathRooted(file)) { yield return file; yield break; }
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        if (!string.IsNullOrEmpty(win)) yield return Path.Combine(win, file);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(local)) yield return Path.Combine(local, "Microsoft", "Windows", "Fonts", file);
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var dir in new[] { "/usr/share/fonts/truetype/inter", "/usr/share/fonts/opentype/inter", "/usr/share/fonts/truetype/dejavu",
                     "/usr/share/fonts/TTF", "/usr/local/share/fonts", Path.Combine(home, ".local/share/fonts"), Path.Combine(home, ".fonts"),
                     Path.Combine(home, "Library/Fonts"), "/Library/Fonts", "/System/Library/Fonts", "/System/Library/Fonts/Supplemental" })
            yield return Path.Combine(dir, file);
        yield return Path.Combine(AppContext.BaseDirectory, "Fonts", file);
    }

    /// <summary>A panel: in Frost a rounded sheet of glass with a soft shadow and a lit top edge; in Dark a flat fill.</summary>
    public static void DrawPanel(UiCanvas c, Kettle.UI.Rect r) => DrawPanel(c, r, Current.Radius);

    /// <summary>A panel with its own corner radius (the pills are rounder than the panels; none in Dark).</summary>
    public static void DrawPanel(UiCanvas c, Kettle.UI.Rect r, float radius)
    {
        var t = Current;
        if (t.Radius <= 0) radius = 0;
        if (t.ShadowSize > 0 && t.Shadow.a > 0)
            c.RoundFill(new Kettle.UI.Rect(r.X, r.Y + t.ShadowSize * 0.35f, r.W, r.H), radius, t.Shadow, t.ShadowSize);
        bool glass = t.Glassy;   // see-through panels ask for the blurred scene behind them (UiCanvas's backdrop seam)
        if (radius > 0) c.RoundFill(r, radius, t.PanelFill, backdrop: glass);
        else if (glass) c.GlassFill(r, t.PanelFill);
        else c.Fill(r, t.PanelFill);
        if (t.Highlight.a > 0)
        {
            float inset = MathF.Max(radius * 0.6f, 1);
            c.Fill(new Kettle.UI.Rect(r.X + inset, r.Y, MathF.Max(0, r.W - 2 * inset), 1), t.Highlight);
        }
    }

    /// <summary>A control's background (a button, a field): rounded in Frost, square in Dark.</summary>
    public static void DrawControl(UiCanvas c, Kettle.UI.Rect r, Color color)
    {
        if (color.a <= 0) return;
        if (Current.ControlRadius > 0) c.RoundFill(r, Current.ControlRadius, color);
        else c.Fill(r, color);
    }
}

/// <summary>Watches the theme in use when it's a file: <see cref="Poll"/> (now and then, not every frame) reads it again
/// once it's saved. A broken edit keeps the look in force and says why.</summary>
public sealed class ThemeWatch
{
    DateTime stamp;
    /// <summary>The file watched (null for a built-in theme).</summary>
    public string File { get; private set; }

    public void Watch(ThemeData t)
    {
        File = t == null || t.Source.StartsWith("builtin:", StringComparison.Ordinal) ? null : t.Source;
        stamp = File == null ? default : System.IO.File.GetLastWriteTimeUtc(File);
    }

    /// <summary>The theme read again when its file changed since; null when it didn't, or with <paramref name="error"/>
    /// when the edit doesn't load.</summary>
    public ThemeData Poll(out string error)
    {
        error = null;
        if (File == null || !System.IO.File.Exists(File)) return null;
        var now = System.IO.File.GetLastWriteTimeUtc(File);
        if (now == stamp) return null;
        stamp = now;
        try { return ThemeData.Load(File); }
        catch (Exception e) when (e is FormatException or JsonException or IOException or InvalidOperationException)
        {
            error = e.Message;
            return null;
        }
    }
}
