using System.Diagnostics;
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
        public string Player;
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

    public static Result Build(Project project, string targetName, string output, bool publishPlayer = true)
    {
        var sw = Stopwatch.StartNew();
        var target = Targets.Resolve(targetName, project);
        if (!target.Ready) throw new InvalidOperationException($"target {target.Name}: not buildable yet (its milestone hasn't come)");
        if (Array.IndexOf(target.BuildOn, Targets.HostOs) < 0)
            throw new InvalidOperationException($"target {target.Name}: builds on {string.Join(" or ", target.BuildOn)} (this is {Targets.HostOs}); CI has a runner for it");
        output = Path.GetFullPath(output);
        if (Directory.Exists(output)) Directory.Delete(output, true);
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
            string exe = Path.Combine(output, target.Rid.StartsWith("win") ? "kettle-player.exe" : "kettle-player");
            if (!File.Exists(exe)) throw new InvalidOperationException("publish made no " + exe);
            result.Player = exe;
        }

        string files = manifest.Length > 2 ? manifest.ToString(0, manifest.Length - 2) + "\n" : "";
        File.WriteAllText(Path.Combine(output, "build.json"),
            "{\n  \"kettle\": \"build\",\n  \"version\": 1,\n" +
            $"  \"project\": {JsonSerializer.Serialize(project.Name)},\n  \"target\": \"{target.Name}\",\n  \"engine\": \"{KettleInfo.Version}\",\n" +
            $"  \"graphics\": \"{target.Graphics}\", \"shaders\": \"{target.Shaders}\", \"textures\": \"{target.Textures}\", \"quality\": \"{target.Quality}\", \"resolution\": \"{target.Resolution}\",\n" +
            $"  \"aot\": {(result.Aot ? "true" : "false")},\n  \"files\": [\n{files}  ]\n}}\n");
        result.Time = sw.Elapsed;
        return result;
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
