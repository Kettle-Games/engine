using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Kettle.Compat.Editing
{
    /// <summary>Edits JSON-with-comments text in place: finds a value by key or an array entry by its "name", and replaces
    /// or adds one value, leaving every comment, line break and alignment around it as it was. For hand-written plans
    /// (Bards' Overworld.json) that people read and diff, where re-serialising would lose the comments.</summary>
    public static class JsoncText
    {
        /// <summary>A value's text: [Start, End).</summary>
        public readonly struct Span
        {
            public readonly int Start, End;
            public Span(int start, int end) { Start = start; End = end; }
            public bool Ok => Start >= 0 && End > Start;
            public static readonly Span None = new Span(-1, -1);
        }

        /// <summary>The root value (the first value in the text).</summary>
        public static Span Root(string s)
        {
            int i = Skip(s, 0);
            return i < s.Length ? new Span(i, ValueEnd(s, i)) : Span.None;
        }

        /// <summary>The value of <paramref name="key"/> directly inside the object at <paramref name="obj"/>.</summary>
        public static Span Key(string s, Span obj, string key)
        {
            if (!obj.Ok || s[obj.Start] != '{') return Span.None;
            int i = obj.Start + 1;
            while (true)
            {
                i = Skip(s, i);
                if (i >= obj.End || s[i] == '}') return Span.None;
                if (s[i] == ',') { i++; continue; }
                if (s[i] != '"') return Span.None;
                int ke = StringEnd(s, i);
                string k = Unquote(s, i, ke);
                i = Skip(s, ke);
                if (i >= obj.End || s[i] != ':') return Span.None;
                i = Skip(s, i + 1);
                int ve = ValueEnd(s, i);
                if (k == key) return new Span(i, ve);
                i = ve;
            }
        }

        /// <summary>The entries of the array at <paramref name="arr"/>.</summary>
        public static List<Span> Entries(string s, Span arr)
        {
            var list = new List<Span>();
            if (!arr.Ok || s[arr.Start] != '[') return list;
            int i = arr.Start + 1;
            while (true)
            {
                i = Skip(s, i);
                if (i >= arr.End || s[i] == ']') return list;
                if (s[i] == ',') { i++; continue; }
                int e = ValueEnd(s, i);
                list.Add(new Span(i, e));
                i = e;
            }
        }

        /// <summary>An entry of a top-level section: the entry of the array <paramref name="section"/> whose "name" is
        /// <paramref name="name"/>, or the section itself when it is an object and <paramref name="name"/> is null.</summary>
        public static Span Entry(string s, string section, string name)
        {
            var sec = Key(s, Root(s), section);
            if (!sec.Ok) return Span.None;
            if (name == null) return s[sec.Start] == '{' ? sec : Span.None;
            if (s[sec.Start] != '[') return Span.None;
            foreach (var e in Entries(s, sec))
            {
                if (s[e.Start] != '{') continue;
                var n = Key(s, e, "name");
                if (n.Ok && s[n.Start] == '"' && Unquote(s, n.Start, n.End) == name) return e;
            }
            return Span.None;
        }

        /// <summary>Sets <paramref name="key"/> of the object at <paramref name="obj"/> to <paramref name="valueJson"/>
        /// (JSON text): replaces the old value where it is, or adds the key at the start of the object. Returns the new text.</summary>
        public static string Set(string s, Span obj, string key, string valueJson)
        {
            if (!obj.Ok || s[obj.Start] != '{') throw new ArgumentException("not an object");
            var v = Key(s, obj, key);
            if (v.Ok) return s.Substring(0, v.Start) + valueJson + s.Substring(v.End);
            // add it after the last value (before any space, comment or the closing brace), so the other keys keep their places
            int last = -1, i = obj.Start + 1;
            while (true)
            {
                i = Skip(s, i);
                if (i >= obj.End - 1 || s[i] == '}') break;
                if (s[i] == ',') { i++; continue; }
                int ke = ValueEnd(s, i);              // the key
                i = Skip(s, ke);
                if (i >= obj.End || s[i] != ':') break;
                i = ValueEnd(s, Skip(s, i + 1));      // its value
                last = i;
            }
            if (last < 0)
            {
                int at = obj.Start + 1;
                return s.Substring(0, at) + " " + Quote(key) + ": " + valueJson + " " + s.Substring(at).TrimStart(' ');
            }
            return s.Substring(0, last) + ", " + Quote(key) + ": " + valueJson + s.Substring(last);
        }

        /// <summary>Removes <paramref name="key"/> (and its comma) from the object at <paramref name="obj"/>, if present.</summary>
        public static string Remove(string s, Span obj, string key)
        {
            var v = Key(s, obj, key);
            if (!v.Ok) return s;
            // back from the value to the key's opening quote
            int k = v.Start - 1;
            while (k > obj.Start && s[k] != ':') k--;
            k--;
            while (k > obj.Start && char.IsWhiteSpace(s[k])) k--;
            int keyStart = s.LastIndexOf('"', k - 1);
            int end = Skip(s, v.End);
            if (end < s.Length && s[end] == ',') { end = end + 1; while (end < s.Length && s[end] == ' ') end++; }
            else
            {
                // last key: take the comma before it instead
                int c = keyStart - 1;
                while (c > obj.Start && char.IsWhiteSpace(s[c])) c--;
                if (s[c] == ',') keyStart = c;
            }
            return s.Substring(0, keyStart) + s.Substring(end);
        }

        // ------------------------------------------------------------------ values

        public static bool TryNumber(string s, Span v, out double d)
        {
            d = 0;
            return v.Ok && double.TryParse(s.AsSpan(v.Start, v.End - v.Start), NumberStyles.Float, CultureInfo.InvariantCulture, out d);
        }

        public static string Text(string s, Span v) => v.Ok ? s.Substring(v.Start, v.End - v.Start) : null;

        /// <summary>A number as the plan writes it: whole numbers without a point, others to at most 2 decimals.</summary>
        public static string Number(double d)
        {
            double r = Math.Round(d, 2);
            if (Math.Abs(r - Math.Round(r)) < 1e-9) return ((long)Math.Round(r)).ToString(CultureInfo.InvariantCulture);
            return r.ToString("0.##", CultureInfo.InvariantCulture);
        }

        public static string Numbers(IReadOnlyList<double> values)
        {
            var b = new StringBuilder("[");
            for (int i = 0; i < values.Count; i++) { if (i > 0) b.Append(", "); b.Append(Number(values[i])); }
            return b.Append(']').ToString();
        }

        public static string Quote(string v)
        {
            var b = new StringBuilder("\"");
            foreach (char c in v)
            {
                if (c == '"' || c == '\\') b.Append('\\').Append(c);
                else if (c == '\n') b.Append("\\n");
                else if (c < ' ') b.Append("\\u").Append(((int)c).ToString("x4"));
                else b.Append(c);
            }
            return b.Append('"').ToString();
        }

        public static string Unquote(string s, int start, int end)
        {
            var b = new StringBuilder();
            for (int i = start + 1; i < end - 1; i++)
            {
                char c = s[i];
                if (c != '\\' || i + 1 >= end - 1) { b.Append(c); continue; }
                char n = s[++i];
                switch (n)
                {
                    case 'n': b.Append('\n'); break;
                    case 't': b.Append('\t'); break;
                    case 'r': b.Append('\r'); break;
                    case 'u' when i + 4 < end: b.Append((char)int.Parse(s.AsSpan(i + 1, 4), NumberStyles.HexNumber)); i += 4; break;
                    default: b.Append(n); break;
                }
            }
            return b.ToString();
        }

        // ------------------------------------------------------------------ scanning

        /// <summary>Past whitespace and // and /* */ comments.</summary>
        public static int Skip(string s, int i)
        {
            while (i < s.Length)
            {
                char c = s[i];
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if (c == '/' && i + 1 < s.Length && s[i + 1] == '/') { while (i < s.Length && s[i] != '\n') i++; continue; }
                if (c == '/' && i + 1 < s.Length && s[i + 1] == '*') { int e = s.IndexOf("*/", i + 2, StringComparison.Ordinal); i = e < 0 ? s.Length : e + 2; continue; }
                break;
            }
            return i;
        }

        static int StringEnd(string s, int i)
        {
            for (int j = i + 1; j < s.Length; j++)
            {
                if (s[j] == '\\') { j++; continue; }
                if (s[j] == '"') return j + 1;
            }
            return s.Length;
        }

        /// <summary>The end of the value starting at <paramref name="i"/>.</summary>
        public static int ValueEnd(string s, int i)
        {
            if (i >= s.Length) return i;
            char c = s[i];
            if (c == '"') return StringEnd(s, i);
            if (c == '{' || c == '[')
            {
                int depth = 0;
                for (int j = i; j < s.Length; j++)
                {
                    char d = s[j];
                    if (d == '"') { j = StringEnd(s, j) - 1; continue; }
                    if (d == '/' && j + 1 < s.Length && (s[j + 1] == '/' || s[j + 1] == '*')) { j = Skip(s, j) - 1; continue; }
                    if (d == '{' || d == '[') depth++;
                    else if (d == '}' || d == ']') { if (--depth == 0) return j + 1; }
                }
                return s.Length;
            }
            int k = i;
            while (k < s.Length && !char.IsWhiteSpace(s[k]) && s[k] != ',' && s[k] != '}' && s[k] != ']' && !(s[k] == '/' && k + 1 < s.Length && (s[k + 1] == '/' || s[k + 1] == '*'))) k++;
            return k;
        }
    }
}
