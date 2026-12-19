using System.Text;

namespace Kettle.Unity.Import;

/// <summary>What a conversion brought over, what it left behind and why: written beside the converted project.</summary>
public sealed class ConvertReport
{
    public readonly SortedDictionary<string, int> Converted = new(StringComparer.Ordinal);
    public readonly SortedDictionary<string, SortedDictionary<string, int>> Skipped = new(StringComparer.Ordinal);
    /// <summary>Game scripts met on objects (kept as data on their objects until the scripts come over).</summary>
    public readonly SortedDictionary<string, int> Scripts = new(StringComparer.Ordinal);
    public readonly List<string> Notes = new();

    public void Count(string what, int n = 1) => Converted[what] = Converted.GetValueOrDefault(what) + n;

    public void Skip(string what, string why)
    {
        if (!Skipped.TryGetValue(what, out var reasons)) Skipped[what] = reasons = new(StringComparer.Ordinal);
        reasons[why] = reasons.GetValueOrDefault(why) + 1;
    }

    public void Script(string name) => Scripts[name] = Scripts.GetValueOrDefault(name) + 1;

    public int SkippedCount { get { int n = 0; foreach (var r in Skipped.Values) foreach (var c in r.Values) n += c; return n; } }

    public string ToMarkdown(string title)
    {
        var sb = new StringBuilder();
        sb.Append("# ").Append(title).Append("\n\n");
        foreach (var n in Notes) sb.Append(n).Append("\n\n");
        sb.Append("## Brought over\n\n| What | Count |\n|---|---|\n");
        foreach (var kv in Converted) sb.Append($"| {kv.Key} | {kv.Value} |\n");
        sb.Append("\n## Left behind\n\n| What | Why | Count |\n|---|---|---|\n");
        foreach (var kv in Skipped)
            foreach (var r in kv.Value) sb.Append($"| {kv.Key} | {r.Key.Replace("|", "\\|")} | {r.Value} |\n");
        sb.Append("\n## Game scripts on objects (kept as data until the scripts come over)\n\n| Script | Uses |\n|---|---|\n");
        foreach (var kv in Scripts) sb.Append($"| {kv.Key} | {kv.Value} |\n");
        return sb.ToString();
    }
}
