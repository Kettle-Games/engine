using System.Text;

namespace Kettle.Pipeline;

/// <summary>
/// Builds laid out for Steam's content builder (SteamPipe), as the Steamworks SDK's <c>tools/ContentBuilder</c> folder
/// is: <c>content/&lt;target&gt;/</c> holding the build, <c>scripts/</c> holding an app build script and a depot build
/// script for each depot, and <c>output/</c> for steamcmd's logs. Nothing is uploaded here and nothing asks for an
/// account: the steps are in docs/Steam.md. The app script previews (<c>"Preview" "1"</c>) and sets nothing live
/// until someone changes it by hand.
/// </summary>
public static class Steam
{
    /// <summary>Whether Steam ships for this target: Windows, Linux and the Deck (a folder with a program).</summary>
    public static bool Ships(TargetProfile t) => t.Packaging == "folder" && (t.Rid.StartsWith("win", StringComparison.Ordinal) || t.Rid.StartsWith("linux", StringComparison.Ordinal));

    /// <summary>The depot a target's builds go into: its own, else the project's.</summary>
    public static string Depot(Project project, TargetProfile target) => target.SteamDepot ?? project.SteamDepot;

    /// <summary>Throws, saying what's missing, when the target can't be laid out for Steam.</summary>
    public static void CanLay(Project project, TargetProfile target)
    {
        if (!Ships(target)) throw new InvalidOperationException($"target {target.Name}: Steam takes Windows, Linux and Steam Deck folders");
        if (project.SteamAppId == null) throw new InvalidOperationException($"{project.Name} has no Steam app id (kettle.project.json: \"steam\": {{\"appId\": …, \"depot\": …}})");
        if (Depot(project, target) == null) throw new InvalidOperationException($"{project.Name} has no Steam depot for {target.Name} (\"steam\": {{\"depot\": …}}, or targets.{target.Name}.steamDepot)");
    }

    /// <summary>Copies a finished build into <c>steam/content/&lt;target&gt;</c> beside it and writes the scripts for every
    /// target laid out there so far. Returns the <c>steam</c> folder.</summary>
    public static string Lay(Project project, TargetProfile target, string build)
    {
        CanLay(project, target);
        string root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(build))!, "steam");
        string content = Path.Combine(root, "content", target.Name);
        if (Directory.Exists(content)) Directory.Delete(content, true);
        CopyTree(build, content);
        foreach (var dev in new[] { "steam_appid.txt" }) File.Delete(Path.Combine(content, dev));   // development only
        Directory.CreateDirectory(Path.Combine(root, "output"));
        string scripts = Path.Combine(root, "scripts");
        Directory.CreateDirectory(scripts);

        // every target laid out so far, by depot (two targets can't share one: Steam would mix their files)
        var depots = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var dir in Directory.EnumerateDirectories(Path.Combine(root, "content")).Order(StringComparer.Ordinal))
        {
            string name = Path.GetFileName(dir);
            string depot = Depot(project, Targets.Resolve(name, project));
            if (depot == null) continue;
            if (depots.TryGetValue(depot, out var other) && other != name)
                throw new InvalidOperationException($"targets {other} and {name} both go into Steam depot {depot}: give one its own (targets.{name}.steamDepot)");
            depots[depot] = name;
        }
        foreach (var f in Directory.EnumerateFiles(scripts, "*.vdf")) File.Delete(f);
        char sep = Path.DirectorySeparatorChar;   // steamcmd runs where this was laid out
        var app = new StringBuilder();
        app.Append("\"AppBuild\"\n{\n");
        app.Append($"\t\"AppID\" \"{project.SteamAppId}\"\n");
        app.Append($"\t\"Desc\" \"{Quote(project.Name)} {KettleInfo.Version} (Kettle: {string.Join(", ", depots.Values)})\"\n");
        app.Append("\t\"Preview\" \"1\"\n");   // a dry run until changed by hand (docs/Steam.md)
        app.Append("\t\"SetLive\" \"\"\n");    // never live by itself: a branch is set live in Steamworks
        app.Append($"\t\"ContentRoot\" \"..{sep}content{sep}\"\n");
        app.Append($"\t\"BuildOutput\" \"..{sep}output{sep}\"\n");
        app.Append("\t\"Depots\"\n\t{\n");
        foreach (var (depot, name) in depots)
        {
            app.Append($"\t\t\"{depot}\" \"depot_build_{depot}.vdf\"\n");
            File.WriteAllText(Path.Combine(scripts, $"depot_build_{depot}.vdf"),
                "\"DepotBuild\"\n{\n" +
                $"\t\"DepotID\" \"{depot}\"\n" +
                "\t\"FileMapping\"\n\t{\n" +
                $"\t\t\"LocalPath\" \"{name}{sep}*\"\n" +
                "\t\t\"DepotPath\" \".\"\n" +
                "\t\t\"Recursive\" \"1\"\n" +
                "\t}\n" +
                "\t\"FileExclusion\" \"*.pdb\"\n" +
                "\t\"FileExclusion\" \"*.dbg\"\n" +
                "\t\"FileExclusion\" \"steam_appid.txt\"\n" +
                "}\n");
        }
        app.Append("\t}\n}\n");
        File.WriteAllText(Path.Combine(scripts, $"app_build_{project.SteamAppId}.vdf"), app.ToString());
        Log.Info($"steam: {target.Name} laid out for app {project.SteamAppId}, depot {Depot(project, target)}: {root} (steamcmd +run_app_build; see docs/Steam.md)");
        return root;
    }

    static string Quote(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var d in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, d)));
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(f, Path.Combine(to, Path.GetRelativePath(from, f)), overwrite: true);
    }
}
