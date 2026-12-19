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

    public static byte[] Compile(string source, string fileName, ShaderStage stage, ShaderBytecode target, Func<string, string> include = null)
    {
        if (target == ShaderBytecode.Msl) return Msl.FromSpirvBytes(Compile(source, fileName, stage, ShaderBytecode.Spirv, include));
        var args = new List<string>
        {
            Path.GetFileName(fileName),
            "-E", stage == ShaderStage.Vertex ? "VSMain" : "PSMain",
            "-T", stage == ShaderStage.Vertex ? "vs_6_0" : "ps_6_0",
            "-HV", "2021", "-O3", "-Qstrip_debug", "-Wno-ignored-attributes",
        };
        if (target == ShaderBytecode.Spirv) args.AddRange(SpirvArgs); else args.Add("-Qstrip_reflect");
        using var compiler = Dxc.CreateDxcCompiler<IDxcCompiler3>();
        using var utils = Dxc.CreateDxcUtils();
        string dir = Path.GetDirectoryName(Path.GetFullPath(fileName));
        (string, string)? Resolve(string name)
        {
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
    /// <paramref name="keptSpirv"/> reads the SPIR-V kept in the repository even where DXC runs (as a Mac does).</summary>
    public static Func<string, ShaderStage, byte[]> Library(string engineRoot, ShaderBytecode target, ContentCache cache, bool keptSpirv = false)
    {
        var sources = Sources(engineRoot);
        var loaded = new Dictionary<(string, ShaderStage), byte[]>();
        return (name, stage) =>
        {
            if (loaded.TryGetValue((name, stage), out var b)) return b;
            if (!sources.TryGetValue(name, out var path)) throw new FileNotFoundException($"no shader \"{name}\" under modules/*/Shaders");
            if (target == ShaderBytecode.Msl)
            {
                var spirv = Spirv(path, stage, cache, keptSpirv);
                string mslKey = ContentCache.Key(spirv, $"{stage}/msl", Msl.Version);
                b = File.ReadAllBytes(cache.GetOrCook("msl", mslKey, () => Msl.FromSpirvBytes(spirv)));
            }
            else if (target == ShaderBytecode.Spirv) b = Spirv(path, stage, cache, keptSpirv);
            else
            {
                string text = File.ReadAllText(path);
                b = File.ReadAllBytes(cache.GetOrCook(Extension(target), SourceKey(path, stage, target), () => Compile(text, path, stage, target)));
            }
            loaded[(name, stage)] = b;
            return b;
        };
    }

    /// <summary>The cache key of a shader's source (with its includes) for one stage and bytecode.</summary>
    public static string SourceKey(string path, ShaderStage stage, ShaderBytecode target)
        => ContentCache.Key(Encoding.UTF8.GetBytes(File.ReadAllText(path) + IncludesOf(path)), $"{stage}/{target}", CookerVersion);

    /// <summary>A shader's SPIR-V: compiled where DXC runs, else the copy kept beside the source.</summary>
    static byte[] Spirv(string path, ShaderStage stage, ContentCache cache, bool kept)
    {
        string key = SourceKey(path, stage, ShaderBytecode.Spirv);
        if (DxcRuns && !kept) return File.ReadAllBytes(cache.GetOrCook("spv", key, () => Compile(File.ReadAllText(path), path, stage, ShaderBytecode.Spirv)));
        var (spv, keyFile) = Kept(path, stage);
        if (!File.Exists(spv) || !File.Exists(keyFile))
            throw new FileNotFoundException($"{Path.GetFileName(path)} ({stage}): no SPIR-V kept beside it, and DXC doesn't run here; run `kettle shaders` on Linux or Windows");
        if (File.ReadAllText(keyFile).Trim() != key)
            throw new InvalidDataException($"{Path.GetFileName(path)} ({stage}): the kept SPIR-V is older than the source, and DXC doesn't run here; run `kettle shaders` on Linux or Windows and commit");
        return File.ReadAllBytes(spv);
    }

    /// <summary>Where a shader's SPIR-V is kept in the repository: (bytecode file, key file).</summary>
    public static (string Spv, string Key) Kept(string path, ShaderStage stage)
    {
        string dir = Path.Combine(Path.GetDirectoryName(path)!, "spirv");
        string stem = $"{Path.GetFileNameWithoutExtension(path)}.{(stage == ShaderStage.Vertex ? "vs" : "ps")}";
        return (Path.Combine(dir, stem + ".spv"), Path.Combine(dir, stem + ".key"));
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
        foreach (var (name, path) in Sources(engineRoot))
            foreach (var stage in new[] { ShaderStage.Vertex, ShaderStage.Fragment })
            {
                var (spv, keyFile) = Kept(path, stage);
                var fresh = Compile(File.ReadAllText(path), path, stage, ShaderBytecode.Spirv);
                if (!File.Exists(spv) || !File.Exists(keyFile) || File.ReadAllText(keyFile).Trim() != SourceKey(path, stage, ShaderBytecode.Spirv)
                    || KeptBytesCompared && !File.ReadAllBytes(spv).AsSpan().SequenceEqual(fresh))
                    stale.Add(Path.GetRelativePath(engineRoot, spv).Replace('\\', '/'));
            }
        return stale;
    }

    /// <summary>Rewrites the kept SPIR-V of every engine shader that changed; returns the files written (needs DXC).</summary>
    public static List<string> WriteKept(string engineRoot)
    {
        var written = new List<string>();
        foreach (var (name, path) in Sources(engineRoot))
            foreach (var stage in new[] { ShaderStage.Vertex, ShaderStage.Fragment })
            {
                var (spv, keyFile) = Kept(path, stage);
                var fresh = Compile(File.ReadAllText(path), path, stage, ShaderBytecode.Spirv);
                string key = SourceKey(path, stage, ShaderBytecode.Spirv);
                if (File.Exists(spv) && File.Exists(keyFile) && File.ReadAllText(keyFile).Trim() == key
                    && (!KeptBytesCompared || File.ReadAllBytes(spv).AsSpan().SequenceEqual(fresh))) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(spv)!);
                File.WriteAllBytes(spv, fresh);
                File.WriteAllText(keyFile, key + "\n");
                written.Add(Path.GetRelativePath(engineRoot, spv).Replace('\\', '/'));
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

    /// <summary>Cooks every engine shader for a target into <paramref name="outDir"/> (name.vs.spv, name.ps.spv …).</summary>
    public static int CookAll(string engineRoot, ShaderBytecode target, ContentCache cache, string outDir)
    {
        var lib = Library(engineRoot, target, cache);
        Directory.CreateDirectory(outDir);
        int n = 0;
        foreach (var name in Sources(engineRoot).Keys)
            foreach (var stage in new[] { ShaderStage.Vertex, ShaderStage.Fragment })
            {
                File.WriteAllBytes(Path.Combine(outDir, $"{name}.{(stage == ShaderStage.Vertex ? "vs" : "ps")}.{Extension(target)}"), lib(name, stage));
                n++;
            }
        return n;
    }
}
