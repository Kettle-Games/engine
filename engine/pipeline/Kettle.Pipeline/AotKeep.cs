using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Kettle.Pipeline;

/// <summary>What ahead-of-time compilation can't see: the scenes and data assets make a game's lists and arrays by
/// reflection (a <c>List&lt;Song&gt;</c> field filled from a file), and NativeAOT only has a constructor for a generic
/// type the code names. Rooting the game's assembly keeps its own types, not .NET's lists of them. So the build reads
/// every saved field of the game's scripts (public or [SerializeField]) and writes a file naming each constructed
/// generic and array type there, kept with its constructors; it's compiled into the player with the scripts.</summary>
public static class AotKeep
{
    /// <summary>Writes the keep file for <paramref name="scripts"/> (compiled with <paramref name="defines"/> against the
    /// player's engine assemblies and <paramref name="plugins"/>); returns the number of types kept.</summary>
    public static int Write(string scripts, IEnumerable<string> defines, IEnumerable<string> plugins, string file, out int skipped)
    {
        var options = new CSharpParseOptions(LanguageVersion.Latest, preprocessorSymbols: defines);
        var trees = Directory.GetFiles(scripts, "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(f => CSharpSyntaxTree.ParseText(SourceText.From(File.ReadAllText(f), Encoding.UTF8), options, f)).ToList();
        trees.Add(CSharpSyntaxTree.ParseText(SourceText.From(Kettle.Project.ScriptUsings, Encoding.UTF8), options, "usings.g.cs"));
        var refs = ScriptCompiler.Framework().Concat(EngineAssemblies()).Concat(plugins ?? []).Distinct(StringComparer.Ordinal)
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p));
        var compilation = CSharpCompilation.Create("Keep", trees, refs, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));

        var keep = new SortedSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        int unreachable = 0;
        foreach (var type in Types(compilation.Assembly.GlobalNamespace))
            foreach (var field in type.GetMembers().OfType<IFieldSymbol>())
                if (Saved(field)) Visit(field.Type);
        skipped = unreachable;
        string text = Source(keep);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        if (!File.Exists(file) || File.ReadAllText(file) != text) File.WriteAllText(file, text);   // unchanged, the publish stays incremental
        return keep.Count;

        void Visit(ITypeSymbol t)
        {
            if (t == null || !seen.Add(t)) return;
            switch (t)
            {
                case IArrayTypeSymbol a:
                    Visit(a.ElementType);
                    Add(a);
                    break;
                case INamedTypeSymbol { IsGenericType: true } g when !g.IsUnboundGenericType:
                    foreach (var arg in g.TypeArguments) Visit(arg);
                    Add(g);
                    break;
            }
        }

        void Add(ITypeSymbol t)
        {
            if (Open(t) || Broken(t)) return;
            if (!Reachable(t, compilation)) { unreachable++; return; }   // a private nested type, say: nothing outside can name it
            keep.Add(t.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
        }
    }

    /// <summary>A field a file fills, as Kettle saves them: public or [SerializeField], not static, read-only or
    /// [NonSerialized]. The scripts' own working fields are made by their code, which ahead-of-time compiles as is.</summary>
    static bool Saved(IFieldSymbol f) =>
        !f.IsConst && !f.IsStatic && !f.IsReadOnly && !f.IsImplicitlyDeclared
        && !f.GetAttributes().Any(a => a.AttributeClass?.Name == "NonSerializedAttribute")
        && (f.DeclaredAccessibility == Accessibility.Public || f.GetAttributes().Any(a => a.AttributeClass?.Name == "SerializeFieldAttribute"));

    static string Source(IEnumerable<string> types)
    {
        var sb = new StringBuilder();
        sb.Append("// Made by kettle build (Kettle.Pipeline.AotKeep): the game's list and array types, kept for ahead-of-time code.\n");
        sb.Append("using System.Diagnostics.CodeAnalysis;\n\n");
        sb.Append("static class KettleAotKeep\n{\n");
        sb.Append("    const DynamicallyAccessedMemberTypes Made = DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors;\n");
        sb.Append("    static void Keep<[DynamicallyAccessedMembers(Made)] T>() { }\n\n");
        sb.Append("    [System.Runtime.CompilerServices.ModuleInitializer]\n");
        sb.Append("    internal static void All()\n    {\n");
        foreach (var t in types) sb.Append("        Keep<").Append(t).Append(">();\n");
        sb.Append("    }\n}\n");
        return sb.ToString();
    }

    static IEnumerable<INamedTypeSymbol> Types(INamespaceSymbol ns)
    {
        foreach (var m in ns.GetMembers())
        {
            if (m is INamespaceSymbol child) { foreach (var t in Types(child)) yield return t; continue; }
            foreach (var t in Nested((INamedTypeSymbol)m)) yield return t;
        }
    }

    static IEnumerable<INamedTypeSymbol> Nested(INamedTypeSymbol t)
    {
        yield return t;
        foreach (var n in t.GetTypeMembers()) foreach (var x in Nested(n)) yield return x;
    }

    static bool Open(ITypeSymbol t) => t switch
    {
        ITypeParameterSymbol => true,
        IArrayTypeSymbol a => Open(a.ElementType),
        INamedTypeSymbol n => n.TypeArguments.Any(Open) || (n.ContainingType != null && Open(n.ContainingType)),
        IPointerTypeSymbol or IFunctionPointerTypeSymbol => true,
        _ => false,
    };

    static bool Broken(ITypeSymbol t) => t switch
    {
        IErrorTypeSymbol => true,
        IArrayTypeSymbol a => Broken(a.ElementType),
        INamedTypeSymbol n => n.TypeArguments.Any(Broken),
        _ => false,
    } || t.IsRefLikeType || t.IsStatic;

    // the keep file is a top-level class in the game's assembly: every type it names must be visible there
    static bool Reachable(ITypeSymbol t, Compilation c) => t switch
    {
        IArrayTypeSymbol a => Reachable(a.ElementType, c),
        INamedTypeSymbol n => c.IsSymbolAccessibleWithin(n, c.Assembly) && n.TypeArguments.All(a => Reachable(a, c)),
        _ => true,
    };

    /// <summary>The engine assemblies the player references (its project's references, by name), loaded where this
    /// process can find them: the editor and the checks reference every module.</summary>
    static IEnumerable<string> EngineAssemblies()
    {
        string csproj = Path.Combine(Builder.EngineRoot(), "hosts", "Player", "Kettle.Player.csproj");
        foreach (Match m in Regex.Matches(File.ReadAllText(csproj), "<ProjectReference Include=\"([^\"]+)\""))
        {
            string name = Path.GetFileNameWithoutExtension(m.Groups[1].Value.Replace('\\', '/'));
            string location = null;
            try { location = Assembly.Load(new AssemblyName(name)).Location; }
            catch (Exception e) when (e is FileNotFoundException or FileLoadException or BadImageFormatException) { }
            if (!string.IsNullOrEmpty(location)) yield return location;
        }
    }
}
