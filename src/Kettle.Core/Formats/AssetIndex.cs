using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Kettle.Serialization;

namespace Kettle.Formats
{
    /// <summary>One asset of <c>kettle.assets.json</c>.</summary>
    public sealed class AssetIndexEntry
    {
        /// <summary>Unity-style asset path (<c>Assets/...</c>, <c>Packages/name/...</c>).</summary>
        public string Path;
        /// <summary>The asset ID: the GUID Unity gave it (32 lower-case hex digits).</summary>
        public string Guid;
        /// <summary>Importer type name (<c>TextureImporter</c>...); <c>DefaultImporter</c> when the file doesn't say.</summary>
        public string Importer = "DefaultImporter";
        public bool Folder;
        /// <summary>The file is not in the project (a script of a Unity package Kettle provides itself): only the ID and path are kept.</summary>
        public bool External;
        internal JsonElement Settings;   // reader: the "settings" object (default when absent)
        internal bool HasSettings;
        string metaYaml;

        /// <summary>The entry as the text of a Unity .meta file (guid + importer section with the kept settings), so code that
        /// reads importer settings from metas works unchanged.</summary>
        public string MetaYaml => metaYaml;

        public UnityYamlFile ParseMeta(string metaPath = null) => UnityYaml.Parse(metaYaml, metaPath, false);

        internal void BuildMetaYaml(FormatContext ctx)
        {
            var y = new StringBuilder(128).Append("fileFormatVersion: 2\nguid: ").Append(Guid).Append('\n');
            if (Folder) y.Append("folderAsset: yes\n");
            y.Append(ValueCodec.YamlKey(Importer)).Append(':');
            if (HasSettings && Settings.ValueKind == JsonValueKind.Object && Settings.GetPropertyCount() > 0)
                DocumentReader.EmitAfterKey(y, Settings, 0, ctx);
            else y.Append(" {}\n");
            metaYaml = y.ToString();
        }
    }

    /// <summary>
    /// <c>kettle.assets.json</c>: every asset's ID (the GUID from its .meta) and the import settings Kettle still uses,
    /// one line per asset, sorted by path (docs/Formats.md, "Asset IDs").
    /// </summary>
    public static class AssetIndex
    {
        /// <summary>A whitelist node: null children = keep the whole value.</summary>
        sealed class Spec
        {
            public Dictionary<string, Spec> Children;
            public static Spec Build(params string[] paths)
            {
                var root = new Spec { Children = new Dictionary<string, Spec>(StringComparer.Ordinal) };
                foreach (var p in paths)
                {
                    var cur = root;
                    var parts = p.Split('.');
                    for (int i = 0; i < parts.Length; i++)
                    {
                        cur.Children ??= new Dictionary<string, Spec>(StringComparer.Ordinal);
                        if (!cur.Children.TryGetValue(parts[i], out var next)) cur.Children[parts[i]] = next = new Spec();
                        if (i < parts.Length - 1 && next.Children == null) next.Children = new Dictionary<string, Spec>(StringComparer.Ordinal);
                        cur = next;
                    }
                }
                return root;
            }
        }

        /// <summary>
        /// Import settings that still matter, by importer (paths into the importer section; lists apply the rest of the
        /// path to every item). Everything else in a .meta (Unity's platform, compression, editor and bundling settings)
        /// is left out. The engine reads every one of these today except where noted in docs/Formats.md.
        /// </summary>
        static readonly Dictionary<string, Spec> Kept = new Dictionary<string, Spec>(StringComparer.Ordinal)
        {
            ["TextureImporter"] = Spec.Build(
                "textureType", "textureShape", "mipmaps.enableMipMap", "mipmaps.sRGBTexture", "maxTextureSize", "nPOTScale",
                "textureSettings.filterMode", "textureSettings.aniso", "textureSettings.mipBias", "textureSettings.wrapU",
                "textureSettings.wrapV", "textureSettings.wrapW", "alphaIsTransparency", "isReadable",
                "spriteMode", "spritePixelsToUnits", "alignment", "spritePivot", "spriteBorder",
                "platformSettings.buildTarget", "platformSettings.maxTextureSize", "platformSettings.overridden",
                "spriteSheet.sprites.name", "spriteSheet.sprites.rect", "spriteSheet.sprites.alignment", "spriteSheet.sprites.pivot",
                "spriteSheet.sprites.border", "spriteSheet.sprites.internalID", "internalIDToNameTable", "fileIDToRecycleName"),
            ["MonoImporter"] = Spec.Build("executionOrder"),
            ["NativeFormatImporter"] = Spec.Build("mainObjectFileID"),
            ["ModelImporter"] = Spec.Build("meshes.globalScale", "meshes.useFileScale", "meshes.isReadable", "internalIDToNameTable", "fileIDToRecycleName"),
            ["AudioImporter"] = Spec.Build("defaultSettings.loadType", "defaultSettings.preloadAudioData", "forceToMono", "normalize", "loadInBackground", "ambisonic", "3D"),
            ["ScriptedImporter"] = Spec.Build("script", "importSettings", "instantiationSettings"),
            ["TrueTypeFontImporter"] = Spec.Build("fontSize", "fontNames", "fontRenderingMode", "characterSpacing", "characterPadding"),
            ["ShaderImporter"] = Spec.Build("defaultTextures", "nonModifiableTextures"),
        };

        /// <summary>Top-level settings left out when they hold Unity's (and the engine's) default.</summary>
        static readonly Dictionary<(string, string), string> Defaults = new Dictionary<(string, string), string>
        {
            { ("MonoImporter", "executionOrder"), "0" },
        };

        // ------------------------------------------------------------------ writing

        /// <summary>The importer section of a parsed .meta (and its type), or null.</summary>
        public static YamlNode ImporterOf(UnityYamlFile meta, out string type)
        {
            type = null;
            var root = meta?.First?.Root;
            if (root == null || !root.IsMapping) return null;
            for (int i = 0; i < root.Count; i++)
                if (root.KeyAt(i).EndsWith("Importer", StringComparison.Ordinal)) { type = root.KeyAt(i); return root[i]; }
            return null;
        }

        public static bool IsFolder(UnityYamlFile meta) => meta?.First?.Root?.GetString("folderAsset") == "yes";

        /// <summary>The kept settings of an importer section as one-line JSON (<c>"key": value</c> pairs, comma-separated), or "" when none.
        /// <paramref name="dropped"/> counts the importer's keys that were left out.</summary>
        public static List<(string key, string json)> KeptSettings(string importerType, YamlNode importer, FormatContext ctx, Action<string> dropped = null)
        {
            var list = new List<(string, string)>();
            if (importer == null || !importer.IsMapping) return list;
            Kept.TryGetValue(importerType ?? "", out var spec);
            for (int i = 0; i < importer.Count; i++)
            {
                string key = importer.KeyAt(i);
                Spec child = null;
                if (spec?.Children == null || !spec.Children.TryGetValue(key, out child)) { dropped?.Invoke(key); continue; }
                var v = importer[i];
                if (Defaults.TryGetValue((importerType, key), out var def) && v.IsScalar && v.Value == def) continue;
                if (!v.IsScalar && v.Count == 0) continue;   // empty lists / tables: the same as absent
                var sb = new StringBuilder();
                if (!WriteFiltered(sb, v, child, ctx, dropped == null ? null : k => dropped(key + "." + k))) continue;
                list.Add((key, sb.ToString()));
            }
            return list;
        }

        // compact JSON of `n` keeping what `spec` allows; false if nothing is left of a filtered mapping
        static bool WriteFiltered(StringBuilder sb, YamlNode n, Spec spec, FormatContext ctx, Action<string> dropped)
        {
            if (n.IsScalar) { DocumentWriter.WriteScalar(sb, n.Value); return true; }
            if (ValueCodec.TryEncodeRef(n, ctx, out string r, out _)) { if (r == null) sb.Append("null"); else ValueCodec.AppendJsonString(sb, r); return true; }
            if (n.IsSequence)
            {
                sb.Append('[');
                for (int i = 0; i < n.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    int mark = sb.Length;
                    if (!WriteFiltered(sb, n[i], spec, ctx, i == 0 ? dropped : null)) { sb.Length = mark; sb.Append("{}"); }
                }
                sb.Append(']');
                return true;
            }
            bool any = false;
            sb.Append('{');
            for (int i = 0; i < n.Count; i++)
            {
                Spec child = null;
                if (spec?.Children != null && !spec.Children.TryGetValue(n.KeyAt(i), out child)) { dropped?.Invoke(n.KeyAt(i)); continue; }
                int mark = sb.Length;
                if (any) sb.Append(", ");
                ValueCodec.AppendJsonString(sb, n.KeyAt(i));
                sb.Append(": ");
                if (!WriteFiltered(sb, n[i], child, ctx, null)) { sb.Length = mark; continue; }
                any = true;
            }
            sb.Append('}');
            return any || spec?.Children == null;
        }

        public sealed class Source
        {
            public string Path, Guid;
            public bool External;
            public UnityYamlFile Meta;   // null: no settings (e.g. only the GUID is known)
            public string ImporterType;  // when Meta is null
        }

        public static string Write(IEnumerable<Source> sources, FormatContext ctx)
        {
            var list = new List<Source>(sources);
            list.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
            var sb = new StringBuilder(list.Count * 96 + 256);
            sb.Append("{\n  \"kettle\": \"assets\",\n  \"version\": ").Append(KettleFormat.Version).Append(",\n  \"assets\": {");
            var line = new StringBuilder(256);
            for (int i = 0; i < list.Count; i++)
            {
                var s = list[i];
                var imp = ImporterOf(s.Meta, out string type);
                type ??= s.ImporterType ?? "DefaultImporter";
                var settings = KeptSettings(type, imp, ctx);
                line.Clear();
                line.Append("{\"id\": \"").Append(s.Guid).Append('"');
                if (type != "DefaultImporter") { line.Append(", \"importer\": "); ValueCodec.AppendJsonString(line, type); }
                if (IsFolder(s.Meta)) line.Append(", \"folder\": true");
                if (s.External) line.Append(", \"external\": true");
                int head = line.Length;
                if (settings.Count > 0)
                {
                    line.Append(", \"settings\": {");
                    for (int j = 0; j < settings.Count; j++)
                    {
                        if (j > 0) line.Append(", ");
                        ValueCodec.AppendJsonString(line, settings[j].key);
                        line.Append(": ").Append(settings[j].json);
                    }
                    line.Append('}');
                }
                line.Append('}');
                sb.Append(i == 0 ? "\n" : ",\n").Append("    ");
                ValueCodec.AppendJsonString(sb, s.Path);
                sb.Append(": ");
                if (line.Length <= 200 || settings.Count == 0) { sb.Append(line); continue; }
                // long settings (sprite sheets): one setting per line
                sb.Append(line, 0, head).Append(", \"settings\": {");
                for (int j = 0; j < settings.Count; j++)
                {
                    sb.Append(j == 0 ? "\n" : ",\n").Append("      ");
                    ValueCodec.AppendJsonString(sb, settings[j].key);
                    sb.Append(": ").Append(settings[j].json);
                }
                sb.Append("\n    }}");
            }
            sb.Append(list.Count > 0 ? "\n  }\n}\n" : "}\n}\n");
            return sb.ToString();
        }

        // ------------------------------------------------------------------ reading

        public static List<AssetIndexEntry> Read(byte[] json, string path, FormatContext ctx)
        {
            // the entries keep JsonElements only while building their meta text
            using var doc = JsonDocument.Parse(DocumentReader.StripBom(json), new JsonDocumentOptions { MaxDepth = 256 });
            var root = doc.RootElement;
            if (!root.TryGetProperty("kettle", out var k) || k.GetString() != "assets") throw new InvalidDataException($"{path}: not a Kettle asset index");
            DocumentReader.CheckVersion(root, path);
            var list = new List<AssetIndexEntry>();
            if (!root.TryGetProperty("assets", out var assets)) return list;
            foreach (var p in assets.EnumerateObject())
            {
                var v = p.Value;
                var e = new AssetIndexEntry { Path = p.Name, Guid = v.GetProperty("id").GetString().ToLowerInvariant() };
                if (v.TryGetProperty("importer", out var imp)) e.Importer = imp.GetString();
                if (v.TryGetProperty("folder", out var f)) e.Folder = f.ValueKind == JsonValueKind.True;
                if (v.TryGetProperty("external", out var x)) e.External = x.ValueKind == JsonValueKind.True;
                if (v.TryGetProperty("settings", out var s)) { e.Settings = s; e.HasSettings = true; }
                list.Add(e);
            }
            // references inside settings derive their type from the index itself
            var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in list) paths[e.Guid] = e.Path;
            var outer = ctx?.AssetPathOfGuid;
            var local = new FormatContext { AssetPathOfGuid = g => paths.TryGetValue(g, out var p) ? p : outer?.Invoke(g), ReadSidecar = ctx?.ReadSidecar };
            foreach (var e in list)
            {
                e.BuildMetaYaml(local);
                e.Settings = default;
                e.HasSettings = false;
            }
            return list;
        }

        public static List<AssetIndexEntry> Load(string indexPath) =>
            Read(File.ReadAllBytes(indexPath), indexPath, FormatContext.ForFile(indexPath));

        /// <summary>Adds assets to an index file (a scene made in the editor), keeping every entry it has; the entries
        /// added are returned with their meta text, for the asset database. An asset already listed keeps its ID.</summary>
        public static List<AssetIndexEntry> Add(string indexPath, IEnumerable<Source> added)
        {
            var ctx = FormatContext.ForFile(indexPath);
            var old = File.Exists(indexPath) ? Load(indexPath) : new List<AssetIndexEntry>();
            var sources = new List<Source>(old.Count + 4);
            var have = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in old) { sources.Add(new Source { Path = e.Path, Guid = e.Guid, External = e.External, Meta = e.ParseMeta() }); have.Add(e.Path); }
            var fresh = new HashSet<string>(StringComparer.Ordinal);
            foreach (var s in added) if (have.Add(s.Path)) { sources.Add(s); fresh.Add(s.Path); }
            File.WriteAllText(indexPath, Write(sources, ctx));
            var now = Load(indexPath);
            now.RemoveAll(e => !fresh.Contains(e.Path));
            return now;
        }
    }
}
