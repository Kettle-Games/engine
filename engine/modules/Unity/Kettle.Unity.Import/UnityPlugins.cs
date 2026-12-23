using System.Reflection.PortableExecutable;

namespace Kettle.Unity.Import;

/// <summary>
/// The managed libraries a Unity game's scripts use, for its Kettle project's <c>plugins</c> folder: .NET assemblies
/// under Assets (outside Editor folders; Bards' MeltySynth), and the Unity packages whose library is a plain NuGet one
/// that the converter carries (<c>com.unity.nuget.newtonsoft-json</c>: Newtonsoft.Json). Reads the Unity project only.
/// </summary>
public static class UnityPlugins
{
    /// <summary>Full paths, one per library name (the first found), sorted by name.</summary>
    public static List<string> Find(string projectRoot)
    {
        var byName = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string assets = Path.Combine(projectRoot, "Assets");
        if (Directory.Exists(assets))
            foreach (var f in ProjectFiles.Under(assets, "*.dll").OrderBy(f => f, StringComparer.Ordinal))
            {
                string rel = Path.GetRelativePath(projectRoot, f).Replace('\\', '/');
                if (rel.Contains("/Editor/", StringComparison.Ordinal) || !IsManaged(f)) continue;
                byName.TryAdd(Path.GetFileName(f), f);
            }
        string manifest = Path.Combine(projectRoot, "Packages", "manifest.json");
        if (File.Exists(manifest) && ProjectFiles.Text(manifest)?.Contains("\"com.unity.nuget.newtonsoft-json\"", StringComparison.Ordinal) == true)
        {
            string json = typeof(Newtonsoft.Json.JsonConvert).Assembly.Location;
            byName.TryAdd(Path.GetFileName(json), json);
        }
        return byName.Values.ToList();
    }

    /// <summary>Copies them into <paramref name="outDir"/>/plugins; returns how many. One that can't be copied is
    /// told to <paramref name="left"/>, with why.</summary>
    public static int Copy(string projectRoot, string outDir, Action<string, string> left = null)
    {
        var found = Find(projectRoot);
        return found.Count(f => Copied(f, Path.Combine(outDir, "plugins", Path.GetFileName(f)), left));
    }

    /// <summary>
    /// The game's Steam settings for its Kettle project (<c>"steam"</c>, without the braces' name), or null when it has
    /// none: the app and depot ids from <c>BuildPipeline/Steam/steam.config.json</c> (Bards' build pipeline keeps them
    /// there; ids of 0 are none), and Steam's libraries for Windows and Linux (64-bit) from the Steamworks.NET package
    /// Unity fetched, copied to <paramref name="outDir"/>/natives/steam so a build ships them beside its program.
    /// </summary>
    public static string Steam(string projectRoot, string steamworksPackage, string outDir, out string note)
    {
        note = null;
        string config = Path.Combine(projectRoot, "BuildPipeline", "Steam", "steam.config.json");
        if (!File.Exists(config)) return null;
        string app, depot;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(config));
            string Id(string name) => doc.RootElement.TryGetProperty(name, out var v) && (v.ValueKind == System.Text.Json.JsonValueKind.Number ? v.GetRawText() : v.GetString()) is { } s
                && ulong.TryParse(s, out ulong n) && n > 0 ? n.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
            app = Id("appId"); depot = Id("depotId");
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException) { note = $"{config} isn't JSON of the kind expected: {e.Message}"; return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { note = $"{config} can't be read: {e.Message}"; return null; }
        if (app == null) return null;
        var sb = new System.Text.StringBuilder();
        sb.Append($"{{\"appId\": \"{app}\"");
        if (depot != null) sb.Append($", \"depot\": \"{depot}\"");
        var libs = new List<string>();
        if (steamworksPackage != null && Directory.Exists(steamworksPackage))
        {
            string dir = Path.Combine(outDir, "natives", "steam");
            foreach (var (rid, file) in new[] { ("win-x64", "steam_api64.dll"), ("linux-x64", "libsteam_api.so") })
            {
                var found = ProjectFiles.Under(steamworksPackage, file)
                    .OrderByDescending(f => f.Replace('\\', '/').Contains("x86_64", StringComparison.Ordinal)).ThenBy(f => f, StringComparer.Ordinal).FirstOrDefault();
                if (found == null) continue;
                ProjectFiles.Copy(found, Path.Combine(dir, file));
                libs.Add($"\"{rid}\": \"natives/steam/{file}\"");
            }
        }
        if (libs.Count > 0) sb.Append(", \"libraries\": {").Append(string.Join(", ", libs)).Append('}');
        else note = "Steam's library (steam_api64.dll, libsteam_api.so) wasn't found: Unity fetches it into Library/PackageCache "
                    + "(com.rlabrecque.steamworks.net) when the project opens. Builds run without Steam until it's there.";
        sb.Append('}');
        return sb.ToString();
    }

    /// <summary>Copies Assets/StreamingAssets (the files a game opens itself by path: Bards' sound fonts and MIDI) to
    /// <paramref name="outDir"/>/StreamingAssets, which the player names <c>Application.streamingAssetsPath</c> and a
    /// build ships uncooked. Skips .meta files, and files already there with the same size and time. Returns how many
    /// files came over; one that can't is told to <paramref name="left"/>.</summary>
    public static int CopyStreamingAssets(string projectRoot, string outDir, Action<string, string> left = null)
    {
        string from = Path.Combine(projectRoot, "Assets", "StreamingAssets");
        if (!Directory.Exists(from)) return 0;
        int n = 0;
        foreach (var f in ProjectFiles.Under(from, "*"))
        {
            if (f.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;
            string dst = Path.Combine(outDir, "StreamingAssets", Path.GetRelativePath(from, f));
            var src = new FileInfo(f);
            var had = new FileInfo(dst);
            if (had.Exists && had.Length == src.Length && had.LastWriteTimeUtc == src.LastWriteTimeUtc) { n++; continue; }
            if (!Copied(f, dst, left)) continue;
            File.SetLastWriteTimeUtc(dst, src.LastWriteTimeUtc);
            n++;
        }
        return n;
    }

    static bool Copied(string from, string to, Action<string, string> left)
    {
        try { ProjectFiles.Copy(from, to); return true; }
        catch (Exception e) when (left != null && e is IOException or UnauthorizedAccessException && ProjectFiles.OneFiles(e)) { left(from, e.Message); return false; }
    }

    static bool IsManaged(string file)
    {
        try
        {
            using var s = File.OpenRead(file);
            using var pe = new PEReader(s);
            return pe.HasMetadata;
        }
        catch (Exception e) when (e is BadImageFormatException or IOException or InvalidOperationException or UnauthorizedAccessException) { return false; }
    }
}
