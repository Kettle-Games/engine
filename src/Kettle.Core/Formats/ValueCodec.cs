using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Kettle.Serialization;

namespace Kettle.Formats
{
    /// <summary>A parsed reference string (<c>"#123"</c>, <c>"guid:fileID"</c>, <c>"guid:fileID:type"</c>).</summary>
    public struct RefText
    {
        public long FileId;
        public string Guid;   // null for local
        public int Type;      // -1: derive
    }

    /// <summary>
    /// The value rules shared by every Kettle JSON file (docs/Formats.md, "Values"):
    /// numbers stay numbers (their exact text), other scalars are strings, <c>{fileID: 0}</c> is <c>null</c>,
    /// references are <c>"#fileID"</c> (same file) or <c>"guid:fileID"</c> (with <c>":type"</c> only when it
    /// differs from the default), a real string that would read as a reference, or starts with <c>~</c>, gets a
    /// leading <c>~</c>.
    /// </summary>
    public static class ValueCodec
    {
        // ------------------------------------------------------------------ JSON text

        public static void AppendJsonString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20 || c == (char)0x2028 || c == (char)0x2029) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        /// <summary>True if <paramref name="s"/> is a JSON number token (so it can be written as-is and read back as the same text).</summary>
        public static bool IsJsonNumber(ReadOnlySpan<char> s)
        {
            int i = 0, n = s.Length;
            if (n == 0) return false;
            if (s[i] == '-') { i++; if (i == n) return false; }
            if (s[i] == '0') i++;
            else if (s[i] >= '1' && s[i] <= '9') { while (i < n && char.IsAsciiDigit(s[i])) i++; }
            else return false;
            if (i < n && s[i] == '.')
            {
                i++;
                int d = i;
                while (i < n && char.IsAsciiDigit(s[i])) i++;
                if (i == d) return false;
            }
            if (i < n && (s[i] == 'e' || s[i] == 'E'))
            {
                i++;
                if (i < n && (s[i] == '+' || s[i] == '-')) i++;
                int d = i;
                while (i < n && char.IsAsciiDigit(s[i])) i++;
                if (i == d) return false;
            }
            return i == n;
        }

        static bool IsCanonicalInt(ReadOnlySpan<char> s)
        {
            int i = 0;
            if (s.Length == 0) return false;
            if (s[0] == '-') { i = 1; if (s.Length == 1) return false; }
            if (s[i] == '0') return s.Length == i + 1 && i == 0;   // "0" (not "-0")
            for (; i < s.Length; i++) if (!char.IsAsciiDigit(s[i])) return false;
            return s.Length <= 20;
        }

        static bool IsLowerHexGuid(ReadOnlySpan<char> s)
        {
            if (s.Length != 32) return false;
            foreach (char c in s) if (!(char.IsAsciiDigit(c) || (c >= 'a' && c <= 'f'))) return false;
            return true;
        }

        // ------------------------------------------------------------------ references

        /// <summary>
        /// If <paramref name="n"/> is a reference mapping (<c>{fileID: X}</c> or <c>{fileID: X, guid: G, type: T}</c> in
        /// that order, canonical numbers, lower-case guid), its JSON form: null for <c>{fileID: 0}</c>, else the
        /// reference string. False if it isn't one.
        /// </summary>
        public static bool TryEncodeRef(YamlNode n, FormatContext ctx, out string text, out bool explicitType)
        {
            text = null;
            explicitType = false;
            if (n == null || !n.IsMapping || (n.Count != 1 && n.Count != 3) || n.KeyAt(0) != "fileID") return false;
            var id = n[0];
            if (!id.IsScalar || !IsCanonicalInt(id.Value)) return false;
            if (n.Count == 1)
            {
                if (id.Value == "0") return true;   // null
                text = "#" + id.Value;
                return true;
            }
            if (n.KeyAt(1) != "guid" || n.KeyAt(2) != "type") return false;
            var g = n[1];
            var t = n[2];
            if (!g.IsScalar || !t.IsScalar || !IsLowerHexGuid(g.Value)) return false;
            string ts = t.Value;
            if (ts.Length != 1 || !char.IsAsciiDigit(ts[0])) return false;
            int type = ts[0] - '0';
            int def = KettleFormat.DefaultRefType(g.Value, ctx?.AssetPathOfGuid);
            explicitType = def != type;
            text = explicitType ? g.Value + ":" + id.Value + ":" + ts : g.Value + ":" + id.Value;
            return true;
        }

        /// <summary>Parses a reference string. False for ordinary strings.</summary>
        public static bool TryParseRef(string s, out RefText r)
        {
            r = default;
            if (string.IsNullOrEmpty(s)) return false;
            if (s[0] == '#')
            {
                if (!IsCanonicalInt(s.AsSpan(1)) || s == "#0") return false;
                r.FileId = long.Parse(s.AsSpan(1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                r.Type = -1;
                return true;
            }
            if (s.Length < 34 || s[32] != ':' || !IsLowerHexGuid(s.AsSpan(0, 32))) return false;
            var rest = s.AsSpan(33);
            int colon = rest.IndexOf(':');
            var idPart = colon < 0 ? rest : rest.Slice(0, colon);
            if (!IsCanonicalInt(idPart)) return false;
            int type = -1;
            if (colon >= 0)
            {
                var tp = rest.Slice(colon + 1);
                if (tp.Length != 1 || !char.IsAsciiDigit(tp[0])) return false;
                type = tp[0] - '0';
            }
            r.Guid = s.Substring(0, 32);
            r.FileId = long.Parse(idPart, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            r.Type = type;
            return true;
        }

        /// <summary>The YAML text Unity writes for a parsed reference (deriving the type when it was left out).</summary>
        public static string RefToYaml(in RefText r, FormatContext ctx)
        {
            string id = r.FileId.ToString(CultureInfo.InvariantCulture);
            if (r.Guid == null) return "{fileID: " + id + "}";
            int type = r.Type >= 0 ? r.Type : KettleFormat.DefaultRefType(r.Guid, ctx?.AssetPathOfGuid);
            if (type < 0) type = 3;
            return "{fileID: " + id + ", guid: " + r.Guid + ", type: " + type.ToString(CultureInfo.InvariantCulture) + "}";
        }

        // ------------------------------------------------------------------ strings

        /// <summary>The JSON string content for a literal string value (adds the <c>~</c> escape when needed).</summary>
        public static string EscapeLiteral(string s) =>
            s.Length > 0 && (s[0] == '~' || TryParseRef(s, out _)) ? "~" + s : s;

        /// <summary>Inverse of <see cref="EscapeLiteral"/> for a string that is not a reference.</summary>
        public static string UnescapeLiteral(string s) => s.Length > 0 && s[0] == '~' ? s.Substring(1) : s;

        // ------------------------------------------------------------------ YAML text (reader side)

        /// <summary>A string as a single-line YAML scalar (empty string → empty text, i.e. an empty plain scalar).</summary>
        public static string YamlScalar(string s)
        {
            if (s.Length == 0) return "";
            foreach (char c in s)
                if (c < 0x20 || c > 0x7E) return DoubleQuoted(s);
            return UnityYaml.FormatString(s);
        }

        public static string YamlKey(string k)
        {
            if (k.Length == 0) return "''";
            foreach (char c in k)
                if (c < 0x20 || c > 0x7E) return DoubleQuoted(k);
            return UnityYaml.FormatString(k);
        }

        static string DoubleQuoted(string s)
        {
            var sb = new StringBuilder(s.Length + 8).Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20 || c == 0x7F) sb.Append("\\x").Append(((int)c).ToString("X2", CultureInfo.InvariantCulture));
                        else sb.Append(c);   // non-ASCII stays as UTF-8 text
                        break;
                }
            }
            return sb.Append('"').ToString();
        }

        // ------------------------------------------------------------------ prefab property paths

        /// <summary><c>m_Materials.Array.data[0]</c> → <c>m_Materials[0]</c>, <c>list.Array.size</c> → <c>list.size()</c>. Null if the
        /// path would not come back unchanged.</summary>
        public static string PrettyPath(string p)
        {
            string q = p.Replace(".Array.data[", "[", StringComparison.Ordinal).Replace(".Array.size", ".size()", StringComparison.Ordinal);
            return UnityPath(q) == p ? q : null;
        }

        public static string UnityPath(string q)
        {
            if (q.IndexOf('[') < 0 && q.IndexOf("size()", StringComparison.Ordinal) < 0) return q;
            var sb = new StringBuilder(q.Length + 16);
            for (int i = 0; i < q.Length; i++)
            {
                char c = q[i];
                if (c == '[') { sb.Append(".Array.data["); continue; }
                if (c == '.' && string.CompareOrdinal(q, i, ".size()", 0, 7) == 0) { sb.Append(".Array.size"); i += 6; continue; }
                sb.Append(c);
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------ Unity bookkeeping fields

        internal static readonly string[] HeaderKeys = { "m_ObjectHideFlags", "m_CorrespondingSourceObject", "m_PrefabInstance", "m_PrefabAsset" };

        /// <summary>Bookkeeping fields a Kettle file leaves out when they hold these values (YAML text).</summary>
        internal static readonly Dictionary<string, string> NoiseDefaults = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "m_ObjectHideFlags", "0" },
            { "m_CorrespondingSourceObject", "{fileID: 0}" },
            { "m_PrefabInstance", "{fileID: 0}" },
            { "m_PrefabAsset", "{fileID: 0}" },
            { "m_GameObject", "{fileID: 0}" },
            { "m_EditorHideFlags", "0" },
            { "m_EditorClassIdentifier", "" },
        };

        internal static bool IsNoiseDefault(string key, YamlNode n)
        {
            if (!NoiseDefaults.TryGetValue(key, out var def)) return false;
            if (def == "{fileID: 0}") return n.IsMapping && n.Count == 1 && n.KeyAt(0) == "fileID" && n[0].IsScalar && n[0].Value == "0";
            if (!n.IsScalar) return false;
            return def.Length == 0 ? n.IsEmpty : n.Value == def;
        }

        /// <summary>
        /// The reader's rule for putting the bookkeeping fields back (docs/Formats.md, "Left-out fields"): the four
        /// header fields first when none is present; for script objects (with <c>m_Script</c>) <c>m_GameObject</c>
        /// before <c>m_Enabled</c>, <c>m_EditorHideFlags</c> before <c>m_Script</c> and <c>m_EditorClassIdentifier</c>
        /// after <c>m_Name</c>. Returns the full key order.
        /// </summary>
        internal static List<string> RestoreKeys(List<string> keys)
        {
            var r = new List<string>(keys.Count + 7);
            r.AddRange(keys);
            bool anyHeader = false;
            foreach (var h in HeaderKeys) if (r.Contains(h)) { anyHeader = true; break; }
            if (!anyHeader) r.InsertRange(r.Count > 0 && r[0] == "serializedVersion" ? 1 : 0, HeaderKeys);
            if (!r.Contains("m_Script")) return r;
            if (!r.Contains("m_GameObject"))
            {
                int i = r.IndexOf("m_Enabled");
                if (i < 0) i = r.IndexOf("m_EditorHideFlags");
                if (i < 0) i = r.IndexOf("m_Script");
                r.Insert(i, "m_GameObject");
            }
            if (!r.Contains("m_EditorHideFlags")) r.Insert(r.IndexOf("m_Script"), "m_EditorHideFlags");
            if (!r.Contains("m_EditorClassIdentifier"))
            {
                int i = r.IndexOf("m_Name");
                if (i < 0) i = r.IndexOf("m_Script");
                r.Insert(i + 1, "m_EditorClassIdentifier");
            }
            return r;
        }

        internal static bool SameKeys(List<string> a, List<string> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++) if (!string.Equals(a[i], b[i], StringComparison.Ordinal)) return false;
            return true;
        }
    }
}
