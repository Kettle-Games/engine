using System;
using System.Collections.Generic;
using System.Globalization;

namespace Kettle.Serialization
{
    public enum YamlKind : byte { Scalar, Mapping, Sequence }

    public enum ScalarStyle : byte { Plain, SingleQuoted, DoubleQuoted }

    /// <summary>
    /// One node of a parsed Unity YAML file: a scalar, a mapping (ordered keys) or a sequence.
    /// Every node remembers where it sits in the source text so edits can be spliced in place.
    /// </summary>
    public sealed class YamlNode
    {
        public readonly YamlKind Kind;
        /// <summary>Quoting of a scalar (Plain for collections).</summary>
        public ScalarStyle Style;
        /// <summary>True for <c>{...}</c> / <c>[...]</c> collections.</summary>
        public bool IsFlow;
        /// <summary>Offset of the node's first character in the source text.</summary>
        public int Start;
        /// <summary>Length of the node's text (0 for an empty value).</summary>
        public int Length;
        /// <summary>Block collections: the column of their keys / dashes. Scalars: the column of the
        /// key or dash that owns them (continuation lines are indented deeper than this).</summary>
        public int Indent;
        /// <summary>Offset just after the owning <c>key:</c> colon or <c>-</c> dash (-1 for flow members and roots).</summary>
        public int Slot = -1;
        public YamlNode Parent;

        internal struct Entry
        {
            public string Key;      // null in sequences
            public YamlNode Node;
            public int KeyStart;    // offset of the key's first character (mappings)
        }

        static readonly Entry[] NoEntries = new Entry[0];

        readonly string source;
        Entry[] entries = NoEntries;
        string value;       // decoded scalar cache
        string rawOverride; // set by the editor

        internal YamlNode(YamlKind kind, string source)
        {
            Kind = kind;
            this.source = source;
        }

        public int End => Start + Length;
        public bool IsScalar => Kind == YamlKind.Scalar;
        public bool IsMapping => Kind == YamlKind.Mapping;
        public bool IsSequence => Kind == YamlKind.Sequence;

        // ---- collections ----

        /// <summary>Number of children (mapping entries or sequence items); 0 for scalars.</summary>
        public int Count => entries.Length;
        public YamlNode this[int index] => entries[index].Node;
        public string KeyAt(int index) => entries[index].Key;
        /// <summary>Offset in the source text of the i-th key of a mapping.</summary>
        public int KeyStartAt(int index) => entries[index].KeyStart;

        public IEnumerable<YamlNode> Children { get { foreach (var e in entries) yield return e.Node; } }
        public IEnumerable<string> Keys { get { foreach (var e in entries) yield return e.Key; } }

        /// <summary>The value for <paramref name="key"/>, or null if this isn't a mapping or has no such key.</summary>
        public YamlNode this[string key] => TryGet(key, out var n) ? n : null;

        public bool TryGet(string key, out YamlNode node)
        {
            int i = IndexOfKey(key);
            node = i < 0 ? null : entries[i].Node;
            return i >= 0;
        }

        public int IndexOfKey(string key)
        {
            if (Kind == YamlKind.Mapping)
                for (int i = 0; i < entries.Length; i++)
                    if (string.Equals(entries[i].Key, key, StringComparison.Ordinal)) return i;
            return -1;
        }

        internal void SetEntries(Entry[] e)
        {
            entries = e;
            foreach (var x in e) x.Node.Parent = this;
        }

        // ---- scalars ----

        /// <summary>The exact source text of the node (for scalars: including quotes).</summary>
        public string Raw => rawOverride ?? source.Substring(Start, Length);

        public ReadOnlySpan<char> RawSpan => rawOverride != null ? rawOverride.AsSpan() : source.AsSpan(Start, Length);

        /// <summary>The decoded scalar value (quotes and escapes removed, multi-line text folded).</summary>
        public string Value
        {
            get
            {
                if (Kind != YamlKind.Scalar) return null;
                return value ??= UnityYaml.DecodeScalar(RawSpan, Style);
            }
        }

        public bool IsEmpty => Kind == YamlKind.Scalar ? RawSpan.Length == 0 : Count == 0;

        internal void SetRawOverride(string raw, ScalarStyle style)
        {
            rawOverride = raw;
            Style = style;
            value = null;
        }

        ReadOnlySpan<char> NumberSpan => Style == ScalarStyle.Plain ? RawSpan.Trim() : Value.AsSpan().Trim();

        public float ToFloat(float fallback = 0f) =>
            float.TryParse(NumberSpan, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : fallback;

        public double ToDouble(double fallback = 0d) =>
            double.TryParse(NumberSpan, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : fallback;

        public int ToInt(int fallback = 0) =>
            int.TryParse(NumberSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : fallback;

        public long ToLong(long fallback = 0) =>
            long.TryParse(NumberSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? l : fallback;

        public ulong ToULong(ulong fallback = 0) =>
            ulong.TryParse(NumberSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? l : fallback;

        /// <summary>Unity writes bools as 0/1; also accepts true/false/yes/no.</summary>
        public bool ToBool(bool fallback = false)
        {
            var s = NumberSpan;
            if (s.Length == 0) return fallback;
            if (s.SequenceEqual("1") || s.Equals("true", StringComparison.OrdinalIgnoreCase) || s.Equals("yes", StringComparison.OrdinalIgnoreCase)) return true;
            if (s.SequenceEqual("0") || s.Equals("false", StringComparison.OrdinalIgnoreCase) || s.Equals("no", StringComparison.OrdinalIgnoreCase)) return false;
            return long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? l != 0 : fallback;
        }

        /// <summary>Decodes a hex blob such as <c>_typelessdata</c> or <c>m_IndexBuffer</c>.</summary>
        public byte[] HexToBytes() => Convert.FromHexString(NumberSpan);

        // ---- convenience for child values ----

        public float GetFloat(string key, float fallback = 0f) => TryGet(key, out var n) ? n.ToFloat(fallback) : fallback;
        public int GetInt(string key, int fallback = 0) => TryGet(key, out var n) ? n.ToInt(fallback) : fallback;
        public long GetLong(string key, long fallback = 0) => TryGet(key, out var n) ? n.ToLong(fallback) : fallback;
        public bool GetBool(string key, bool fallback = false) => TryGet(key, out var n) ? n.ToBool(fallback) : fallback;
        public string GetString(string key, string fallback = null) => TryGet(key, out var n) && n.IsScalar ? n.Value : fallback;

        public override string ToString() => Kind switch
        {
            YamlKind.Scalar => Raw,
            YamlKind.Mapping => $"Mapping[{Count}]",
            _ => $"Sequence[{Count}]",
        };
    }
}
