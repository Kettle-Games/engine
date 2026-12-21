using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;

namespace Kettle.Pipeline;

/// <summary>Compiles a game's scripts (every <c>.cs</c> under its scripts folder) in memory, for the editor. The
/// player gets the same files compiled ahead of time by the build instead, so this never ships.</summary>
public static class ScriptCompiler
{
    public sealed record Result(byte[] Assembly, byte[] Symbols, IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings, int Files)
    {
        public bool Ok => Assembly != null;
    }

    /// <summary>Compiles <paramref name="folder"/>'s scripts against the running framework and
    /// <paramref name="references"/> (the engine assemblies the game may use). <paramref name="name"/> names the
    /// assembly; give each hot-reload generation its own.</summary>
    public static Result Compile(string folder, string name, IEnumerable<string> references, IEnumerable<string> defines = null)
    {
        var files = Sources(folder);
        var options = new CSharpParseOptions(LanguageVersion.Latest, preprocessorSymbols: defines);
        var trees = files.Select(f => CSharpSyntaxTree.ParseText(SourceText.From(File.ReadAllText(f), System.Text.Encoding.UTF8), options, f)).ToList();
        // the same implicit usings as the player build
        trees.Add(CSharpSyntaxTree.ParseText(SourceText.From(Kettle.Project.ScriptUsings, System.Text.Encoding.UTF8), options, "usings.g.cs"));

        var refs = Framework().Concat(references).Distinct(StringComparer.Ordinal).Select(p => MetadataReference.CreateFromFile(p));
        return Emit(CSharpCompilation.Create(name, trees, refs, Options), files.Length);
    }

    /// <summary>The scripts under <paramref name="folder"/> (not bin, obj or hidden folders), in a stable order.</summary>
    internal static string[] Sources(string folder) => Directory.Exists(folder)
        ? Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories).Where(f => !Ignored(folder, f)).OrderBy(f => f, StringComparer.Ordinal).ToArray()
        : Array.Empty<string>();

    /// <summary>Debug code (what the editor's hot reload patches), no nullable analysis, no unsafe code.</summary>
    internal static readonly CSharpCompilationOptions Options = new(
        OutputKind.DynamicallyLinkedLibrary,
        optimizationLevel: OptimizationLevel.Debug,
        nullableContextOptions: NullableContextOptions.Disable,
        allowUnsafe: false);

    internal static Result Emit(CSharpCompilation compilation, int files)
    {
        using var dll = new MemoryStream();
        using var pdb = new MemoryStream();
        var emitted = compilation.Emit(dll, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
        var errors = emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(Describe).ToList();
        var warnings = emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning).Select(Describe).ToList();
        return emitted.Success
            ? new Result(dll.ToArray(), pdb.ToArray(), errors, warnings, files)
            : new Result(null, null, errors, warnings, files);
    }

    static bool Ignored(string root, string file)
    {
        string rel = Path.GetRelativePath(root, file);
        foreach (var part in rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            if (part is "bin" or "obj" || part.StartsWith('.')) return true;
        return false;
    }

    internal static string Describe(Diagnostic d)
    {
        var span = d.Location.GetLineSpan();
        string where = span.IsValid ? $"{Path.GetFileName(span.Path)}({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1})" : "scripts";
        return $"{where}: {d.Id}: {d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}";
    }

    static ImmutableArray<string> framework;

    /// <summary>The framework assemblies the editor itself runs on (the same ones the scripts will load against).</summary>
    internal static ImmutableArray<string> Framework()
    {
        if (!framework.IsDefault) return framework;
        string tpa = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string ?? "";
        framework = tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(p => Path.GetFileName(p) is var n && (n.StartsWith("System.", StringComparison.Ordinal) || n is "System.dll" or "netstandard.dll" or "mscorlib.dll" or "Microsoft.CSharp.dll"))
            .ToImmutableArray();
        return framework;
    }
}
