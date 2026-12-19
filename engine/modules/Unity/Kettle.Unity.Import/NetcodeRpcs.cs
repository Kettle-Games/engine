using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Kettle.Unity.Import;

/// <summary>
/// Unity Netcode's universal RPCs (<c>[Rpc(SendTo.Server)] void OpenRpc(int gate, RpcParams p = default)</c>): Unity's
/// IL post-processor turns each call into a send; Kettle writes the same in source. Each [Rpc] method gets a first line
/// that sends the call to its targets and goes on only where this machine is one
/// (<c>if (!__RpcSend(__RpcBegin(nameof(OpenRpc))?.Arg(gate), ref p)) return;</c>), and its class a static
/// <c>__Rpc_OpenRpc</c> that reads the arguments when the call arrives and runs it (Kettle.Net's
/// <c>RpcAttribute</c> says how). Purely syntactic: it runs after the other rewrites.
/// </summary>
public static class NetcodeRpcs
{
    public static SyntaxTree Rewrite(SyntaxTree tree, out int count)
    {
        var rewriter = new Rewriter();
        var root = rewriter.Visit(tree.GetRoot());
        count = rewriter.Count;
        return count == 0 ? tree : tree.WithRootAndOptions(root, tree.Options);
    }

    static bool IsRpc(MethodDeclarationSyntax m) =>
        m.AttributeLists.SelectMany(l => l.Attributes).Any(a => LastName(a.Name) is "Rpc" or "RpcAttribute")
        && !m.Modifiers.Any(SyntaxKind.StaticKeyword) && !m.Modifiers.Any(SyntaxKind.AbstractKeyword)
        && (m.Body != null || m.ExpressionBody != null)
        && m.ReturnType is PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword };

    static string LastName(NameSyntax n) => n switch
    {
        QualifiedNameSyntax q => q.Right.Identifier.Text,
        AliasQualifiedNameSyntax a => a.Name.Identifier.Text,
        SimpleNameSyntax s => s.Identifier.Text,
        _ => null,
    };

    static bool IsRpcParams(ParameterSyntax p) => p.Type is { } t && LastName(t as NameSyntax ?? SyntaxFactory.IdentifierName("x")) == "RpcParams";

    static bool Done(MethodDeclarationSyntax m) => m.Body?.Statements.FirstOrDefault()?.ToString().Contains("__RpcBegin(", StringComparison.Ordinal) == true;

    sealed class Rewriter : CSharpSyntaxRewriter
    {
        public int Count;

        public override SyntaxNode VisitClassDeclaration(ClassDeclarationSyntax node)
        {
            var cls = (ClassDeclarationSyntax)base.VisitClassDeclaration(node);
            var rpcs = cls.Members.OfType<MethodDeclarationSyntax>().Where(m => IsRpc(m) && !Done(m)).ToList();
            if (rpcs.Count == 0) return cls;
            var names = new HashSet<string>(StringComparer.Ordinal);
            var receivers = new List<MemberDeclarationSyntax>();
            string self = cls.Identifier.Text + (cls.TypeParameterList?.ToString() ?? "");
            cls = cls.ReplaceNodes(rpcs, (original, _) =>
            {
                string name = original.Identifier.Text;
                if (!names.Add(name)) return original;   // an overload: only the first is networked (Kettle finds RPCs by name)
                receivers.Add(Receiver(original, self));
                Count++;
                return WithPrologue(original);
            });
            return cls.AddMembers(receivers.ToArray());
        }

        static MethodDeclarationSyntax WithPrologue(MethodDeclarationSyntax m)
        {
            var call = new StringBuilder($"__RpcBegin(nameof({m.Identifier.Text}))");
            string rpcParams = null;
            bool first = true;
            foreach (var p in m.ParameterList.Parameters)
            {
                if (IsRpcParams(p)) { rpcParams = p.Identifier.ToString(); continue; }
                call.Append(first ? "?." : ".").Append("Arg(").Append(p.Identifier.ToString()).Append(')');
                first = false;
            }
            string line = rpcParams == null ? $"if (!__RpcSend({call})) return;" : $"if (!__RpcSend({call}, ref {rpcParams})) return;";
            var prologue = SyntaxFactory.ParseStatement(line);
            BlockSyntax body;
            if (m.Body != null)
            {
                var indent = m.Body.Statements.FirstOrDefault()?.GetLeadingTrivia() ?? SyntaxFactory.TriviaList(SyntaxFactory.Whitespace("        "));
                body = m.Body.WithStatements(m.Body.Statements.Insert(0, prologue.WithLeadingTrivia(indent).WithTrailingTrivia(SyntaxFactory.EndOfLine("\n"))));
                return m.WithBody(body);
            }
            body = SyntaxFactory.Block(prologue, SyntaxFactory.ExpressionStatement(m.ExpressionBody!.Expression));
            return m.WithExpressionBody(null).WithSemicolonToken(default).WithBody(body.NormalizeWhitespace().WithLeadingTrivia(SyntaxFactory.Space)).WithTrailingTrivia(m.GetTrailingTrivia());
        }

        static MemberDeclarationSyntax Receiver(MethodDeclarationSyntax m, string self)
        {
            var sb = new StringBuilder();
            sb.Append($"    static void __Rpc_{m.Identifier.Text}(global::Kettle.Net.NetworkBehaviour __self, global::Kettle.Net.NetReader __args, ulong __sender)\n    {{\n");
            var args = new List<string>();
            foreach (var p in m.ParameterList.Parameters)
            {
                if (IsRpcParams(p))
                {
                    args.Add("new global::Kettle.Net.RpcParams { Receive = new global::Kettle.Net.RpcReceiveParams { SenderClientId = __sender } }");
                    continue;
                }
                sb.Append($"        global::Kettle.Net.RpcArgs.Arg(__args, out {p.Type} {p.Identifier});\n");
                args.Add(p.Identifier.ToString());
            }
            sb.Append($"        (({self})__self).{m.Identifier.Text}({string.Join(", ", args)});\n    }}\n");
            return SyntaxFactory.ParseMemberDeclaration(sb.ToString())!.WithLeadingTrivia(SyntaxFactory.EndOfLine("\n"));
        }
    }
}
