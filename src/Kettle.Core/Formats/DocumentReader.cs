using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Kettle.Serialization;

namespace Kettle.Formats
{
    /// <summary>
    /// Reads a Kettle scene / prefab / asset file back into the document model the engine's loaders consume
    /// (<see cref="UnityYamlFile"/>: same documents, class IDs, file IDs, field names and values). It writes the
    /// equivalent Unity YAML text and parses it with <see cref="UnityYaml"/>, so every node is a normal node.
    /// </summary>
    public static class DocumentReader
    {
        static readonly JsonDocumentOptions Options = new JsonDocumentOptions { MaxDepth = 512 };

        public static UnityYamlFile Read(byte[] json, string path, FormatContext ctx)
        {
            using var doc = JsonDocument.Parse(StripBom(json), Options);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("kettle", out var k) || !KettleFormat.TryParseKind(k.GetString(), out var kind))
                throw new InvalidDataException($"{path}: not a Kettle file");
            if (kind == KettleKind.Project || kind == KettleKind.Assets) throw new InvalidDataException($"{path}: a {k.GetString()} file is read with its own reader");
            CheckVersion(root, path);
            var y = new StringBuilder(json.Length + json.Length / 4);
            y.Append("%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n");
            if (root.TryGetProperty("objects", out var objs))
                foreach (var o in objs.EnumerateArray()) EmitDocument(y, o, true, ctx);
            return UnityYaml.Parse(y.ToString(), path, false);
        }

        internal static ReadOnlyMemory<byte> StripBom(byte[] b) =>
            b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF ? b.AsMemory(3) : b;

        internal static void CheckVersion(JsonElement root, string path)
        {
            if (root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.Number && v.GetInt32() > KettleFormat.Version)
                throw new InvalidDataException($"{path}: format version {v.GetInt32()} is newer than this reader ({KettleFormat.Version})");
        }

        // ------------------------------------------------------------------ documents

        internal static void EmitDocument(StringBuilder y, JsonElement o, bool restoreBookkeeping, FormatContext ctx)
        {
            long id = 0;
            string type = null;
            int cls = int.MinValue;
            bool stripped = false, verbatim = false, hasValue = false;
            JsonElement value = default;
            var fields = new List<(string key, JsonElement v)>();
            foreach (var p in o.EnumerateObject())
            {
                string n = p.Name;
                if (n.Length > 0 && n[0] == '$')
                {
                    switch (n)
                    {
                        case "$id": id = long.Parse(p.Value.GetRawText(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture); break;
                        case "$type": type = p.Value.GetString(); break;
                        case "$class": cls = p.Value.GetInt32(); break;
                        case "$stripped": stripped = p.Value.ValueKind == JsonValueKind.True; break;
                        case "$verbatim": verbatim = p.Value.ValueKind == JsonValueKind.True; break;
                        case "$value": value = p.Value; hasValue = true; break;
                        // "$script" and unknown "$" keys are informational
                    }
                    continue;
                }
                fields.Add((n, p.Value));
            }
            if (type == null) throw new InvalidDataException($"object {id} has no $type");
            if (cls == int.MinValue && !KettleFormat.ClassIds.TryGetValue(type, out cls)) throw new InvalidDataException($"object {id}: unknown type {type} and no $class");

            y.Append("--- !u!").Append(cls.ToString(CultureInfo.InvariantCulture)).Append(" &").Append(id.ToString(CultureInfo.InvariantCulture));
            if (stripped) y.Append(" stripped");
            y.Append('\n').Append(ValueCodec.YamlKey(type)).Append(':');
            if (hasValue) { EmitAfterKey(y, value, 0, ctx); return; }

            // the bookkeeping fields the writer left out
            List<string> order = null;
            if (restoreBookkeeping && !verbatim)
            {
                var keys = new List<string>(fields.Count);
                foreach (var f in fields) keys.Add(f.key);
                var full = ValueCodec.RestoreKeys(keys);
                if (full.Count != keys.Count) order = full;
            }
            if (fields.Count == 0 && order == null) { y.Append(" {}\n"); return; }
            y.Append('\n');

            bool texture = cls == 28, prefabInstance = cls == 1001;
            int fi = 0;
            int count = order?.Count ?? fields.Count;
            for (int i = 0; i < count; i++)
            {
                if (order != null && (fi >= fields.Count || !string.Equals(fields[fi].key, order[i], StringComparison.Ordinal)))
                {
                    // an inserted default
                    y.Append("  ").Append(order[i]).Append(':');
                    string def = ValueCodec.NoiseDefaults[order[i]];
                    if (def.Length > 0) y.Append(' ').Append(def);
                    y.Append('\n');
                    continue;
                }
                var (key, v) = fields[fi++];
                y.Append("  ").Append(ValueCodec.YamlKey(key)).Append(':');
                if (texture && key == "_typelessdata" && v.ValueKind == JsonValueKind.Object && v.TryGetProperty("$png", out var png))
                {
                    y.Append(' ').Append(TextureHex(fields, png.GetString(), ctx)).Append('\n');
                    continue;
                }
                if (prefabInstance && key == "m_Modification" && v.ValueKind == JsonValueKind.Object && v.GetPropertyCount() > 0)
                {
                    y.Append('\n');
                    EmitModification(y, v, 4, ctx);
                    continue;
                }
                EmitAfterKey(y, v, 2, ctx);
            }
        }

        static string TextureHex(List<(string key, JsonElement v)> fields, string png, FormatContext ctx)
        {
            int w = 0, h = 0, fmt = -1;
            foreach (var (key, v) in fields)
            {
                if (v.ValueKind != JsonValueKind.Number) continue;
                if (key == "m_Width") w = v.GetInt32();
                else if (key == "m_Height") h = v.GetInt32();
                else if (key == "m_TextureFormat") fmt = v.GetInt32();
            }
            if (ctx?.ReadSidecar == null) throw new InvalidDataException($"texture data in {png}, but no sidecar reader");
            byte[] raw = TexturePixels.FromPng(ctx.ReadSidecar(png), w, h, fmt);
            return Convert.ToHexStringLower(raw);
        }

        // ------------------------------------------------------------------ values

        /// <summary>Writes the rest of a <c>key:</c> line (and nested lines): <paramref name="col"/> is the key's column.</summary>
        internal static void EmitAfterKey(StringBuilder y, JsonElement v, int col, FormatContext ctx)
        {
            switch (v.ValueKind)
            {
                case JsonValueKind.Object:
                    if (v.GetPropertyCount() == 0) { y.Append(" {}\n"); return; }
                    y.Append('\n');
                    EmitEntries(y, v, col + 2, ctx);
                    return;
                case JsonValueKind.Array:
                    if (v.GetArrayLength() == 0) { y.Append(" []\n"); return; }
                    y.Append('\n');
                    EmitItems(y, v, col, ctx);   // Unity style: dashes at the key's column
                    return;
                default:
                    string s = ScalarYaml(v, ctx);
                    if (s.Length > 0) y.Append(' ').Append(s);
                    y.Append('\n');
                    return;
            }
        }

        static void EmitEntries(StringBuilder y, JsonElement obj, int col, FormatContext ctx, bool firstOnDashLine = false)
        {
            bool first = true;
            foreach (var p in obj.EnumerateObject())
            {
                if (!(first && firstOnDashLine)) y.Append(' ', col);
                first = false;
                y.Append(ValueCodec.YamlKey(p.Name)).Append(':');
                EmitAfterKey(y, p.Value, col, ctx);
            }
        }

        static void EmitItems(StringBuilder y, JsonElement arr, int col, FormatContext ctx)
        {
            foreach (var item in arr.EnumerateArray())
            {
                y.Append(' ', col).Append('-');
                switch (item.ValueKind)
                {
                    case JsonValueKind.Object:
                        if (item.GetPropertyCount() == 0) { y.Append(" {}\n"); break; }
                        y.Append(' ');
                        EmitEntries(y, item, col + 2, ctx, firstOnDashLine: true);
                        break;
                    case JsonValueKind.Array:
                        if (item.GetArrayLength() == 0) { y.Append(" []\n"); break; }
                        y.Append('\n');
                        EmitItems(y, item, col + 2, ctx);
                        break;
                    default:
                        string s = ScalarYaml(item, ctx);
                        if (s.Length > 0) y.Append(' ').Append(s);
                        y.Append('\n');
                        break;
                }
            }
        }

        /// <summary>A JSON scalar (number, string, null, true/false) as YAML text.</summary>
        internal static string ScalarYaml(JsonElement v, FormatContext ctx)
        {
            switch (v.ValueKind)
            {
                case JsonValueKind.Number: return v.GetRawText();
                case JsonValueKind.Null: return "{fileID: 0}";
                case JsonValueKind.True: return "true";
                case JsonValueKind.False: return "false";
                case JsonValueKind.String:
                    string s = v.GetString();
                    if (ValueCodec.TryParseRef(s, out var r)) return ValueCodec.RefToYaml(r, ctx);
                    return ValueCodec.YamlScalar(ValueCodec.UnescapeLiteral(s));
                default: throw new InvalidDataException($"unexpected JSON value {v.ValueKind}");
            }
        }

        // ------------------------------------------------------------------ prefab instances

        static void EmitModification(StringBuilder y, JsonElement mod, int col, FormatContext ctx)
        {
            foreach (var p in mod.EnumerateObject())
            {
                y.Append(' ', col).Append(ValueCodec.YamlKey(p.Name)).Append(':');
                if (p.Name == "m_Modifications" && p.Value.ValueKind == JsonValueKind.Object && p.Value.GetPropertyCount() > 0)
                {
                    y.Append('\n');
                    foreach (var t in p.Value.EnumerateObject())
                    {
                        if (!ValueCodec.TryParseRef(t.Name, out var target)) throw new InvalidDataException($"modification target '{t.Name}' is not a reference");
                        string targetYaml = ValueCodec.RefToYaml(target, ctx);
                        foreach (var m in t.Value.EnumerateObject())
                        {
                            string value, objRef;
                            var v = m.Value;
                            if (v.ValueKind == JsonValueKind.Object)
                            {
                                value = ModScalar(v.GetProperty("$value"), ctx);
                                objRef = ScalarOrFlow(v.GetProperty("$ref"), ctx);
                            }
                            else if (v.ValueKind == JsonValueKind.String && ValueCodec.TryParseRef(v.GetString(), out var r))
                            {
                                value = "";
                                objRef = ValueCodec.RefToYaml(r, ctx);
                            }
                            else if (v.ValueKind == JsonValueKind.Null) { value = ""; objRef = "{fileID: 0}"; }
                            else { value = ModScalar(v, ctx); objRef = "{fileID: 0}"; }
                            y.Append(' ', col).Append("- target: ").Append(targetYaml).Append('\n');
                            y.Append(' ', col + 2).Append("propertyPath: ").Append(ValueCodec.YamlScalar(ValueCodec.UnityPath(m.Name))).Append('\n');
                            y.Append(' ', col + 2).Append("value:");
                            if (value.Length > 0) y.Append(' ').Append(value);
                            y.Append('\n');
                            y.Append(' ', col + 2).Append("objectReference: ").Append(objRef).Append('\n');
                        }
                    }
                    continue;
                }
                EmitAfterKey(y, p.Value, col, ctx);
            }
        }

        static string ModScalar(JsonElement v, FormatContext ctx)
        {
            if (v.ValueKind == JsonValueKind.Number) return v.GetRawText();
            if (v.ValueKind == JsonValueKind.String) return ValueCodec.YamlScalar(ValueCodec.UnescapeLiteral(v.GetString()));
            return ScalarYaml(v, ctx);
        }

        // a reference / scalar on one line, or a small mapping as a flow mapping
        static string ScalarOrFlow(JsonElement v, FormatContext ctx)
        {
            if (v.ValueKind != JsonValueKind.Object) return ScalarYaml(v, ctx);
            var sb = new StringBuilder("{");
            bool first = true;
            foreach (var p in v.EnumerateObject())
            {
                if (!first) sb.Append(", ");
                first = false;
                sb.Append(ValueCodec.YamlKey(p.Name)).Append(": ").Append(ScalarOrFlow(p.Value, ctx));
            }
            return sb.Append('}').ToString();
        }
    }
}
