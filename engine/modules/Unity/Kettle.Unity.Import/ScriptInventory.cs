using System.Reflection;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Kettle.Unity.Import;

/// <summary>
/// Which Unity APIs a project's scripts use, and which of them Kettle has under the same name: the gap list for
/// bringing the scripts over. Read from the syntax alone (Unity's assemblies aren't at hand, so there is no semantic
/// model): a name counts as Unity's when the project doesn't declare it and .NET doesn't have it. Members read off a
/// value are matched by name only. Editor scripts (under an Editor folder) are counted apart; they don't come over.
/// </summary>
public sealed class ScriptInventory
{
    public int Files, Lines, EditorFiles;
    public readonly SortedDictionary<string, int> Usings = new(StringComparer.Ordinal);
    public readonly Dictionary<string, int> BaseTypes = new(StringComparer.Ordinal);
    public readonly Dictionary<string, int> Types = new(StringComparer.Ordinal);
    public readonly Dictionary<string, int> StaticMembers = new(StringComparer.Ordinal);    // Type.Member
    public readonly Dictionary<string, int> Members = new(StringComparer.Ordinal);          // .member on a value
    public readonly Dictionary<string, int> Inherited = new(StringComparer.Ordinal);        // bare: transform, GetComponent
    public readonly Dictionary<string, int> Messages = new(StringComparer.Ordinal);         // Update, OnTriggerEnter…
    public readonly Dictionary<string, int> Attributes = new(StringComparer.Ordinal);

    static readonly HashSet<string> MessageNames = new(StringComparer.Ordinal)
    {
        "Awake", "Start", "Update", "FixedUpdate", "LateUpdate", "OnEnable", "OnDisable", "OnDestroy", "OnValidate", "Reset",
        "OnTriggerEnter", "OnTriggerExit", "OnTriggerStay", "OnCollisionEnter", "OnCollisionExit", "OnCollisionStay",
        "OnControllerColliderHit", "OnDrawGizmos", "OnDrawGizmosSelected", "OnGUI", "OnApplicationQuit", "OnApplicationFocus",
        "OnApplicationPause", "OnBecameVisible", "OnBecameInvisible", "OnAnimatorIK", "OnAnimatorMove", "OnAudioFilterRead",
        "OnRenderObject", "OnWillRenderObject", "OnTransformParentChanged", "OnTransformChildrenChanged", "OnMouseDown",
        "OnNetworkSpawn", "OnNetworkDespawn", "OnGainedOwnership", "OnLostOwnership",
    };
    // names .NET has as well, which are Unity's in a file that uses UnityEngine
    static readonly HashSet<string> UnityFirst = new(StringComparer.Ordinal)
    {
        "Random", "Object", "Debug", "Vector2", "Vector3", "Vector4", "Quaternion", "Matrix4x4", "Plane", "Ray", "Color", "Time",
        "Application", "Screen", "Input", "Cursor", "Resources", "Gradient", "Bounds", "Rect", "Light", "Camera", "Mesh",
    };

    readonly HashSet<string> declared = new(StringComparer.Ordinal);
    readonly HashSet<string> bclTypes = new(StringComparer.Ordinal), bclMembers = new(StringComparer.Ordinal);

    public static ScriptInventory Read(string projectRoot)
    {
        var inv = new ScriptInventory();
        inv.LoadBcl();
        var trees = new List<(SyntaxTree tree, bool unity)>();
        foreach (var file in ProjectFiles.Under(Path.Combine(projectRoot, "Assets"), "*.cs"))
        {
            string rel = Path.GetRelativePath(projectRoot, file).Replace('\\', '/');
            if (rel.Contains("/Editor/", StringComparison.Ordinal)) { inv.EditorFiles++; continue; }
            if (rel.Contains("/TextMesh Pro/", StringComparison.Ordinal) || rel.Contains("/Plugins/", StringComparison.Ordinal)) continue;
            if (ProjectFiles.Text(file) is not { } text) continue;   // the rewriter says so
            var tree = CSharpSyntaxTree.ParseText(text, new CSharpParseOptions(LanguageVersion.Latest), path: rel);
            inv.Files++;
            inv.Lines += text.Count(c => c == '\n') + 1;
            bool unity = false;
            foreach (var u in tree.GetCompilationUnitRoot().DescendantNodes().OfType<UsingDirectiveSyntax>())
            {
                string ns = u.Name?.ToString() ?? "";
                inv.Usings[ns] = inv.Usings.GetValueOrDefault(ns) + 1;
                if (ns.StartsWith("UnityEngine", StringComparison.Ordinal)) unity = true;
            }
            inv.Declare(tree.GetRoot());
            trees.Add((tree, unity));
        }
        foreach (var (tree, unity) in trees) inv.Walk(tree.GetRoot(), unity);
        return inv;
    }

    void LoadBcl()
    {
        var assemblies = new[] { typeof(object), typeof(Enumerable), typeof(List<>), typeof(StringBuilder), typeof(File), typeof(System.Globalization.CultureInfo),
            typeof(System.Threading.Tasks.Task), typeof(System.Collections.Concurrent.ConcurrentQueue<>), typeof(System.Diagnostics.Stopwatch), typeof(Uri),
            typeof(System.Text.RegularExpressions.Regex), typeof(System.Collections.Generic.LinkedList<>) }.Select(t => t.Assembly).Distinct();
        foreach (var a in assemblies)
            foreach (var t in a.GetExportedTypes())
            {
                if (t.Namespace == null || !t.Namespace.StartsWith("System", StringComparison.Ordinal)) continue;
                int tick = t.Name.IndexOf('`');
                bclTypes.Add(tick < 0 ? t.Name : t.Name[..tick]);
                foreach (var m in t.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)) bclMembers.Add(m.Name);
            }
    }

    void Declare(SyntaxNode root)
    {
        foreach (var n in root.DescendantNodes())
            switch (n)
            {
                case BaseTypeDeclarationSyntax t: declared.Add(t.Identifier.Text); break;
                case DelegateDeclarationSyntax d: declared.Add(d.Identifier.Text); break;
                case MethodDeclarationSyntax m: declared.Add(m.Identifier.Text); break;
                case PropertyDeclarationSyntax p: declared.Add(p.Identifier.Text); break;
                case EventDeclarationSyntax e: declared.Add(e.Identifier.Text); break;
                case VariableDeclaratorSyntax v: declared.Add(v.Identifier.Text); break;
                case ParameterSyntax p: declared.Add(p.Identifier.Text); break;
                case EnumMemberDeclarationSyntax em: declared.Add(em.Identifier.Text); break;
                case TypeParameterSyntax tp: declared.Add(tp.Identifier.Text); break;
                case SingleVariableDesignationSyntax sv: declared.Add(sv.Identifier.Text); break;
                case ForEachStatementSyntax fe: declared.Add(fe.Identifier.Text); break;
                case LocalFunctionStatementSyntax lf: declared.Add(lf.Identifier.Text); break;
                case UsingDirectiveSyntax u when u.Alias != null: declared.Add(u.Alias.Name.Identifier.Text); break;
                case NamespaceDeclarationSyntax ns: foreach (var part in ns.Name.ToString().Split('.')) declared.Add(part); break;
                case FileScopedNamespaceDeclarationSyntax fs: foreach (var part in fs.Name.ToString().Split('.')) declared.Add(part); break;
                case CatchDeclarationSyntax c: declared.Add(c.Identifier.Text); break;
            }
    }

    static void Add(Dictionary<string, int> d, string k) => d[k] = d.GetValueOrDefault(k) + 1;

    bool IsUnityType(string name, bool unityFile)
    {
        if (name.Length == 0 || !char.IsUpper(name[0]) || declared.Contains(name)) return false;
        if (unityFile && UnityFirst.Contains(name)) return true;
        return !bclTypes.Contains(name);
    }

    // a namespace-qualified name's last part: UnityEngine.Random → Random
    static readonly string[] Namespaces = { "UnityEngine", "UnityEditor", "Unity", "TMPro", "Steamworks" };
    static readonly HashSet<string> NamespaceRoots = new(StringComparer.Ordinal) { "System", "UnityEngine", "UnityEditor", "Unity", "TMPro", "Steamworks", "Newtonsoft", "MeltySynth", "Kettle", "global" };

    void Walk(SyntaxNode root, bool unityFile)
    {
        foreach (var n in root.DescendantNodes())
        {
            switch (n)
            {
                case ClassDeclarationSyntax c when c.BaseList != null:
                {
                    string b = Simple(c.BaseList.Types[0].Type);
                    if (!declared.Contains(b) && !bclTypes.Contains(b)) Add(BaseTypes, b);
                    foreach (var m in c.Members.OfType<MethodDeclarationSyntax>())
                        if (MessageNames.Contains(m.Identifier.Text)) Add(Messages, m.Identifier.Text);
                    break;
                }
                case AttributeSyntax a:
                {
                    string name = Simple(a.Name);
                    if (!declared.Contains(name) && !declared.Contains(name + "Attribute") && !bclTypes.Contains(name + "Attribute") && !bclTypes.Contains(name)) Add(Attributes, name);
                    break;
                }
                case MemberBindingExpressionSyntax mb:   // x?.member
                {
                    string member = mb.Name.Identifier.Text;
                    if (member.Length == 0) break;   // `x?.` with nothing after it: a script left mid-edit
                    if (!declared.Contains(member) && (char.IsLower(member[0]) || !bclMembers.Contains(member))) Add(Members, mb.Name is GenericNameSyntax ? member + "<>" : member);
                    break;
                }
                case MemberAccessExpressionSyntax ma:
                {
                    string member = ma.Name.Identifier.Text;
                    if (member.Length == 0) break;
                    string text = ma.Expression.ToString();
                    if (text == "System" || text.StartsWith("System.", StringComparison.Ordinal)) break;
                    if (NamespaceRoots.Contains(text)) break;   // UnityEngine.X: the type X, counted by itself
                    string receiver = ma.Expression switch
                    {
                        IdentifierNameSyntax id => id.Identifier.Text,
                        MemberAccessExpressionSyntax inner when Namespaces.Any(ns => inner.Expression.ToString() == ns || inner.Expression.ToString().StartsWith(ns + ".", StringComparison.Ordinal)) => inner.Name.Identifier.Text,
                        _ => null,
                    };
                    if (receiver != null && IsUnityType(receiver, unityFile)) { Add(StaticMembers, receiver + "." + member); break; }
                    if (Namespaces.Any(ns => ma.Expression.ToString() == ns)) break;   // UnityEngine.X: counted as the type X
                    if (declared.Contains(member)) break;
                    if (char.IsLower(member[0]) || !bclMembers.Contains(member)) Add(Members, member);
                    break;
                }
                case IdentifierNameSyntax id:
                {
                    string name = id.Identifier.Text;
                    if (name.Length == 0) break;
                    if (n.Parent is MemberAccessExpressionSyntax pma && pma.Name == n) break;          // .name: counted above
                    if (n.Parent is MemberBindingExpressionSyntax) break;
                    if (NamespaceRoots.Contains(name)) break;
                    if (n.Parent is MemberAccessExpressionSyntax pe && pe.Expression == n && IsUnityType(name, unityFile)) { Add(Types, name); break; }
                    if (n.Parent is QualifiedNameSyntax || n.Parent is UsingDirectiveSyntax || n.Parent is NameColonSyntax || n.Parent is NameEqualsSyntax) break;
                    if (n.Parent is AttributeSyntax) break;
                    if (n.Parent is InvocationExpressionSyntax inv && inv.Expression == n)
                    {
                        if (!declared.Contains(name) && !bclMembers.Contains(name)) Add(Inherited, name);
                        break;
                    }
                    if (char.IsLower(name[0]))
                    {
                        if (!declared.Contains(name) && name is not ("var" or "nameof" or "value" or "_")) Add(Inherited, name);
                        break;
                    }
                    if (SyntaxFacts.IsInTypeOnlyContext(id) || n.Parent is ObjectCreationExpressionSyntax || n.Parent is TypeArgumentListSyntax)
                    {
                        if (IsUnityType(name, unityFile)) Add(Types, name);
                    }
                    else if (!declared.Contains(name) && !bclTypes.Contains(name) && !bclMembers.Contains(name)) Add(Inherited, name);   // IsOwner, IsServer…
                    break;
                }
                case GenericNameSyntax g:
                {
                    string name = g.Identifier.Text;
                    if (n.Parent is MemberAccessExpressionSyntax pma && pma.Name == n) { if (!declared.Contains(name)) Add(Members, name + "<>"); break; }
                    if (n.Parent is MemberBindingExpressionSyntax) break;
                    if (n.Parent is InvocationExpressionSyntax inv && inv.Expression == n) { if (!declared.Contains(name) && !bclMembers.Contains(name)) Add(Inherited, name + "<>"); break; }
                    if (IsUnityType(name, unityFile)) Add(Types, name + "<>");
                    break;
                }
                case QualifiedNameSyntax q when Namespaces.Any(ns => q.Left.ToString() == ns || q.Left.ToString().StartsWith(ns + ".", StringComparison.Ordinal)) && q.Parent is not UsingDirectiveSyntax && q.Parent is not QualifiedNameSyntax:
                    Add(Types, q.Right.Identifier.Text);
                    break;
            }
        }
    }

    static string Simple(TypeSyntax t) => t switch
    {
        GenericNameSyntax g => g.Identifier.Text + "<>",
        QualifiedNameSyntax q => Simple(q.Right),
        IdentifierNameSyntax i => i.Identifier.Text,
        AliasQualifiedNameSyntax a => Simple(a.Name),
        _ => t.ToString(),
    };
    static string Simple(NameSyntax n) => Simple((TypeSyntax)n);

    // ---- against Kettle ----

    /// <summary>The assemblies a game's scripts see: the runtime and the modules (those beside the running program).</summary>
    public static List<Assembly> GameAssemblies()
    {
        var list = new List<Assembly>();
        foreach (var name in new[] { "Kettle.Core", "Kettle.Render", "Kettle.Physics", "Kettle.Audio", "Kettle.Input", "Kettle.Animation",
                     "Kettle.Net", "Kettle.Terrain", "Kettle.GameUI", "Kettle.UI", "Kettle.XR", "Kettle.Capture" })
        {
            try { list.Add(Assembly.Load(new AssemblyName(name))); }
            catch (Exception e) when (e is FileNotFoundException or FileLoadException or BadImageFormatException) { }
        }
        return list;
    }

    /// <summary>Unity's names whose Kettle counterpart is named otherwise.</summary>
    public static readonly Dictionary<string, string> Counterparts = new(StringComparer.Ordinal)
    {
        ["MonoBehaviour"] = "Behaviour", ["GameObject"] = "Entity", ["Component"] = "Behaviour",
    };

    sealed class KettleApi
    {
        public readonly Dictionary<string, Type> Types = new(StringComparer.Ordinal);
        public readonly HashSet<string> Members = new(StringComparer.Ordinal);
        public readonly HashSet<string> BehaviourMembers = new(StringComparer.Ordinal);
    }

    static KettleApi Api(IEnumerable<Assembly> kettle)
    {
        var api = new KettleApi();
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy;
        foreach (var a in kettle.Distinct())
            foreach (var t in a.GetExportedTypes())
            {
                int tick = t.Name.IndexOf('`');
                string name = tick < 0 ? t.Name : t.Name[..tick] + "<>";
                api.Types.TryAdd(name, t);
                if (tick >= 0) api.Types.TryAdd(t.Name[..tick], t);
                foreach (var m in t.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)) { api.Members.Add(m.Name); api.Members.Add(m.Name + "<>"); }
                // .NET types Kettle's API is made of (System.Numerics' vectors and quaternions) count as Kettle's
                foreach (var used in Signatures(t))
                    if (used.Namespace == "System.Numerics" && !used.IsGenericType) api.Types.TryAdd(used.Name, used);
                if (t.Name == "Behaviour")
                    foreach (var m in t.GetMembers(all)) if (m is not MethodBase mb || mb.IsPublic || mb.IsFamily || mb.IsFamilyOrAssembly) { api.BehaviourMembers.Add(m.Name); api.BehaviourMembers.Add(m.Name + "<>"); }
            }
        return api;
    }

    static IEnumerable<Type> Signatures(Type t)
    {
        foreach (var m in t.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            switch (m)
            {
                case FieldInfo f: yield return f.FieldType; break;
                case PropertyInfo p: yield return p.PropertyType; break;
                case MethodInfo mi:
                    yield return mi.ReturnType;
                    foreach (var p in mi.GetParameters()) yield return p.ParameterType.IsByRef ? p.ParameterType.GetElementType() : p.ParameterType;
                    break;
            }
        }
    }

    static bool HasType(KettleApi api, string name) => api.Types.ContainsKey(name) || Counterparts.TryGetValue(name, out var k) && api.Types.ContainsKey(k);

    static bool HasStatic(KettleApi api, string typeDotMember)
    {
        int dot = typeDotMember.IndexOf('.');
        if (!api.Types.TryGetValue(typeDotMember[..dot], out var t)) return false;
        string member = typeDotMember[(dot + 1)..];
        return t.GetMember(member, BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance | BindingFlags.FlattenHierarchy).Length > 0;
    }

    public (int names, int have, long uses, long haveUses) Coverage(IEnumerable<Assembly> kettle)
    {
        var api = Api(kettle);
        int names = 0, have = 0; long uses = 0, haveUses = 0;
        void Sum(Dictionary<string, int> d, Func<string, bool> has)
        {
            foreach (var (k, v) in d) { names++; uses += v; if (has(k)) { have++; haveUses += v; } }
        }
        Sum(Types, k => HasType(api, k));
        Sum(StaticMembers, k => HasStatic(api, k));
        Sum(Members, api.Members.Contains);
        Sum(Inherited, k => api.BehaviourMembers.Contains(k) || api.Members.Contains(k));
        Sum(Messages, api.BehaviourMembers.Contains);
        return (names, have, uses, haveUses);
    }

    public string ToMarkdown(string title, IEnumerable<Assembly> kettle, int minUses = 1)
    {
        var api = Api(kettle);
        var (names, have, uses, haveUses) = Coverage(kettle);
        var sb = new StringBuilder();
        sb.Append($"# {title}\n\n");
        sb.Append($"{Files} scripts ({Lines:N0} lines) read; {EditorFiles} editor scripts left aside. Of the {names:N0} Unity names they use, ");
        sb.Append($"Kettle has {have:N0} under the same name ({100.0 * have / Math.Max(1, names):F0}%), covering {100.0 * haveUses / Math.Max(1, uses):F0}% of the {uses:N0} uses.\n\n");
        sb.Append("Read from the syntax alone (no Unity assemblies): a name counts as Unity's (or a package's) when the scripts don't declare it ");
        sb.Append("and .NET doesn't have it; members read off a value are matched by name. ✓ = Kettle has the name (types: or .NET's, ");
        sb.Append("where Kettle's API uses System.Numerics); a name after it is Kettle's counterpart.\n\n");

        void Table(string heading, Dictionary<string, int> d, Func<string, bool> has, string note = null)
        {
            sb.Append($"## {heading}\n\n");
            if (note != null) sb.Append(note).Append("\n\n");
            sb.Append("| Name | Uses | Kettle |\n|---|---|---|\n");
            int shown = 0;
            foreach (var (k, v) in d.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal))
            {
                if (v < minUses) continue;
                string mark = has(k) ? "✓" + (Counterparts.TryGetValue(k, out var cp) ? $" `{cp}`" : api.Types.TryGetValue(k, out var kt) && kt.Namespace == "System.Numerics" ? " (System.Numerics)" : "") : "";
                sb.Append($"| `{k}` | {v} | {mark} |\n");
                shown++;
            }
            int hidden = d.Count - shown;
            if (hidden > 0) sb.Append($"\n{hidden} more used fewer than {minUses} times.\n");
            sb.Append('\n');
        }
        sb.Append("## Namespaces\n\n| using | Files |\n|---|---|\n");
        foreach (var (k, v) in Usings.OrderByDescending(kv => kv.Value)) sb.Append($"| `{k}` | {v} |\n");
        sb.Append('\n');
        Table("Base classes", BaseTypes, k => HasType(api, k));
        Table("Messages (methods Unity calls)", Messages, api.BehaviourMembers.Contains);
        Table("Types", Types, k => HasType(api, k));
        Table("Static members", StaticMembers, k => HasStatic(api, k));
        Table("Inherited members used bare", Inherited, k => api.BehaviourMembers.Contains(k) || api.Members.Contains(k), "`transform`, `GetComponent<>()` and the like, from MonoBehaviour and its bases.");
        Table("Members read off values", Members, api.Members.Contains, "Matched by name only: Kettle having `position` somewhere counts.");
        Table("Attributes", Attributes, api.Types.ContainsKey);
        return sb.ToString();
    }
}
