using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Kettle.Pipeline;

/// <summary>Builds a project for one target: cooks its content into the target's formats (through the content cache)
/// and publishes <c>kettle-player</c> for the target's runtime, ahead of time, with the game's scripts compiled in.</summary>
public static class Builder
{
    public const string CookerVersion = "copy-1";

    public sealed class Result
    {
        public TargetProfile Target;
        public string Output;
        /// <summary>The shipped program (named after the game) and, beside the output, its debug symbols.</summary>
        public string Player, Symbols;
        /// <summary>The .tar.gz (Linux) or .zip (Windows) of the output, when packed.</summary>
        public string Archive;
        /// <summary>What the folder asks of the system: libraries, and the newest glibc (Linux).</summary>
        public SortedSet<string> SystemLibraries = new();
        public Version Glibc;
        public int Files, CacheHits, CacheMisses;
        public bool Aot;
        public TimeSpan Time;
    }

    /// <summary>The engine folder (the one holding Kettle.slnx): KETTLE_ENGINE, else up from this program.</summary>
    public static string EngineRoot()
    {
        string env = Environment.GetEnvironmentVariable("KETTLE_ENGINE");
        if (!string.IsNullOrEmpty(env)) return Path.GetFullPath(env);
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Kettle.slnx"))) return d.FullName;
        throw new InvalidOperationException("can't find the engine folder (Kettle.slnx); set KETTLE_ENGINE");
    }

    /// <summary>Folders of a project that are never content.</summary>
    static readonly string[] NotContent = { "build", ".kettle", "checks", "bin", "obj" };

    /// <summary>The program's file name: the project's name with characters a file system or shell trips on replaced.</summary>
    public static string ProgramName(string project)
    {
        var sb = new StringBuilder();
        foreach (char c in project ?? "")
        {
            char k = char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-';
            if (k != '-' || sb.Length == 0 || sb[^1] != '-') sb.Append(k);
        }
        string name = sb.ToString().Trim('-', '.');
        return name.Length == 0 ? "kettle-player" : name;
    }

    public static Result Build(Project project, string targetName, string output, bool publishPlayer = true, bool pack = false)
    {
        var sw = Stopwatch.StartNew();
        var target = Targets.Resolve(targetName, project);
        if (!target.Ready) throw new InvalidOperationException($"target {target.Name}: not buildable yet (its milestone hasn't come)");
        if (Array.IndexOf(target.BuildOn, Targets.HostOs) < 0)
            throw new InvalidOperationException($"target {target.Name}: builds on {string.Join(" or ", target.BuildOn)} (this is {Targets.HostOs}); CI has a runner for it");
        output = Path.GetFullPath(output).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (Directory.Exists(output)) Directory.Delete(output, true);
        string symbols = output + ".symbols";
        if (Directory.Exists(symbols)) Directory.Delete(symbols, true);
        string content = Path.Combine(output, "content");
        Directory.CreateDirectory(content);

        var result = new Result { Target = target, Output = output };
        var cache = new ContentCache(Path.Combine(project.Root, ".kettle", "cache"));
        var manifest = new StringBuilder();
        string scripts = project.Scripts == null ? null : project.PathOf(project.Scripts);
        foreach (string file in Directory.EnumerateFiles(project.Root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            string rel = Path.GetRelativePath(project.Root, file).Replace('\\', '/');
            string top = rel.Split('/')[0];
            if (Array.IndexOf(NotContent, top) >= 0) continue;
            if (scripts != null && file.StartsWith(scripts + Path.DirectorySeparatorChar, StringComparison.Ordinal)) continue; // compiled in, not shipped
            byte[] src = File.ReadAllBytes(file);
            string settings = Cookers.Settings(rel, target);
            string key = ContentCache.Key(src, settings, CookerVersion);
            string cooked = cache.GetOrCook(target.Name, key, () => Cookers.Cook(rel, src, target));
            string dst = Path.Combine(content, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(cooked, dst, overwrite: true);
            manifest.Append("    {\"path\": ").Append(JsonSerializer.Serialize(rel)).Append(", \"hash\": \"").Append(key).Append("\"},\n");
            result.Files++;
        }
        // the engine's shaders, compiled for the target's GPU (the player never compiles a shader)
        var bytecode = target.Shaders switch { "spirv" => Kettle.Platform.ShaderBytecode.Spirv, "dxil" => Kettle.Platform.ShaderBytecode.Dxil, _ => (Kettle.Platform.ShaderBytecode?)null };
        if (bytecode is { } bc)
        {
            int n = Shaders.ShaderCompiler.CookAll(EngineRoot(), bc, cache, Path.Combine(content, "shaders"));
            foreach (var f in Directory.EnumerateFiles(Path.Combine(content, "shaders")).Order(StringComparer.Ordinal))
                manifest.Append("    {\"path\": ").Append(JsonSerializer.Serialize("shaders/" + Path.GetFileName(f))).Append(", \"hash\": \"engine\"},\n");
            result.Files += n;
        }
        result.CacheHits = cache.Hits; result.CacheMisses = cache.Misses;

        if (publishPlayer)
        {
            result.Aot = true;
            Publish(target, scripts, output);
            bool windows = target.Rid.StartsWith("win", StringComparison.Ordinal);
            string ext = windows ? ".exe" : "";
            string published = Path.Combine(output, "kettle-player" + ext);
            if (!File.Exists(published)) throw new InvalidOperationException("publish made no " + published);
            string exe = Path.Combine(output, ProgramName(project.Name) + ext);
            if (exe != published) File.Move(published, exe, overwrite: true);
            result.Player = exe;
            // debug symbols don't ship: they go beside the folder, kept for reading crash reports
            Directory.CreateDirectory(symbols);
            foreach (string f in Directory.EnumerateFiles(output).Where(f => f.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dbg", StringComparison.Ordinal)).ToList())
                File.Move(f, Path.Combine(symbols, Path.GetFileName(f)), overwrite: true); // the program's debug link names kettle-player.dbg
            result.Symbols = symbols;
            var (problems, system, glibc) = Binaries.CheckFolder(output, windows);
            if (problems.Count > 0) throw new InvalidOperationException($"target {target.Name}: the folder wouldn't run on a clean machine:\n  " + string.Join("\n  ", problems));
            result.SystemLibraries = system;
            result.Glibc = glibc;
        }

        string files = manifest.Length > 2 ? manifest.ToString(0, manifest.Length - 2) + "\n" : "";
        File.WriteAllText(Path.Combine(output, "build.json"),
            "{\n  \"kettle\": \"build\",\n  \"version\": 1,\n" +
            $"  \"project\": {JsonSerializer.Serialize(project.Name)},\n  \"target\": \"{target.Name}\",\n  \"engine\": \"{KettleInfo.Version}\",\n" +
            $"  \"graphics\": \"{target.Graphics}\", \"shaders\": \"{target.Shaders}\", \"textures\": \"{target.Textures}\", \"quality\": \"{target.Quality}\", \"resolution\": \"{target.Resolution}\",\n" +
            $"  \"window\": \"{target.Window}\",\n" +
            (result.Player != null ? $"  \"player\": {JsonSerializer.Serialize(Path.GetFileName(result.Player))},\n" : "") +
            (result.Aot ? $"  \"system\": [{string.Join(", ", result.SystemLibraries.Select(l => "\"" + l + "\""))}]," + (result.Glibc != null ? $" \"glibc\": \"{result.Glibc}\"," : "") + "\n" : "") +
            $"  \"aot\": {(result.Aot ? "true" : "false")},\n  \"files\": [\n{files}  ]\n}}\n");
        if (pack) result.Archive = Pack(output, ProgramName(project.Name), target);
        result.Time = sw.Elapsed;
        return result;
    }

    /// <summary>One archive of the output folder, beside it, holding a single folder named after the game: a .zip for
    /// Windows, a .tar.gz elsewhere (it keeps the program's execute bit). Entries are sorted and dated 2000-01-01, so
    /// the same folder packs to the same bytes.</summary>
    public static string Pack(string output, string name, TargetProfile target)
    {
        string parent = Path.GetDirectoryName(output)!;
        bool zip = target.Rid.StartsWith("win", StringComparison.Ordinal);
        string archive = Path.Combine(parent, $"{name}-{target.Name}{(zip ? ".zip" : ".tar.gz")}");
        if (File.Exists(archive)) File.Delete(archive);
        var when = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var files = Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories)
            .Select(f => (path: f, rel: name + "/" + Path.GetRelativePath(output, f).Replace('\\', '/'))).OrderBy(f => f.rel, StringComparer.Ordinal).ToList();
        using var stream = File.Create(archive);
        if (zip)
        {
            using var z = new ZipArchive(stream, ZipArchiveMode.Create);
            foreach (var (path, rel) in files)
            {
                var e = z.CreateEntry(rel, CompressionLevel.Optimal);
                e.LastWriteTime = when;
                using var to = e.Open();
                using var from = File.OpenRead(path);
                from.CopyTo(to);
            }
        }
        else
        {
            using var gz = new GZipStream(stream, CompressionLevel.Optimal);
            using var tar = new TarWriter(gz, TarEntryFormat.Ustar, leaveOpen: false);
            var dirs = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var (_, rel) in files)
                for (int i = rel.IndexOf('/'); i >= 0; i = rel.IndexOf('/', i + 1)) dirs.Add(rel[..(i + 1)]);
            foreach (string d in dirs)
                tar.WriteEntry(new UstarTarEntry(TarEntryType.Directory, d) { Mode = (UnixFileMode)0b111_101_101, ModificationTime = when });
            foreach (var (path, rel) in files)
            {
                bool exec = rel == name + "/" + name;
                using var from = File.OpenRead(path);
                tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, rel)
                {
                    Mode = exec ? (UnixFileMode)0b111_101_101 : (UnixFileMode)0b110_100_100,
                    ModificationTime = when,
                    DataStream = from,
                });
            }
        }
        return archive;
    }

    static void Publish(TargetProfile target, string scripts, string output)
    {
        string engine = EngineRoot();
        string csproj = Path.Combine(engine, "hosts", "Player", "Kettle.Player.csproj");
        var args = new List<string>
        {
            "publish", csproj, "-c", "Release", "-r", target.Rid, "-o", output, "--nologo", "-v", "quiet",
            "-p:PublishAot=true", "-p:SelfContained=true", "-p:KettleDefines=" + string.Join("%3B", target.Defines),
            // per-target build folders, so two targets on one runtime never share compiled defines
            "--artifacts-path", Path.Combine(engine, ".artifacts", "targets", target.Name),
        };
        if (scripts != null && Directory.Exists(scripts)) args.Add("-p:KettleGameScripts=" + scripts);
        var psi = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string stdout = p.StandardOutput.ReadToEnd(), stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"publishing kettle-player for {target.Name} failed:\n{stdout}\n{stderr}");
    }
}

/// <summary>Per-file converters. Today every project file is copied as-is (engine shaders are cooked above); texture
/// and model cookers join with their importers.</summary>
public static class Cookers
{
    public static string Settings(string relativePath, TargetProfile target) => "copy";
    public static byte[] Cook(string relativePath, byte[] source, TargetProfile target) => source;
}
