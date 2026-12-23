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

    readonly List<Delta> deltas = new();
    /// <summary>The deltas applied since the last full build, in order (a fresh load of that build's image takes them again).</summary>
    public IReadOnlyList<Delta> Deltas { get { Ready(); return deltas; } }
    /// <summary>Whether the last full build was read from the cache.</summary>
    public bool FromCache { get; private set; }
    public int Files => files.Count;

    public sealed record Delta(byte[] Metadata, byte[] IL, byte[] Pdb);
    public sealed record AddedField(string Type, string Name, bool Static, bool Initialized);

    /// <summary>A patch: either compile errors in the changed files (the running code stays) or a delta to apply.</summary>
    public sealed class Patch
    {
        public IReadOnlyList<string> Errors = Array.Empty<string>();
        public Delta Delta;
        public int Methods, AddedMethods, AddedTypes;
        /// <summary>The fields added in place, by their type's full (metadata) name; existing objects get zeros, so
        /// those with an initializer (<see cref="AddedField.Initialized"/>) should be given its value.</summary>
        public readonly List<AddedField> AddedFields = new();
        /// <summary>The metadata tokens of the types the delta adds or changes, for the update handlers.</summary>
        public readonly List<int> ChangedTypes = new();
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

    /// <summary>The scripts as they are on disk. An <see cref="IOException"/> says which can't be read; with scripts
    /// running, a folder that has gone is one too (no folder isn't the same as no scripts).</summary>
    Dictionary<string, string> Read()
    {
        if (files.Count > 0 && !Directory.Exists(folder)) throw new IOException($"the scripts folder isn't there: {folder}");
        return ScriptCompiler.Read(folder, f => files.TryGetValue(f, out var was) && was.text.Length > 0);
    }

    SyntaxTree Parse(string path, string text) => CSharpSyntaxTree.ParseText(SourceText.From(text, System.Text.Encoding.UTF8), parse, path);

    /// <summary>A folder for the first build's image, so the next open with the same scripts, engine and settings
    /// loads it instead of compiling (null: no cache).</summary>
    public string Cache;
    Task warming, practice;
    CancellationTokenSource stopPractice;
    bool cacheFailed;

    /// <summary>Compiles every script (reusing the parsed trees of unchanged files). On success the result becomes the
    /// running code's sources and the baseline later patches are made against. The first build is read from
    /// <see cref="Cache"/> when it's there; its sources are then parsed and its baseline made on a worker.</summary>
    public ScriptCompiler.Result Full(string name)
    {
        Ready();
        Dictionary<string, string> now;
        try { now = Read(); }
        catch (IOException e) { return new ScriptCompiler.Result(null, null, [e.Message], Array.Empty<string>(), files.Count); }
        refs ??= ScriptCompiler.Framework().Concat(references).Distinct(StringComparer.Ordinal).Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToList();
        string key = Cache != null && compilation == null && !cacheFailed ? Key(name, now) : null;
        if (key != null && Cached(key, now.Count) is { } hit)
        {
            warming = Task.Run(() => Warm(name, now, hit.Assembly));
            FromCache = true;
            return hit;
        }
        var next = new Dictionary<string, (string text, SyntaxTree tree)>(StringComparer.Ordinal);
        foreach (var (path, text) in now)
            next[path] = files.TryGetValue(path, out var had) && had.text == text ? had : (text, Parse(path, text));
        var c = Compilation(name, next);
        var r = ScriptCompiler.Emit(c, now.Count);
        if (!r.Ok) return r;
        Became(c, next, r.Assembly);
        FromCache = false;
        if (key != null) Store(key, r);
        return r;
    }

    CSharpCompilation Compilation(string name, Dictionary<string, (string text, SyntaxTree tree)> sources)
    {
        var trees = sources.Values.Select(v => v.tree).ToList();
        trees.Add(CSharpSyntaxTree.ParseText(SourceText.From(Kettle.Project.ScriptUsings, System.Text.Encoding.UTF8), parse, "usings.g.cs"));
        return CSharpCompilation.Create(name, trees, refs, ScriptCompiler.Options);
    }

    void Became(CSharpCompilation c, Dictionary<string, (string text, SyntaxTree tree)> sources, byte[] image)
    {
        compilation = c;
        files.Clear();
        foreach (var kv in sources) files[kv.Key] = kv.Value;
        baseline = CanPatch ? EmitBaseline.CreateInitialBaseline(c, ModuleMetadata.CreateFromImage(image), _ => default, _ => default, hasPortableDebugInformation: true) : null;
        deltas.Clear();
    }

    /// <summary>After a cached first build: the compilation that image came from, made again (parsing every file) so
    /// edits can be patched against it.</summary>
    void Warm(string name, Dictionary<string, string> sources, byte[] image)
    {
        try
        {
            var parsed = new Dictionary<string, (string text, SyntaxTree tree)>(StringComparer.Ordinal);
            foreach (var (path, text) in sources) parsed[path] = (text, Parse(path, text));
            var c = Compilation(name, parsed);
            Became(c, parsed, image);
            // a practice build nobody waits for, so the compiler's own code is compiled (JIT) before the first edit:
            // without it the first full reload takes half again as long. On one thread, to leave the others to the game
            // and its first frames.
            stopPractice = new CancellationTokenSource();
            var token = stopPractice.Token;
            var single = c.WithOptions(c.Options.WithConcurrentBuild(false));
            practice = Task.Run(() =>
            {
                try { single.Emit(Stream.Null, Stream.Null, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb), cancellationToken: token); }
                catch (OperationCanceledException) { }
                catch (Exception e) when (e is not OutOfMemoryException) { Log.Warn("scripts: the practice build stopped (" + e.Message + ")"); }
            });
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            cacheFailed = true;   // the next reload compiles everything
            Log.Warn("scripts: the cached build's sources didn't load again (" + e.Message + ")");
        }
    }

    /// <summary>Waits for the worker making the cached build's compilation, if one is running, and stops its practice
    /// build (the real one is about to start).</summary>
    void Ready()
    {
        var w = warming;
        if (w != null) { w.Wait(); warming = null; }
        stopPractice?.Cancel();
    }

    /// <summary>Waits for the work done after a cached open (the compilation made again and the practice build), as
    /// someone would before their first edit. Returns how long it waited.</summary>
    public TimeSpan Settle()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        warming?.Wait();
        practice?.Wait();
        return clock.Elapsed;
    }

    string Key(string name, Dictionary<string, string> sources)
    {
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        void Add(string s) { hash.AppendData(System.Text.Encoding.UTF8.GetBytes(s)); hash.AppendData([0]); }
        Add("kettle scripts 1");
        Add(typeof(CSharpCompilation).Assembly.FullName);
        Add(name);
        Add(string.Join(";", parse.PreprocessorSymbolNames));
        foreach (var r in refs.OfType<PortableExecutableReference>())
        {
            var f = new FileInfo(r.FilePath);
            Add(FormattableString.Invariant($"{f.FullName}|{f.Length}|{f.LastWriteTimeUtc.Ticks}"));
        }
        foreach (var (path, text) in sources) { Add(Path.GetRelativePath(folder, path)); Add(text); }
        return Convert.ToHexString(hash.GetHashAndReset())[..32].ToLowerInvariant();
    }

    ScriptCompiler.Result Cached(string key, int count)
    {
        string dll = Path.Combine(Cache, key + ".dll"), pdb = Path.Combine(Cache, key + ".pdb");
        try
        {
            string sum = Path.Combine(Cache, key + ".sum");
            if (!File.Exists(dll) || !File.Exists(pdb) || !File.Exists(sum)) return null;
            byte[] image = File.ReadAllBytes(dll), symbols = File.ReadAllBytes(pdb);
            if (File.ReadAllText(sum) != Sum(image, symbols)) { Log.Warn("scripts: the kept build is damaged, compiling again"); return null; }
            return new ScriptCompiler.Result(image, symbols, Array.Empty<string>(), Array.Empty<string>(), count);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    static string Sum(byte[] image, byte[] symbols)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(image)) + " " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(symbols));

    /// <summary>Keeps this build as the only one in the cache (each file written beside, then moved, so a reader never
    /// sees half; the hash of both last, so one a power cut damaged isn't loaded).</summary>
    void Store(string key, ScriptCompiler.Result r)
    {
        try
        {
            Directory.CreateDirectory(Cache);
            foreach (var old in Directory.GetFiles(Cache))
                try { File.Delete(old); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // another editor on this project is reading it
            foreach (var (ext, bytes) in new[] { (".pdb", r.Symbols), (".dll", r.Assembly), (".sum", System.Text.Encoding.UTF8.GetBytes(Sum(r.Assembly, r.Symbols))) })
                ContentCache.Replace(Path.Combine(Cache, key + ext), bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn("scripts: not cached (" + e.Message + ")"); }
    }

    /// <summary>The scripts as they are now against the running code: null when a full build is needed (or this
    /// process can't patch), else a patch: no methods when nothing that runs changed, errors when the changed files
    /// don't compile, or a delta for <see cref="MetadataUpdater.ApplyUpdate"/> (then <see cref="Accept"/> it).</summary>
    public Patch TryPatch()
    {
        Ready();
        if (baseline == null || compilation == null) return null;
        Dictionary<string, string> now;
        try { now = Read(); }
        catch (IOException e) { return new Patch { Errors = [e.Message] }; }
        if (files.Keys.Any(k => !now.ContainsKey(k))) return null;   // a file deleted
        var changed = new Dictionary<string, (string text, SyntaxTree tree)>(StringComparer.Ordinal);
        foreach (var (path, text) in now)
            if (!files.TryGetValue(path, out var had) || had.text != text) changed[path] = (text, Parse(path, text));
        var patch = new Patch { Changed = changed, Compilation = compilation, Baseline = baseline };
        if (changed.Count == 0) return patch;

        var next = compilation;
        var plan = new Plan();
        foreach (var (path, (_, tree)) in changed)
        {
            if (files.TryGetValue(path, out var had))
            {
                if (!Compare(had.tree.GetRoot(), tree.GetRoot(), plan)) return null;
                next = next.ReplaceSyntaxTree(had.tree, tree);
            }
            else
            {
                if (!NewFile(tree.GetRoot(), plan)) return null;
                next = next.AddSyntaxTrees(tree);
            }
        }
        if (plan.Bodies.Count == 0 && plan.Methods.Count == 0 && plan.Types.Count == 0 && plan.Fields.Count == 0)
        {
            // comments or spacing only: nothing runs differently
            patch.Compilation = next;
            return patch;
        }

        var edits = new List<SemanticEdit>();
        var updated = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        foreach (var (was, now2) in plan.Bodies)
        {
            var oldSymbol = Method(compilation.GetSemanticModel(was.SyntaxTree), was);
            var newSymbol = Method(next.GetSemanticModel(now2.SyntaxTree), now2);
            if (oldSymbol == null || newSymbol == null) return null;
            if (updated.Add(newSymbol)) edits.Add(new SemanticEdit(SemanticEditKind.Update, oldSymbol, newSymbol));
        }
        var added = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        foreach (var n in plan.Methods.Concat(plan.Types))
        {
            if (next.GetSemanticModel(n.SyntaxTree).GetDeclaredSymbol(n) is not { } symbol) return null;
            added.Add(symbol);
            edits.Add(new SemanticEdit(SemanticEditKind.Insert, null, symbol));
        }
        // fields: each variable added; a field with an initializer changes its type's constructors (they set it), so
        // each that doesn't hand on to another of its own (this(...)) is updated too, the implicit one included
        foreach (var f in plan.Fields)
        {
            var model = next.GetSemanticModel(f.SyntaxTree);
            bool initialized = false;
            INamedTypeSymbol owner = null;
            foreach (var v in f.Declaration.Variables)
            {
                if (model.GetDeclaredSymbol(v) is not IFieldSymbol field) return null;
                added.Add(field);
                edits.Add(new SemanticEdit(SemanticEditKind.Insert, null, field));
                owner = field.ContainingType;
                initialized |= v.Initializer != null;
                patch.AddedFields.Add(new AddedField(MetadataName(field.ContainingType), field.Name, field.IsStatic, v.Initializer != null));
            }
            if (!initialized || owner == null) continue;
            if (f.Modifiers.Any(SyntaxKind.StaticKeyword)) return null;   // a static's initializer is the static constructor's: the full reload
            var oldOwner = compilation.GetTypeByMetadataName(MetadataName(owner));
            if (oldOwner == null) return null;
            foreach (var ctor in owner.InstanceConstructors)
            {
                if (Chains(ctor)) continue;
                var oldCtor = oldOwner.InstanceConstructors.FirstOrDefault(c => c.Parameters.Select(p => p.Type.ToDisplayString())
                    .SequenceEqual(ctor.Parameters.Select(p => p.Type.ToDisplayString())));
                if (oldCtor == null) return null;
                if (updated.Add(ctor)) edits.Add(new SemanticEdit(SemanticEditKind.Update, oldCtor, ctor));
            }
        }
        bool Added(ISymbol symbol)
        {
            for (var x = symbol?.OriginalDefinition; x != null; x = x.ContainingSymbol?.OriginalDefinition)
                if (added.Contains(x)) return true;
            return false;
        }
        using var meta = new MemoryStream();
        using var il = new MemoryStream();
        using var pdb = new MemoryStream();
        var diff = next.EmitDifference(baseline, edits, Added, meta, il, pdb);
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
        foreach (var t in diff.ChangedTypes) patch.ChangedTypes.Add(System.Reflection.Metadata.Ecma335.MetadataTokens.GetToken(t));
        patch.Methods = plan.Bodies.Count;
        patch.AddedMethods = plan.Methods.Count;
        patch.AddedTypes = plan.Types.Count;
        patch.Compilation = next;
        patch.Baseline = diff.Baseline;
        return patch;
    }

    /// <summary>What a patch does: bodies changed (old, new), methods and types added (their new declarations).</summary>
    sealed class Plan
    {
        public readonly List<(SyntaxNode was, SyntaxNode now)> Bodies = new();
        public readonly List<SyntaxNode> Methods = new(), Types = new();
        public readonly List<FieldDeclarationSyntax> Fields = new();
    }

    static string MetadataName(INamedTypeSymbol t)
    {
        string name = t.MetadataName;
        for (var c = t.ContainingType; c != null; c = c.ContainingType) name = c.MetadataName + "+" + name;
        var ns = t.ContainingNamespace;
        return ns == null || ns.IsGlobalNamespace ? name : ns.ToDisplayString() + "." + name;
    }

    /// <summary>A constructor that starts with this(...): the one it calls sets the fields.</summary>
    static bool Chains(IMethodSymbol ctor) => ctor.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).OfType<ConstructorDeclarationSyntax>()
        .Any(c => c.Initializer is { RawKind: (int)SyntaxKind.ThisConstructorInitializer });

    /// <summary>Whether a file's new version can be patched in: the same usings, namespaces and type headers, no type
    /// or member gone, each kept member the same outside its body. Fills <paramref name="plan"/> with the bodies that
    /// differ, and the methods and types added (a method only when it isn't virtual and a phase or message the
    /// runtime finds by name: those take the full reload).</summary>
    static bool Compare(SyntaxNode a, SyntaxNode b, Plan plan)
    {
        if (Outline(a) != Outline(b)) return false;
        var was = TypesOf(a);
        var now = TypesOf(b);
        if (was == null || now == null || was.Keys.Any(k => !now.ContainsKey(k))) return false;   // a type gone
        foreach (var (key, type) in now)
        {
            if (!was.TryGetValue(key, out var old))
            {
                if (!CanAdd(type)) return false;
                if (type.Parent is not BaseTypeDeclarationSyntax parent || was.ContainsKey(KeyOf(parent))) plan.Types.Add(type);   // not inside a type added too
                continue;
            }
            if (!SameMembers(old, type, plan)) return false;
        }
        return true;
    }

    /// <summary>A new file: types only (no global usings, assembly attributes or top-level statements), all added.</summary>
    static bool NewFile(SyntaxNode root, Plan plan)
    {
        if (root is not CompilationUnitSyntax unit || unit.AttributeLists.Count > 0 || unit.Usings.Any(u => u.GlobalKeyword != default)
            || unit.DescendantNodes().OfType<GlobalStatementSyntax>().Any()) return false;
        var types = TypesOf(root);
        if (types == null) return false;
        foreach (var t in types.Values)
        {
            if (!CanAdd(t)) return false;
            if (t.Parent is not BaseTypeDeclarationSyntax) plan.Types.Add(t);
        }
        return true;
    }

    static bool CanAdd(SyntaxNode type) =>
        type is not TypeDeclarationSyntax t || !t.Modifiers.Any(SyntaxKind.PartialKeyword);   // a partial type's other parts aren't new

    /// <summary>A file's tokens outside its type declarations: usings, namespaces, attributes.</summary>
    static string Outline(SyntaxNode root)
    {
        var sb = new System.Text.StringBuilder();
        Walk(root);
        return sb.ToString();

        void Walk(SyntaxNode n)
        {
            foreach (var child in n.ChildNodesAndTokens())
            {
                if (child.IsToken) { sb.Append(child.AsToken().Text).Append('\u0001'); continue; }
                if (child.AsNode() is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax) continue;
                Walk(child.AsNode());
            }
        }
    }

    /// <summary>Every type declared in a file (nested ones too) by its full name; null when one is declared twice.</summary>
    static Dictionary<string, SyntaxNode> TypesOf(SyntaxNode root)
    {
        var types = new Dictionary<string, SyntaxNode>(StringComparer.Ordinal);
        foreach (var n in root.DescendantNodes(n => n is not BlockSyntax and not ArrowExpressionClauseSyntax))
            if (n is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax)
                if (!types.TryAdd(KeyOf(n), n)) return null;
        return types;
    }

    static string KeyOf(SyntaxNode n)
    {
        var parts = new List<string>();
        for (var x = n; x != null; x = x.Parent)
            switch (x)
            {
                case TypeDeclarationSyntax t: parts.Add(t.Identifier.Text + "`" + (t.TypeParameterList?.Parameters.Count ?? 0)); break;
                case BaseTypeDeclarationSyntax e: parts.Add(e.Identifier.Text); break;
                case DelegateDeclarationSyntax d: parts.Add(d.Identifier.Text + "`" + (d.TypeParameterList?.Parameters.Count ?? 0)); break;
                case BaseNamespaceDeclarationSyntax ns: parts.Add(ns.Name.ToString()); break;
            }
        parts.Reverse();
        return string.Join(".", parts);
    }

    /// <summary>A type kept: the same header and every member kept (by its tokens outside bodies); bodies that differ
    /// are updates, members that are new are added methods when they can be.</summary>
    static bool SameMembers(SyntaxNode a, SyntaxNode b, Plan plan)
    {
        if (a is EnumDeclarationSyntax || a is DelegateDeclarationSyntax || b is EnumDeclarationSyntax || b is DelegateDeclarationSyntax)
            return Tokens(a) == Tokens(b);
        if (a is not TypeDeclarationSyntax ta || b is not TypeDeclarationSyntax tb || Header(ta) != Header(tb)) return false;
        var was = new Dictionary<string, Queue<MemberDeclarationSyntax>>(StringComparer.Ordinal);
        foreach (var m in ta.Members)
        {
            if (m is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax) continue;   // nested types: compared on their own
            string key = Shape(m, new List<SyntaxNode>());
            if (!was.TryGetValue(key, out var q)) was[key] = q = new Queue<MemberDeclarationSyntax>();
            q.Enqueue(m);
        }
        foreach (var m in tb.Members)
        {
            if (m is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax) continue;
            var bodies = new List<SyntaxNode>();
            string key = Shape(m, bodies);
            if (was.TryGetValue(key, out var q) && q.Count > 0)
            {
                var old = q.Dequeue();
                var oldBodies = new List<SyntaxNode>();
                Shape(old, oldBodies);
                for (int i = 0; i < bodies.Count; i++)
                    if (Tokens(oldBodies[i]) != Tokens(bodies[i])) plan.Bodies.Add((oldBodies[i], bodies[i]));
                continue;
            }
            if (m is FieldDeclarationSyntax field && CanAddField(field, tb)) { plan.Fields.Add(field); continue; }
            if (!CanAddMethod(m, tb)) return false;
            plan.Methods.Add(m);
        }
        return was.Values.All(q => q.Count == 0);   // nothing gone
    }

    /// <summary>A field added to a class (the runtime can't add one to a struct): not a constant or fixed buffer, and
    /// a static one without an initializer (that would be the static constructor's).</summary>
    static bool CanAddField(FieldDeclarationSyntax f, TypeDeclarationSyntax type) =>
        type is ClassDeclarationSyntax || (type is RecordDeclarationSyntax r && !r.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword))
        ? !f.Modifiers.Any(k => k.Kind() is SyntaxKind.ConstKeyword or SyntaxKind.FixedKeyword)
          && !(f.Modifiers.Any(SyntaxKind.StaticKeyword) && f.Declaration.Variables.Any(v => v.Initializer != null))
          && !type.AttributeLists.SelectMany(l => l.Attributes).Any(a => a.Name.ToString().Contains("StructLayout"))
        : false;

    static readonly HashSet<string> Phases = new(StringComparer.Ordinal) { "Awake", "Start", "Update", "LateUpdate", "FixedUpdate", "Reset" };

    static bool CanAddMethod(MemberDeclarationSyntax m, TypeDeclarationSyntax type) =>
        m is MethodDeclarationSyntax method && type is not InterfaceDeclarationSyntax && method.ExplicitInterfaceSpecifier == null
        && !method.Modifiers.Any(k => k.Kind() is SyntaxKind.VirtualKeyword or SyntaxKind.OverrideKeyword or SyntaxKind.AbstractKeyword
            or SyntaxKind.ExternKeyword or SyntaxKind.PartialKeyword)
        && !Phases.Contains(method.Identifier.Text)
        && !(method.Identifier.Text.Length > 2 && method.Identifier.Text.StartsWith("On", StringComparison.Ordinal) && char.IsUpper(method.Identifier.Text[2]));

    /// <summary>A type's declaration without its members: attributes, modifiers, name, type parameters, bases, constraints.</summary>
    static string Header(TypeDeclarationSyntax t) => string.Join('\u0001', t.ChildNodesAndTokens()
        .Where(c => !(c.IsNode && c.AsNode() is MemberDeclarationSyntax) && !c.IsKind(SyntaxKind.OpenBraceToken) && !c.IsKind(SyntaxKind.CloseBraceToken))
        .SelectMany(c => c.IsToken ? [c.AsToken()] : c.AsNode().DescendantTokens()).Select(k => k.Text));

    /// <summary>The patch was applied: its sources become the running code's.</summary>
    public void Accept(Patch p)
    {
        compilation = p.Compilation;
        baseline = p.Baseline;
        foreach (var kv in p.Changed) files[kv.Key] = kv.Value;
        if (p.Delta != null) deltas.Add(p.Delta);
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
