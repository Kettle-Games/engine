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
        foreach (string script in Project.Scripts())
        {
            SyntaxNode root;
            try { root = CSharpSyntaxTree.ParseText(File.ReadAllText(Project.FullPath(script))).GetRoot(); }
            catch (IOException) { continue; }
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
