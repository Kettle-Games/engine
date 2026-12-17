using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Kettle.Serialization
{
    public sealed class UnityYamlException : Exception
    {
        public readonly int Line;
        public UnityYamlException(string message, string path, int line)
            : base($"{path ?? "<yaml>"}({line}): {message}") { Line = line; }
    }

    /// <summary>
    /// Reads Unity's Force-Text YAML dialect: <c>%YAML</c>/<c>%TAG</c> directives, <c>--- !u!cls &amp;id [stripped]</c>
    /// documents, block mappings and sequences (including Unity's sequences at the parent key's indent),
    /// flow mappings / sequences, plain / single / double quoted scalars (multi-line too).
    /// Also formats values the way Unity writes them.
    /// </summary>
    public static class UnityYaml
    {
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, false);

        public static UnityYamlFile Parse(byte[] bytes, string path = null)
        {
            bool bom = HasBom(bytes);
            int skip = bom ? 3 : 0;
            return Parse(Utf8.GetString(bytes, skip, bytes.Length - skip), path, bom);
        }

        public static UnityYamlFile Parse(string text, string path = null, bool hasBom = false)
        {
            var file = new UnityYamlFile(text, path, hasBom);
            new Parser(text, path).ParseFile(file);
            return file;
        }

        /// <summary>True if the bytes start (after an optional BOM) with a <c>%YAML</c> directive.</summary>
        public static bool HasYamlHeader(ReadOnlySpan<byte> head)
        {
            if (head.Length >= 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF) head = head.Slice(3);
            return head.StartsWith("%YAML"u8);
        }

        static bool HasBom(byte[] b) => b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF;

        internal static byte[] Encode(string text, bool bom)
        {
            int count = Utf8.GetByteCount(text);
            var bytes = new byte[count + (bom ? 3 : 0)];
            if (bom) { bytes[0] = 0xEF; bytes[1] = 0xBB; bytes[2] = 0xBF; }
            Utf8.GetBytes(text, 0, text.Length, bytes, bom ? 3 : 0);
            return bytes;
        }

        // ------------------------------------------------------------------ scalar decoding

        /// <summary>Decodes a scalar's source text: strips quotes, resolves escapes, folds line breaks.</summary>
        public static string DecodeScalar(ReadOnlySpan<char> raw, ScalarStyle style)
        {
            if (style == ScalarStyle.Plain)
                return raw.IndexOfAny('\n', '\r') < 0 ? new string(raw) : Fold(raw, false, false);
            if (raw.Length < 2) return "";
            var inner = raw.Slice(1, raw.Length - 2);
            if (style == ScalarStyle.SingleQuoted && inner.IndexOfAny('\'', '\n', '\r') < 0) return new string(inner);
            if (style == ScalarStyle.DoubleQuoted && inner.IndexOfAny('\\', '\n', '\r') < 0) return new string(inner);
            return Fold(inner, style == ScalarStyle.SingleQuoted, style == ScalarStyle.DoubleQuoted);
        }

        static string Fold(ReadOnlySpan<char> t, bool single, bool dbl)
        {
            var sb = new StringBuilder(t.Length);
            int i = 0;
            while (i < t.Length)
            {
                char c = t[i];
                if (c == '\r' || c == '\n')
                {
                    while (sb.Length > 0 && (sb[^1] == ' ' || sb[^1] == '\t')) sb.Length--;
                    i = SkipBreak(t, i);
                    int empties = 0;
                    while (true)
                    {
                        while (i < t.Length && (t[i] == ' ' || t[i] == '\t')) i++;
                        if (i < t.Length && (t[i] == '\r' || t[i] == '\n')) { i = SkipBreak(t, i); empties++; }
                        else break;
                    }
                    if (empties > 0) sb.Append('\n', empties); else sb.Append(' ');
                    continue;
                }
                if (single && c == '\'' && i + 1 < t.Length && t[i + 1] == '\'') { sb.Append('\''); i += 2; continue; }
                if (dbl && c == '\\' && i + 1 < t.Length)
                {
                    char e = t[i + 1];
                    i += 2;
                    switch (e)
                    {
                        case '\r':
                        case '\n':
                            i = SkipBreak(t, i - 1);
                            while (i < t.Length && (t[i] == ' ' || t[i] == '\t')) i++;
                            break;
                        case 'n': sb.Append('\n'); break;
                        case 't': case '\t': sb.Append('\t'); break;
                        case 'r': sb.Append('\r'); break;
                        case '0': sb.Append('\0'); break;
                        case 'a': sb.Append('\a'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'e': sb.Append((char)0x1B); break;
                        case 'f': sb.Append('\f'); break;
                        case 'v': sb.Append('\v'); break;
                        case 'N': sb.Append((char)0x0085); break;
                        case '_': sb.Append((char)0x00A0); break;
                        case 'L': sb.Append((char)0x2028); break;
                        case 'P': sb.Append((char)0x2029); break;
                        case 'x': i = AppendHex(sb, t, i, 2); break;
                        case 'u': i = AppendHex(sb, t, i, 4); break;
                        case 'U': i = AppendHex(sb, t, i, 8); break;
                        default: sb.Append(e); break; // \\ \" \/ \space
                    }
                    continue;
                }
                sb.Append(c);
                i++;
            }
            return sb.ToString();
        }

        static int SkipBreak(ReadOnlySpan<char> t, int i)
        {
            if (t[i] == '\r') i++;
            if (i < t.Length && t[i] == '\n') i++;
            return i;
        }

        static int AppendHex(StringBuilder sb, ReadOnlySpan<char> t, int i, int digits)
        {
            if (i + digits > t.Length || !int.TryParse(t.Slice(i, digits), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int cp))
                return i;
            sb.Append(char.ConvertFromUtf32(cp));
            return i + digits;
        }

        // ------------------------------------------------------------------ formatting (Unity style)

        /// <summary>
        /// Formats a float the way Unity writes it: the shortest text that round-trips, in plain decimal
        /// notation (<c>0.5</c>, <c>1</c>, <c>-0</c>, <c>-0.00000004371139</c>), switching to exponent
        /// notation for tiny/huge values (<c>6.1446057e-15</c>).
        /// </summary>
        public static string FormatFloat(float v)
        {
            if (float.IsNaN(v)) return "NaN";
            if (float.IsPositiveInfinity(v)) return "Infinity";
            if (float.IsNegativeInfinity(v)) return "-Infinity";
            if (v == 0) return BitConverter.SingleToInt32Bits(v) < 0 ? "-0" : "0";
            return FormatShortest(v.ToString("R", CultureInfo.InvariantCulture));
        }

        public static string FormatDouble(double v)
        {
            if (double.IsNaN(v)) return "NaN";
            if (double.IsPositiveInfinity(v)) return "Infinity";
            if (double.IsNegativeInfinity(v)) return "-Infinity";
            if (v == 0) return BitConverter.DoubleToInt64Bits(v) < 0 ? "-0" : "0";
            return FormatShortest(v.ToString("R", CultureInfo.InvariantCulture));
        }

        // Smallest / largest decimal exponent written in plain notation. Bards' files show plain text
        // down to 2.19e-9 and exponents from 2.8e-14; the exact switch point between is a guess.
        const int MinPlainExponent = -10;
        const int MaxPlainExponent = 15;

        // Rewrites .NET's shortest round-trip text ("1.5", "1E-05", "-1.2345E+20") in Unity's notation.
        static string FormatShortest(string r)
        {
            bool neg = r[0] == '-';
            int i = neg ? 1 : 0;
            int ePos = r.IndexOf('E');
            string mant = ePos < 0 ? r.Substring(i) : r.Substring(i, ePos - i);
            int exp = ePos < 0 ? 0 : int.Parse(r.AsSpan(ePos + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            int dot = mant.IndexOf('.');
            string digits = dot < 0 ? mant : mant.Remove(dot, 1);
            int point = (dot < 0 ? mant.Length : dot) + exp; // decimal point position within digits
            int lead = 0;
            while (lead < digits.Length - 1 && digits[lead] == '0') { lead++; point--; }
            digits = digits.Substring(lead).TrimEnd('0');
            if (digits.Length == 0) return neg ? "-0" : "0";
            int sciExp = point - 1;

            var sb = new StringBuilder(24);
            if (neg) sb.Append('-');
            if (sciExp < MinPlainExponent || sciExp > MaxPlainExponent)
            {
                sb.Append(digits[0]);
                if (digits.Length > 1) sb.Append('.').Append(digits, 1, digits.Length - 1);
                sb.Append('e').Append(sciExp < 0 ? '-' : '+');
                int a = Math.Abs(sciExp);
                if (a < 10) sb.Append('0');
                sb.Append(a.ToString(CultureInfo.InvariantCulture));
            }
            else if (point <= 0)
                sb.Append("0.").Append('0', -point).Append(digits);
            else if (point >= digits.Length)
                sb.Append(digits).Append('0', point - digits.Length);
            else
                sb.Append(digits, 0, point).Append('.').Append(digits, point, digits.Length - point);
            return sb.ToString();
        }

        public static string FormatInt(long v) => v.ToString(CultureInfo.InvariantCulture);
        public static string FormatBool(bool v) => v ? "1" : "0";

        /// <summary>
        /// Writes a string as a YAML scalar the way Unity does: plain when safe, single-quoted when it
        /// holds YAML punctuation, double-quoted with escapes for non-ASCII or control characters.
        /// <paramref name="indent"/> is the column of continuation lines for multi-line strings.
        /// </summary>
        public static string FormatString(string s, int indent = 2, string newLine = "\n")
        {
            if (string.IsNullOrEmpty(s)) return "";
            bool needsDouble = false, needsQuote = false;
            foreach (char c in s)
            {
                if (c == '\n') continue;
                if (c < 0x20 || c > 0x7E) { needsDouble = true; break; }
            }
            if (!needsDouble)
            {
                char f = s[0];
                bool indicator = ",[]{}#&*!|>'\"%@`".IndexOf(f) >= 0
                                 || ("-?:".IndexOf(f) >= 0 && (s.Length == 1 || s[1] == ' '));
                // Unity leaves ',', '{', quotes and even " #" inside plain text, but quotes "[" / "]" and ": "
                needsQuote = indicator || s[0] == ' ' || s[^1] == ' ' || s.Contains(": ") || s[^1] == ':'
                             || s.AsSpan().IndexOfAny('[', ']') >= 0 || s.Contains('\n');
                if (s.Contains('\n'))
                {
                    // multi-line single quotes fold one break per empty line; leading/trailing spaces on
                    // lines would be lost, so use double quotes then
                    foreach (var line in s.Split('\n'))
                        if (line.Length > 0 && (line[0] == ' ' || line[^1] == ' ')) { needsDouble = true; break; }
                }
            }
            if (!needsDouble && !needsQuote) return s;
            if (!needsDouble)
            {
                string body = s.Replace("'", "''");
                if (body.Contains('\n'))
                    body = body.Replace("\n", newLine + newLine + new string(' ', indent));
                return "'" + body + "'";
            }
            var sb = new StringBuilder(s.Length + 8).Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\r': sb.Append("\\r"); break;
                    default:
                        if (c < 0x20 || c > 0x7E) sb.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }

        // ------------------------------------------------------------------ the parser

        sealed class Parser
        {
            readonly string s;
            readonly string path;
            readonly int n;
            int pos; // always the start of a line between parse calls
            readonly Dictionary<string, string> keys = new Dictionary<string, string>();
            readonly Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> keyLookup;
            // children of the collections being parsed; each collection copies its slice out when done
            YamlNode.Entry[] stack = new YamlNode.Entry[64];
            int top;

            void Push(string key, YamlNode node, int keyStart)
            {
                if (top == stack.Length) Array.Resize(ref stack, top * 2);
                stack[top++] = new YamlNode.Entry { Key = key, Node = node, KeyStart = keyStart };
            }

            void PopInto(YamlNode parent, int from)
            {
                if (top == from) return;
                var e = new YamlNode.Entry[top - from];
                Array.Copy(stack, from, e, 0, e.Length);
                Array.Clear(stack, from, e.Length);
                top = from;
                parent.SetEntries(e);
            }

            public Parser(string text, string path)
            {
                s = text;
                this.path = path;
                n = text.Length;
                keyLookup = keys.GetAlternateLookup<ReadOnlySpan<char>>();
            }

            UnityYamlException Error(int at, string message)
            {
                int line = 1;
                for (int i = 0; i < at && i < n; i++) if (s[i] == '\n') line++;
                return new UnityYamlException(message, path, line);
            }

            bool IsEol(int p) => p >= n || s[p] == '\n' || s[p] == '\r';
            int NextLine(int p) { int i = s.IndexOf('\n', p); return i < 0 ? n : i + 1; }
            int LineEnd(int p) { int i = s.IndexOf('\n', p); return i < 0 ? n : i; }
            int TrimEnd(int from, int to) { while (to > from && (s[to - 1] == ' ' || s[to - 1] == '\t' || s[to - 1] == '\r')) to--; return to; }
            bool IsDash(int p) => s[p] == '-' && (p + 1 >= n || s[p + 1] == ' ' || s[p + 1] == '\r' || s[p + 1] == '\n');
            bool At(int p, string word) => string.CompareOrdinal(s, p, word, 0, word.Length) == 0;
            bool IsBoundary(int p) => (At(p, "---") || At(p, "...")) && (p + 3 >= n || s[p + 3] == ' ' || s[p + 3] == '\r' || s[p + 3] == '\n');

            /// <summary>Skips blank and comment lines from <paramref name="line"/>. False at end of file or at a document boundary.</summary>
            bool NextContentLine(ref int line, out int indent, out int content)
            {
                while (line < n)
                {
                    int p = line;
                    while (p < n && s[p] == ' ') p++;
                    indent = p - line;
                    content = p;
                    if (IsEol(p) || s[p] == '#') { line = NextLine(p); continue; }
                    if (indent == 0 && (s[p] == '%' || IsBoundary(p))) return false;
                    return true;
                }
                indent = 0; content = n;
                return false;
            }

            string Intern(ReadOnlySpan<char> key)
            {
                if (keyLookup.TryGetValue(key, out var k)) return k;
                k = new string(key);
                keys[k] = k;
                return k;
            }

            public void ParseFile(UnityYamlFile file)
            {
                pos = 0;
                UnityYamlDocument prev = null;
                while (pos < n)
                {
                    int p = pos;
                    while (p < n && s[p] == ' ') p++;
                    if (IsEol(p) || s[p] == '#' || (p == pos && s[p] == '%')) { pos = NextLine(p); continue; }
                    if (p == pos && At(p, "...") && IsBoundary(p)) { pos = NextLine(p); continue; }

                    var doc = new UnityYamlDocument { ClassId = -1, Start = pos };
                    if (prev != null) prev.End = doc.Start;
                    if (p == pos && IsBoundary(p))
                    {
                        ParseHeader(p + 3, doc);
                        pos = NextLine(p);
                    }
                    int line = pos;
                    if (NextContentLine(ref line, out int indent, out int content))
                    {
                        pos = line;
                        var body = ParseBlockNode(content, indent, indent - 1);
                        doc.Body = body;
                        if (doc.ClassId >= 0 && body.IsMapping && body.Count > 0)
                        {
                            doc.TypeName = body.KeyAt(0);
                            doc.Root = body[0];
                        }
                        else doc.Root = body;
                        line = pos;
                        if (NextContentLine(ref line, out _, out int extra))
                            throw Error(extra, "unexpected content after document body");
                        pos = line;
                    }
                    else pos = line;
                    file.Documents.Add(doc);
                    if (doc.ClassId >= 0) file.ByFileId.TryAdd(doc.FileId, doc);
                    prev = doc;
                }
                if (prev != null) prev.End = n;
            }

            // "--- !u!114 &11400000 stripped"
            void ParseHeader(int p, UnityYamlDocument doc)
            {
                int end = TrimEnd(p, LineEnd(p));
                var rest = s.AsSpan(p, end - p).Trim();
                while (rest.Length > 0)
                {
                    int sp = rest.IndexOf(' ');
                    var tok = sp < 0 ? rest : rest.Slice(0, sp);
                    rest = sp < 0 ? default : rest.Slice(sp + 1).TrimStart();
                    if (tok.StartsWith("!u!"))
                    {
                        if (!int.TryParse(tok.Slice(3), NumberStyles.Integer, CultureInfo.InvariantCulture, out doc.ClassId))
                            throw Error(p, "bad class id in document header");
                    }
                    else if (tok.StartsWith("&"))
                    {
                        if (!long.TryParse(tok.Slice(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out doc.FileId))
                            throw Error(p, "bad file id in document header");
                        if (doc.ClassId < 0) doc.ClassId = 0;
                    }
                    else if (tok.SequenceEqual("stripped")) doc.Stripped = true;
                    else throw Error(p, "unexpected token in document header: " + tok.ToString());
                }
            }

            // A node starting at `content` (column `column`), owned by something at `parentIndent`.
            YamlNode ParseBlockNode(int content, int column, int parentIndent)
            {
                if (IsDash(content)) return ParseBlockSequence(content, column);
                if (IsKey(content)) return ParseBlockMapping(content, column);
                return ParseInline(content, parentIndent);
            }

            // Does the line at p start with "key:" (colon followed by space or end of line)?
            bool IsKey(int p)
            {
                char c = s[p];
                if (c == '{' || c == '[') return false;
                if (c == '\'' || c == '"')
                {
                    int q = QuotedEnd(p);
                    while (q < n && s[q] == ' ') q++;
                    return q < n && s[q] == ':' && (IsEol(q + 1) || s[q + 1] == ' ');
                }
                for (int i = p; i < n; i++)
                {
                    char d = s[i];
                    if (d == '\n' || d == '\r') return false;
                    if (d == ':' && (IsEol(i + 1) || s[i + 1] == ' ')) return true;
                }
                return false;
            }

            YamlNode ParseBlockMapping(int p, int column)
            {
                var map = new YamlNode(YamlKind.Mapping, s) { Start = p, Indent = column };
                int end = p, from = top;
                while (true)
                {
                    string key;
                    int colon;
                    if (s[p] == '\'' || s[p] == '"')
                    {
                        int q = QuotedEnd(p);
                        key = DecodeScalar(s.AsSpan(p, q - p), s[p] == '"' ? ScalarStyle.DoubleQuoted : ScalarStyle.SingleQuoted);
                        colon = s.IndexOf(':', q);
                    }
                    else
                    {
                        colon = p;
                        while (true)
                        {
                            if (IsEol(colon)) throw Error(p, "expected 'key:'");
                            if (s[colon] == ':' && (IsEol(colon + 1) || s[colon + 1] == ' ')) break;
                            colon++;
                        }
                        key = Intern(s.AsSpan(p, TrimEnd(p, colon) - p));
                    }
                    var value = ParseMappingValue(colon + 1, column);
                    value.Slot = colon + 1;
                    Push(key, value, p);
                    end = Math.Max(colon + 1, value.End);

                    int line = pos;
                    if (!NextContentLine(ref line, out int indent, out int content)) { pos = line; break; }
                    if (indent < column || IsDash(content)) { pos = line; break; }
                    if (indent > column) throw Error(content, "unexpected indentation");
                    pos = line;
                    p = content;
                }
                map.Length = end - map.Start;
                PopInto(map, from);
                return map;
            }

            YamlNode ParseMappingValue(int afterColon, int keyColumn)
            {
                int q = afterColon;
                while (q < n && (s[q] == ' ' || s[q] == '\t')) q++;
                if (!IsEol(q) && s[q] != '#') return ParseInline(q, keyColumn);

                int next = NextLine(q);
                int line = next;
                if (NextContentLine(ref line, out int indent, out int content))
                {
                    if (indent > keyColumn) { pos = line; return ParseBlockNode(content, indent, keyColumn); }
                    if (indent == keyColumn && IsDash(content)) { pos = line; return ParseBlockSequence(content, indent); }
                }
                pos = next;
                return Empty(q, keyColumn);
            }

            YamlNode ParseBlockSequence(int p, int column)
            {
                var seq = new YamlNode(YamlKind.Sequence, s) { Start = p, Indent = column };
                int end = p + 1, from = top;
                while (true)
                {
                    int q = p + 1;
                    while (q < n && s[q] == ' ') q++;
                    YamlNode item;
                    if (IsEol(q) || s[q] == '#')
                    {
                        int next = NextLine(q);
                        int line = next;
                        if (NextContentLine(ref line, out int indent, out int content) && indent > column)
                        {
                            pos = line;
                            item = ParseBlockNode(content, indent, column);
                        }
                        else { pos = next; item = Empty(q, column); }
                    }
                    else item = ParseBlockNode(q, column + (q - p), column);
                    item.Slot = p + 1;
                    Push(null, item, -1);
                    end = Math.Max(p + 1, item.End);

                    int l = pos;
                    if (!NextContentLine(ref l, out int ind, out int c) || ind != column || !IsDash(c)) { pos = l; break; }
                    pos = l;
                    p = c;
                }
                seq.Length = end - seq.Start;
                PopInto(seq, from);
                return seq;
            }

            YamlNode Empty(int at, int indent) => new YamlNode(YamlKind.Scalar, s) { Start = at, Length = 0, Indent = indent };

            // A value on the current line: flow collection, quoted or plain scalar. Leaves pos at the next line.
            YamlNode ParseInline(int q, int parentIndent)
            {
                char c = s[q];
                YamlNode node;
                if (c == '{' || c == '[' || c == '\'' || c == '"')
                {
                    int p = q;
                    node = ParseFlowValue(ref p);
                    while (p < n && (s[p] == ' ' || s[p] == '\t')) p++;
                    if (!IsEol(p) && s[p] != '#') throw Error(p, "unexpected text after value");
                    node.Indent = parentIndent;
                    pos = NextLine(p);
                    return node;
                }
                if (c == '|' || c == '>') throw Error(q, "block scalars (| and >) are not supported");

                // plain scalar, possibly continued on deeper-indented lines
                int end = TrimEnd(q, LineEnd(q));
                int nextLine = NextLine(q);
                while (true)
                {
                    int line = nextLine;
                    if (!NextContentLine(ref line, out int indent, out int content) || indent <= parentIndent) break;
                    end = TrimEnd(content, LineEnd(content));
                    nextLine = NextLine(content);
                }
                pos = nextLine;
                return new YamlNode(YamlKind.Scalar, s) { Start = q, Length = end - q, Indent = parentIndent };
            }

            int QuotedEnd(int p)
            {
                char quote = s[p];
                int i = p + 1;
                while (i < n)
                {
                    char c = s[i];
                    if (quote == '"' && c == '\\') { i += 2; continue; }
                    if (c == quote)
                    {
                        if (quote == '\'' && i + 1 < n && s[i + 1] == '\'') { i += 2; continue; }
                        return i + 1;
                    }
                    i++;
                }
                throw Error(p, "unterminated quoted string");
            }

            int SkipSpace(int p)
            {
                while (p < n && (s[p] == ' ' || s[p] == '\t' || s[p] == '\r' || s[p] == '\n')) p++;
                return p;
            }

            YamlNode ParseFlowValue(ref int p)
            {
                if (p >= n) throw Error(p, "unexpected end of file");
                char c = s[p];
                if (c == '{') return ParseFlowCollection(ref p, true);
                if (c == '[') return ParseFlowCollection(ref p, false);
                if (c == '\'' || c == '"')
                {
                    int end = QuotedEnd(p);
                    var q = new YamlNode(YamlKind.Scalar, s)
                    {
                        Start = p, Length = end - p,
                        Style = c == '"' ? ScalarStyle.DoubleQuoted : ScalarStyle.SingleQuoted,
                    };
                    p = end;
                    return q;
                }
                int start = p;
                while (p < n && s[p] != ',' && s[p] != '}' && s[p] != ']' && s[p] != '\n' && s[p] != '\r') p++;
                int e = TrimEnd(start, p);
                return new YamlNode(YamlKind.Scalar, s) { Start = start, Length = e - start };
            }

            YamlNode ParseFlowCollection(ref int p, bool mapping)
            {
                char close = mapping ? '}' : ']';
                var node = new YamlNode(mapping ? YamlKind.Mapping : YamlKind.Sequence, s) { Start = p, IsFlow = true };
                int from = top;
                p = SkipSpace(p + 1);
                while (true)
                {
                    if (p >= n) throw Error(node.Start, "unterminated flow collection");
                    if (s[p] == close) { p++; break; }
                    if (mapping)
                    {
                        int keyStart = p;
                        string key;
                        if (s[p] == '\'' || s[p] == '"')
                        {
                            int q = QuotedEnd(p);
                            key = DecodeScalar(s.AsSpan(p, q - p), s[p] == '"' ? ScalarStyle.DoubleQuoted : ScalarStyle.SingleQuoted);
                            p = q;
                        }
                        else
                        {
                            while (p < n && s[p] != ',' && s[p] != close && !(s[p] == ':' && (p + 1 >= n || " \t\r\n,}".IndexOf(s[p + 1]) >= 0))) p++;
                            key = Intern(s.AsSpan(keyStart, TrimEnd(keyStart, p) - keyStart));
                        }
                        p = SkipSpace(p);
                        YamlNode value;
                        if (p < n && s[p] == ':')
                        {
                            p = SkipSpace(p + 1);
                            value = s[p] == ',' || s[p] == close ? Empty(p, -1) : ParseFlowValue(ref p);
                        }
                        else value = Empty(p, -1);
                        Push(key, value, keyStart);
                    }
                    else Push(null, ParseFlowValue(ref p), -1);
                    p = SkipSpace(p);
                    if (p < n && s[p] == ',') { p = SkipSpace(p + 1); continue; }
                    if (p < n && s[p] == close) { p++; break; }
                    throw Error(p, $"expected ',' or '{close}'");
                }
                node.Length = p - node.Start;
                PopInto(node, from);
                return node;
            }
        }
    }
}
