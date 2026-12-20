using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace Kettle;

public enum ValueKind : byte { Null, Bool, Number, String, Array, Object }

/// <summary>
/// An authored value, shaped like JSON: null, bool, number, string, array or object (ordered members). Immutable and
/// compared by content. Its meaning comes from the field it is bound to: <c>[x, y, z]</c> is a vector, <c>"#7DB35A"</c>
/// a colour, <c>{"$ref": "&lt;id&gt;", "path": "World/Oak"}</c> an object reference. Numbers keep their exact text, so a
/// value read and written again never changes (<c>0.50</c> stays <c>0.50</c>).
/// </summary>
public sealed class Value : IEquatable<Value>
{
    public readonly ValueKind Kind;
    readonly bool b;
    readonly double n;
    readonly string s;              // string value, or the number's text when it isn't the shortest (null: it is)
    readonly Value[] items;         // array items, or object member values
    readonly string[] keys;         // object member names

    Value(ValueKind k, bool b = false, double n = 0, string s = null, Value[] items = null, string[] keys = null)
    { Kind = k; this.b = b; this.n = n; this.s = s; this.items = items; this.keys = keys; }

    public static readonly Value Null = new(ValueKind.Null);
    public static readonly Value True = new(ValueKind.Bool, b: true);
    public static readonly Value False = new(ValueKind.Bool, b: false);
    public static Value Of(bool v) => v ? True : False;
    public static Value Of(double v)
    {
        if (double.IsNaN(v) || double.IsInfinity(v)) throw new ArgumentException("numbers must be finite");
        return new(ValueKind.Number, n: v);
    }
    public static Value Of(string v) => v == null ? Null : new(ValueKind.String, s: v);
    public static Value Number(string text) => new(ValueKind.Number, n: double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture), s: text);
    public static Value Array(params Value[] items) => new(ValueKind.Array, items: items ?? System.Array.Empty<Value>());
    public static Value Array(IEnumerable<Value> items) => new(ValueKind.Array, items: items.ToArray());
    public static Value Object(IReadOnlyList<KeyValuePair<string, Value>> members)
        => new(ValueKind.Object, keys: members.Select(m => m.Key).ToArray(), items: members.Select(m => m.Value).ToArray());
    public static Value Object(params (string key, Value value)[] members)
        => new(ValueKind.Object, keys: members.Select(m => m.key).ToArray(), items: members.Select(m => m.value).ToArray());
    public static Value Vector(params double[] v) => Array(v.Select(Of).ToArray());
    public static Value Of(Vector3 v) => Vector(v.X, v.Y, v.Z);
    public static Value Ref(ObjectId id, string path) => path == null
        ? Object(("$ref", Of(id.ToString())))
        : Object(("$ref", Of(id.ToString())), ("path", Of(path)));

    public bool IsNull => Kind == ValueKind.Null;
    public bool AsBool => Kind == ValueKind.Bool ? b : throw Wrong("a bool");
    public double AsNumber => Kind == ValueKind.Number ? n : throw Wrong("a number");
    public string AsString => Kind == ValueKind.String ? s : throw Wrong("a string");
    public string NumberText => Kind == ValueKind.Number ? s ?? FormatNumber(n) : throw Wrong("a number");
    public int Count => Kind is ValueKind.Array or ValueKind.Object ? items.Length : 0;
    public Value this[int i] => Kind is ValueKind.Array or ValueKind.Object ? items[i] : throw Wrong("an array");
    public string KeyAt(int i) => Kind == ValueKind.Object ? keys[i] : throw Wrong("an object");

    public Value Get(string key)
    {
        if (Kind != ValueKind.Object) return null;
        for (int i = 0; i < keys.Length; i++) if (keys[i] == key) return items[i];
        return null;
    }

    public IEnumerable<Value> Items => Kind == ValueKind.Array ? items : System.Array.Empty<Value>();
    public IEnumerable<KeyValuePair<string, Value>> Members
    {
        get { if (Kind == ValueKind.Object) for (int i = 0; i < keys.Length; i++) yield return new(keys[i], items[i]); }
    }

    /// <summary>An object reference: <c>{"$ref": id, "path": …}</c>.</summary>
    public bool IsRef => Kind == ValueKind.Object && keys.Length >= 1 && keys[0] == "$ref";
    public ObjectId RefId => IsRef && ObjectId.TryParse(items[0].s, out var id) ? id : ObjectId.None;
    public string RefPath => IsRef ? Get("path")?.s : null;

    /// <summary>A file reference: <c>{"$asset": id, "path": …}</c> (the ID from the project's file index).</summary>
    public bool IsAsset => Kind == ValueKind.Object && keys.Length >= 1 && keys[0] == "$asset";
    public ObjectId AssetId => IsAsset && ObjectId.TryParse(items[0].s, out var id) ? id : ObjectId.None;
    public string AssetPath => IsAsset ? Get("path")?.s : null;
    public static Value Asset(ObjectId id, string path) => Object(("$asset", Of(id.ToString())), ("path", Of(path)));

    public bool TryVector3(out Vector3 v)
    {
        v = default;
        if (Kind != ValueKind.Array || items.Length != 3) return false;
        foreach (var x in items) if (x.Kind != ValueKind.Number) return false;
        v = new Vector3((float)items[0].n, (float)items[1].n, (float)items[2].n);
        return true;
    }

    InvalidOperationException Wrong(string what) => new($"{ToJson()} is not {what}");

    /// <summary>Shortest text that reads back to the same number; a value that fits a float is written as the float
    /// (0.1f is "0.1", not "0.10000000149011612").</summary>
    public static string FormatNumber(double d)
    {
        if (double.IsNaN(d) || double.IsInfinity(d)) throw new ArgumentException("numbers must be finite");
        Span<char> text = stackalloc char[32];
        return new string(text[..FormatNumber(d, text)]);
    }

    /// <summary><see cref="FormatNumber(double)"/> into <paramref name="text"/> (32 chars hold any), without allocating.</summary>
    static int FormatNumber(double d, Span<char> text)
    {
        int n;
        if (d == Math.Floor(d) && Math.Abs(d) < 1e15) ((long)d).TryFormat(text, out n, default, CultureInfo.InvariantCulture);
        else if ((double)(float)d == d) ((float)d).TryFormat(text, out n, "R", CultureInfo.InvariantCulture);
        else d.TryFormat(text, out n, "R", CultureInfo.InvariantCulture);
        return n;
    }

    // ---- JSON ----

    public static Value FromJson(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Null => Null,
        JsonValueKind.True => True,
        JsonValueKind.False => False,
        JsonValueKind.Number => Number(e.GetRawText()),
        JsonValueKind.String => Of(e.GetString()),
        JsonValueKind.Array => Array(e.EnumerateArray().Select(FromJson).ToArray()),
        JsonValueKind.Object => Object(e.EnumerateObject().Select(p => new KeyValuePair<string, Value>(p.Name, FromJson(p.Value))).ToList()),
        _ => throw new FormatException("unexpected JSON " + e.ValueKind),
    };

    public static Value ParseJson(string json) => ParseUtf8(Encoding.UTF8.GetBytes(json));

    /// <summary>A UTF-8 JSON document (comments skipped, a byte-order mark allowed) read straight into values, without
    /// a JsonDocument in between. Member names and short strings repeat a great deal in a scene ("$type",
    /// "Transform", "0"), so each is made once per document and shared.</summary>
    public static Value ParseUtf8(ReadOnlySpan<byte> json)
    {
        if (json.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) json = json[3..];
        var r = new Utf8JsonReader(json, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip });
        if (!r.Read()) throw new JsonException("an empty document");
        var parser = new Utf8Parser();
        var v = parser.Read(ref r, 0);
        if (r.Read()) throw new JsonException($"more after the document's value (at byte {r.TokenStartIndex})");
        return v;
    }

    sealed class Utf8Parser
    {
        // names, and short strings and numbers as whole values (values are immutable, so equal ones can be one)
        readonly HashSet<string> pool = new(StringComparer.Ordinal);
        readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> lookup;
        readonly Dictionary<string, Value> strings = new(StringComparer.Ordinal);
        readonly Dictionary<string, Value>.AlternateLookup<ReadOnlySpan<char>> stringLookup;
        readonly Dictionary<double, Value> numbers = new();   // numbers written in their shortest form, by value
        readonly Dictionary<string, Value> texts = new(StringComparer.Ordinal);   // and the others ("0.50"), by their text
        readonly Dictionary<string, Value>.AlternateLookup<ReadOnlySpan<char>> textLookup;
        readonly List<List<Value>> values = new();     // a scratch list per depth
        readonly List<List<string>> names = new();
        readonly List<string[]> lastNames = new();     // per depth, the names of the last object: a list of objects shares them
        const int Short = 32, Most = 65536, MostNumbers = 4096;

        public Utf8Parser()
        {
            lookup = pool.GetAlternateLookup<ReadOnlySpan<char>>();
            stringLookup = strings.GetAlternateLookup<ReadOnlySpan<char>>();
            textLookup = texts.GetAlternateLookup<ReadOnlySpan<char>>();
        }

        string Text(ReadOnlySpan<byte> utf8)
        {
            if (utf8.Length > Short) return Encoding.UTF8.GetString(utf8);
            Span<char> chars = stackalloc char[Short];
            int n = Encoding.UTF8.GetChars(utf8, chars);
            if (lookup.TryGetValue(chars[..n], out var known)) return known;
            var made = new string(chars[..n]);
            if (pool.Count < Most) pool.Add(made);
            return made;
        }

        string Text(ref Utf8JsonReader r) => r.ValueIsEscaped ? r.GetString() : Text(r.ValueSpan);

        Value String(ref Utf8JsonReader r)
        {
            if (r.ValueIsEscaped || r.ValueSpan.Length > Short) return new(ValueKind.String, s: r.GetString());
            Span<char> chars = stackalloc char[Short];
            int n = Encoding.UTF8.GetChars(r.ValueSpan, chars);
            if (stringLookup.TryGetValue(chars[..n], out var known)) return known;
            var v = new Value(ValueKind.String, s: new string(chars[..n]));
            if (strings.Count < Most) strings[v.s] = v;
            return v;
        }

        // A number keeps its text only when that isn't the shortest that reads back the same ("0.50", "1e3"): most
        // are, and making a string for each of a scene's 150k numbers was a fifth of reading it.
        Value Number(ReadOnlySpan<byte> utf8)
        {
            double d = double.Parse(utf8, NumberStyles.Float, CultureInfo.InvariantCulture);
            Span<char> shortest = stackalloc char[32];
            int n = FormatNumber(d, shortest);
            bool same = n == utf8.Length;
            for (int i = 0; same && i < n; i++) same = shortest[i] == utf8[i];
            if (!same)
            {
                if (utf8.Length > Short) return new(ValueKind.Number, n: d, s: Encoding.UTF8.GetString(utf8));
                Span<char> chars = stackalloc char[Short];
                int c = Encoding.UTF8.GetChars(utf8, chars);
                if (textLookup.TryGetValue(chars[..c], out var same1)) return same1;
                var odd = new Value(ValueKind.Number, n: d, s: new string(chars[..c]));
                if (texts.Count < MostNumbers) texts[odd.s] = odd;
                return odd;
            }
            if (numbers.TryGetValue(d, out var known)) return known;
            var v = new Value(ValueKind.Number, n: d);
            if (numbers.Count < MostNumbers) numbers[d] = v;
            return v;
        }

        public Value Read(ref Utf8JsonReader r, int depth)
        {
            switch (r.TokenType)
            {
                case JsonTokenType.Null: return Null;
                case JsonTokenType.True: return True;
                case JsonTokenType.False: return False;
                case JsonTokenType.Number: return Number(r.ValueSpan);
                case JsonTokenType.String: return String(ref r);
                case JsonTokenType.StartArray:
                {
                    var list = Scratch(values, depth);
                    while (r.Read() && r.TokenType != JsonTokenType.EndArray) list.Add(Read(ref r, depth + 1));
                    var items = list.Count == 0 ? System.Array.Empty<Value>() : list.ToArray();
                    list.Clear();
                    return new(ValueKind.Array, items: items);
                }
                case JsonTokenType.StartObject:
                {
                    var list = Scratch(values, depth);
                    var keys = Scratch(names, depth);
                    while (r.Read() && r.TokenType != JsonTokenType.EndObject)
                    {
                        keys.Add(Text(ref r));
                        r.Read();
                        list.Add(Read(ref r, depth + 1));
                    }
                    while (lastNames.Count <= depth) lastNames.Add(null);
                    var shared = lastNames[depth];
                    if (!SameNames(shared, keys)) lastNames[depth] = shared = keys.ToArray();
                    var v = new Value(ValueKind.Object, keys: shared, items: list.ToArray());
                    list.Clear(); keys.Clear();
                    return v;
                }
                default: throw new JsonException("unexpected JSON " + r.TokenType);
            }
        }

        // names are pooled strings, so the same name is the same string
        static bool SameNames(string[] a, List<string> b)
        {
            if (a == null || a.Length != b.Count) return false;
            for (int i = 0; i < a.Length; i++) if (!ReferenceEquals(a[i], b[i])) return false;
            return true;
        }

        static List<T> Scratch<T>(List<List<T>> lists, int depth)
        {
            while (lists.Count <= depth) lists.Add(new List<T>());
            return lists[depth];
        }
    }

    /// <summary>Compact JSON on one line, with a space after ':' and ',' (the scene files' style).</summary>
    public string ToJson() { var sb = new StringBuilder(); WriteJson(sb); return sb.ToString(); }

    public void WriteJson(StringBuilder sb)
    {
        switch (Kind)
        {
            case ValueKind.Null: sb.Append("null"); break;
            case ValueKind.Bool: sb.Append(b ? "true" : "false"); break;
            case ValueKind.Number:
                if (s != null) sb.Append(s);
                else { Span<char> text = stackalloc char[32]; sb.Append(text[..FormatNumber(n, text)]); }
                break;
            case ValueKind.String: WriteString(sb, s); break;
            case ValueKind.Array:
                sb.Append('[');
                for (int i = 0; i < items.Length; i++) { if (i > 0) sb.Append(", "); items[i].WriteJson(sb); }
                sb.Append(']');
                break;
            case ValueKind.Object:
                sb.Append('{');
                for (int i = 0; i < items.Length; i++) { if (i > 0) sb.Append(", "); WriteString(sb, keys[i]); sb.Append(": "); items[i].WriteJson(sb); }
                sb.Append('}');
                break;
        }
    }

    public static void WriteString(StringBuilder sb, string str)
    {
        sb.Append('"');
        foreach (char c in str)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
    }

    public override string ToString() => ToJson();

    // ---- equality: by content; numbers by value (0.50 equals 0.5) ----

    public bool Equals(Value o)
    {
        if (ReferenceEquals(this, o)) return true;
        if (o is null || o.Kind != Kind) return false;
        switch (Kind)
        {
            case ValueKind.Null: return true;
            case ValueKind.Bool: return b == o.b;
            case ValueKind.Number: return n == o.n;
            case ValueKind.String: return s == o.s;
            case ValueKind.Array:
                if (items.Length != o.items.Length) return false;
                for (int i = 0; i < items.Length; i++) if (!items[i].Equals(o.items[i])) return false;
                return true;
            default:
                if (items.Length != o.items.Length) return false;
                for (int i = 0; i < items.Length; i++) if (keys[i] != o.keys[i] || !items[i].Equals(o.items[i])) return false;
                return true;
        }
    }

    public override bool Equals(object o) => o is Value v && Equals(v);
    public override int GetHashCode() => Kind switch
    {
        ValueKind.Number => n.GetHashCode(),
        ValueKind.String => s.GetHashCode(),
        ValueKind.Bool => b ? 1 : 2,
        ValueKind.Array or ValueKind.Object => HashCode.Combine(Kind, items.Length, items.Length > 0 ? items[0].GetHashCode() : 0),
        _ => 0,
    };
    public static bool Same(Value a, Value b) => a is null ? b is null : a.Equals(b);
}
