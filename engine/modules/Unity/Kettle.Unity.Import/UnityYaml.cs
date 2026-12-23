using System.Globalization;
using System.Text;

namespace Kettle.Unity.Import;

/// <summary>A node of Unity's YAML: a mapping (keys in file order), a sequence or a scalar (kept as text).</summary>
public abstract class YNode
{
    public virtual YNode this[string key] => null;
    public virtual YNode this[int index] => null;
    public virtual int Count => 0;
    public virtual string Text => null;

    public float Float(float fallback = 0) => float.TryParse(Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && float.IsFinite(f) ? f : fallback;
    public long Long(long fallback = 0) => long.TryParse(Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? l : fallback;
    public int Int(int fallback = 0) => (int)Long(fallback);
    public bool Bool => Long() != 0;
}

public sealed class YMap : YNode
{
    public readonly List<KeyValuePair<string, YNode>> Items = new();
    public override YNode this[string key] { get { foreach (var kv in Items) if (kv.Key == key) return kv.Value; return null; } }
    public override int Count => Items.Count;
    public void Set(string key, YNode value)
    {
        for (int i = 0; i < Items.Count; i++) if (Items[i].Key == key) { Items[i] = new(key, value); return; }
        Items.Add(new(key, value));
    }
    public YMap Clone()
    {
        var m = new YMap();
        foreach (var kv in Items) m.Items.Add(new(kv.Key, YamlCopy.Of(kv.Value)));
        return m;
    }
}

public sealed class YSeq : YNode
{
    public readonly List<YNode> Items = new();
    public override YNode this[int index] => index >= 0 && index < Items.Count ? Items[index] : null;
    public override int Count => Items.Count;
}

public sealed class YScalar : YNode
{
    public readonly string Value;
    public YScalar(string value) { Value = value; }
    public override string Text => Value;
    public override string ToString() => Value;
}

static class YamlCopy
{
    public static YNode Of(YNode n) => n switch
    {
        YMap m => m.Clone(),
        YSeq s => Seq(s),
        _ => n,
    };
    static YSeq Seq(YSeq s) { var c = new YSeq(); foreach (var i in s.Items) c.Items.Add(Of(i)); return c; }
}

/// <summary>One object of a Unity file: <c>--- !u!&lt;classID&gt; &amp;&lt;fileID&gt;</c>, then its type and body.</summary>
public sealed class UnityObject
{
    public int ClassId;
    public long FileId;
    public string Type;
    public YMap Body;
    /// <summary>A stand-in for an object that lives in a prefab (the scene keeps only its ID).</summary>
    public bool Stripped;
    public override string ToString() => $"{Type} &{FileId}";
    public UnityObject Clone(long fileId) => new() { ClassId = ClassId, FileId = fileId, Type = Type, Body = Body.Clone(), Stripped = Stripped };
}

/// <summary>
/// Reads the YAML Unity writes for scenes, prefabs, materials and assets (text serialization). Only the subset Unity
/// uses: block mappings and sequences (a sequence's dashes sit at its key's indent), flow mappings and sequences on
/// one line, plain and quoted scalars (quoted ones may run over several lines). Tags other than the document's
/// <c>!u!</c> header aren't used inside bodies.
/// </summary>
public static class UnityYaml
{
    public static List<UnityObject> ReadFile(string path) => Read(File.ReadAllText(path), path);

    public static List<UnityObject> Read(string text, string source = "yaml")
    {
        var objects = new List<UnityObject>();
        var lines = text.Replace("\r\n", "\n").Split('\n');
        int conflict = Array.FindIndex(lines, l => l.StartsWith("<<<<<<< ", StringComparison.Ordinal));
        if (conflict >= 0) throw new FormatException($"{source}:{conflict + 1}: a merge conflict that was never resolved (Unity can't open it either)");
        int i = 0;
        while (i < lines.Length)
        {
            var line = lines[i];
            if (!line.StartsWith("--- ", StringComparison.Ordinal)) { i++; continue; }
            var o = Header(line, source, i + 1);
            i++;
            // the body: "TypeName:" then the mapping, until the next document
            int end = i;
            while (end < lines.Length && !lines[end].StartsWith("--- ", StringComparison.Ordinal)) end++;
            if (i < end)
            {
                var first = lines[i];
                o.Type = first.TrimEnd().TrimEnd(':');
                var parser = new Parser(lines, i + 1, end, source);
                o.Body = parser.Map(parser.NextIndent()) ?? new YMap();
            }
            else o.Body = new YMap();
            objects.Add(o);
            i = end;
        }
        return objects;
    }

    static UnityObject Header(string line, string source, int at)
    {
        // --- !u!1 &12345 [stripped]
        var o = new UnityObject();
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var p in parts)
        {
            if (p.StartsWith("!u!", StringComparison.Ordinal)) o.ClassId = int.Parse(p.AsSpan(3), CultureInfo.InvariantCulture);
            else if (p.StartsWith('&')) o.FileId = long.Parse(p.AsSpan(1), CultureInfo.InvariantCulture);
            else if (p == "stripped") o.Stripped = true;
        }
        if (o.ClassId == 0) throw new FormatException($"{source}:{at}: not a Unity object header: {line}");
        return o;
    }

    /// <summary>Parses one flow or plain value (used for prefab overrides' values, too).</summary>
    public static YNode Inline(string text)
    {
        int p = 0;
        return Flow(text, ref p, top: true);
    }

    sealed class Parser
    {
        readonly string[] lines; readonly int end; readonly string source;
        int at;
        public Parser(string[] lines, int start, int end, string source) { this.lines = lines; at = start; this.end = end; this.source = source; }

        static int Indent(string l) { int n = 0; while (n < l.Length && l[n] == ' ') n++; return n; }
        static bool Blank(string l) { foreach (var c in l) if (c != ' ' && c != '\t') return false; return true; }
        void SkipBlank() { while (at < end && Blank(lines[at])) at++; }
        public int NextIndent() { SkipBlank(); return at < end ? Indent(lines[at]) : -1; }
        bool IsDash(string l, int indent) => l.Length > indent && l[indent] == '-' && (l.Length == indent + 1 || l[indent + 1] == ' ');

        public YMap Map(int indent)
        {
            if (indent < 0) return null;
            var map = new YMap();
            while (true)
            {
                SkipBlank();
                if (at >= end) break;
                var l = lines[at];
                int ind = Indent(l);
                if (ind != indent || IsDash(l, ind)) break;
                at++;
                ParseEntry(map, l.AsSpan(ind).ToString(), indent);
            }
            return map;
        }

        // "key: value" or "key:" at this indent (value on the following lines)
        void ParseEntry(YMap map, string content, int indent)
        {
            int colon = KeyColon(content);
            if (colon < 0) throw new FormatException($"{source}:{at}: expected \"key: value\", got \"{content}\"");
            string key = content[..colon];
            if (key.Length > 1 && (key[0] == '\'' || key[0] == '"')) key = key[1..^1];
            string rest = colon + 1 < content.Length ? content[(colon + 1)..].Trim() : "";
            map.Items.Add(new(key, rest.Length > 0 ? Scalar(rest, indent) : Nested(indent)));
        }

        // the value of a "key:" with nothing after it: a deeper block, a sequence at the same indent, or empty
        YNode Nested(int indent)
        {
            int next = NextIndent();
            if (next < 0) return new YScalar("");
            var l = lines[at];
            if (next == indent && IsDash(l, next)) return Seq(next);
            if (next > indent) return IsDash(l, next) ? Seq(next) : Map(next);
            return new YScalar("");
        }

        YSeq Seq(int indent)
        {
            var seq = new YSeq();
            while (true)
            {
                SkipBlank();
                if (at >= end) break;
                var l = lines[at];
                int ind = Indent(l);
                if (ind != indent || !IsDash(l, ind)) break;
                at++;
                string item = ind + 2 <= l.Length ? l[(ind + 2)..].TrimEnd() : "";
                if (item.Length == 0)
                {
                    int next = NextIndent();
                    seq.Items.Add(next > indent ? (IsDash(lines[at], next) ? Seq(next) : Map(next)) : new YScalar(""));
                }
                else if (item[0] != '{' && item[0] != '[' && item[0] != '\'' && item[0] != '"' && KeyColon(item) >= 0)
                {
                    // "- key: value": a mapping whose first entry shares the dash's line; the rest sit two deeper
                    var map = new YMap();
                    ParseEntry(map, item, indent + 2);
                    var more = Map(indent + 2);
                    if (more != null) map.Items.AddRange(more.Items);
                    seq.Items.Add(map);
                }
                else seq.Items.Add(Scalar(item, indent));
            }
            return seq;
        }

        // a value after "key: " or "- ": flow, quoted (maybe over several lines) or plain (continuation lines deeper)
        YNode Scalar(string text, int indent)
        {
            char c = text[0];
            if (c == '{' || c == '[')
            {
                // a flow collection may wrap onto deeper lines
                while (!Balanced(text) && at < end && Indent(lines[at]) > indent) text += " " + lines[at++].Trim();
                int p = 0;
                return Flow(text, ref p, top: true);
            }
            if (c == '\'' || c == '"')
            {
                var sb = new StringBuilder(text);
                while (!Closed(sb.ToString(), c) && at < end)
                {
                    var next = lines[at++];
                    sb.Append(Blank(next) ? "\n" : (sb[^1] == '\n' ? "" : " ") + next.Trim());
                }
                return new YScalar(Unquote(sb.ToString()));
            }
            // plain scalar continued on deeper lines
            while (at < end && !Blank(lines[at]) && Indent(lines[at]) > indent && !lines[at].TrimStart().StartsWith("- ", StringComparison.Ordinal) && KeyColon(lines[at].TrimStart()) < 0)
                text += " " + lines[at++].Trim();
            return new YScalar(text);
        }

        static bool Balanced(string s)
        {
            int depth = 0; bool q = false; char qc = '\0';
            foreach (var ch in s)
            {
                if (q) { if (ch == qc) q = false; continue; }
                if (ch == '\'' || ch == '"') { q = true; qc = ch; }
                else if (ch == '{' || ch == '[') depth++;
                else if (ch == '}' || ch == ']') depth--;
            }
            return depth <= 0;
        }

        static bool Closed(string s, char q)
        {
            if (s.Length < 2) return false;
            if (q == '\'')
            {
                // '' is an escaped quote inside
                int i = 1;
                while (i < s.Length) { if (s[i] == '\'') { if (i + 1 < s.Length && s[i + 1] == '\'') { i += 2; continue; } return i == s.Length - 1 || s[(i + 1)..].Trim().Length == 0; } i++; }
                return false;
            }
            for (int i = 1; i < s.Length; i++) { if (s[i] == '\\') { i++; continue; } if (s[i] == '"') return true; }
            return false;
        }
    }

    // where "key:" ends: the first ':' followed by a space or the end, outside quotes and flow brackets
    static int KeyColon(string s)
    {
        if (s.Length == 0 || s[0] == '{' || s[0] == '[') return -1;
        bool q = false; char qc = '\0';
        for (int i = 0; i < s.Length; i++)
        {
            char ch = s[i];
            if (q) { if (ch == qc) q = false; continue; }
            if (i == 0 && (ch == '\'' || ch == '"')) { q = true; qc = ch; continue; }
            if (ch == ':' && (i + 1 == s.Length || s[i + 1] == ' ')) return i;
        }
        return -1;
    }

    static string Unquote(string s)
    {
        s = s.Trim();
        if (s.Length >= 2 && s[0] == '\'' && s[^1] == '\'') return s[1..^1].Replace("''", "'");
        if (s.Length >= 2 && s[0] == '"' && s[^1] == '"')
        {
            var sb = new StringBuilder();
            for (int i = 1; i < s.Length - 1; i++)
            {
                char c = s[i];
                if (c != '\\' || i + 1 >= s.Length - 1) { sb.Append(c); continue; }
                char e = s[++i];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 't': sb.Append('\t'); break;
                    case 'r': sb.Append('\r'); break;
                    case '0': sb.Append('\0'); break;
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case ' ': sb.Append(' '); break;
                    case 'u' when i + 4 < s.Length: sb.Append((char)Convert.ToInt32(s.Substring(i + 1, 4), 16)); i += 4; break;
                    case 'x' when i + 2 < s.Length: sb.Append((char)Convert.ToInt32(s.Substring(i + 1, 2), 16)); i += 2; break;
                    default: sb.Append(e); break;
                }
            }
            return sb.ToString();
        }
        return s;
    }

    static YNode Flow(string s, ref int p, bool top)
    {
        while (p < s.Length && s[p] == ' ') p++;
        if (p >= s.Length) return new YScalar("");
        char c = s[p];
        if (c == '{')
        {
            p++;
            var map = new YMap();
            while (true)
            {
                while (p < s.Length && (s[p] == ' ' || s[p] == ',')) p++;
                if (p >= s.Length) break;
                if (s[p] == '}') { p++; break; }
                int k = p;
                while (p < s.Length && s[p] != ':' && s[p] != ',' && s[p] != '}') p++;
                string key = s[k..p].Trim();
                YNode value = new YScalar("");
                if (p < s.Length && s[p] == ':') { p++; value = Flow(s, ref p, top: false); }
                map.Items.Add(new(key, value));
            }
            return map;
        }
        if (c == '[')
        {
            p++;
            var seq = new YSeq();
            while (true)
            {
                while (p < s.Length && (s[p] == ' ' || s[p] == ',')) p++;
                if (p >= s.Length) break;
                if (s[p] == ']') { p++; break; }
                int was = p;
                seq.Items.Add(Flow(s, ref p, top: false));
                if (p == was) throw new FormatException($"a list that closes with '{s[p]}': {s}");   // a damaged line: reading on would never end
            }
            return seq;
        }
        if (c == '\'' || c == '"')
        {
            int start = p++;
            while (p < s.Length)
            {
                if (s[p] == c) { if (c == '\'' && p + 1 < s.Length && s[p + 1] == '\'') { p += 2; continue; } p++; break; }
                if (c == '"' && s[p] == '\\') p++;
                p++;
            }
            return new YScalar(Unquote(s[start..Math.Min(p, s.Length)]));
        }
        if (top) { p = s.Length; return new YScalar(s.Trim()); }
        int from = p;
        while (p < s.Length && s[p] != ',' && s[p] != '}' && s[p] != ']') p++;
        return new YScalar(s[from..p].Trim());
    }
}
