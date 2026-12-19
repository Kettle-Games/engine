using System.Text.Json;

namespace Kettle.Unity.Import;

/// <summary>
/// How one game's scripts come over beyond the rewrite rules: kept in the engine repository beside the game
/// (games/&lt;Game&gt;/port.json), never in the game's own project.
/// <code>{ "drop": ["Assets/Scripts/SoundGym/"], "replacements": "replacements" }</code>
/// <c>drop</c>: script paths (or folders, ending in /) left out of the port. <c>replacements</c>: a folder of
/// hand-written Kettle scripts. One named like a game script (same file name) stands in for it; one that matches none
/// is added (a package's API the game uses, written for Kettle). Each choice is noted in QUESTIONS.md.
/// </summary>
public sealed class PortPlan
{
    public readonly List<string> Drop = new();
    /// <summary>Replacement file name → its text.</summary>
    public readonly SortedDictionary<string, string> Replacements = new(StringComparer.Ordinal);
    public int Dropped, Replaced, Added;

    public static PortPlan Load(string dir)
    {
        var plan = new PortPlan();
        if (dir == null) return plan;
        string file = Path.Combine(dir, "port.json");
        if (!File.Exists(file)) return plan;
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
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

    public override string ToString() => $"{Dropped} dropped, {Replaced} replaced, {Added} added by the port plan";
}
