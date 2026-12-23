using System.Globalization;
using System.Text.Json.Nodes;

namespace Kettle.Shells;

/// <summary>A project the editor opened: its folder, its name and when it was last opened.</summary>
public sealed record RecentProject(string Path, string Name, DateTime Opened);

/// <summary>The projects the editor opened, newest first, for the start window: kept in the user's prefs.json
/// (%LOCALAPPDATA%\Kettle\prefs.json on Windows, ~/.local/share/Kettle/prefs.json elsewhere; KETTLE_PREFS names
/// another file), under "recent". Other keys in the file are kept as they are.</summary>
public static class RecentProjects
{
    public const int Kept = 20;

    public static string DefaultPath()
    {
        string env = Environment.GetEnvironmentVariable("KETTLE_PREFS");
        if (!string.IsNullOrEmpty(env)) return env;
        string dir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(dir)) dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        return System.IO.Path.Combine(dir, "Kettle", "prefs.json");
    }

    /// <summary>The picture of a project the start window shows (written by the editor when it opens the project).</summary>
    public static string PictureOf(string projectRoot) => System.IO.Path.Combine(projectRoot, ".kettle", "start.png");

    /// <summary>The list, newest first (empty if there's no file or it can't be read).</summary>
    public static List<RecentProject> Load(string file = null)
    {
        file ??= DefaultPath();
        try { return Parse(File.Exists(file) ? File.ReadAllText(file) : null); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new List<RecentProject>(); }
    }

    /// <summary>The list in a prefs.json's text, newest first.</summary>
    public static List<RecentProject> Parse(string text)
    {
        var list = new List<RecentProject>();
        if (ParseObject(text)?["recent"] is not JsonArray recent) return list;
        foreach (var n in recent)
        {
            if (n is not JsonObject o || o["path"]?.GetValue<string>() is not { Length: > 0 } path) continue;
            string name = o["name"]?.GetValue<string>() ?? System.IO.Path.GetFileName(path.TrimEnd('/', '\\'));
            DateTime.TryParse(o["opened"]?.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var opened);
            list.Add(new RecentProject(path, name, opened.ToUniversalTime()));
        }
        list.Sort((a, b) => b.Opened.CompareTo(a.Opened));
        return list;
    }

    /// <summary>The file's text with the project at the top of the list, opened now (the host writes it: shells
    /// don't write files).</summary>
    public static string Touched(string text, string root, string name, DateTime now)
    {
        root = System.IO.Path.GetFullPath(root);
        var list = Parse(text);
        list.RemoveAll(p => Same(p.Path, root));
        list.Insert(0, new RecentProject(root, name, now));
        return Written(text, list);
    }

    /// <summary>The file's text with the project taken off the list (its folder is left as it is).</summary>
    public static string Removed(string text, string root)
    {
        var list = Parse(text);
        list.RemoveAll(p => Same(p.Path, root));
        return Written(text, list);
    }

    static bool Same(string a, string b) => string.Equals(System.IO.Path.GetFullPath(a).TrimEnd('/', '\\'), System.IO.Path.GetFullPath(b).TrimEnd('/', '\\'),
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    static JsonObject ParseObject(string text)
    {
        try { return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text) as JsonObject; }
        catch (System.Text.Json.JsonException) { return null; }
    }

    static string Written(string text, List<RecentProject> list)
    {
        var root = ParseObject(text) ?? new JsonObject();
        var recent = new JsonArray();
        foreach (var p in list.Take(Kept))
            recent.Add(new JsonObject { ["path"] = p.Path, ["name"] = p.Name, ["opened"] = p.Opened.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) });
        root["recent"] = recent;
        return root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>When, in words: "Just now", "12 minutes ago", "Today", "Yesterday", "3 days ago", or the date.</summary>
    public static string When(DateTime opened, DateTime now)
    {
        if (opened == default) return "";
        var local = opened.ToLocalTime();
        var ago = now.ToLocalTime() - local;
        if (ago.TotalMinutes < 1) return "Just now";
        if (ago.TotalMinutes < 60) return $"{(int)ago.TotalMinutes} minute{((int)ago.TotalMinutes == 1 ? "" : "s")} ago";
        if (ago.TotalHours < 12) return $"{(int)ago.TotalHours} hour{((int)ago.TotalHours == 1 ? "" : "s")} ago";
        int days = (now.ToLocalTime().Date - local.Date).Days;
        if (days == 0) return "Today";
        if (days == 1) return "Yesterday";
        if (days < 7) return $"{days} days ago";
        return local.ToString(local.Year == now.ToLocalTime().Year ? "d MMM" : "d MMM yyyy", CultureInfo.InvariantCulture);
    }
}
