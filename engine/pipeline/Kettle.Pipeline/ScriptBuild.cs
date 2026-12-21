using System.Reflection.Metadata;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;

namespace Kettle.Pipeline;

/// <summary>A game's scripts kept compiled between reloads, for the editor. A full build parses only the files that
/// changed. A change that touches nothing but method bodies (statements, lambdas, coroutines, property and accessor
/// bodies) is compiled as a .NET hot reload delta: only those methods, patched into the running assembly, every object,
/// field and static kept as it is. Anything else (a member or type added or removed, a signature, a field initializer,
/// a file added or deleted) takes the full build.</summary>
sealed class ScriptBuild
{
    readonly string folder;
    readonly CSharpParseOptions parse;
    readonly IEnumerable<string> references;
    List<MetadataReference> refs;

    // the running code's sources: what the last full build or accepted patch compiled
    CSharpCompilation compilation;
    EmitBaseline baseline;
    readonly Dictionary<string, (string text, SyntaxTree tree)> files = new(StringComparer.Ordinal);

    /// <summary>The deltas applied since the last full build, in order (a fresh load of that build's image takes them again).</summary>
    public readonly List<Delta> Deltas = new();
    public int Files => files.Count;

    public sealed record Delta(byte[] Metadata, byte[] IL, byte[] Pdb);

    /// <summary>A patch: either compile errors in the changed files (the running code stays) or a delta to apply.</summary>
    public sealed class Patch
    {
        public IReadOnlyList<string> Errors = Array.Empty<string>();
        public Delta Delta;
        public int Methods;
        internal CSharpCompilation Compilation;
        internal EmitBaseline Baseline;
        internal Dictionary<string, (string text, SyntaxTree tree)> Changed;
    }

    public ScriptBuild(string folder, IEnumerable<string> references, IEnumerable<string> defines)
    {
        this.folder = folder;
        this.references = references;
        parse = new CSharpParseOptions(LanguageVersion.Latest, preprocessorSymbols: defines);
    }

    /// <summary>Whether this process can patch running code (it was started with DOTNET_MODIFIABLE_ASSEMBLIES=debug).</summary>
    public static bool CanPatch => MetadataUpdater.IsSupported;

    Dictionary<string, string> Read()
    {
        var now = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in ScriptCompiler.Sources(folder)) now[f] = File.ReadAllText(f);
        return now;
    }

    SyntaxTree Parse(string path, string text) => CSharpSyntaxTree.ParseText(SourceText.From(text, System.Text.Encoding.UTF8), parse, path);

    /// <summary>Compiles every script (reusing the parsed trees of unchanged files). On success the result becomes the
    /// running code's sources and the baseline later patches are made against.</summary>
    public ScriptCompiler.Result Full(string name)
    {
        var now = Read();
        var next = new Dictionary<string, (string text, SyntaxTree tree)>(StringComparer.Ordinal);
        foreach (var (path, text) in now)
            next[path] = files.TryGetValue(path, out var had) && had.text == text ? had : (text, Parse(path, text));
        var trees = next.Values.Select(v => v.tree).ToList();
        trees.Add(CSharpSyntaxTree.ParseText(SourceText.From(Kettle.Project.ScriptUsings, System.Text.Encoding.UTF8), parse, "usings.g.cs"));
        refs ??= ScriptCompiler.Framework().Concat(references).Distinct(StringComparer.Ordinal).Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToList();
        var c = CSharpCompilation.Create(name, trees, refs, ScriptCompiler.Options);
        var r = ScriptCompiler.Emit(c, now.Count);
        if (!r.Ok) return r;
        compilation = c;
        files.Clear();
        foreach (var kv in next) files[kv.Key] = kv.Value;
        baseline = CanPatch ? EmitBaseline.CreateInitialBaseline(c, ModuleMetadata.CreateFromImage(r.Assembly), _ => default, _ => default, hasPortableDebugInformation: true) : null;
        Deltas.Clear();
        return r;
    }

    /// <summary>The scripts as they are now against the running code: null when a full build is needed (or this
    /// process can't patch), else a patch: no methods when nothing that runs changed, errors when the changed files
    /// don't compile, or a delta for <see cref="MetadataUpdater.ApplyUpdate"/> (then <see cref="Accept"/> it).</summary>
    public Patch TryPatch()
    {
        if (baseline == null || compilation == null) return null;
        var now = Read();
        if (now.Count != files.Count || now.Keys.Any(k => !files.ContainsKey(k))) return null;   // a file added or deleted
        var changed = new Dictionary<string, (string text, SyntaxTree tree)>(StringComparer.Ordinal);
        foreach (var (path, text) in now)
            if (files[path].text != text) changed[path] = (text, Parse(path, text));
        var patch = new Patch { Changed = changed, Compilation = compilation, Baseline = baseline };
        if (changed.Count == 0) return patch;

        var next = compilation;
        var bodies = new List<(SyntaxNode was, SyntaxNode now)>();
        foreach (var (path, (_, tree)) in changed)
        {
            var old = files[path].tree;
            if (!SameShape(old.GetRoot(), tree.GetRoot(), bodies)) return null;
            next = next.ReplaceSyntaxTree(old, tree);
        }
        if (bodies.Count == 0)
        {
            // comments or spacing only: nothing runs differently
            patch.Compilation = next;
            return patch;
        }

        var edits = new List<SemanticEdit>();
        foreach (var (was, now2) in bodies)
        {
            var oldSymbol = Method(compilation.GetSemanticModel(was.SyntaxTree), was);
            var newSymbol = Method(next.GetSemanticModel(now2.SyntaxTree), now2);
            if (oldSymbol == null || newSymbol == null) return null;
            edits.Add(new SemanticEdit(SemanticEditKind.Update, oldSymbol, newSymbol));
        }
        using var meta = new MemoryStream();
        using var il = new MemoryStream();
        using var pdb = new MemoryStream();
        var diff = next.EmitDifference(baseline, edits, _ => false, meta, il, pdb);
        if (!diff.Success)
        {
            // a compile error in what was edited keeps the running code; anything else (an edit hot reload can't
            // take) is the full build's
            var errors = changed.Values.SelectMany(v => next.GetSemanticModel(v.tree).GetDiagnostics())
                .Where(d => d.Severity == DiagnosticSeverity.Error).Select(ScriptCompiler.Describe).ToList();
            if (errors.Count == 0) return null;
            patch.Errors = errors;
            return patch;
        }
        patch.Delta = new Delta(meta.ToArray(), il.ToArray(), pdb.ToArray());
        patch.Methods = edits.Count;
        patch.Compilation = next;
        patch.Baseline = diff.Baseline;
        return patch;
    }

    /// <summary>The patch was applied: its sources become the running code's.</summary>
    public void Accept(Patch p)
    {
        compilation = p.Compilation;
        baseline = p.Baseline;
        foreach (var kv in p.Changed) files[kv.Key] = kv.Value;
        if (p.Delta != null) Deltas.Add(p.Delta);
    }

    static IMethodSymbol Method(SemanticModel model, SyntaxNode body) => body.Parent switch
    {
        BaseMethodDeclarationSyntax m => model.GetDeclaredSymbol(m) as IMethodSymbol,
        AccessorDeclarationSyntax a => model.GetDeclaredSymbol(a) as IMethodSymbol,
        BasePropertyDeclarationSyntax p => (model.GetDeclaredSymbol(p) as IPropertySymbol)?.GetMethod,
        _ => null,
    };

    /// <summary>A member's body: a method's, constructor's, operator's or accessor's block or arrow, or a property's arrow.</summary>
    static SyntaxNode Body(SyntaxNode n) => n switch
    {
        BaseMethodDeclarationSyntax m => (SyntaxNode)m.Body ?? m.ExpressionBody,
        AccessorDeclarationSyntax a => (SyntaxNode)a.Body ?? a.ExpressionBody,
        PropertyDeclarationSyntax p => p.ExpressionBody,
        IndexerDeclarationSyntax i => i.ExpressionBody,
        _ => null,
    };

    /// <summary>Whether two versions of a file declare the same things (their tokens equal outside member bodies;
    /// spacing and comments aside), adding each pair of bodies that differ to <paramref name="bodies"/>.</summary>
    static bool SameShape(SyntaxNode a, SyntaxNode b, List<(SyntaxNode, SyntaxNode)> bodies)
    {
        var ba = new List<SyntaxNode>();
        var bb = new List<SyntaxNode>();
        if (Shape(a, ba) != Shape(b, bb) || ba.Count != bb.Count) return false;
        for (int i = 0; i < ba.Count; i++)
            if (Tokens(ba[i]) != Tokens(bb[i])) bodies.Add((ba[i], bb[i]));
        return true;
    }

    static string Shape(SyntaxNode root, List<SyntaxNode> bodies)
    {
        var sb = new System.Text.StringBuilder();
        Walk(root);
        return sb.ToString();

        void Walk(SyntaxNode n)
        {
            foreach (var child in n.ChildNodesAndTokens())
            {
                if (child.IsToken) { sb.Append(child.AsToken().Text).Append('\u0001'); continue; }
                var node = child.AsNode();
                if (node.Parent != null && Body(node.Parent) == node) { bodies.Add(node); sb.Append(node is BlockSyntax ? "{…}" : "=>…").Append('\u0001'); continue; }
                Walk(node);
            }
        }
    }

    static string Tokens(SyntaxNode n) => string.Join('\u0001', n.DescendantTokens().Select(t => t.Text));
}
