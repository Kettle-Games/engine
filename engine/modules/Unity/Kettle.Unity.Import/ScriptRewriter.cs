using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Kettle.Unity.Import;

/// <summary>One way of rewriting Unity code for Kettle, read from rewrite-rules.json.</summary>
public sealed class RewriteRule
{
    public string Kind, From, To, Before, After;
    public string[] On = [];
    public string[] Usings = [];
    public int? Args;
    public bool Bound, InBehaviour;

    public string Id => Kind switch
    {
        "using" => "using " + From,
        "static" => $"{string.Join("/", On)}.{From}{(Args is int n ? "(" + n + ")" : "")}",
        "member" => $".{From}{(Args is int m ? "(" + m + ")" : "")} on {string.Join("/", On)}",
        "inherited" => From + (Args is int n ? "(" + n + ")" : ""),
        "type" => From + " → " + To,
        "prefix" => From + ".",
        "new" => $"new {string.Join("/", On)}({Args})",
        "operator" => $"{string.Join("/", On)} {From} {To}",
        "conversion" => $"{From} → {string.Join("/", On)}",
        "indexer" => $"{string.Join("/", On)}[{From}]",
        "generic" => $"{From}<{string.Join("/", On)}>" + (Args is int g ? "(" + g + ")" : ""),
        "foreach" => "foreach over " + string.Join("/", On),
        _ => Kind,
    };

    public static List<RewriteRule> Load()
    {
        using var stream = typeof(RewriteRule).Assembly.GetManifestResourceStream("Kettle.Unity.Import.rewrite-rules.json")
            ?? throw new InvalidOperationException("rewrite-rules.json isn't embedded");
        using var doc = JsonDocument.Parse(stream);
        var list = new List<RewriteRule>();
        foreach (var r in doc.RootElement.GetProperty("rules").EnumerateArray())
        {
            var rule = new RewriteRule
            {
                Kind = r.GetProperty("kind").GetString(),
                From = r.GetProperty("from").GetString(),
                Before = r.GetProperty("before").GetString(),
                After = r.GetProperty("after").GetString(),
                Bound = r.TryGetProperty("bound", out var b) && b.GetBoolean(),
                InBehaviour = r.TryGetProperty("inBehaviour", out var ib) && ib.GetBoolean(),
                Args = r.TryGetProperty("args", out var a) ? a.GetInt32() : null,
            };
            var to = r.GetProperty("to");
            if (to.ValueKind == JsonValueKind.Array) rule.Usings = to.EnumerateArray().Select(e => e.GetString()).ToArray();
            else rule.To = to.GetString();
            if (r.TryGetProperty("on", out var on)) rule.On = on.EnumerateArray().Select(e => e.GetString()).ToArray();
            list.Add(rule);
        }
        return list;
    }
}

/// <summary>
/// Rewrites a Unity game's scripts for Kettle with Roslyn: usings by their names, then, pass by pass, every name the
/// compiler can't bind against Kettle that a rule knows (Vector3.up → Vector3.UnitY, v.x → v.X, gameObject → entity),
/// and Unity's message methods into overrides. Rules match on what the compiler knows (a member's receiver type), so a
/// game's own names are never touched. What still doesn't compile afterwards is the work left by hand.
/// </summary>
public sealed class ScriptRewriter
{
    public readonly List<RewriteRule> Rules;
    public readonly Dictionary<string, int> Applied = new(StringComparer.Ordinal);
    public int MaxPasses = 6;

    public ScriptRewriter(List<RewriteRule> rules = null) { Rules = rules ?? RewriteRule.Load(); }

    /// <summary>The game's plugin libraries (<see cref="UnityPlugins"/>), compiled against with Kettle's.</summary>
    public readonly List<string> Plugins = new();

    /// <summary>A Unity project's game scripts (relative path → text), leaving out editor scripts, TextMesh Pro and
    /// plugins as the inventory does.</summary>
    public static Dictionary<string, string> GameScripts(string projectRoot)
    {
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in ProjectFiles.Under(Path.Combine(projectRoot, "Assets"), "*.cs"))
        {
            string rel = Path.GetRelativePath(projectRoot, file).Replace('\\', '/');
            if (rel.Contains("/Editor/", StringComparison.Ordinal) || rel.Contains("/TextMesh Pro/", StringComparison.Ordinal)
                || rel.Contains("/Plugins/", StringComparison.Ordinal)) continue;
            if (ProjectFiles.Text(file, why => Log.Warn($"script left behind: {rel}: {why}")) is { } text) files[rel] = text;
        }
        return new Dictionary<string, string>(files, StringComparer.Ordinal);
    }

    /// <summary>Rewrites a Unity project's game scripts into <paramref name="outDir"/>/scripts (same relative paths)
    /// and returns the report section. Reads the Unity project; writes only under outDir.</summary>
    public string RewriteProject(string projectRoot, string outDir, out IReadOnlyList<Diagnostic> errors, out int files, PortPlan plan = null)
    {
        var scripts = GameScripts(projectRoot);
        plan?.Apply(scripts);
        if (Plugins.Count == 0) Plugins.AddRange(UnityPlugins.Find(projectRoot));
        files = scripts.Count;
        var output = Rewrite(scripts, out errors);
        string root = Path.Combine(outDir, "scripts");
        foreach (var (rel, text) in output)
        {
            string path = Path.Combine(root, rel.StartsWith("Assets/", StringComparison.Ordinal) ? rel["Assets/".Length..] : rel);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        plan?.Install(outDir);
        string md = ErrorsMarkdown(errors, files, Applied);
        return plan == null ? md : md.Replace("## Rewritten for Kettle\n", $"## Rewritten for Kettle\n\nThe port plan: {plan}.\n");
    }

    /// <summary>Rewrites and compiles a game's scripts into an assembly (null, with the errors, if it doesn't build).</summary>
    public static byte[] Build(IReadOnlyDictionary<string, string> files, ScriptRewriter rewriter, string assemblyName, out IReadOnlyList<Diagnostic> errors)
    {
        var output = rewriter.Rewrite(files, out errors);
        if (errors.Count > 0) return null;
        var trees = output.Select(f => CSharpSyntaxTree.ParseText(f.Value, ParseOptions, path: f.Key));
        var compilation = Compile(trees, References().Concat(rewriter.Plugins.Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)))).WithAssemblyName(assemblyName).WithOptions(
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true, nullableContextOptions: NullableContextOptions.Disable,
                optimizationLevel: OptimizationLevel.Release));
        using var ms = new MemoryStream();
        var result = compilation.Emit(ms);
        errors = result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        return result.Success ? ms.ToArray() : null;
    }

    public static CSharpParseOptions ParseOptions => new(LanguageVersion.Latest);

    /// <summary>Rewrites the files (relative path → text) as one compilation; returns path → new text.</summary>
    public Dictionary<string, string> Rewrite(IReadOnlyDictionary<string, string> files, out IReadOnlyList<Diagnostic> errors)
    {
        var trees = files.Select(f => OpenNested(RewriteUsings(CSharpSyntaxTree.ParseText(f.Value, ParseOptions, path: f.Key)))).ToList();
        var refs = References().Concat(Plugins.Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))).ToList();
        CSharpCompilation compilation = null;
        for (int pass = 0; ; pass++)
        {
            compilation = Compile(trees, refs);
            if (pass >= MaxPasses) break;
            bool changed = false;
            for (int i = 0; i < trees.Count; i++)
            {
                var model = compilation.GetSemanticModel(trees[i]);
                var root = trees[i].GetRoot();
                var edits = Collect(model, root, pass == 0);
                if (edits.Count == 0) continue;
                changed = true;
                var newRoot = root.ReplaceNodes(edits.Keys, (o, r) => Apply(o, r, edits[o]));
                trees[i] = trees[i].WithRootAndOptions(newRoot, trees[i].Options);
            }
            if (!changed) break;
        }
        // Unity Netcode's [Rpc] methods: sent by a first line and received by a static method (NetcodeRpcs)
        int rpcs = 0;
        for (int i = 0; i < trees.Count; i++) { trees[i] = NetcodeRpcs.Rewrite(trees[i], out int n); rpcs += n; }
        if (rpcs > 0) { Applied["netcode-rpc"] = rpcs; compilation = Compile(trees, refs); }
        // one error per place and kind ([Tooltip] is reported as both Tooltip and TooltipAttribute)
        errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)
            .DistinctBy(d => (d.Location.SourceTree?.FilePath, d.Location.SourceSpan.Start, ErrorKey(d))).ToList();
        return trees.ToDictionary(t => t.FilePath, t => t.GetText().ToString(), StringComparer.Ordinal);
    }

    /// <summary>The scripts as the player and the editor compile them: with Kettle's implicit usings, so a name that
    /// only clashes there (UnityEngine's Object against System's) shows up here and a rule can fix it.</summary>
    public static CSharpCompilation Compile(IEnumerable<SyntaxTree> trees, IEnumerable<MetadataReference> refs) =>
        CSharpCompilation.Create("Game", trees.Append(UsingsTree), refs, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
            allowUnsafe: true, nullableContextOptions: NullableContextOptions.Disable));

    static readonly SyntaxTree UsingsTree = CSharpSyntaxTree.ParseText(Kettle.Project.ScriptUsings, ParseOptions, path: "usings.g.cs");

    static List<MetadataReference> cachedRefs;

    /// <summary>.NET's assemblies plus Kettle's runtime and modules: what a game's scripts compile against.</summary>
    public static List<MetadataReference> References()
    {
        if (cachedRefs != null) return cachedRefs;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
            foreach (var p in tpa.Split(Path.PathSeparator))
            {
                string n = Path.GetFileNameWithoutExtension(p);
                if (n.StartsWith("System", StringComparison.Ordinal) || n is "mscorlib" or "netstandard" || n.StartsWith("Microsoft.CSharp", StringComparison.Ordinal)
                    || n.StartsWith("Microsoft.Win32", StringComparison.Ordinal)) paths.Add(p);
            }
        foreach (var a in ScriptInventory.GameAssemblies())
        {
            if (!string.IsNullOrEmpty(a.Location)) paths.Add(a.Location);
            foreach (var r in a.GetReferencedAssemblies())
                if (r.Name!.StartsWith("Kettle", StringComparison.Ordinal))
                    try { var ra = Assembly.Load(r); if (!string.IsNullOrEmpty(ra.Location)) paths.Add(ra.Location); }
                    catch (Exception e) when (e is FileNotFoundException or FileLoadException) { }
        }
        return cachedRefs = paths.Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToList();
    }

    // ---- usings (by name, before anything binds) ----

    SyntaxTree RewriteUsings(SyntaxTree tree)
    {
        var root = (CompilationUnitSyntax)tree.GetRoot();
        var have = new HashSet<string>(root.Usings.Select(u => u.Name?.ToString() ?? ""), StringComparer.Ordinal);
        var list = new List<UsingDirectiveSyntax>();
        bool changed = false;
        foreach (var u in root.Usings)
        {
            var rule = u.Alias == null && u.StaticKeyword.IsKind(SyntaxKind.None)
                ? Rules.FirstOrDefault(r => r.Kind == "using" && r.From == u.Name?.ToString()) : null;
            if (rule == null) { list.Add(u); continue; }
            changed = true;
            Count(rule);
            bool first = true;
            foreach (var ns in rule.Usings)
            {
                if (!have.Add(ns) && ns != rule.From) continue;
                var nu = SyntaxFactory.UsingDirective(SyntaxFactory.ParseName(" " + ns)).WithTrailingTrivia(SyntaxFactory.EndOfLine("\n"));
                if (first) nu = nu.WithLeadingTrivia(u.GetLeadingTrivia());
                first = false;
                list.Add(nu);
            }
        }
        // UnityEngine.RequireComponent, TMPro.TextMeshPro written out in full where the file has no using: the prefix
        // rule strips the namespace, so the file gets that namespace's usings
        foreach (var q in root.DescendantNodes().OfType<QualifiedNameSyntax>().Concat<SyntaxNode>(root.DescendantNodes().OfType<MemberAccessExpressionSyntax>()))
        {
            if (q.Parent is QualifiedNameSyntax or MemberAccessExpressionSyntax || q.Ancestors().Any(a => a is UsingDirectiveSyntax)) continue;
            string text = q.ToString();
            var rule = Rules.Where(r => r.Kind == "using" && text.StartsWith(r.From + ".", StringComparison.Ordinal)).MaxBy(r => r.From.Length);
            if (rule == null || have.Contains(rule.From)) continue;
            have.Add(rule.From);
            foreach (var ns in rule.Usings)
                if (have.Add(ns))
                {
                    list.Add(SyntaxFactory.UsingDirective(SyntaxFactory.ParseName(" " + ns)).WithTrailingTrivia(SyntaxFactory.EndOfLine("\n")));
                    changed = true;
                }
        }
        if (!changed) return tree;
        return tree.WithRootAndOptions(root.WithUsings(SyntaxFactory.List(list)), tree.Options);
    }

    // ---- nested saved types (by syntax) ----

    /// <summary>A private nested [Serializable] class or struct, or enum, becomes internal: a saved list of it is made
    /// from a file at run time, which a build made ahead of time can only do for types its keep file can name
    /// (<c>AotKeep</c>). Nothing outside the scripts can see the difference.</summary>
    SyntaxTree OpenNested(SyntaxTree tree)
    {
        var root = tree.GetRoot();
        var nested = root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>()
            .Where(t => t.Parent is TypeDeclarationSyntax && !t.Modifiers.Any(m => m.Kind() is SyntaxKind.PublicKeyword or SyntaxKind.InternalKeyword or SyntaxKind.ProtectedKeyword)
                && (t is EnumDeclarationSyntax || t is ClassDeclarationSyntax or StructDeclarationSyntax && t.AttributeLists.SelectMany(a => a.Attributes)
                    .Any(a => a.Name.ToString() is "Serializable" or "System.Serializable" or "SerializableAttribute" or "System.SerializableAttribute")))
            .ToList();
        if (nested.Count == 0) return tree;
        Applied["nested-saved-internal"] = Applied.GetValueOrDefault("nested-saved-internal") + nested.Count;
        var newRoot = root.ReplaceNodes(nested, (_, t) =>
        {
            var mods = t.Modifiers;
            int at = mods.IndexOf(SyntaxKind.PrivateKeyword);
            var internalKw = SyntaxFactory.Token(SyntaxKind.InternalKeyword);
            if (at >= 0) mods = mods.Replace(mods[at], internalKw.WithTriviaFrom(mods[at]));
            else
            {
                // no modifier: "internal " goes before the keyword, after the attributes (keeping their line breaks)
                var keyword = t switch { ClassDeclarationSyntax c => c.Keyword, StructDeclarationSyntax st => st.Keyword, EnumDeclarationSyntax e => e.EnumKeyword, _ => default };
                internalKw = internalKw.WithLeadingTrivia(mods.Count > 0 ? mods[0].LeadingTrivia : keyword.LeadingTrivia).WithTrailingTrivia(SyntaxFactory.Space);
                if (mods.Count > 0) mods = mods.Replace(mods[0], mods[0].WithLeadingTrivia()).Insert(0, internalKw);
                else
                {
                    mods = SyntaxFactory.TokenList(internalKw);
                    t = t switch
                    {
                        ClassDeclarationSyntax c => c.WithKeyword(c.Keyword.WithLeadingTrivia()),
                        StructDeclarationSyntax st => st.WithKeyword(st.Keyword.WithLeadingTrivia()),
                        EnumDeclarationSyntax e => e.WithEnumKeyword(e.EnumKeyword.WithLeadingTrivia()),
                        _ => t,
                    };
                }
            }
            return t.WithModifiers(mods);
        });
        return tree.WithRootAndOptions(newRoot, tree.Options);
    }

    // ---- the semantic passes ----

    sealed record Edit(RewriteRule Rule, string Kind);

    Dictionary<SyntaxNode, Edit> Collect(SemanticModel model, SyntaxNode root, bool firstPass)
    {
        var edits = new Dictionary<SyntaxNode, Edit>();
        var game = model.Compilation.Assembly;
        CollectConversions(model, root, edits);
        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                case MemberAccessExpressionSyntax ma when ma.IsKind(SyntaxKind.SimpleMemberAccessExpression) && ma.Name is IdentifierNameSyntax or GenericNameSyntax:
                    CollectMember(model, ma, firstPass, game, edits);
                    break;
                case GenericNameSyntax g when g.Parent is InvocationExpressionSyntax gi && gi.Expression == g:
                    CollectGeneric(model, g, (InvocationExpressionSyntax)g.Parent, edits);
                    break;
                case IdentifierNameSyntax id when !(id.Parent is MemberAccessExpressionSyntax pm && pm.Name == id) && !(id.Parent is QualifiedNameSyntax pq && pq.Right == id)
                                                  && !id.Ancestors().Any(a => a is UsingDirectiveSyntax):
                    CollectIdentifier(model, id, edits);
                    break;
                case MethodDeclarationSyntax m:
                    CollectMessage(model, m, game, edits);
                    break;
                case ObjectCreationExpressionSyntax oc when oc.ArgumentList != null && oc.Initializer == null:
                    CollectNew(model, oc, edits);
                    break;
                case BinaryExpressionSyntax be when !be.HasAnnotation(Swapped):
                    CollectOperator(model, be, edits);
                    break;
                case AssignmentExpressionSyntax ae when !ae.HasAnnotation(Swapped):
                    CollectOperator(model, ae, edits);
                    break;
                case ForEachStatementSyntax fe:
                    CollectForEach(model, fe, edits);
                    break;
                case ElementAccessExpressionSyntax ea when ea.ArgumentList.Arguments.Count == 1
                                                          && !(ea.Parent is AssignmentExpressionSyntax pa && pa.Left == ea):
                    CollectIndexer(model, ea, edits);
                    break;
            }
        }
        return edits;
    }

    static bool Binds(SymbolInfo info) => info.Symbol != null || info.CandidateSymbols.Length > 0;

    void CollectMember(SemanticModel model, MemberAccessExpressionSyntax ma, bool firstPass, IAssemblySymbol game, Dictionary<SyntaxNode, Edit> edits)
    {
        var info = model.GetSymbolInfo(ma);
        // bound: resolved, or only a near miss (wrong arguments: v.Normalize() finds the static Normalize(Vector3))
        bool bound = info.Symbol != null || firstPass && info.CandidateSymbols.Length > 0 && Rules.Any(r => r.Bound && r.From == ma.Name.Identifier.Text);
        var symbol = info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
        string name = ma.Name.Identifier.Text;
        var invocation = ma.Parent is InvocationExpressionSyntax inv && inv.Expression == ma ? inv : null;
        // list.Sort(keptComparer): fine in Unity's Mono, a new delegate each call in .NET (a "bound" member rule)
        if (info.Symbol is IMethodSymbol { Name: "Sort", ContainingType: { Name: "List", ContainingNamespace: { Name: "Generic" } } } sort
            && sort.Parameters.Length == 1 && sort.Parameters[0].Type is INamedTypeSymbol { Name: "IComparer" })
        {
            var sortRule = Rules.FirstOrDefault(r => r.Kind == "member" && r.Bound && r.From == name && r.On.Contains("List") && Fits(r, invocation, model, ma));
            if (sortRule != null) { edits[invocation] = new Edit(sortRule, "member"); return; }
        }
        if (bound && (!firstPass || SymbolEqualityComparer.Default.Equals(symbol.ContainingAssembly, game))) return;

        var receiver = model.GetSymbolInfo(ma.Expression).Symbol;
        string staticType = receiver is INamedTypeSymbol t ? t.Name
            : receiver == null && ma.Expression is IdentifierNameSyntax rid && model.GetTypeInfo(ma.Expression).Type is null or IErrorTypeSymbol ? rid.Identifier.Text
            : null;
        RewriteRule rule;
        if (staticType != null)
            rule = Rules.FirstOrDefault(r => r.Kind == "static" && r.From == name && r.On.Contains(staticType) && r.Bound == bound && Fits(r, invocation, model, ma));
        else
        {
            if (bound) return;
            var type = model.GetTypeInfo(ma.Expression).Type;
            if (type == null || type is IErrorTypeSymbol) return;
            var names = new HashSet<string>(StringComparer.Ordinal);
            // a type parameter (T where T : Component) has its constraints' members
            var roots = type is ITypeParameterSymbol tp ? tp.ConstraintTypes.ToList() : [type];
            foreach (var root in roots)
                for (var bt = root; bt != null; bt = bt.BaseType) names.Add(bt.Name);
            rule = Rules.FirstOrDefault(r => r.Kind == "member" && r.From == name && r.On.Any(names.Contains) && Fits(r, invocation, model, ma));
        }
        if (rule == null) return;
        edits[rule.Args != null ? invocation : ma] = new Edit(rule, "member");
    }

    // foreach over IReadOnlyList<T> / IList<T>: the boxed enumerator allocates each loop (in Unity too); walked by index
    void CollectForEach(SemanticModel model, ForEachStatementSyntax fe, Dictionary<SyntaxNode, Edit> edits)
    {
        if (edits.ContainsKey(fe.Expression)) return;
        if (model.GetTypeInfo(fe.Expression).Type is not INamedTypeSymbol { TypeKind: TypeKind.Interface, IsGenericType: true } type
            || type.ContainingNamespace?.ToDisplayString() != "System.Collections.Generic") return;
        var rule = Rules.FirstOrDefault(r => r.Kind == "foreach" && r.On.Contains(type.Name));
        if (rule != null) edits[fe.Expression] = new Edit(rule, "conversion");
    }

    // m[i] on a type whose indexer means something else in Kettle (Unity's Matrix4x4[int]): From is the index's type
    void CollectIndexer(SemanticModel model, ElementAccessExpressionSyntax ea, Dictionary<SyntaxNode, Edit> edits)
    {
        var type = model.GetTypeInfo(ea.Expression).Type;
        if (type == null || type is IErrorTypeSymbol) return;
        var index = model.GetTypeInfo(ea.ArgumentList.Arguments[0].Expression).Type;
        var rule = Rules.FirstOrDefault(r => r.Kind == "indexer" && r.On.Contains(type.Name) && r.From == index?.Name);
        if (rule != null) edits[ea] = new Edit(rule, "indexer");
    }

    // GetComponent<NetworkManager>() in a behaviour: an inherited generic method called with a type argument that means
    // something else in Kettle (On: the type argument's names)
    void CollectGeneric(SemanticModel model, GenericNameSyntax g, InvocationExpressionSyntax invocation, Dictionary<SyntaxNode, Edit> edits)
    {
        if (g.TypeArgumentList.Arguments.Count != 1) return;
        var arg = model.GetTypeInfo(g.TypeArgumentList.Arguments[0]).Type;
        string argName = arg is null or IErrorTypeSymbol ? g.TypeArgumentList.Arguments[0].ToString() : arg.Name;
        var rule = Rules.FirstOrDefault(r => r.Kind == "generic" && r.From == g.Identifier.Text && r.On.Contains(argName) && Fits(r, invocation, model, g));
        if (rule == null || !InBehaviour(model, g)) return;
        edits[invocation] = new Edit(rule, "generic");
    }

    // UnityEngine.Vector3 → Vector3: an unbound namespace in front of a name
    void CollectPrefix(SemanticModel model, SyntaxNode qualified, IdentifierNameSyntax left, Dictionary<SyntaxNode, Edit> edits)
    {
        var rule = Rules.FirstOrDefault(r => r.Kind == "prefix" && r.From == left.Identifier.Text);
        if (rule == null || Binds(model.GetSymbolInfo(left))) return;
        edits[qualified] = new Edit(rule, "prefix");
    }

    void CollectIdentifier(SemanticModel model, IdentifierNameSyntax id, Dictionary<SyntaxNode, Edit> edits)
    {
        if (CollectNamespace(model, id, edits)) return;
        if (id.Parent is QualifiedNameSyntax qn && qn.Left == id && qn.Parent is not UsingDirectiveSyntax && qn.Parent is not QualifiedNameSyntax) { CollectPrefix(model, qn, id, edits); return; }
        if (id.Parent is MemberAccessExpressionSyntax pa && pa.Expression == id) CollectPrefix(model, pa, id, edits);
        var info = model.GetSymbolInfo(id);
        string name = id.Identifier.Text;
        var type = Rules.FirstOrDefault(r => r.Kind == "type" && r.From == name);
        // a type rule also settles a name that's ambiguous (UnityEngine's Object, now Kettle's, against System's)
        if (type != null && (!Binds(info) || info.CandidateReason == CandidateReason.Ambiguous)) { edits[id] = new Edit(type, "type"); return; }
        if (Binds(info)) return;
        var invocation = id.Parent is InvocationExpressionSyntax inv && inv.Expression == id ? inv : null;
        var rule = Rules.FirstOrDefault(r => r.Kind == "inherited" && r.From == name && Fits(r, invocation, model, id));
        if (rule == null || !InBehaviour(model, id)) return;
        edits[rule.Args != null ? invocation : id] = new Edit(rule, "inherited");
    }

    // UnityEngine.InputSystem.Gamepad → Kettle.InputSystem.Gamepad: a written-out namespace that a using rule maps to
    // exactly one of Kettle's (the longest that matches)
    bool CollectNamespace(SemanticModel model, IdentifierNameSyntax id, Dictionary<SyntaxNode, Edit> edits)
    {
        if (id.Parent is not (QualifiedNameSyntax or MemberAccessExpressionSyntax)) return false;
        SyntaxNode node = id, best = null;
        string dotted = id.Identifier.Text;
        RewriteRule bestRule = null;
        while (true)
        {
            var p = node.Parent;
            string right;
            if (p is QualifiedNameSyntax q && q.Left == node) right = q.Right.Identifier.Text;
            else if (p is MemberAccessExpressionSyntax m && m.Expression == node && m.IsKind(SyntaxKind.SimpleMemberAccessExpression)) right = m.Name.Identifier.Text;
            else break;
            dotted += "." + right;
            node = p;
            var rule = Rules.FirstOrDefault(r => r.Kind == "using" && r.From == dotted && r.Usings.Length == 1);
            if (rule != null) { best = node; bestRule = rule; }
        }
        if (best == null || Binds(model.GetSymbolInfo(id))) return false;
        edits[best] = new Edit(bestRule, "namespace");
        return true;
    }

    // a constructor Kettle has differently: new GameObject("x") → scene.Spawn("x") (Kettle's own `new Entity("x")`
    // goes to the active scene; a behaviour's object belongs in its own). One with an initializer is left to compile.
    void CollectNew(SemanticModel model, ObjectCreationExpressionSyntax oc, Dictionary<SyntaxNode, Edit> edits)
    {
        if (oc.Initializer != null) return;
        if (model.GetTypeInfo(oc).Type is not INamedTypeSymbol t || t is IErrorTypeSymbol) return;
        string ns = t.ContainingNamespace?.ToDisplayString();
        // Kettle's types by rule; System.Numerics' only where Unity's constructor has no match (new Vector3(x, y))
        if (ns != "Kettle" && !(ns == "System.Numerics" && model.GetSymbolInfo(oc).Symbol == null)) return;
        int n = oc.ArgumentList?.Arguments.Count ?? 0;
        var rule = Rules.FirstOrDefault(r => r.Kind == "new" && r.On.Contains(t.Name) && r.Args == n && (!r.InBehaviour || InBehaviour(model, oc)));
        if (rule != null) edits[oc] = new Edit(rule, "new");
    }

    // Unity converts between Vector2, Vector3 and Vector4 implicitly (new parts 0, extra parts dropped); System.Numerics
    // doesn't. Where the compiler says such a conversion is missing, it's made explicit: v.AsVector3() and so on.
    static readonly Regex Quoted = new("'([^']*)'", RegexOptions.Compiled);

    void CollectConversions(SemanticModel model, SyntaxNode root, Dictionary<SyntaxNode, Edit> edits)
    {
        foreach (var d in model.GetDiagnostics())
        {
            if (d.Id is not ("CS1503" or "CS0029" or "CS0030") || d.Location.SourceTree != root.SyntaxTree) continue;
            var quoted = Quoted.Matches(d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)).Select(m => m.Groups[1].Value).ToList();
            if (quoted.Count < 2) continue;
            string from = VectorName(quoted[^2]), to = VectorName(quoted[^1]);
            if (from == null || to == null || from == to) continue;
            var rule = Rules.FirstOrDefault(r => r.Kind == "conversion" && r.From == from && r.On.Contains(to));
            if (rule == null) continue;
            var node = root.FindNode(d.Location.SourceSpan, getInnermostNodeForTie: true);
            if (node is ArgumentSyntax arg) node = arg.Expression;
            var value = node is CastExpressionSyntax cast ? cast.Expression : node as ExpressionSyntax;
            if (value == null || model.GetTypeInfo(value).Type?.ToDisplayString() != "System.Numerics." + from) continue;
            edits[node] = new Edit(rule, "conversion");
        }
    }

    static string VectorName(string type) => type is "System.Numerics.Vector2" or "System.Numerics.Vector3" or "System.Numerics.Vector4" ? type[16..] : null;

    // Unity's matrices multiply the other way round (a * b applies b first): a product of two System.Numerics
    // matrices swaps its operands, once (the swapped node is marked so later passes leave it).
    static readonly SyntaxAnnotation Swapped = new("kettle-swapped");

    void CollectOperator(SemanticModel model, ExpressionSyntax e, Dictionary<SyntaxNode, Edit> edits)
    {
        var (op, left, right) = e switch
        {
            BinaryExpressionSyntax b => (b.OperatorToken.Text, b.Left, b.Right),
            AssignmentExpressionSyntax a => (a.OperatorToken.Text, a.Left, a.Right),
            _ => default,
        };
        if (op == null) return;
        var lt = model.GetTypeInfo(left).Type;
        var rt = model.GetTypeInfo(right).Type;
        if (lt == null || rt == null || lt is IErrorTypeSymbol || rt is IErrorTypeSymbol) return;
        string ns(ITypeSymbol t) => t.ContainingNamespace?.ToDisplayString();
        var rule = Rules.FirstOrDefault(r => r.Kind == "operator" && r.From == op && r.On.Contains(lt.Name) && r.On.Contains(rt.Name)
                                             && ns(lt) == "System.Numerics" && ns(rt) == "System.Numerics");
        if (rule != null) edits[e] = new Edit(rule, "operator");
    }

    static ExpressionSyntax Operand(ExpressionSyntax e) =>
        (e is BinaryExpressionSyntax or AssignmentExpressionSyntax or ConditionalExpressionSyntax ? SyntaxFactory.ParenthesizedExpression(e.WithoutTrivia()) : e.WithoutTrivia())
        .WithAdditionalAnnotations(e.GetAnnotations(Swapped.Kind));

    bool Fits(RewriteRule r, InvocationExpressionSyntax invocation, SemanticModel model, SyntaxNode at)
    {
        if (r.Args is int n) { if (invocation == null || invocation.ArgumentList.Arguments.Count != n) return false; }
        else if (invocation != null) return false;
        return !r.InBehaviour || InBehaviour(model, at);
    }

    // in a behaviour's own code, where `scene` and `entity` are there: not in a static member, static local function
    // or static lambda
    static bool InBehaviour(SemanticModel model, SyntaxNode at, string orBase = "Behaviour")
    {
        foreach (var up in at.Ancestors())
        {
            if (up is ClassDeclarationSyntax) break;
            var mods = up switch
            {
                MemberDeclarationSyntax m => m.Modifiers,
                LocalFunctionStatementSyntax f => f.Modifiers,
                AnonymousFunctionExpressionSyntax l => l.Modifiers,
                _ => default,
            };
            if (mods.Any(SyntaxKind.StaticKeyword) || mods.Any(SyntaxKind.ConstKeyword)) return false;
        }
        var cls = at.Ancestors().OfType<ClassDeclarationSyntax>().FirstOrDefault();
        if (cls == null || model.GetDeclaredSymbol(cls) is not INamedTypeSymbol t) return false;
        for (var b = t.BaseType; b != null; b = b.BaseType)
            if ((b.Name == "Behaviour" || b.Name == orBase) && b.ContainingNamespace?.ToDisplayString() == "Kettle") return true;
            else if (b is IErrorTypeSymbol && b.Name is "MonoBehaviour" or "NetworkBehaviour") return true;   // not rewritten yet
        return false;
    }

    // Unity calls Update, Awake, OnValidate... by name; Kettle's are virtual, so a game's become overrides.
    void CollectMessage(SemanticModel model, MethodDeclarationSyntax m, IAssemblySymbol game, Dictionary<SyntaxNode, Edit> edits)
    {
        var rule = Rules.FirstOrDefault(r => r.Kind == "message");
        if (rule == null || m.Parent is not ClassDeclarationSyntax || !InBehaviour(model, m, "ScriptableObject")) return;
        if (m.ReturnType is not PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword } || m.TypeParameterList != null) return;
        if (m.Modifiers.Any(SyntaxKind.StaticKeyword) || m.Modifiers.Any(SyntaxKind.NewKeyword) || m.Modifiers.Any(SyntaxKind.AbstractKeyword)) return;
        bool already = m.Modifiers.Any(SyntaxKind.ProtectedKeyword) && m.Modifiers.Any(SyntaxKind.OverrideKeyword) && !m.Modifiers.Any(SyntaxKind.InternalKeyword);
        if (already) return;
        var symbol = model.GetDeclaredSymbol(m);
        if (symbol == null) return;
        string name = m.Identifier.Text;
        int count = m.ParameterList.Parameters.Count;
        for (var b = symbol.ContainingType.BaseType; b != null; b = b.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(b.ContainingAssembly, game)) continue;
            foreach (var member in b.GetMembers(name))
                if (member is IMethodSymbol bm && (bm.IsVirtual || bm.IsAbstract || bm.IsOverride) && bm.Parameters.Length == count
                    && bm.DeclaredAccessibility is Accessibility.Protected or Accessibility.ProtectedOrInternal)
                {
                    edits[m] = new Edit(rule, "message");
                    return;
                }
        }
    }

    // ---- applying ----

    SyntaxNode Apply(SyntaxNode original, SyntaxNode rewritten, Edit edit)
    {
        Count(edit.Rule);
        if (edit.Kind == "message")
        {
            var m = (MethodDeclarationSyntax)rewritten;
            var keep = m.Modifiers.Where(t => t.IsKind(SyntaxKind.AsyncKeyword) || t.IsKind(SyntaxKind.UnsafeKeyword) || t.IsKind(SyntaxKind.SealedKeyword));
            var lead = m.GetLeadingTrivia();
            var mods = new List<SyntaxToken>
            {
                SyntaxFactory.Token(SyntaxKind.ProtectedKeyword).WithLeadingTrivia(lead).WithTrailingTrivia(SyntaxFactory.Space),
                SyntaxFactory.Token(SyntaxKind.OverrideKeyword).WithTrailingTrivia(SyntaxFactory.Space),
            };
            mods.AddRange(keep.Select(k => k.WithLeadingTrivia().WithTrailingTrivia(SyntaxFactory.Space)));
            return m.WithModifiers(SyntaxFactory.TokenList(mods)).WithReturnType(m.ReturnType.WithLeadingTrivia());
        }
        if (edit.Kind == "prefix")
        {
            SyntaxNode right = rewritten switch { QualifiedNameSyntax q => q.Right, MemberAccessExpressionSyntax m => m.Name, _ => rewritten };
            // UnityEngine.Object → Kettle.Object: a bare `Object` is ambiguous with C#'s object where the file says `using System;`
            if (right is SimpleNameSyntax { Identifier.Text: "Object" })
                right = rewritten switch
                {
                    QualifiedNameSyntax q => q.WithLeft(SyntaxFactory.IdentifierName("Kettle")),
                    MemberAccessExpressionSyntax m => m.WithExpression(SyntaxFactory.IdentifierName("Kettle")),
                    _ => right,
                };
            return right.WithLeadingTrivia(rewritten.GetLeadingTrivia()).WithTrailingTrivia(rewritten.GetTrailingTrivia());
        }
        if (edit.Kind == "operator")
        {
            // a * b → b * a; m *= b → m = b * m
            var sp = SyntaxFactory.Space;
            ExpressionSyntax swapped = rewritten switch
            {
                BinaryExpressionSyntax b => b.WithLeft(Operand(b.Right).WithTrailingTrivia(sp)).WithRight(Operand(b.Left)),
                AssignmentExpressionSyntax a => SyntaxFactory.AssignmentExpression(SyntaxKind.SimpleAssignmentExpression, a.Left.WithoutTrivia().WithTrailingTrivia(sp),
                    SyntaxFactory.Token(SyntaxKind.EqualsToken).WithTrailingTrivia(sp),
                    SyntaxFactory.BinaryExpression(SyntaxKind.MultiplyExpression, Operand(a.Right).WithTrailingTrivia(sp),
                        SyntaxFactory.Token(SyntaxKind.AsteriskToken).WithTrailingTrivia(sp), Operand(a.Left)).WithAdditionalAnnotations(Swapped)),
                _ => (ExpressionSyntax)rewritten,
            };
            return swapped.WithAdditionalAnnotations(Swapped).WithLeadingTrivia(rewritten.GetLeadingTrivia()).WithTrailingTrivia(rewritten.GetTrailingTrivia());
        }
        if (edit.Kind == "namespace")
        {
            SyntaxNode ns = rewritten is QualifiedNameSyntax ? SyntaxFactory.ParseName(edit.Rule.Usings[0]) : SyntaxFactory.ParseExpression(edit.Rule.Usings[0]);
            return ns.WithLeadingTrivia(rewritten.GetLeadingTrivia()).WithTrailingTrivia(rewritten.GetTrailingTrivia());
        }
        if (edit.Kind == "conversion")
        {
            var value = rewritten is CastExpressionSyntax c ? c.Expression : (ExpressionSyntax)rewritten;
            var operand = value.WithoutTrivia();
            if (!IsPrimary(operand)) operand = SyntaxFactory.ParenthesizedExpression(operand);
            var made = SyntaxFactory.ParseExpression(edit.Rule.To.Replace("$self", operand.ToFullString()));
            return made.WithLeadingTrivia(rewritten.GetLeadingTrivia()).WithTrailingTrivia(rewritten.GetTrailingTrivia());
        }
        if (edit.Kind == "type")
        {
            var id = (IdentifierNameSyntax)rewritten;
            if (edit.Rule.To.Contains('.'))   // a qualified name (Kettle.Object), parsed so it binds as one
                return SyntaxFactory.ParseName(edit.Rule.To).WithLeadingTrivia(id.GetLeadingTrivia()).WithTrailingTrivia(id.GetTrailingTrivia());
            return id.WithIdentifier(SyntaxFactory.Identifier(id.Identifier.LeadingTrivia, edit.Rule.To, id.Identifier.TrailingTrivia));
        }

        // a template: $self is what the member is read off, $0, $1... the arguments
        string self = null, typeArg = null;
        List<string> args = null;
        switch (rewritten)
        {
            case InvocationExpressionSyntax inv:
                args = inv.ArgumentList.Arguments.Select(a => a.ToString()).ToList();
                if (inv.Expression is MemberAccessExpressionSyntax im) self = im.Expression.ToString();
                var called = inv.Expression is MemberAccessExpressionSyntax gm ? gm.Name : inv.Expression as SimpleNameSyntax;
                if (called is GenericNameSyntax gn && gn.TypeArgumentList.Arguments.Count == 1) typeArg = gn.TypeArgumentList.Arguments[0].ToString();
                break;
            case MemberAccessExpressionSyntax ma:
                self = ma.Expression.ToString();
                break;
            case ObjectCreationExpressionSyntax oc:
                args = oc.ArgumentList!.Arguments.Select(a => a.ToString()).ToList();
                break;
            case ElementAccessExpressionSyntax ea:
                self = ea.Expression.ToString();
                args = ea.ArgumentList.Arguments.Select(a => a.ToString()).ToList();
                break;
        }
        string text = Placeholder.Replace(edit.Rule.To, m =>
            m.Value == "$self" ? self ?? "" : m.Value == "$T" ? typeArg ?? m.Value : args != null && int.TryParse(m.Value.AsSpan(1), out int i) && i < args.Count ? args[i] : m.Value);
        // Log.Info(…) inside a class with its own Log member: Kettle's Log, by its full name
        if (text.StartsWith("Log.", StringComparison.Ordinal) && HasMember(original, "Log")) text = "Kettle." + text;
        var expr = SyntaxFactory.ParseExpression(text);
        if (!IsPrimary(expr) && NeedsParens(original)) expr = SyntaxFactory.ParenthesizedExpression(expr);
        return expr.WithLeadingTrivia(rewritten.GetLeadingTrivia()).WithTrailingTrivia(rewritten.GetTrailingTrivia());
    }

    static readonly Regex Placeholder = new(@"\$(self|\d|T)", RegexOptions.Compiled);

    static bool HasMember(SyntaxNode at, string name) => at.Ancestors().OfType<TypeDeclarationSyntax>().Any(t => t.Members.Any(m => m switch
    {
        MethodDeclarationSyntax md => md.Identifier.Text == name,
        PropertyDeclarationSyntax pd => pd.Identifier.Text == name,
        FieldDeclarationSyntax fd => fd.Declaration.Variables.Any(v => v.Identifier.Text == name),
        _ => false,
    }));

    static bool IsPrimary(ExpressionSyntax e) => e is IdentifierNameSyntax or GenericNameSyntax or MemberAccessExpressionSyntax or InvocationExpressionSyntax
        or LiteralExpressionSyntax or ParenthesizedExpressionSyntax or ObjectCreationExpressionSyntax or ElementAccessExpressionSyntax
        or InterpolatedStringExpressionSyntax or ThisExpressionSyntax or PredefinedTypeSyntax;

    static bool NeedsParens(SyntaxNode original) => original.Parent is MemberAccessExpressionSyntax or BinaryExpressionSyntax
        or PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax or ElementAccessExpressionSyntax or CastExpressionSyntax
        or ConditionalAccessExpressionSyntax or InvocationExpressionSyntax;

    void Count(RewriteRule rule) => Applied[rule.Id] = Applied.GetValueOrDefault(rule.Id) + 1;

    // ---- what's left ----

    /// <summary>A compiler error grouped by what it's about: "CS0246 InputAction", "CS1061 Vector3.Set".</summary>
    public static string ErrorKey(Diagnostic d)
    {
        string msg = d.GetMessage(System.Globalization.CultureInfo.InvariantCulture);
        var quoted = Regex.Matches(msg, "'([^']*)'").Select(m => m.Groups[1].Value).ToList();
        string what = d.Id switch
        {
            "CS1061" or "CS0117" when quoted.Count >= 2 => Short(quoted[0]) + "." + quoted[1],
            "CS0246" or "CS0103" or "CS0234" when quoted.Count >= 1 => quoted[0],
            _ => quoted.Count > 0 ? string.Join(", ", quoted.Take(2).Select(Short)) : msg.Length > 60 ? msg[..60] : msg,
        };
        if (d.Id == "CS0246" && what.EndsWith("Attribute", StringComparison.Ordinal)) what = what[..^"Attribute".Length];
        return d.Id + " " + what;
    }

    static string Short(string type)
    {
        int dot = type.LastIndexOf('.');
        return dot >= 0 && !type.Contains('<') ? type[(dot + 1)..] : type;
    }

    public static string ErrorsMarkdown(IReadOnlyList<Diagnostic> errors, int files, Dictionary<string, int> applied, int top = 80)
    {
        var sb = new StringBuilder();
        int dirty = errors.Select(e => e.Location.SourceTree?.FilePath).Distinct().Count();
        sb.AppendLine($"## Rewritten for Kettle\n");
        sb.AppendLine($"{applied.Values.Sum():N0} rewrites by {applied.Count} rules. Compiled against Kettle afterwards: " +
                      $"{files - dirty:N0} of {files:N0} scripts compile clean; {errors.Count:N0} errors are left by hand.\n");
        sb.AppendLine("| Rule | Rewrites |\n|---|---|");
        foreach (var (k, v) in applied.OrderByDescending(p => p.Value)) sb.AppendLine($"| `{k}` | {v:N0} |");
        sb.AppendLine("\n### Left by hand (compiler errors, grouped)\n");
        sb.AppendLine("| Error | Count |\n|---|---|");
        var groups = errors.GroupBy(ErrorKey).OrderByDescending(g => g.Count()).ToList();
        foreach (var g in groups.Take(top)) sb.AppendLine($"| `{g.Key}` | {g.Count():N0} |");
        if (groups.Count > top) sb.AppendLine($"\n{groups.Count - top:N0} more kinds, {groups.Skip(top).Sum(g => g.Count()):N0} errors.");
        sb.AppendLine("\n| Error code | Count |\n|---|---|");
        foreach (var g in errors.GroupBy(e => e.Id).OrderByDescending(g => g.Count()).Take(12))
            sb.AppendLine($"| {g.Key} | {g.Count():N0} |");
        return sb.ToString();
    }
}
