using System.Text;
using Kettle.Platform;
using Vortice.Dxc;

namespace Kettle.Pipeline.Shaders;

/// <summary>
/// Compiles the engine's HLSL shaders with DXC: SPIR-V for Vulkan, DXIL for Direct3D 12, and MSL for Metal (SPIR-V
/// translated by SPIRV-Cross, <see cref="Msl"/>). DXC has no macOS build on NuGet, so each shader's SPIR-V is also
/// kept in the repository beside its source (<c>Shaders/spirv/NAME.vs.spv</c> with its source key in
/// <c>NAME.vs.key</c>): a Mac reads those, and the <c>shaders</c> check fails when one is out of date
/// (<c>kettle shaders</c> rewrites them on Linux or Windows).
/// Each file holds one program with entry points <c>VSMain</c> and <c>PSMain</c>, written to SDL3 GPU's binding rules
/// (vertex: textures and storage at space0, uniforms at space1; fragment: space2 and space3). DXC maps
/// <c>register(xN, spaceM)</c> to Vulkan set M, binding N, which is SDL's layout, so one source serves both.
/// Shaders are compiled when a build cooks them (the player loads bytecode, never compiles) or, in the editor, once
/// per change through the content cache.
/// </summary>
public static class ShaderCompiler
{
    public const string CookerVersion = "hlsl-dxc-1";

    public static readonly string[] SpirvArgs = { "-spirv", "-fspv-target-env=vulkan1.0", "-fvk-use-dx-layout", "-fvk-support-nonzero-base-instance" };

    public static string Extension(ShaderBytecode b) => b switch { ShaderBytecode.Spirv => "spv", ShaderBytecode.Dxil => "dxil", _ => "msl" };

    /// <param name="detail">A game's surface detail (its .hlsli's text): compiled with <c>KETTLE_DETAIL</c> defined and
    /// the text standing in for <c>kettle-detail.hlsli</c> (surface.hlsli).</param>
    public static byte[] Compile(string source, string fileName, ShaderStage stage, ShaderBytecode target, Func<string, string> include = null, string detail = null)
    {
        if (target == ShaderBytecode.Msl) return Msl.FromSpirvBytes(Compile(source, fileName, stage, ShaderBytecode.Spirv, include, detail));
        var args = new List<string>
        {
            Path.GetFileName(fileName),
            "-E", stage == ShaderStage.Vertex ? "VSMain" : "PSMain",
            "-T", stage == ShaderStage.Vertex ? "vs_6_0" : "ps_6_0",
            "-HV", "2021", "-O3", "-Qstrip_debug", "-Wno-ignored-attributes",
        };
        if (target == ShaderBytecode.Spirv) args.AddRange(SpirvArgs); else args.Add("-Qstrip_reflect");
        if (detail != null) { args.Add("-D"); args.Add("KETTLE_DETAIL=1"); }
        using var compiler = Dxc.CreateDxcCompiler<IDxcCompiler3>();
        using var utils = Dxc.CreateDxcUtils();
        string dir = Path.GetDirectoryName(Path.GetFullPath(fileName));
        (string, string)? Resolve(string name)
        {
            if (detail != null && Path.GetFileName(name) == DetailInclude) return (DetailInclude, detail);
            string text = include?.Invoke(name);
            if (text != null) return (name, text);
            string p = Path.Combine(dir, name.TrimStart('.', '/', '\\'));
            return File.Exists(p) ? (p, File.ReadAllText(p)) : null;
        }
        // DxcNative passes wchar_t strings of the platform's width (Vortice's UTF-16 only works on Windows)
        using var handler = new DxcNative.IncludeHandler(utils, Resolve);
        using (var result = DxcNative.Compile(compiler, source, args.ToArray(), handler))
        {
            if (result.GetStatus().Failure) throw new FormatException($"{fileName} ({stage}): {result.GetErrors()}");
            return result.GetObjectBytecodeArray();
        }
    }

    /// <summary>Every engine shader source: <c>modules/*/**/Shaders/*.hlsl</c>, by name.</summary>
    public static Dictionary<string, string> Sources(string engineRoot)
    {
        var d = new Dictionary<string, string>();
        string modules = Path.Combine(engineRoot, "modules");
        if (!Directory.Exists(modules)) return d;
        foreach (var f in Directory.EnumerateFiles(modules, "*.hlsl", SearchOption.AllDirectories))
        {
            if (f.Contains("/bin/") || f.Contains("/obj/") || f.Contains("\\bin\\") || f.Contains("\\obj\\")) continue;
            if (Path.GetFileName(Path.GetDirectoryName(f)) != "Shaders") continue;
            d[Path.GetFileNameWithoutExtension(f)] = f;
        }
        return d;
    }

    /// <summary>A shader library for the editor and checks: compiles on first use, through the content cache.
    /// <paramref name="keptSpirv"/> reads the SPIR-V kept in the repository even where DXC runs (as a Mac does).
    /// <paramref name="projectRoot"/>'s surface details (<see cref="Details"/>) are there too, as
    /// <c>PROGRAM+DETAIL</c> (fragment stage only).</summary>
    public static Func<string, ShaderStage, byte[]> Library(string engineRoot, ShaderBytecode target, ContentCache cache, bool keptSpirv = false, string projectRoot = null)
    {
        var sources = Sources(engineRoot);
        var details = projectRoot != null ? Details(projectRoot, skipBroken: true) : new Dictionary<string, Detail>();
        var loaded = new Dictionary<(string, ShaderStage), byte[]>();
        return (name, stage) =>
        {
            if (loaded.TryGetValue((name, stage), out var b)) return b;
            Source src;
            int plus = name.IndexOf('+');
            if (plus > 0)
            {
                if (stage != ShaderStage.Fragment || !details.TryGetValue(name[(plus + 1)..], out var d) || d.Program != name[..plus] || !sources.TryGetValue(d.Program, out var basePath))
                    throw new FileNotFoundException($"no surface detail \"{name}\" ({stage}) under {projectRoot ?? "(no project)"}/shaders/details");
                src = new Source(basePath, d.Path);
            }
            else if (sources.TryGetValue(name, out var path)) src = new Source(path, null);
            else throw new FileNotFoundException($"no shader \"{name}\" under modules/*/Shaders");
            if (target == ShaderBytecode.Msl)
            {
                var spirv = Spirv(src, stage, cache, keptSpirv);
                string mslKey = ContentCache.Key(spirv, $"{stage}/msl", Msl.Version);
                b = File.ReadAllBytes(cache.GetOrCook("msl", mslKey, () => Msl.FromSpirvBytes(spirv)));
            }
            else if (target == ShaderBytecode.Spirv) b = Spirv(src, stage, cache, keptSpirv);
            else b = File.ReadAllBytes(cache.GetOrCook(Extension(target), SourceKey(src, stage, target), () => CompileSource(src, stage, target)));
            loaded[(name, stage)] = b;
            return b;
        };
    }

    /// <summary>An engine program, or one with a game's surface detail in it.</summary>
    readonly record struct Source(string Path, string DetailPath);

    static byte[] CompileSource(Source s, ShaderStage stage, ShaderBytecode target)
        => Compile(File.ReadAllText(s.Path), s.Path, stage, target, detail: s.DetailPath != null ? File.ReadAllText(s.DetailPath) : null);

    // ---- a game's surface details ----

    /// <summary>What surface.hlsli includes in place of a game's detail.</summary>
    public const string DetailInclude = "kettle-detail.hlsli";

    /// <summary>The Kettle shaders a detail can extend, and the engine program that draws each.</summary>
    public static string DetailProgram(string shader) => shader switch
    {
        "Kettle/Flat Lit" => "foliage",
        "Kettle/Flat Terrain" => "terrain",
        _ => null,
    };

    /// <summary>A game's surface detail: <c>shaders/details/NAME.hlsli</c> and the program its NAME.json extends.</summary>
    public readonly record struct Detail(string Name, string Path, string Program)
    {
        /// <summary>The cooked variant's name: <c>PROGRAM+NAME</c>.</summary>
        public string Variant => Program + "+" + Name;
    }

    /// <summary>A project's surface details (<c>shaders/details/*.hlsli</c> with a .json beside each saying which Kettle
    /// shader it extends), by name. A detail without its .json, or extending a shader that takes none, is refused; with
    /// <paramref name="skipBroken"/> (the editor, where the file is still being written) it is logged and left out.</summary>
    public static Dictionary<string, Detail> Details(string projectRoot, bool skipBroken = false)
    {
        var d = new Dictionary<string, Detail>();
        string dir = System.IO.Path.Combine(projectRoot, "shaders", "details");
        if (!Directory.Exists(dir)) return d;
        foreach (var f in Directory.EnumerateFiles(dir, "*.hlsli").Order(StringComparer.Ordinal))
        {
            string name = System.IO.Path.GetFileNameWithoutExtension(f);
            try { d[name] = new Detail(name, f, Extends(name, System.IO.Path.ChangeExtension(f, ".json"))); }
            catch (Exception e) when (skipBroken && e is IOException or UnauthorizedAccessException or FormatException) { Log.Error($"{e.Message} (left out)"); }
        }
        return d;
    }

    static string Extends(string name, string json)
    {
        if (!File.Exists(json)) throw new FileNotFoundException($"surface detail {name}: no {name}.json beside it", json);
        string extends;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(json));
            extends = doc.RootElement.TryGetProperty("extends", out var e) ? e.GetString() : null;
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException) { throw new FormatException($"surface detail {name}: {name}.json can't be read: {e.Message}", e); }
        return DetailProgram(extends ?? "")
            ?? throw new FormatException($"surface detail {name}: \"extends\": \"{extends}\" isn't a Kettle shader that takes a detail (Kettle/Flat Lit, Kettle/Flat Terrain)");
    }

    /// <summary>The projects whose details keep their SPIR-V beside them (as the engine's shaders do): the games and
    /// ports kept in their own repositories beside the engine's (a folder there with shaders/details and a
    /// kettle.project.json or port.json) and those KETTLE_GAMES lists (separated by ;).</summary>
    public static IEnumerable<string> KeptDetailProjects(string engineRoot)
    {
        static bool Kept(string p) => Directory.Exists(System.IO.Path.Combine(p, "shaders", "details"))
            && (File.Exists(System.IO.Path.Combine(p, "kettle.project.json")) || File.Exists(System.IO.Path.Combine(p, "port.json")));
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var tops = new List<string>();
        string beside = System.IO.Path.GetFullPath(System.IO.Path.Combine(engineRoot, "..", ".."));
        tops.Add(beside);
        var found = new List<string>();
        foreach (string g in (Environment.GetEnvironmentVariable("KETTLE_GAMES") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (Directory.Exists(g)) found.Add(System.IO.Path.GetFullPath(g));
        foreach (string top in tops)
            if (Directory.Exists(top))
                foreach (var p in Directory.EnumerateDirectories(top).Order(StringComparer.Ordinal)) found.Add(System.IO.Path.GetFullPath(p));
        foreach (var p in found)
            if (Kept(p) && seen.Add(p)) yield return p;
    }

    /// <summary>Every program whose SPIR-V is kept: the engine's (both stages) and the repository's details (fragment).</summary>
    static IEnumerable<(Source Source, ShaderStage Stage)> AllKept(string engineRoot)
    {
        var sources = Sources(engineRoot);
        foreach (var path in sources.Values)
            foreach (var stage in new[] { ShaderStage.Vertex, ShaderStage.Fragment }) yield return (new Source(path, null), stage);
        foreach (var project in KeptDetailProjects(engineRoot))
            foreach (var d in Details(project).Values)
                yield return (new Source(sources[d.Program], d.Path), ShaderStage.Fragment);
    }

    /// <summary>The cache key of a shader's source (with its includes) for one stage and bytecode.</summary>
    public static string SourceKey(string path, ShaderStage stage, ShaderBytecode target) => SourceKey(new Source(path, null), stage, target);

    static string SourceKey(Source s, ShaderStage stage, ShaderBytecode target)
    {
        string text = File.ReadAllText(s.Path) + IncludesOf(s.Path);
        if (s.DetailPath != null) text += "\n// detail\n" + File.ReadAllText(s.DetailPath);
        return ContentCache.Key(Encoding.UTF8.GetBytes(text), $"{stage}/{target}", CookerVersion);
    }

    /// <summary>A shader's SPIR-V: compiled where DXC runs, else the copy kept beside the source.</summary>
    static byte[] Spirv(Source src, ShaderStage stage, ContentCache cache, bool kept)
    {
        string key = SourceKey(src, stage, ShaderBytecode.Spirv);
        if (DxcRuns && !kept) return File.ReadAllBytes(cache.GetOrCook("spv", key, () => CompileSource(src, stage, ShaderBytecode.Spirv)));
        var (spv, keyFile) = Kept(src, stage);
        string what = System.IO.Path.GetFileName(spv);
        if (!File.Exists(spv) || !File.Exists(keyFile))
            throw new FileNotFoundException($"{what}: no SPIR-V kept for it, and DXC doesn't run here; run `kettle shaders` on Linux or Windows");
        if (File.ReadAllText(keyFile).Trim() != key)
            throw new InvalidDataException($"{what}: the kept SPIR-V is older than the source, and DXC doesn't run here; run `kettle shaders` on Linux or Windows and commit");
        return File.ReadAllBytes(spv);
    }

    /// <summary>Where a shader's SPIR-V is kept in the repository: (bytecode file, key file).</summary>
    public static (string Spv, string Key) Kept(string path, ShaderStage stage) => Kept(new Source(path, null), stage);

    /// <summary>An engine shader's beside it (<c>Shaders/spirv/NAME.vs.spv</c>); a detail's variant beside the detail
    /// (<c>shaders/details/spirv/PROGRAM+NAME.ps.spv</c>).</summary>
    static (string Spv, string Key) Kept(Source s, ShaderStage stage)
    {
        string from = s.DetailPath ?? s.Path;
        string dir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(from)!, "spirv");
        string name = System.IO.Path.GetFileNameWithoutExtension(s.Path);
        if (s.DetailPath != null) name += "+" + System.IO.Path.GetFileNameWithoutExtension(s.DetailPath);
        string stem = $"{name}.{(stage == ShaderStage.Vertex ? "vs" : "ps")}";
        return (System.IO.Path.Combine(dir, stem + ".spv"), System.IO.Path.Combine(dir, stem + ".key"));
    }

    /// <summary>Whether kept SPIR-V is compared byte for byte with a fresh compile: on Linux only, where it is written.
    /// DXC's Windows build gives different (equally valid) bytes for some fragment shaders, so there only the source
    /// key is compared, and `kettle shaders` doesn't rewrite files whose source hasn't changed.</summary>
    public static bool KeptBytesCompared => OperatingSystem.IsLinux();

    /// <summary>The kept SPIR-V files that are missing, older than their source, or (on Linux) don't match a fresh
    /// compile (needs DXC).</summary>
    public static List<string> StaleKept(string engineRoot)
    {
        var stale = new List<string>();
        foreach (var (src, stage) in AllKept(engineRoot))
        {
            var (spv, keyFile) = Kept(src, stage);
            var fresh = CompileSource(src, stage, ShaderBytecode.Spirv);
            if (!File.Exists(spv) || !File.Exists(keyFile) || File.ReadAllText(keyFile).Trim() != SourceKey(src, stage, ShaderBytecode.Spirv)
                || KeptBytesCompared && !File.ReadAllBytes(spv).AsSpan().SequenceEqual(fresh))
                stale.Add(System.IO.Path.GetRelativePath(engineRoot, spv).Replace('\\', '/'));
        }
        return stale;
    }

    /// <summary>Rewrites the kept SPIR-V of every engine shader and repository detail that changed; returns the files
    /// written (needs DXC).</summary>
    public static List<string> WriteKept(string engineRoot)
    {
        var written = new List<string>();
        foreach (var (src, stage) in AllKept(engineRoot))
        {
            var (spv, keyFile) = Kept(src, stage);
            var fresh = CompileSource(src, stage, ShaderBytecode.Spirv);
            string key = SourceKey(src, stage, ShaderBytecode.Spirv);
            if (File.Exists(spv) && File.Exists(keyFile) && File.ReadAllText(keyFile).Trim() == key
                && (!KeptBytesCompared || File.ReadAllBytes(spv).AsSpan().SequenceEqual(fresh))) continue;
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(spv)!);
            File.WriteAllBytes(spv, fresh);
            File.WriteAllText(keyFile, key + "\n");
            written.Add(System.IO.Path.GetRelativePath(engineRoot, spv).Replace('\\', '/'));
        }
        return written;
    }

    static bool? dxcRuns;
    /// <summary>Whether DXC's native library loads here (not on macOS: no NuGet build of it).</summary>
    public static bool DxcRuns
    {
        get
        {
            if (dxcRuns is bool known) return known;
            try { using var u = Dxc.CreateDxcUtils(); dxcRuns = true; }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { dxcRuns = false; }
            return dxcRuns.Value;
        }
    }

    /// <summary>The text of the shared include files next to a shader (so a change to one recompiles its users).</summary>
    static string IncludesOf(string path)
    {
        var sb = new StringBuilder();
        foreach (var f in Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.hlsli").OrderBy(x => x, StringComparer.Ordinal)) sb.Append(File.ReadAllText(f));
        return sb.ToString();
    }

    /// <summary>Cooks every engine shader for a target into <paramref name="outDir"/> (name.vs.spv, name.ps.spv …), and
    /// <paramref name="projectRoot"/>'s surface details (PROGRAM+DETAIL.ps.spv).</summary>
    public static int CookAll(string engineRoot, ShaderBytecode target, ContentCache cache, string outDir, string projectRoot = null)
    {
        var lib = Library(engineRoot, target, cache, projectRoot: projectRoot);
        Directory.CreateDirectory(outDir);
        int n = 0;
        string Ps(ShaderStage stage) => stage == ShaderStage.Vertex ? "vs" : "ps";
        foreach (var name in Sources(engineRoot).Keys)
            foreach (var stage in new[] { ShaderStage.Vertex, ShaderStage.Fragment })
            {
                File.WriteAllBytes(System.IO.Path.Combine(outDir, $"{name}.{Ps(stage)}.{Extension(target)}"), lib(name, stage));
                n++;
            }
        if (projectRoot != null)
            foreach (var d in Details(projectRoot).Values)
            {
                File.WriteAllBytes(System.IO.Path.Combine(outDir, $"{d.Variant}.ps.{Extension(target)}"), lib(d.Variant, ShaderStage.Fragment));
                n++;
            }
        return n;
    }
}
