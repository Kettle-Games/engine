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
            foreach (var f in Directory.EnumerateFiles(assets, "*.dll", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
            {
                string rel = Path.GetRelativePath(projectRoot, f).Replace('\\', '/');
                if (rel.Contains("/Editor/", StringComparison.Ordinal) || !IsManaged(f)) continue;
                byName.TryAdd(Path.GetFileName(f), f);
            }
        string manifest = Path.Combine(projectRoot, "Packages", "manifest.json");
        if (File.Exists(manifest) && File.ReadAllText(manifest).Contains("\"com.unity.nuget.newtonsoft-json\"", StringComparison.Ordinal))
        {
            string json = typeof(Newtonsoft.Json.JsonConvert).Assembly.Location;
            byName.TryAdd(Path.GetFileName(json), json);
        }
        return byName.Values.ToList();
    }

    /// <summary>Copies them into <paramref name="outDir"/>/plugins; returns how many.</summary>
    public static int Copy(string projectRoot, string outDir)
    {
        var found = Find(projectRoot);
        if (found.Count == 0) return 0;
        string dir = Path.Combine(outDir, "plugins");
        Directory.CreateDirectory(dir);
        foreach (var f in found) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)), overwrite: true);
        return found.Count;
    }

    /// <summary>Copies Assets/StreamingAssets (the files a game opens itself by path: Bards' sound fonts and MIDI) to
    /// <paramref name="outDir"/>/StreamingAssets, which the player names <c>Application.streamingAssetsPath</c> and a
    /// build ships uncooked. Skips .meta files, and files already there with the same size and time. Returns how many
    /// files the folder holds.</summary>
    public static int CopyStreamingAssets(string projectRoot, string outDir)
    {
        string from = Path.Combine(projectRoot, "Assets", "StreamingAssets");
        if (!Directory.Exists(from)) return 0;
        int n = 0;
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            if (f.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;
            string dst = Path.Combine(outDir, "StreamingAssets", Path.GetRelativePath(from, f));
            n++;
            var src = new FileInfo(f);
            var had = new FileInfo(dst);
            if (had.Exists && had.Length == src.Length && had.LastWriteTimeUtc == src.LastWriteTimeUtc) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(f, dst, overwrite: true);
            File.SetLastWriteTimeUtc(dst, src.LastWriteTimeUtc);
        }
        return n;
    }

    static bool IsManaged(string file)
    {
        try
        {
            using var s = File.OpenRead(file);
            using var pe = new PEReader(s);
            return pe.HasMetadata;
        }
        catch (Exception e) when (e is BadImageFormatException or IOException or InvalidOperationException) { return false; }
    }
}
