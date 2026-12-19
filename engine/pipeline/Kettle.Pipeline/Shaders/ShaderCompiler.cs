using System.Text;
using Kettle.Platform;
using Vortice.Dxc;

namespace Kettle.Pipeline.Shaders;

/// <summary>
/// Compiles the engine's HLSL shaders with DXC: SPIR-V for Vulkan, DXIL for Direct3D 12 (Metal waits for milestone 10).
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
        if (target == ShaderBytecode.Msl) throw new NotSupportedException("Metal shaders arrive with milestone 10");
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

    /// <summary>A shader library for the editor and checks: compiles on first use, through the content cache.</summary>
    public static Func<string, ShaderStage, byte[]> Library(string engineRoot, ShaderBytecode target, ContentCache cache)
    {
        var sources = Sources(engineRoot);
        var loaded = new Dictionary<(string, ShaderStage), byte[]>();
        return (name, stage) =>
        {
            if (loaded.TryGetValue((name, stage), out var b)) return b;
            if (!sources.TryGetValue(name, out var path)) throw new FileNotFoundException($"no shader \"{name}\" under modules/*/Shaders");
            string text = File.ReadAllText(path);
            string key = ContentCache.Key(Encoding.UTF8.GetBytes(text + IncludesOf(path)), $"{stage}/{target}", CookerVersion);
            b = File.ReadAllBytes(cache.GetOrCook(Extension(target), key, () => Compile(text, path, stage, target)));
            loaded[(name, stage)] = b;
            return b;
        };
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
