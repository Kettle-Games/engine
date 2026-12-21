using System.Text.Json;

namespace Kettle.Unity.Import;

/// <summary>
/// One game's port: what it needs beyond the converter's general rules, kept in the engine repository in a port folder
/// (ports/&lt;game&gt;/port.json), never in the game's own project. Every field is optional:
/// <code>{
///   "name": "Bards",
///   "source": ["$KETTLE_BARDS", "../../bards", "C:/Projects/bards"],
///   "drop": ["Assets/Scripts/SoundGym/"],
///   "replacements": "replacements",
///   "shaderMap": "shader-map.json",
///   "shaders": "shaders",
///   "project": { "scatter": { "type": "ScatterField" } }
/// }</code>
/// <c>name</c>: the converted project's name. <c>source</c>: where the Unity project is usually found (an environment
/// variable as <c>$NAME</c>; a relative path from the engine folder, Kettle.slnx's), first one there wins; for tools such
/// as <c>kettle try</c>. <c>drop</c>: script paths (or folders, ending in /) left out of the port. <c>replacements</c>:
/// a folder of hand-written Kettle scripts. One named like a game script (same file name) stands in for it; one that
/// matches none is added (a package's API the game uses, written for Kettle). <c>shaderMap</c>: the game's shader and
/// property names → Kettle's (render's ShaderMap), copied to the converted project's root. <c>shaders</c>: a folder of
/// the game's own shader pieces (details/&lt;Name&gt;.hlsli and .json), copied into the converted project's shaders/
/// (default: the port's shaders/ folder, if it has one). <c>project</c>: settings
/// put into the converted kettle.project.json (its prop field, icons). Each choice is noted in QUESTIONS.md.
/// </summary>
public sealed class PortPlan
{
    public readonly List<string> Drop = new();
    /// <summary>Replacement file name → its text.</summary>
    public readonly SortedDictionary<string, string> Replacements = new(StringComparer.Ordinal);
    public int Dropped, Replaced, Added;
    /// <summary>The port folder (null for none).</summary>
    public string Dir { get; private set; }
    public string Name { get; private set; }
    public readonly List<string> Sources = new();
    /// <summary>The shader map's file in the port folder, or null.</summary>
    public string ShaderMap { get; private set; }

    /// <summary>The shader map's shader names: the game's → Kettle's (empty without a map).</summary>
    public IReadOnlyDictionary<string, string> ShaderNames { get; private set; } = new Dictionary<string, string>();

    /// <summary>The port's folder of shader pieces, or null.</summary>
    public string Shaders { get; private set; }

    /// <summary>The file a converted project keeps the port's shader map in (render's ShaderMap reads it there).</summary>
    public const string ShaderMapFile = "shader-map.json";

    public static PortPlan Load(string dir)
    {
        var plan = new PortPlan();
        if (dir == null) return plan;
        plan.Dir = Path.GetFullPath(dir);
        string file = Path.Combine(dir, "port.json");
        if (!File.Exists(file)) return plan;
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        if (doc.RootElement.TryGetProperty("name", out var name)) plan.Name = name.GetString();
        if (doc.RootElement.TryGetProperty("source", out var source))
            foreach (var d in source.EnumerateArray()) plan.Sources.Add(d.GetString());
        if (doc.RootElement.TryGetProperty("project", out var settings) && settings.ValueKind == JsonValueKind.Object) plan.ProjectSettings = settings.GetRawText();
        if (doc.RootElement.TryGetProperty("shaderMap", out var map) && map.GetString() is { } mapFile)
            plan.ShaderMap = File.Exists(Path.Combine(dir, mapFile)) ? Path.Combine(plan.Dir, mapFile)
                : throw new FileNotFoundException($"{file}: no shader map {mapFile}", Path.Combine(dir, mapFile));
        if (plan.ShaderMap != null)
        {
            using var mapDoc = JsonDocument.Parse(File.ReadAllText(plan.ShaderMap));
            if (mapDoc.RootElement.TryGetProperty("shaders", out var names))
                plan.ShaderNames = names.EnumerateObject().ToDictionary(e => e.Name, e => e.Value.GetString(), StringComparer.Ordinal);
        }
        if (doc.RootElement.TryGetProperty("shaders", out var shaders) && shaders.GetString() is { } shaderDir)
            plan.Shaders = Directory.Exists(Path.Combine(dir, shaderDir)) ? Path.Combine(plan.Dir, shaderDir)
                : throw new DirectoryNotFoundException($"{file}: no shaders folder {shaderDir}");
        else if (Directory.Exists(Path.Combine(dir, "shaders"))) plan.Shaders = Path.Combine(plan.Dir, "shaders");
        if (doc.RootElement.TryGetProperty("drop", out var drop))
            foreach (var d in drop.EnumerateArray()) plan.Drop.Add(d.GetString());
        if (doc.RootElement.TryGetProperty("replacements", out var rep) && rep.GetString() is { } folder && Directory.Exists(Path.Combine(dir, folder)))
            foreach (var f in Directory.EnumerateFiles(Path.Combine(dir, folder), "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
                plan.Replacements[Path.GetRelativePath(Path.Combine(dir, folder), f).Replace('\\', '/')] = File.ReadAllText(f);
        return plan;
    }

    /// <summary>Applies the plan to a game's scripts (relative path → text).</summary>
    public void Apply(Dictionary<string, string> scripts)
    {
        foreach (var path in scripts.Keys.ToList())
            if (Drop.Any(d => d.EndsWith('/') ? path.StartsWith(d, StringComparison.Ordinal) : path == d)) { scripts.Remove(path); Dropped++; }
        foreach (var (rel, text) in Replacements)
        {
            string name = Path.GetFileName(rel);
            var same = scripts.Keys.Where(p => Path.GetFileName(p) == name).ToList();
            if (same.Count > 1) throw new InvalidOperationException($"replacement {rel}: {same.Count} game scripts are named {name}; put it at the same path");
            if (same.Count == 1) { scripts[same[0]] = text; Replaced++; }
            else { scripts["Assets/Kettle/" + rel] = text; Added++; }
        }
    }

    /// <summary>The first of <see cref="Sources"/> that is a Unity project (has an Assets folder), or null.
    /// <paramref name="engine"/> (the folder of Kettle.slnx) is what relative ones are taken from.</summary>
    public string FindSource(string engine)
    {
        foreach (var s in Sources)
        {
            string path = s.StartsWith('$') ? Environment.GetEnvironmentVariable(s[1..]) : Path.IsPathRooted(s) ? s : Path.Combine(engine, s);
            if (!string.IsNullOrEmpty(path) && Directory.Exists(Path.Combine(path, "Assets"))) return Path.GetFullPath(path);
        }
        return null;
    }

    /// <summary>Project settings the port adds to the converted kettle.project.json (<c>"project"</c>: its prop field
    /// as <c>"scatter"</c>, hierarchy <c>"icons"</c>, …), as JSON text; null for none.</summary>
    public string ProjectSettings { get; private set; }

    /// <summary>Puts the port's files into a converted project: its shader map at the root, its shader pieces under
    /// shaders/ (each file replacing one of the same path), and its project settings
    /// into kettle.project.json (each one replacing the converter's own of that name).</summary>
    public void Install(string projectRoot)
    {
        if (ShaderMap != null) File.Copy(ShaderMap, Path.Combine(projectRoot, ShaderMapFile), overwrite: true);
        if (Shaders != null)
            foreach (var f in Directory.EnumerateFiles(Shaders, "*", SearchOption.AllDirectories))
            {
                string to = Path.Combine(projectRoot, "shaders", Path.GetRelativePath(Shaders, f));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(f, to, overwrite: true);
            }
        string file = Path.Combine(projectRoot, Kettle.Project.FileName);
        if (ProjectSettings == null || !File.Exists(file)) return;
        var project = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        foreach (var (key, value) in System.Text.Json.Nodes.JsonNode.Parse(ProjectSettings)!.AsObject()) project[key] = value?.DeepClone();
        File.WriteAllText(file, project.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
    }

    public override string ToString() => $"{Dropped} dropped, {Replaced} replaced, {Added} added by the port plan";
}
