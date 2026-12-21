using System.Text.Json;

namespace Kettle;

/// <summary>A game project: a folder with <c>kettle.project.json</c>. One state for every platform: per-target
/// settings are overrides stored beside the defaults, never copies.</summary>
public sealed class Project
{
    public const string FileName = "kettle.project.json";
    public const int FormatVersion = 2;

    public string Root { get; private set; }
    public string Name { get; private set; }
    public string StartScene { get; private set; }
    public IReadOnlyList<string> Scenes { get; private set; } = Array.Empty<string>();
    public string Scripts { get; private set; }
    public string Game { get; private set; }
    public IReadOnlyList<string> Shells { get; private set; } = Array.Empty<string>();
    /// <summary>The object "play from here" puts down (a path in the start scene).</summary>
    public string Player { get; private set; }
    /// <summary>The prefab each player of a networked game gets as its own (<c>"netPlayer"</c>), or null.</summary>
    public string NetPlayer { get; private set; }
    /// <summary>The folder of prefab files (<c>*.prefab.json</c>) the level shell offers.</summary>
    public string Prefabs { get; private set; }
    /// <summary>A folder of managed libraries the game's scripts use (a Unity game's plugins and packages, such as
    /// Newtonsoft.Json): compiled against and loaded with the scripts, and built into the player.</summary>
    public string Plugins { get; private set; }
    /// <summary>Per-target overrides: target name → setting name → value (as JSON text). Only what the project sets.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> TargetOverrides { get; private set; }
        = new Dictionary<string, IReadOnlyDictionary<string, string>>();
    /// <summary>The game's Steam app id (<c>"steam": {"appId"}</c>), or null when it isn't on Steam. A build records it
    /// in build.json, and the player hands it to Steam when the game wasn't launched by Steam (what a steam_appid.txt
    /// beside the program does in development; the file itself isn't shipped).</summary>
    public string SteamAppId { get; private set; }
    /// <summary>The Steam depot builds go into (<c>"steam": {"depot"}</c>); a target can name its own
    /// (<c>targets.linux.steamDepot</c>).</summary>
    public string SteamDepot { get; private set; }
    /// <summary>Steam's library for each runtime (<c>"steam": {"libraries": {"win-x64": "…/steam_api64.dll"}}</c>), relative
    /// to the project: copied beside the program of a build for that runtime. Steam's own redistributable file, from
    /// the game's Steamworks SDK; Kettle doesn't carry it.</summary>
    public IReadOnlyDictionary<string, string> SteamLibraries { get; private set; } = new Dictionary<string, string>();

    /// <summary>The project's prop-field component, if it has one (<c>"scatter"</c>): the terrain's scatter and erase
    /// brushes fill its list of instances. Null: the brushes have nothing to place props into.</summary>
    public ScatterSetting Scatter { get; private set; }
    /// <summary>Icons for component types in the editor's hierarchy (<c>"icons": {"ScatterField": "tree"}</c>), by
    /// type name.</summary>
    public IReadOnlyDictionary<string, string> Icons { get; private set; } = new Dictionary<string, string>();

    public string PathOf(string relative) => Path.GetFullPath(Path.Combine(Root, relative));

    /// <summary>The plugin libraries (<c>*.dll</c> in <see cref="Plugins"/>), full paths, sorted; empty without any.</summary>
    public IReadOnlyList<string> PluginFiles()
    {
        if (Plugins == null || !Directory.Exists(PathOf(Plugins))) return [];
        var files = Directory.GetFiles(PathOf(Plugins), "*.dll");
        Array.Sort(files, StringComparer.Ordinal);
        return files;
    }

    /// <summary>The implicit usings a game's scripts compile with, everywhere they compile (the player build's SDK
    /// gives it the same, plus System.Net.Http): the editor's hot reload and the Unity converter's script check.</summary>
    public const string ScriptUsings = "global using System; global using System.IO; global using System.Collections.Generic; global using System.Linq; global using System.Threading; global using System.Threading.Tasks;";

    /// <summary>Loads a project from its folder or its project file. Throws <see cref="FormatException"/> with the
    /// file and the problem.</summary>
    public static Project Load(string folderOrFile)
    {
        string file = Directory.Exists(folderOrFile) ? Path.Combine(folderOrFile, FileName) : folderOrFile;
        if (!File.Exists(file)) throw new FileNotFoundException("no " + FileName + " at " + folderOrFile, file);
        using var doc = JsonDocument.Parse(File.ReadAllBytes(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var r = doc.RootElement;
        if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("kettle", out var k) || k.GetString() != "project")
            throw new FormatException(file + ": not a Kettle project file (expected \"kettle\": \"project\")");
        int version = r.TryGetProperty("version", out var v) ? v.GetInt32() : 0;
        if (version != FormatVersion) throw new FormatException($"{file}: project format version {version}; this engine reads {FormatVersion}");
        var p = new Project { Root = Path.GetDirectoryName(Path.GetFullPath(file))! };
        p.Name = Str(r, "name") ?? Path.GetFileName(p.Root);
        p.StartScene = Str(r, "start");
        p.Scenes = List(r, "scenes");
        if (p.StartScene == null && p.Scenes.Count > 0) p.StartScene = p.Scenes[0];
        p.Scripts = Str(r, "scripts");
        p.Game = Str(r, "game");
        p.Shells = List(r, "shells");
        p.Player = Str(r, "player");
        p.Prefabs = Str(r, "prefabs");
        p.Plugins = Str(r, "plugins");
        p.NetPlayer = Str(r, "netPlayer");
        if (r.TryGetProperty("scatter", out var sc) && sc.ValueKind == JsonValueKind.Object)
            p.Scatter = Str(sc, "type") is { } scatterType ? new ScatterSetting(scatterType)
            {
                Instances = Str(sc, "instances") ?? "instances", Kinds = Str(sc, "kinds") ?? "kinds", KindName = Str(sc, "kindName") ?? "name",
                Kind = Str(sc, "kind") ?? "kind", Position = Str(sc, "position") ?? "position", Rotation = Str(sc, "rotation") ?? "rotation",
                Scale = Str(sc, "scale") ?? "scale", Rebuild = Str(sc, "rebuild") ?? "Rebuild",
                Colliders = Str(sc, "colliders"), BuildColliders = Str(sc, "buildColliders"),
            } : throw new FormatException($"{file}: \"scatter\" needs a \"type\" (the prop-field component's type name)");
        var icons = new Dictionary<string, string>();
        if (r.TryGetProperty("icons", out var ic) && ic.ValueKind == JsonValueKind.Object)
            foreach (var x in ic.EnumerateObject()) if (x.Value.ValueKind == JsonValueKind.String) icons[x.Name] = x.Value.GetString();
        p.Icons = icons;
        var targets = new Dictionary<string, IReadOnlyDictionary<string, string>>();
        if (r.TryGetProperty("targets", out var t) && t.ValueKind == JsonValueKind.Object)
            foreach (var target in t.EnumerateObject())
            {
                var o = new Dictionary<string, string>();
                foreach (var s in target.Value.EnumerateObject()) o[s.Name] = s.Value.ValueKind == JsonValueKind.String ? s.Value.GetString() : s.Value.GetRawText();
                targets[target.Name] = o;
            }
        p.TargetOverrides = targets;
        if (r.TryGetProperty("steam", out var st) && st.ValueKind == JsonValueKind.Object)
        {
            p.SteamAppId = Id(st, "appId");
            p.SteamDepot = Id(st, "depot");
            var libs = new Dictionary<string, string>();
            if (st.TryGetProperty("libraries", out var l) && l.ValueKind == JsonValueKind.Object)
                foreach (var x in l.EnumerateObject()) if (x.Value.ValueKind == JsonValueKind.String) libs[x.Name] = x.Value.GetString();
            p.SteamLibraries = libs;
        }
        return p;
    }

    /// <summary>A Steam id, written as a number or a string; null when missing or 0 (Steam ids start at 1).</summary>
    static string Id(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        string s = v.ValueKind switch { JsonValueKind.Number => v.GetRawText(), JsonValueKind.String => v.GetString(), _ => null };
        return s != null && ulong.TryParse(s.Trim(), out ulong n) && n > 0 ? n.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
    }

    static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static IReadOnlyList<string> List(JsonElement e, string name)
    {
        var l = new List<string>();
        if (e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array)
            foreach (var x in v.EnumerateArray()) l.Add(x.GetString());
        return l;
    }
}

/// <summary>A game's prop-field component, named in the project (<c>"scatter"</c>), as the terrain's scatter brushes
/// see it: a list of instances (each a kind index, a position, a rotation and a scale), a list of kinds (each with a
/// name), and a method that rebuilds what it draws. Optionally an Entity field it keeps its colliders under and a method
/// that builds them, called again after a stroke while running. Every name but the type has a default:
/// <code>"scatter": {"type": "PropField", "instances": "instances", "kinds": "kinds", "kindName": "name", "kind": "kind",
/// "position": "position", "rotation": "rotation", "scale": "scale", "rebuild": "Rebuild",
/// "colliders": "colliderRoot", "buildColliders": "BuildColliders"}</code></summary>
public sealed record ScatterSetting(string Type)
{
    public string Instances { get; init; } = "instances";
    public string Kinds { get; init; } = "kinds";
    public string KindName { get; init; } = "name";
    public string Kind { get; init; } = "kind";
    public string Position { get; init; } = "position";
    public string Rotation { get; init; } = "rotation";
    public string Scale { get; init; } = "scale";
    public string Rebuild { get; init; } = "Rebuild";
    public string Colliders { get; init; }
    public string BuildColliders { get; init; }
}
