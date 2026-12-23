using System.Buffers.Binary;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Kettle;

namespace Kettle.Unity.Import;

// What a saved field is, read from the scripts' declarations (syntax only): Unity writes an array or list of a
// primitive type (int[], List<float>) as one hex string of the values' little-endian bytes, and only the declaration
// says which strings those are. A field's type also names the [Serializable] class its object holds, for nested ones.
public sealed partial class UnityConverter
{
    /// <summary>A declared field: the primitive keyword of a packed array's elements, or the type name of the object
    /// (or of each element) it holds.</summary>
    readonly record struct DeclaredField(string Packed, string Holds);

    Dictionary<string, Dictionary<string, DeclaredField>> declared;
    Dictionary<string, string> baseOf;
    Dictionary<string, Dictionary<string, string>> formerly;   // type → a [FormerlySerializedAs] old name → the field

    // Unity's own bases: their saved fields are the ones UnitySerializedFields lists
    static readonly HashSet<string> UnityRoots = new(StringComparer.Ordinal) { "MonoBehaviour", "ScriptableObject", "NetworkBehaviour", "StateMachineBehaviour" };

    /// <summary>The name a saved value of <paramref name="type"/> goes by now: itself, the field a
    /// [FormerlySerializedAs] gives it to, or null when it's no field of the script at all (a value an older version
    /// saved, which Unity ignores too). Kept as it is when the script's fields can't all be seen (a base class from a
    /// package, a backing field).</summary>
    string SavedName(string type, string key)
    {
        if (type == null || key.StartsWith('<')) return key;
        if (declared == null) IndexDeclarations();
        if (!declared.ContainsKey(type) || Declared(type, key) != null) return key;
        for (string t = type; t != null; t = baseOf.GetValueOrDefault(t))
            if (formerly.TryGetValue(t, out var renamed) && renamed.TryGetValue(key, out var now)) return now;
        for (int guard = 0; guard < 16; guard++)
        {
            string up = baseOf.GetValueOrDefault(type);
            if (up == null || UnityRoots.Contains(up)) return null;   // every class on the way is the project's: the field isn't there
            if (!declared.ContainsKey(up)) return key;
            type = up;
        }
        return key;
    }

    static readonly Dictionary<string, int> PrimitiveSize = new(StringComparer.Ordinal)
    {
        ["bool"] = 1, ["byte"] = 1, ["sbyte"] = 1, ["char"] = 2, ["short"] = 2, ["ushort"] = 2,
        ["int"] = 4, ["uint"] = 4, ["float"] = 4, ["long"] = 8, ["ulong"] = 8, ["double"] = 8,
    };

    /// <summary>The field <paramref name="field"/> of type <paramref name="type"/> (or of a base class), if declared.</summary>
    DeclaredField? Declared(string type, string field)
    {
        if (declared == null) IndexDeclarations();
        for (int guard = 0; type != null && guard < 16; guard++, type = baseOf.GetValueOrDefault(type))
            if (declared.TryGetValue(type, out var fields) && fields.TryGetValue(field, out var f)) return f;
        return null;
    }

    void IndexDeclarations()
    {
        declared = new(StringComparer.Ordinal);
        baseOf = new(StringComparer.Ordinal);
        formerly = new(StringComparer.Ordinal);
        foreach (string script in Project.Scripts())
        {
            SyntaxNode root;
            try { root = CSharpSyntaxTree.ParseText(File.ReadAllText(Project.FullPath(script))).GetRoot(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var t in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                string name = t.Identifier.Text;
                if (t.BaseList?.Types.FirstOrDefault()?.Type is { } b) baseOf.TryAdd(name, Simple(b));
                var fields = declared.TryGetValue(name, out var have) ? have : declared[name] = new(StringComparer.Ordinal);
                foreach (var f in t.Members.OfType<FieldDeclarationSyntax>())
                {
                    if (f.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword) || m.IsKind(SyntaxKind.ConstKeyword))) continue;
                    var info = Describe(f.Declaration.Type);
                    foreach (var v in f.Declaration.Variables) fields.TryAdd(v.Identifier.Text, info);
                    foreach (var a in f.AttributeLists.SelectMany(l => l.Attributes))
                        if (Simple(a.Name) is "FormerlySerializedAs" or "FormerlySerializedAsAttribute"
                            && a.ArgumentList?.Arguments.FirstOrDefault()?.Expression is LiteralExpressionSyntax { Token.Value: string old }
                            && f.Declaration.Variables.Count == 1)
                            (formerly.TryGetValue(name, out var r) ? r : formerly[name] = new(StringComparer.Ordinal)).TryAdd(old, f.Declaration.Variables[0].Identifier.Text);
                }
            }
        }
    }

    static DeclaredField Describe(TypeSyntax type)
    {
        TypeSyntax element = type switch
        {
            ArrayTypeSyntax a when a.RankSpecifiers.Count == 1 => a.ElementType,
            GenericNameSyntax { Identifier.Text: "List", TypeArgumentList.Arguments.Count: 1 } g => g.TypeArgumentList.Arguments[0],
            QualifiedNameSyntax { Right: GenericNameSyntax { Identifier.Text: "List", TypeArgumentList.Arguments.Count: 1 } g } => g.TypeArgumentList.Arguments[0],
            _ => null,
        };
        if (element is PredefinedTypeSyntax p && PrimitiveSize.ContainsKey(p.Keyword.Text)) return new(p.Keyword.Text, null);
        return new(null, Simple(element ?? type));
    }

    static string Simple(TypeSyntax t) => t switch
    {
        QualifiedNameSyntax q => Simple(q.Right),
        GenericNameSyntax g => g.Identifier.Text,
        SimpleNameSyntax s => s.Identifier.Text,
        NullableTypeSyntax n => Simple(n.ElementType),
        _ => t.ToString(),
    };

    /// <summary>A field of <paramref name="type"/> as Kettle data, decoding a packed array where its declaration says so.</summary>
    /// <summary>A script's saved values as Kettle fields: renamed by [FormerlySerializedAs], and those that are no
    /// field of the script left out (counted in the report).</summary>
    List<KeyValuePair<string, Value>> SavedFields(Context cx, string type, YMap saved, int depth = 0)
    {
        var fields = new List<KeyValuePair<string, Value>>();
        foreach (var kv in saved.Items)
        {
            if (depth == 0 && UnitySerializedFields.Contains(kv.Key)) continue;
            string name = SavedName(type, kv.Key);
            if (name == null) { Report.Skip("saved value", $"{type}.{kv.Key}: no field of the script any more (an older version's; Unity ignores it too)"); continue; }
            if (name != kv.Key && saved[name] != null) continue;   // saved under both names: the new one wins, as in Unity
            if (name != kv.Key) Report.Count("saved value renamed by [FormerlySerializedAs]");
            fields.Add(new(name, TypedField(cx, type, name, kv.Value, depth)));
        }
        return fields;
    }

    Value TypedField(Context cx, string type, string field, YNode n, int depth = 0)
    {
        var d = type == null ? null : Declared(type, field);
        if (d is { Packed: { } keyword } && n is YScalar s && Unpack(s.Value ?? "", keyword) is { } values) return values;
        return FieldValue(cx, n, depth, d?.Holds);
    }

    static Value Unpack(string hex, string keyword)
    {
        int size = PrimitiveSize[keyword];
        if (hex.Length % (size * 2) != 0) return null;
        byte[] bytes;
        try { bytes = System.Convert.FromHexString(hex); }
        catch (FormatException) { return null; }
        var items = new Value[bytes.Length / size];
        for (int i = 0; i < items.Length; i++)
        {
            var b = bytes.AsSpan(i * size, size);
            items[i] = keyword switch
            {
                "bool" => Value.Of(b[0] != 0),
                "byte" => Value.Of(b[0]),
                "sbyte" => Value.Of((sbyte)b[0]),
                "char" => Value.Of(((char)BinaryPrimitives.ReadUInt16LittleEndian(b)).ToString()),
                "short" => Value.Of(BinaryPrimitives.ReadInt16LittleEndian(b)),
                "ushort" => Value.Of(BinaryPrimitives.ReadUInt16LittleEndian(b)),
                "int" => Value.Of(BinaryPrimitives.ReadInt32LittleEndian(b)),
                "uint" => Value.Number(BinaryPrimitives.ReadUInt32LittleEndian(b).ToString(CultureInfo.InvariantCulture)),
                "long" => Value.Number(BinaryPrimitives.ReadInt64LittleEndian(b).ToString(CultureInfo.InvariantCulture)),
                "ulong" => Value.Number(BinaryPrimitives.ReadUInt64LittleEndian(b).ToString(CultureInfo.InvariantCulture)),
                "float" => Value.Number(BinaryPrimitives.ReadSingleLittleEndian(b).ToString("R", CultureInfo.InvariantCulture)),
                _ => Value.Number(BinaryPrimitives.ReadDoubleLittleEndian(b).ToString("R", CultureInfo.InvariantCulture)),
            };
        }
        return Value.Array(items);
    }
}
