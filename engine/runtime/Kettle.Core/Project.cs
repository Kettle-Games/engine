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
        var targets = new Dictionary<string, IReadOnlyDictionary<string, string>>();
        if (r.TryGetProperty("targets", out var t) && t.ValueKind == JsonValueKind.Object)
            foreach (var target in t.EnumerateObject())
            {
                var o = new Dictionary<string, string>();
                foreach (var s in target.Value.EnumerateObject()) o[s.Name] = s.Value.ValueKind == JsonValueKind.String ? s.Value.GetString() : s.Value.GetRawText();
                targets[target.Name] = o;
            }
        p.TargetOverrides = targets;
        return p;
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
