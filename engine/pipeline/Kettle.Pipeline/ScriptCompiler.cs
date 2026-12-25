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
        var files = Read(folder);
        var options = new CSharpParseOptions(LanguageVersion.Latest, preprocessorSymbols: defines);
        var trees = files.Select(f => CSharpSyntaxTree.ParseText(SourceText.From(f.Value, System.Text.Encoding.UTF8), options, f.Key)).ToList();
        // the same implicit usings as the player build
        trees.Add(CSharpSyntaxTree.ParseText(SourceText.From(Kettle.Project.ScriptUsings, System.Text.Encoding.UTF8), options, "usings.g.cs"));

        var refs = Framework().Concat(references).Distinct(StringComparer.Ordinal).Select(p => MetadataReference.CreateFromFile(p));
        return Emit(CSharpCompilation.Create(name, trees, refs, Options), files.Count);
    }

    /// <summary>The scripts under <paramref name="folder"/> (not bin, obj or hidden folders), in a stable order.</summary>
    internal static string[] Sources(string folder) => Directory.Exists(folder)
        ? Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories).Where(f => !Ignored(folder, f)).OrderBy(f => f, StringComparer.Ordinal).ToArray()
        : Array.Empty<string>();

    const int ReadWaitMs = 500, EmptyWaitMs = 500;

    /// <summary>Every script's text, by path. An IDE saves by locking, emptying, renaming or replacing a file, so one that
    /// can't be read, or has gone since the folder was listed, is tried again for half a second; one that
    /// <paramref name="had"/> text and is empty now gets a moment for the rest to arrive. Throws an
    /// <see cref="IOException"/> naming the file that still can't be read.</summary>
    internal static Dictionary<string, string> Read(string folder, Func<string, bool> had = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            string at = folder;
            bool last = clock.ElapsedMilliseconds >= ReadWaitMs;
            try
            {
                var now = new Dictionary<string, string>(StringComparer.Ordinal);
                bool emptied = false;
                foreach (var f in Sources(folder))
                {
                    at = f;
                    string text = ReadText(f, last);
                    emptied |= text.Length == 0 && had?.Invoke(f) == true;
                    now[f] = text;
                }
                if (!emptied || clock.ElapsedMilliseconds >= EmptyWaitMs) return now;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (last) throw new IOException($"{(at == folder ? "the scripts folder" : Path.GetRelativePath(folder, at))} can't be read: {e.Message}", e);
            }
            Thread.Sleep(20);
        }
    }

    // open to everyone meanwhile: a save landing now must never be refused because Kettle is reading. A file that changed
    // as it was read is refused, so half of one isn't compiled; the last try takes it as it is
    static string ReadText(string file, bool anyway)
    {
        using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long length = s.Length;
        var written = File.GetLastWriteTimeUtc(file);
        using var r = new StreamReader(s, System.Text.Encoding.UTF8);
        string text = r.ReadToEnd();
        if (!anyway && (s.Length != length || File.GetLastWriteTimeUtc(file) != written)) throw new IOException("it is being written");
        return text;
    }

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
