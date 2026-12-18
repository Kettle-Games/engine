using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Kettle.Net.Generators
{
    /// <summary>
    /// Makes NGO-style RPCs work without IL post-processing. For every method marked [Rpc] / [ServerRpc] /
    /// [ClientRpc] on a NetworkBehaviour it emits:
    ///  - an accessor for the original method (UnsafeAccessor, so private methods work),
    ///  - an interceptor for each call site (C# interceptors) that asks Kettle.Compat.Net.RpcRuntime whether to
    ///    send (serializing the arguments) and whether to run the body here,
    ///  - a receive handler, registered at module load with a stable id (FNV-1a of "Type.Method(param types)").
    /// The output is C# 9 so it compiles in Unity-format projects too (Unity builds with LangVersion 9).
    /// </summary>
    [Generator(LanguageNames.CSharp)]
    public sealed class RpcGenerator : IIncrementalGenerator
    {
        static readonly DiagnosticDescriptor CannotIntercept = new DiagnosticDescriptor(
            "KNET001", "RPC cannot be networked",
            "RPC '{0}' cannot be networked by Kettle: {1}. Calls to it run locally only.",
            "Kettle.Net", DiagnosticSeverity.Warning, true);

        sealed class Param
        {
            public string Type;      // fully qualified
            public int Kind;         // 0 serialized, 1 RpcParams, 2 ServerRpcParams, 3 ClientRpcParams
        }

        sealed class RpcMethod
        {
            public string Key;           // containing type + name + params, unique per method
            public string TypeName;      // fully qualified containing type
            public string ShortName;     // "Type.Method" for logs
            public string Name;
            public uint Id;
            public int SendTo;
            public int Delivery;
            public bool RequireOwnership;
            public List<Param> Params = new List<Param>();
            public string Problem;
            public Location Location;
        }

        sealed class CallSite
        {
            public RpcMethod Method;
            public string Attribute;     // [InterceptsLocation(...)] syntax
        }

        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var declared = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is MethodDeclarationSyntax m && m.AttributeLists.Count > 0 && m.Identifier.ValueText.EndsWith("Rpc", StringComparison.Ordinal),
                static (ctx, ct) =>
                {
                    var symbol = ctx.SemanticModel.GetDeclaredSymbol((MethodDeclarationSyntax)ctx.Node, ct) as IMethodSymbol;
                    return symbol == null ? null : Describe(symbol, ctx.SemanticModel.Compilation);
                })
                .Where(static m => m != null);

            var calls = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is InvocationExpressionSyntax inv && InvokedName(inv)?.EndsWith("Rpc", StringComparison.Ordinal) == true,
                static (ctx, ct) =>
                {
                    var inv = (InvocationExpressionSyntax)ctx.Node;
                    if (!(ctx.SemanticModel.GetSymbolInfo(inv, ct).Symbol is IMethodSymbol symbol)) return null;
                    var method = Describe(symbol.OriginalDefinition, ctx.SemanticModel.Compilation);
                    if (method == null || method.Problem != null) return null;
                    var location = ctx.SemanticModel.GetInterceptableLocation(inv, ct);
                    if (location == null) return null;
                    return new CallSite { Method = method, Attribute = location.GetInterceptsLocationAttributeSyntax() };
                })
                .Where(static c => c != null);

            var all = declared.Collect().Combine(calls.Collect());
            context.RegisterSourceOutput(all, static (spc, pair) => Emit(spc, pair.Left, pair.Right));
        }

        static string InvokedName(InvocationExpressionSyntax inv) => inv.Expression switch
        {
            IdentifierNameSyntax id => id.Identifier.ValueText,
            MemberAccessExpressionSyntax ma => ma.Name.Identifier.ValueText,
            MemberBindingExpressionSyntax mb => mb.Name.Identifier.ValueText,
            _ => null,
        };

        static bool DerivesFrom(ITypeSymbol t, string fullName)
        {
            for (var x = t; x != null; x = x.BaseType)
                if (x.ToDisplayString() == fullName) return true;
            return false;
        }

        static RpcMethod Describe(IMethodSymbol symbol, Compilation compilation)
        {
            AttributeData attr = null;
            string kind = null;
            foreach (var a in symbol.GetAttributes())
            {
                var c = a.AttributeClass;
                if (c == null || !DerivesFrom(c, "Unity.Netcode.RpcAttribute")) continue;
                attr = a;
                kind = c.ToDisplayString();
                break;
            }
            if (attr == null) return null;

            var type = symbol.ContainingType;
            var m = new RpcMethod
            {
                TypeName = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                ShortName = type.Name + "." + symbol.Name,
                Name = symbol.Name,
                Location = symbol.Locations.FirstOrDefault(),
            };
            switch (kind)
            {
                case "Unity.Netcode.ServerRpcAttribute": m.SendTo = 2; m.RequireOwnership = true; break;      // SendTo.Server
                case "Unity.Netcode.ClientRpcAttribute": m.SendTo = 7; break;                                 // SendTo.ClientsAndHost
                default:
                    if (attr.ConstructorArguments.Length > 0 && attr.ConstructorArguments[0].Value is int st) m.SendTo = st;
                    break;
            }
            foreach (var na in attr.NamedArguments)
            {
                if (na.Key == "Delivery" && na.Value.Value is int d) m.Delivery = d;
                else if (na.Key == "RequireOwnership" && na.Value.Value is bool ro) m.RequireOwnership = ro;
            }

            var sig = new StringBuilder();
            sig.Append(type.ToDisplayString()).Append('.').Append(symbol.Name).Append('(');
            for (int i = 0; i < symbol.Parameters.Length; i++)
            {
                var p = symbol.Parameters[i];
                string pt = p.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                int pk = 0;
                switch (p.Type.ToDisplayString())
                {
                    case "Unity.Netcode.RpcParams": pk = 1; break;
                    case "Unity.Netcode.ServerRpcParams": pk = 2; break;
                    case "Unity.Netcode.ClientRpcParams": pk = 3; break;
                }
                m.Params.Add(new Param { Type = pt, Kind = pk });
                if (i > 0) sig.Append(',');
                sig.Append(p.Type.ToDisplayString());
                if (p.RefKind != RefKind.None) m.Problem ??= "ref/out/in parameters are not supported";
                if (!compilation.IsSymbolAccessibleWithin(p.Type, compilation.Assembly)) m.Problem ??= $"parameter type {p.Type.Name} is not accessible outside its class";
            }
            sig.Append(')');
            m.Key = sig.ToString();
            m.Id = Fnv(m.Key);

            if (!symbol.ReturnsVoid) m.Problem ??= "it must return void";
            if (symbol.IsStatic) m.Problem ??= "it must not be static";
            if (symbol.IsGenericMethod || type.IsGenericType) m.Problem ??= "generic RPCs are not supported";
            if (!compilation.IsSymbolAccessibleWithin(type, compilation.Assembly)) m.Problem ??= $"its class {type.Name} is not accessible outside its containing type";
            if (!DerivesFrom(type, "Unity.Netcode.NetworkBehaviour")) m.Problem ??= "its class is not a NetworkBehaviour";
            return m;
        }

        static uint Fnv(string s)
        {
            uint h = 2166136261;
            foreach (char c in s) { h ^= c; h *= 16777619; }
            return h;
        }

        static void Emit(SourceProductionContext spc, ImmutableArray<RpcMethod> declared, ImmutableArray<CallSite> calls)
        {
            var methods = new Dictionary<string, RpcMethod>();
            foreach (var m in declared) if (!methods.ContainsKey(m.Key)) methods[m.Key] = m;
            foreach (var c in calls) if (!methods.ContainsKey(c.Method.Key)) methods[c.Method.Key] = c.Method;
            if (methods.Count == 0) return;

            var sites = calls.GroupBy(c => c.Method.Key).ToDictionary(g => g.Key, g => g.Select(c => c.Attribute).Distinct().ToList());

            var sb = new StringBuilder();
            sb.AppendLine("// <auto-generated> Kettle RPC generator (src/Kettle.Net/Generators/RpcGenerator.cs) </auto-generated>");
            sb.AppendLine("#pragma warning disable");
            sb.AppendLine("namespace System.Runtime.CompilerServices");
            sb.AppendLine("{");
            sb.AppendLine("    [global::System.AttributeUsage(global::System.AttributeTargets.Method, AllowMultiple = true)]");
            sb.AppendLine("    internal sealed class InterceptsLocationAttribute : global::System.Attribute");
            sb.AppendLine("    {");
            sb.AppendLine("        public InterceptsLocationAttribute(int version, string data) { }");
            sb.AppendLine("    }");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("namespace Kettle.Generated");
            sb.AppendLine("{");
            sb.AppendLine("    internal static class KettleRpcs");
            sb.AppendLine("    {");
            const string RT = "global::Kettle.Compat.Net.RpcRuntime";

            var register = new StringBuilder();
            int index = 0;
            foreach (var m in methods.Values.OrderBy(x => x.Key, StringComparer.Ordinal))
            {
                if (m.Problem != null)
                {
                    spc.ReportDiagnostic(Diagnostic.Create(CannotIntercept, m.Location, m.ShortName, m.Problem));
                    continue;
                }
                int i = index++;
                var ps = m.Params;

                // accessor for the original body
                sb.Append("        [global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = \"").Append(m.Name).AppendLine("\")]");
                sb.Append("        static extern void Call").Append(i).Append('(').Append(m.TypeName).Append(" self");
                for (int k = 0; k < ps.Count; k++) sb.Append(", ").Append(ps[k].Type).Append(" p").Append(k);
                sb.AppendLine(");");
                sb.AppendLine();

                // interceptor for the call sites
                if (sites.TryGetValue(m.Key, out var attrs) && attrs.Count > 0)
                {
                    foreach (var a in attrs) sb.Append("        ").AppendLine(a);
                    sb.Append("        internal static void Send").Append(i).Append("(this ").Append(m.TypeName).Append(" self");
                    for (int k = 0; k < ps.Count; k++) sb.Append(", ").Append(ps[k].Type).Append(" p").Append(k);
                    sb.AppendLine(")");
                    sb.AppendLine("        {");
                    sb.Append("            var s = ").Append(RT).Append(".Begin(self, 0x").Append(m.Id.ToString("X8")).AppendLine("u);");
                    sb.AppendLine("            if (s.Send)");
                    sb.AppendLine("            {");
                    for (int k = 0; k < ps.Count; k++)
                        if (ps[k].Kind == 0) sb.Append("                ").Append(RT).Append(".Write(ref s, p").Append(k).AppendLine(");");
                    sb.Append("                ").Append(RT).AppendLine(".End(self, ref s);");
                    sb.AppendLine("            }");
                    sb.Append("            if (s.InvokeLocal) Call").Append(i).Append("(self");
                    for (int k = 0; k < ps.Count; k++) sb.Append(", p").Append(k);
                    sb.AppendLine(");");
                    sb.AppendLine("        }");
                    sb.AppendLine();
                }

                // receive handler
                sb.Append("        static void Receive").Append(i).AppendLine("(global::Unity.Netcode.NetworkBehaviour target, global::Unity.Netcode.FastBufferReader reader, global::Unity.Netcode.RpcParams rpcParams)");
                sb.AppendLine("        {");
                for (int k = 0; k < ps.Count; k++)
                {
                    sb.Append("            var p").Append(k).Append(" = ");
                    switch (ps[k].Kind)
                    {
                        case 0: sb.Append(RT).Append(".Read<").Append(ps[k].Type).Append(">(reader)"); break;
                        case 1: sb.Append("rpcParams"); break;
                        case 2: sb.Append("new global::Unity.Netcode.ServerRpcParams { Receive = new global::Unity.Netcode.ServerRpcReceiveParams { SenderClientId = rpcParams.Receive.SenderClientId } }"); break;
                        default: sb.Append("default(").Append(ps[k].Type).Append(")"); break;
                    }
                    sb.AppendLine(";");
                }
                sb.Append("            Call").Append(i).Append("((").Append(m.TypeName).Append(")target");
                for (int k = 0; k < ps.Count; k++) sb.Append(", p").Append(k);
                sb.AppendLine(");");
                sb.AppendLine("        }");
                sb.AppendLine();

                register.Append("            ").Append(RT).Append(".Register(typeof(").Append(m.TypeName).Append("), 0x").Append(m.Id.ToString("X8")).Append("u, \"")
                    .Append(m.ShortName).Append("\", (global::Unity.Netcode.SendTo)").Append(m.SendTo).Append(", (global::Unity.Netcode.RpcDelivery)").Append(m.Delivery)
                    .Append(", ").Append(m.RequireOwnership ? "true" : "false").Append(", Receive").Append(i).AppendLine(");");
            }

            sb.AppendLine("        [global::System.Runtime.CompilerServices.ModuleInitializer]");
            sb.AppendLine("        internal static void Register()");
            sb.AppendLine("        {");
            sb.Append(register);
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("}");
            spc.AddSource("KettleRpcs.g.cs", sb.ToString());
        }
    }
}
