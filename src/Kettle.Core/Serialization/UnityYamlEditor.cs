using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Kettle.Serialization
{
    /// <summary>
    /// Edits a parsed Unity YAML file in place. Each change is a splice over the original text, so
    /// everything untouched stays byte-identical. Node offsets always refer to the original text:
    /// make all edits against one parse, then <see cref="ToText"/> (or <see cref="Reparse"/> to edit again).
    /// <para>YAML passed to <see cref="ReplaceValue"/>, <see cref="AddKey"/> and <see cref="AddDocument"/> is
    /// either inline (<c>0.5</c>, <c>{x: 1, y: 2, z: 3}</c>, <c>[]</c>, <c>'text'</c>) or block text written at
    /// column 0 (<c>"a: 1\nb: 2"</c>, <c>"- {fileID: 1}\n- {fileID: 2}"</c>); block text is re-indented to fit,
    /// and sequences under a key go at the key's own indent, the way Unity writes them.</para>
    /// </summary>
    public sealed class UnityYamlEditor
    {
        struct Splice
        {
            public int Start, Length, Order;
            public string Text;
        }

        readonly UnityYamlFile file;
        readonly List<Splice> splices = new List<Splice>();
        readonly Dictionary<YamlNode, int> spliceOfNode = new Dictionary<YamlNode, int>();
        int order;
        bool appendedDocument;

        public UnityYamlEditor(UnityYamlFile file) { this.file = file; }

        public UnityYamlFile File => file;
        public bool HasChanges => splices.Count > 0;
        string NL => file.NewLine;
        string Src => file.Text;

        // ------------------------------------------------------------------ scalars

        /// <summary>Sets a scalar to raw YAML text (already formatted/quoted).</summary>
        public void SetRaw(YamlNode scalar, string raw)
        {
            if (!scalar.IsScalar) throw new InvalidOperationException("SetRaw needs a scalar node; use ReplaceValue for collections");
            string text = raw;
            // "key:" with nothing after it: keep a space between colon and value
            if (scalar.Length == 0 && scalar.Slot >= 0 && scalar.Start == scalar.Slot && raw.Length > 0) text = " " + raw;
            Put(scalar, scalar.Start, scalar.Length, text);
            var style = raw.StartsWith('\'') ? ScalarStyle.SingleQuoted : raw.StartsWith('"') ? ScalarStyle.DoubleQuoted : ScalarStyle.Plain;
            scalar.SetRawOverride(raw, style);
        }

        public void SetFloat(YamlNode scalar, float value) => SetRaw(scalar, UnityYaml.FormatFloat(value));
        public void SetDouble(YamlNode scalar, double value) => SetRaw(scalar, UnityYaml.FormatDouble(value));
        public void SetInt(YamlNode scalar, long value) => SetRaw(scalar, UnityYaml.FormatInt(value));
        public void SetBool(YamlNode scalar, bool value) => SetRaw(scalar, UnityYaml.FormatBool(value));
        public void SetString(YamlNode scalar, string value) => SetRaw(scalar, UnityYaml.FormatString(value, scalar.Indent + 2, NL));

        // ------------------------------------------------------------------ nodes and keys

        /// <summary>Replaces a whole value (scalar, flow or block collection) with new YAML.</summary>
        public void ReplaceValue(YamlNode node, string yaml)
        {
            bool block = IsBlock(yaml, out bool seq);
            if (!block)
            {
                if ((node.IsScalar && node.Length > 0) || node.IsFlow || node.Slot < 0)
                    Put(node, node.Start, node.Length, yaml);
                else
                    Put(node, node.Slot, node.End - node.Slot, yaml.Length == 0 ? " " : " " + yaml);
                return;
            }
            var parent = node.Parent;
            if (node.Slot < 0 || parent == null || parent.IsFlow)
                throw new InvalidOperationException("block YAML can only replace a value in a block mapping or sequence");
            string text;
            if (parent.IsMapping)
                text = NL + Reindent(yaml, seq ? parent.Indent : parent.Indent + 2);
            else
            {
                int col = parent.Indent + 2;
                text = " " + Reindent(yaml, col).Substring(col);
            }
            Put(node, node.Slot, node.End - node.Slot, text);
        }

        /// <summary>Appends <c>key: yaml</c> after the mapping's last entry, at the mapping's indent.</summary>
        public void AddKey(YamlNode mapping, string key, string yaml)
        {
            if (!mapping.IsMapping) throw new InvalidOperationException("AddKey needs a mapping");
            bool block = IsBlock(yaml, out bool seq);
            if (mapping.IsFlow)
            {
                if (block) throw new InvalidOperationException("block YAML can't go inside a flow mapping");
                Insert(mapping.End - 1, (mapping.Count > 0 ? ", " : "") + key + ": " + yaml);
                return;
            }
            int col = mapping.Indent;
            var sb = new StringBuilder();
            sb.Append(NL).Append(' ', col).Append(key).Append(':');
            if (!block) sb.Append(' ').Append(yaml);
            else sb.Append(NL).Append(Reindent(yaml, seq ? col : col + 2));
            Insert(mapping.End, sb.ToString());
        }

        /// <summary>Appends items (block YAML at column 0, each starting with "- ") to a sequence. An empty flow
        /// sequence ("[]") becomes a block sequence.</summary>
        public void AppendToSequence(YamlNode sequence, string itemsYaml)
        {
            if (!sequence.IsSequence) throw new InvalidOperationException("AppendToSequence needs a sequence");
            if (sequence.IsFlow || sequence.Count == 0) { ReplaceValue(sequence, itemsYaml); return; }
            int col = sequence.Indent;
            Insert(sequence.End, NL + Reindent(itemsYaml, col));
        }

        /// <summary>Removes a key and its value (whole lines for block mappings).</summary>
        public bool RemoveKey(YamlNode mapping, string key)
        {
            int i = mapping.IndexOfKey(key);
            if (i < 0) return false;
            var value = mapping[i];
            int keyStart = mapping.KeyStartAt(i);
            if (!mapping.IsFlow)
            {
                int start = keyStart;
                while (start > 0 && Src[start - 1] != '\n') start--;
                int end = Src.IndexOf('\n', Math.Max(value.End, keyStart));
                Put(value, start, (end < 0 ? Src.Length : end + 1) - start, "");
                return true;
            }
            if (mapping.Count == 1) { Put(value, mapping.Start + 1, mapping.Length - 2, ""); return true; }
            if (i < mapping.Count - 1)
                Put(value, keyStart, mapping.KeyStartAt(i + 1) - keyStart, "");
            else
            {
                var prev = mapping[i - 1];
                Put(value, prev.End, value.End - prev.End, "");
            }
            return true;
        }

        // ------------------------------------------------------------------ documents

        /// <summary>
        /// Appends a new <c>--- !u!classId &amp;fileId</c> document. <paramref name="bodyYaml"/> holds the
        /// object's fields at column 0 (<c>"m_ObjectHideFlags: 0\nm_Name: Rock"</c>); it is indented under
        /// <c>TypeName:</c>.
        /// </summary>
        public void AddDocument(int classId, long fileId, string typeName, string bodyYaml, bool stripped = false)
        {
            var sb = new StringBuilder();
            if (!appendedDocument && Src.Length > 0 && Src[^1] != '\n') sb.Append(NL);
            sb.Append("--- !u!").Append(classId.ToString(CultureInfo.InvariantCulture))
              .Append(" &").Append(fileId.ToString(CultureInfo.InvariantCulture));
            if (stripped) sb.Append(" stripped");
            sb.Append(NL).Append(typeName).Append(':');
            if (string.IsNullOrEmpty(bodyYaml)) sb.Append(" {}");
            else sb.Append(NL).Append(Reindent(bodyYaml.TrimEnd('\r', '\n'), 2));
            sb.Append(NL);
            appendedDocument = true;
            Insert(Src.Length, sb.ToString());
        }

        public void RemoveDocument(UnityYamlDocument doc) =>
            splices.Add(new Splice { Start = doc.Start, Length = doc.End - doc.Start, Text = "", Order = order++ });

        public bool RemoveDocument(long fileId)
        {
            if (!file.TryGetDocument(fileId, out var doc)) return false;
            RemoveDocument(doc);
            return true;
        }

        // ------------------------------------------------------------------ output

        /// <summary>The edited text. Overlapping edits: the earliest-starting one wins (e.g. a removed document swallows edits inside it).</summary>
        public string ToText()
        {
            if (splices.Count == 0) return Src;
            var list = new List<Splice>(splices);
            list.Sort((a, b) =>
            {
                int c = a.Start.CompareTo(b.Start);
                if (c != 0) return c;
                c = (a.Length == 0 ? 0 : 1).CompareTo(b.Length == 0 ? 0 : 1); // insertions before replacements
                return c != 0 ? c : a.Order.CompareTo(b.Order);
            });
            var sb = new StringBuilder(Src.Length + 256);
            int cursor = 0;
            foreach (var sp in list)
            {
                if (sp.Start < cursor) continue;
                sb.Append(Src, cursor, sp.Start - cursor).Append(sp.Text);
                cursor = sp.Start + sp.Length;
            }
            sb.Append(Src, cursor, Src.Length - cursor);
            return sb.ToString();
        }

        public byte[] ToBytes() => UnityYaml.Encode(ToText(), file.HasBom);

        public UnityYamlFile Reparse() => UnityYaml.Parse(ToText(), file.Path, file.HasBom);

        /// <summary>Writes the edited file (BOM and line endings preserved).</summary>
        public void Save(string path) => System.IO.File.WriteAllBytes(path, ToBytes());

        // ------------------------------------------------------------------ helpers

        void Put(YamlNode node, int start, int length, string text)
        {
            var sp = new Splice { Start = start, Length = length, Text = text, Order = order++ };
            if (spliceOfNode.TryGetValue(node, out int i)) splices[i] = sp;
            else { spliceOfNode[node] = splices.Count; splices.Add(sp); }
        }

        void Insert(int at, string text) => splices.Add(new Splice { Start = at, Length = 0, Text = text, Order = order++ });

        string Reindent(string yaml, int indent)
        {
            var sb = new StringBuilder(yaml.Length + 16);
            var pad = new string(' ', indent);
            int i = 0;
            bool first = true;
            while (i <= yaml.Length)
            {
                int nl = yaml.IndexOf('\n', i);
                int end = nl < 0 ? yaml.Length : nl;
                var line = yaml.AsSpan(i, end - i).TrimEnd('\r');
                if (!first) sb.Append(NL);
                if (line.Length > 0) sb.Append(pad).Append(line);
                first = false;
                if (nl < 0) break;
                i = nl + 1;
            }
            return sb.ToString();
        }

        /// <summary>Whether a value's YAML is a block collection (it has to replace a node, not a scalar's text).</summary>
        public static bool IsBlockYaml(string yaml) => IsBlock(yaml, out _);

        static bool IsBlock(string yaml, out bool sequence)
        {
            sequence = false;
            if (yaml.Length == 0) return false;
            char c = yaml[0];
            if (c == '{' || c == '[' || c == '\'' || c == '"') return false;
            if (c == '-' && (yaml.Length == 1 || yaml[1] == ' ' || yaml[1] == '\n' || yaml[1] == '\r')) { sequence = true; return true; }
            if (yaml.Contains('\n')) return true;
            int colon = yaml.IndexOf(':');
            return colon > 0 && (colon == yaml.Length - 1 || yaml[colon + 1] == ' ');
        }
    }
}
