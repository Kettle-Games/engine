using System.Text.Json;
using Kettle.Pipeline;

namespace Kettle.Checks;

/// <summary>
/// A game's Steam settings into its builds, and builds laid out for Steam's content builder: the app id in build.json
/// (the player hands it to Steam when Steam didn't launch it), Steam's library beside the program, no steam_appid.txt,
/// and <c>steam/</c> holding content/&lt;target&gt;, an app build script that previews and sets nothing live, and a depot
/// script for each target's depot. Nothing is uploaded.
/// </summary>
static class SteamContentChecks
{
    [Check("steam-content", Order = 12)]
    static void SteamContent()
    {
        var targets = Targets.Defaults.Where(t => t.Ready && t.BuildOn.Contains(Targets.HostOs) && Steam.Ships(t)).Select(t => t.Name).ToList();
        if (targets.Count == 0) throw new SkipCheck($"no Steam target builds on {Targets.HostOs}");
        string dir = Paths.Scratch("steam-content");
        string game = Path.Combine(dir, "Meadow");
        KernelChecks.CopyMeadow(game);
        // the ids as numbers (Bards' build pipeline writes strings: both are read), a depot of its own for the Deck,
        // and a stand-in for Steam's library in the project (a build copies it, never cooks it)
        string file = Path.Combine(game, "kettle.project.json");
        string json = File.ReadAllText(file).Replace("\"targets\": {", "\"steam\": {\"appId\": 480, \"depot\": \"481\", \"libraries\": {\"linux-x64\": \"natives/steam/libsteam_api.so\", \"win-x64\": \"natives/steam/steam_api64.dll\"}},\n  \"targets\": {")
            .Replace("\"steamdeck\": {\"quality\": \"medium\"", "\"steamdeck\": {\"steamDepot\": \"482\", \"quality\": \"medium\"");
        File.WriteAllText(file, json);
        Directory.CreateDirectory(Path.Combine(game, "natives", "steam"));
        File.WriteAllText(Path.Combine(game, "natives", "steam", "libsteam_api.so"), "stand-in");
        File.WriteAllText(Path.Combine(game, "natives", "steam", "steam_api64.dll"), "stand-in");
        var project = Kettle.Project.Load(game);
        Expect.That(project.SteamAppId == "480" && project.SteamDepot == "481" && project.SteamLibraries.Count == 2, $"the project's Steam settings read ({project.SteamAppId}, {project.SteamDepot}, {project.SteamLibraries.Count} libraries)");
        Expect.Equal("482", Targets.Resolve("steamdeck", project).SteamDepot, "a target's own depot");

        string builds = Path.Combine(dir, "build");
        string steam = null;
        foreach (var name in targets)
        {
            var r = Builder.Build(project, name, Path.Combine(builds, name), publishPlayer: false, steam: true);
            steam = r.SteamContent;
            using var doc = JsonDocument.Parse(File.ReadAllText(Builder.BuildJsonOf(r.Output)));
            Expect.Equal("480", doc.RootElement.TryGetProperty("steamAppId", out var id) ? id.GetString() : null, $"{name}: build.json carries the app id");
            Expect.That(!doc.RootElement.GetProperty("files").EnumerateArray().Any(f => f.GetProperty("path").GetString()!.StartsWith("natives/", StringComparison.Ordinal)), $"{name}: Steam's library isn't cooked as content");
            Expect.That(File.Exists(Path.Combine(steam, "content", name, "build.json")), $"{name}: the build is in steam/content/{name}");
        }
        Expect.That(steam != null && !Directory.EnumerateFiles(steam, "steam_appid.txt", SearchOption.AllDirectories).Any(), "no steam_appid.txt (it's for development)");
        string scripts = Path.Combine(steam!, "scripts");
        string app = File.ReadAllText(Path.Combine(scripts, "app_build_480.vdf"));
        Expect.That(app.Contains("\"AppID\" \"480\"") && app.Contains("\"Preview\" \"1\"") && app.Contains("\"SetLive\" \"\""), "the app script: the app, a preview, nothing set live:\n" + app);
        char sep = Path.DirectorySeparatorChar;
        Expect.That(app.Contains($"\"ContentRoot\" \"..{sep}content{sep}\"") && app.Contains($"\"BuildOutput\" \"..{sep}output{sep}\""), "content and output beside the scripts, as Steam's ContentBuilder has them");
        foreach (var name in targets)
        {
            string depot = name == "steamdeck" ? "482" : "481";
            Expect.That(app.Contains($"\"{depot}\" \"depot_build_{depot}.vdf\""), $"{name}: its depot {depot} in the app script");
            string d = File.ReadAllText(Path.Combine(scripts, $"depot_build_{depot}.vdf"));
            Expect.That(d.Contains($"\"DepotID\" \"{depot}\"") && d.Contains($"\"LocalPath\" \"{name}{sep}*\"") && d.Contains("\"DepotPath\" \".\"") && d.Contains("\"FileExclusion\" \"*.pdb\""), $"{name}: its depot script maps content/{name} to the depot's top:\n" + d);
        }
        // two targets into one depot would mix their files: refused
        if (targets.Count > 1)
        {
            File.WriteAllText(file, File.ReadAllText(file).Replace("\"steamDepot\": \"482\", ", ""));
            var same = Kettle.Project.Load(game);
            try { Builder.Build(same, targets[1], Path.Combine(builds, targets[1]), publishPlayer: false, steam: true); throw new CheckFailed("two targets in one depot were laid out"); }
            catch (InvalidOperationException e) { Expect.That(e.Message.Contains("both go into Steam depot 481"), "two targets in one depot are refused: " + e.Message); }
        }
        // no app id: refused before the build starts
        File.WriteAllText(file, File.ReadAllText(Path.Combine(Paths.Of("games/Meadow"), "kettle.project.json")));
        try { Builder.Build(Kettle.Project.Load(game), targets[0], Path.Combine(builds, "none"), publishPlayer: false, steam: true); throw new CheckFailed("laid out with no app id"); }
        catch (InvalidOperationException e) { Expect.That(e.Message.Contains("no Steam app id"), "no app id is refused: " + e.Message); }
        Expect.That(!Directory.Exists(Path.Combine(builds, "none")), "before building anything");
        Note.Add($"{string.Join(" and ", targets)} laid out in steam/ (content, app_build_480.vdf previewing, a depot script each); app id in build.json; no steam_appid.txt");
    }
}
