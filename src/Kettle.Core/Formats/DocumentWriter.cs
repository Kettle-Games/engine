using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Kettle.Serialization;

namespace Kettle.Formats
{
    /// <summary>
    /// Writes a parsed Unity YAML file (scene, prefab, native asset) as a Kettle JSON file (docs/Formats.md).
    /// <see cref="DocumentReader"/> reads it back into the same documents, fields and file IDs.
    /// </summary>
    public static class DocumentWriter
    {
        /// <summary>Longest single-line rendering of a nested value before it is split over lines.</summary>
        const int InlineWidth = 120;

        public static string Write(UnityYamlFile file, KettleKind kind, FormatContext ctx)
        {
            foreach (var d in file.Documents)
                if (d.ClassId < 0) throw new NotSupportedException("a document without a '--- !u!' header");
            var sb = new StringBuilder(Math.Max(256, file.Text.Length));
            sb.Append("{\n  \"kettle\": \"").Append(KettleFormat.KindName(kind)).Append("\",\n  \"version\": ")
              .Append(KettleFormat.Version).Append(",\n  \"objects\": [");
            for (int i = 0; i < file.Documents.Count; i++)
            {
                sb.Append(i == 0 ? "\n" : ",\n");
                WriteDocument(sb, file.Documents[i], 4, kind != KettleKind.Project, ctx);
            }
            sb.Append(file.Documents.Count > 0 ? "\n  ]\n}\n" : "]\n}\n");
            return sb.ToString();
        }

        /// <summary>One document as a JSON object at <paramref name="indent"/> (used by the project settings file too).</summary>
        internal static void WriteDocument(StringBuilder sb, UnityYamlDocument d, int indent, bool leaveOutBookkeeping, FormatContext ctx)
        {
            var stats = ctx?.Stats;
            if (stats != null) stats.Documents++;
            var root = d.Root;
            if (d.TypeName == null || root == null || d.Body == null || !d.Body.IsMapping || d.Body.Count != 1)
                throw new NotSupportedException($"document &{d.FileId} has no single top-level type key");

            string pad = new string(' ', indent), inner = new string(' ', indent + 2);
            sb.Append(pad).Append("{\n");
            sb.Append(inner).Append("\"$id\": ").Append(d.FileId.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\n").Append(inner).Append("\"$type\": ");
            ValueCodec.AppendJsonString(sb, d.TypeName);
            if (!KettleFormat.ClassIds.TryGetValue(d.TypeName, out int cls) || cls != d.ClassId)
                sb.Append(",\n").Append(inner).Append("\"$class\": ").Append(d.ClassId.ToString(CultureInfo.InvariantCulture));
            if (d.Stripped) sb.Append(",\n").Append(inner).Append("\"$stripped\": true");

            if (!root.IsMapping)
            {
                sb.Append(",\n").Append(inner).Append("\"$value\": ");
                WriteValue(sb, root, indent + 2, ctx);
                sb.Append('\n').Append(pad).Append('}');
                return;
            }

            // which fields to write: Unity's bookkeeping fields at their default values are left out when the
            // reader's rule puts exactly them back; otherwise everything is written (and marked if the rule would add)
            var keys = new List<string>(root.Count);
            for (int i = 0; i < root.Count; i++) keys.Add(root.KeyAt(i));
            var skip = new bool[root.Count];
            if (leaveOutBookkeeping)
            {
                var kept = new List<string>(root.Count);
                for (int i = 0; i < root.Count; i++)
                {
                    skip[i] = ValueCodec.IsNoiseDefault(keys[i], root[i]);
                    if (!skip[i]) kept.Add(keys[i]);
                }
                if (!ValueCodec.SameKeys(ValueCodec.RestoreKeys(kept), keys))
                {
                    Array.Clear(skip);
                    if (!ValueCodec.SameKeys(ValueCodec.RestoreKeys(keys), keys))
                    {
                        sb.Append(",\n").Append(inner).Append("\"$verbatim\": true");
                        if (stats != null) stats.VerbatimDocuments++;
                    }
                }
            }

            // informational: the script's class name when Unity didn't write one
            var script = root["m_Script"];
            if (ctx?.ScriptName != null && script != null && script.IsMapping && script["guid"] is YamlNode sg && sg.IsScalar
                && string.IsNullOrEmpty(root.GetString("m_EditorClassIdentifier", "")))
            {
                string name = ctx.ScriptName(sg.Value);
                if (!string.IsNullOrEmpty(name)) { sb.Append(",\n").Append(inner).Append("\"$script\": "); ValueCodec.AppendJsonString(sb, name); }
            }

            bool texture = d.ClassId == 28;
            bool prefabInstance = d.ClassId == 1001;
            for (int i = 0; i < root.Count; i++)
            {
                if (skip[i]) continue;
                sb.Append(",\n").Append(inner);
                ValueCodec.AppendJsonString(sb, keys[i]);
                sb.Append(": ");
                if (texture && keys[i] == "_typelessdata" && TryWriteTextureSidecar(sb, d, ctx)) continue;
                if (prefabInstance && keys[i] == "m_Modification" && root[i].IsMapping && root[i].Count > 0)
                {
                    WriteModification(sb, root[i], indent + 2, ctx);
                    continue;
                }
                WriteValue(sb, root[i], indent + 2, ctx);
            }
            sb.Append('\n').Append(pad).Append('}');
        }

        // ------------------------------------------------------------------ values

        /// <summary>Writes a value whose first character goes at the current position; nested lines are indented from <paramref name="indent"/>.</summary>
        internal static void WriteValue(StringBuilder sb, YamlNode n, int indent, FormatContext ctx)
        {
            if (n.IsScalar) { WriteScalar(sb, n.Value); return; }
            if (ValueCodec.TryEncodeRef(n, ctx, out string r, out _))
            {
                if (r == null) sb.Append("null"); else ValueCodec.AppendJsonString(sb, r);
                return;
            }
            if (n.Count == 0) { sb.Append(n.IsMapping ? "{}" : "[]"); return; }

            int mark = sb.Length;
            if (TryInline(sb, n, ctx, mark + InlineWidth)) return;
            sb.Length = mark;

            string inner = new string(' ', indent + 2);
            sb.Append(n.IsMapping ? '{' : '[');
            for (int i = 0; i < n.Count; i++)
            {
                sb.Append(i == 0 ? "\n" : ",\n").Append(inner);
                if (n.IsMapping) { ValueCodec.AppendJsonString(sb, n.KeyAt(i)); sb.Append(": "); }
                WriteValue(sb, n[i], indent + 2, ctx);
            }
            sb.Append('\n').Append(' ', indent).Append(n.IsMapping ? '}' : ']');
        }

        internal static void WriteScalar(StringBuilder sb, string v)
        {
            if (ValueCodec.IsJsonNumber(v)) sb.Append(v);
            else ValueCodec.AppendJsonString(sb, ValueCodec.EscapeLiteral(v));
        }

        // Single-line form, abandoned (false) once it runs past `limit`.
        static bool TryInline(StringBuilder sb, YamlNode n, FormatContext ctx, int limit)
        {
            if (n.IsScalar) { WriteScalar(sb, n.Value); return sb.Length <= limit; }
            if (ValueCodec.TryEncodeRef(n, ctx, out string r, out _))
            {
                if (r == null) sb.Append("null"); else ValueCodec.AppendJsonString(sb, r);
                return sb.Length <= limit;
            }
            if (n.Count == 0) { sb.Append(n.IsMapping ? "{}" : "[]"); return sb.Length <= limit; }
            sb.Append(n.IsMapping ? '{' : '[');
            for (int i = 0; i < n.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                if (n.IsMapping) { ValueCodec.AppendJsonString(sb, n.KeyAt(i)); sb.Append(": "); }
                if (!TryInline(sb, n[i], ctx, limit)) return false;
                if (sb.Length > limit) return false;
            }
            sb.Append(n.IsMapping ? '}' : ']');
            return sb.Length <= limit;
        }

        // ------------------------------------------------------------------ prefab instances

        // m_Modification with its m_Modifications list as { target: { path: value } } (readable property paths)
        static void WriteModification(StringBuilder sb, YamlNode mod, int indent, FormatContext ctx)
        {
            string inner = new string(' ', indent + 2);
            sb.Append('{');
            for (int i = 0; i < mod.Count; i++)
            {
                sb.Append(i == 0 ? "\n" : ",\n").Append(inner);
                ValueCodec.AppendJsonString(sb, mod.KeyAt(i));
                sb.Append(": ");
                if (mod.KeyAt(i) == "m_Modifications" && mod[i].IsSequence && mod[i].Count > 0)
                {
                    if (ctx?.Stats != null) ctx.Stats.ModificationLists++;
                    int mark = sb.Length;
                    if (TryWriteModifications(sb, mod[i], indent + 2, ctx)) continue;
                    sb.Length = mark;
                    if (ctx?.Stats != null) ctx.Stats.ModificationFallbacks++;
                }
                WriteValue(sb, mod[i], indent + 2, ctx);
            }
            sb.Append('\n').Append(' ', indent).Append('}');
        }

        static bool TryWriteModifications(StringBuilder sb, YamlNode list, int indent, FormatContext ctx)
        {
            // group by target (each target once, contiguous), unique paths within a target
            var groups = new List<(string target, List<(string path, YamlNode value, YamlNode objRef)> items)>();
            var seenTargets = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> paths = null;
            for (int i = 0; i < list.Count; i++)
            {
                var m = list[i];
                if (!m.IsMapping || m.Count != 4 || m.KeyAt(0) != "target" || m.KeyAt(1) != "propertyPath" || m.KeyAt(2) != "value" || m.KeyAt(3) != "objectReference")
                    return false;
                if (!ValueCodec.TryEncodeRef(m[0], ctx, out string target, out _) || target == null) return false;
                if (!m[1].IsScalar || !m[2].IsScalar) return false;
                string path = ValueCodec.PrettyPath(m[1].Value);
                if (path == null || path.Length == 0 || path[0] == '$') return false;
                if (groups.Count == 0 || groups[^1].target != target)
                {
                    if (!seenTargets.Add(target)) return false;
                    groups.Add((target, new List<(string, YamlNode, YamlNode)>()));
                    paths = new HashSet<string>(StringComparer.Ordinal);
                }
                if (!paths.Add(path)) return false;
                groups[^1].items.Add((path, m[2], m[3]));
            }

            string inner = new string(' ', indent + 2), inner2 = new string(' ', indent + 4);
            sb.Append('{');
            for (int g = 0; g < groups.Count; g++)
            {
                sb.Append(g == 0 ? "\n" : ",\n").Append(inner);
                ValueCodec.AppendJsonString(sb, groups[g].target);
                sb.Append(": {");
                var items = groups[g].items;
                for (int i = 0; i < items.Count; i++)
                {
                    sb.Append(i == 0 ? "\n" : ",\n").Append(inner2);
                    ValueCodec.AppendJsonString(sb, items[i].path);
                    sb.Append(": ");
                    WriteModValue(sb, items[i].value, items[i].objRef, ctx);
                }
                sb.Append('\n').Append(inner).Append('}');
            }
            sb.Append('\n').Append(' ', indent).Append('}');
            return true;
        }

        // value with a null object reference → the value; empty value with a reference → the reference;
        // anything else → {"$value": v, "$ref": r}
        static void WriteModValue(StringBuilder sb, YamlNode value, YamlNode objRef, FormatContext ctx)
        {
            bool refEncodes = ValueCodec.TryEncodeRef(objRef, ctx, out string r, out _);
            if (refEncodes && r == null) { if (value.IsEmpty) sb.Append("null"); else WriteScalar(sb, value.Value); return; }
            if (refEncodes && value.IsEmpty) { ValueCodec.AppendJsonString(sb, r); return; }
            sb.Append("{\"$value\": ");
            WriteScalar(sb, value.Value);
            sb.Append(", \"$ref\": ");
            WriteValue(sb, objRef, 0, ctx);
            sb.Append('}');
        }

        // ------------------------------------------------------------------ texture pixels → PNG

        static bool TryWriteTextureSidecar(StringBuilder sb, UnityYamlDocument d, FormatContext ctx)
        {
            if (ctx?.WriteSidecar == null) { if (ctx?.Stats != null) ctx.Stats.InlineTextures++; return false; }
            var b = d.Root;
            var data = b["_typelessdata"];
            int w = b.GetInt("m_Width", 0), h = b.GetInt("m_Height", 0), fmt = b.GetInt("m_TextureFormat", -1);
            int bpp = TexturePixels.BytesPerPixel(fmt);
            if (data == null || !data.IsScalar || data.Style != ScalarStyle.Plain || w <= 0 || h <= 0 || bpp == 0
                || b.GetInt("m_MipCount", 1) != 1 || b.GetInt("image data", -1) != w * h * bpp)
            { if (ctx.Stats != null) ctx.Stats.InlineTextures++; return false; }
            var hex = data.RawSpan;
            if (hex.Length != w * h * bpp * 2) { if (ctx.Stats != null) ctx.Stats.InlineTextures++; return false; }
            foreach (char c in hex)
                if (!(char.IsAsciiDigit(c) || (c >= 'a' && c <= 'f'))) { if (ctx.Stats != null) ctx.Stats.InlineTextures++; return false; }

            byte[] raw = Convert.FromHexString(hex);
            byte[] png = TexturePixels.ToPng(raw, w, h, fmt);
            string name = SidecarName(ctx.SidecarBase ?? "texture", b.GetString("m_Name", ""), d.FileId);
            lock (ctx) { ctx.SidecarNames ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase); if (!ctx.SidecarNames.Add(name)) ctx.SidecarNames.Add(name = SidecarName(ctx.SidecarBase ?? "texture", "", d.FileId)); }
            ctx.WriteSidecar(name, png);
            if (ctx.Stats != null) ctx.Stats.Sidecars++;
            sb.Append("{\"$png\": ");
            ValueCodec.AppendJsonString(sb, name);
            sb.Append('}');
            return true;
        }

        static string SidecarName(string baseName, string texName, long fileId)
        {
            // "<asset name>.<texture name>.png", without repeating the asset name ("LiberationSans SDF.Atlas.png")
            if (texName.StartsWith(baseName, StringComparison.Ordinal)) texName = texName.Substring(baseName.Length).Trim(' ', '-', '_', '.');
            var sb = new StringBuilder(baseName.Length + texName.Length + 8).Append(baseName).Append('.');
            bool any = false;
            foreach (char c in texName)
            {
                if (char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_') { sb.Append(c); any = true; }
            }
            if (!any) sb.Append(fileId.ToString(CultureInfo.InvariantCulture));
            return sb.Append(".png").ToString();
        }
    }
}
