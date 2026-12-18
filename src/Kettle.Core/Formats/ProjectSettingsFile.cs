using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Kettle.Serialization;

namespace Kettle.Formats
{
    /// <summary>
    /// <c>kettle.project.json</c>: the ProjectSettings files Kettle reads, one section per Unity file (same document,
    /// same field names), so the engine's settings readers work unchanged on either source.
    /// </summary>
    public static class ProjectSettingsFile
    {
        /// <summary>The ProjectSettings files that move into the Kettle file (by base name). The engine reads the first six;
        /// ProjectSettings (player: product name, colour space, resolution) and AudioManager are kept for the next steps.</summary>
        public static readonly string[] Sections =
        {
            "TagManager", "TimeManager", "DynamicsManager", "QualitySettings", "GraphicsSettings", "EditorBuildSettings",
            "ProjectSettings", "AudioManager",
        };

        public static string Write(IList<(string name, UnityYamlFile file)> sections, FormatContext ctx)
        {
            var sb = new StringBuilder(64 * 1024);
            sb.Append("{\n  \"kettle\": \"project\",\n  \"version\": ").Append(KettleFormat.Version).Append(",\n  \"settings\": {");
            for (int i = 0; i < sections.Count; i++)
            {
                var (name, file) = sections[i];
                foreach (var d in file.Documents)
                    if (d.ClassId < 0) throw new NotSupportedException($"{name}: a document without a header");
                sb.Append(i == 0 ? "\n" : ",\n").Append("    ");
                ValueCodec.AppendJsonString(sb, name);
                sb.Append(": ");
                if (file.Documents.Count == 1)
                {
                    int mark = sb.Length;
                    DocumentWriter.WriteDocument(sb, file.Documents[0], 4, false, ctx);
                    // WriteDocument indents its first line; here the object follows the key
                    sb.Remove(mark, 4);
                }
                else
                {
                    sb.Append('[');
                    for (int j = 0; j < file.Documents.Count; j++)
                    {
                        sb.Append(j == 0 ? "\n" : ",\n");
                        DocumentWriter.WriteDocument(sb, file.Documents[j], 6, false, ctx);
                    }
                    sb.Append("\n    ]");
                }
            }
            sb.Append(sections.Count > 0 ? "\n  }\n}\n" : "}\n}\n");
            return sb.ToString();
        }

        /// <summary>Every section as its own file (named like the Unity file it came from).</summary>
        public static Dictionary<string, UnityYamlFile> Read(byte[] json, string path, FormatContext ctx)
        {
            using var doc = JsonDocument.Parse(DocumentReader.StripBom(json), new JsonDocumentOptions { MaxDepth = 512 });
            var root = doc.RootElement;
            // a project file without the "kettle" marker is a `kettle new` / G1 project: its settings are plain values
            // (title...), and a converted section (an object with "$type") is read the same way
            bool converted = root.TryGetProperty("kettle", out var k);
            if (converted && k.GetString() != "project") throw new InvalidDataException($"{path}: not a Kettle project file");
            if (converted) DocumentReader.CheckVersion(root, path);
            var result = new Dictionary<string, UnityYamlFile>(StringComparer.OrdinalIgnoreCase);
            if (!root.TryGetProperty("settings", out var settings) || settings.ValueKind != JsonValueKind.Object) return result;
            foreach (var s in settings.EnumerateObject())
            {
                if (!converted && !(s.Value.ValueKind == JsonValueKind.Object && s.Value.TryGetProperty("$type", out _))
                    && !(s.Value.ValueKind == JsonValueKind.Array)) continue;
                var y = new StringBuilder(4096).Append("%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n");
                if (s.Value.ValueKind == JsonValueKind.Array)
                    foreach (var o in s.Value.EnumerateArray()) DocumentReader.EmitDocument(y, o, false, ctx);
                else DocumentReader.EmitDocument(y, s.Value, false, ctx);
                result[s.Name] = UnityYaml.Parse(y.ToString(), Path.Combine(Path.GetDirectoryName(path) ?? "", "ProjectSettings", s.Name + ".asset"), false);
            }
            return result;
        }

        static readonly object cacheLock = new object();
        static string cachedPath;
        static DateTime cachedTime;
        static Dictionary<string, UnityYamlFile> cached;

        /// <summary>
        /// A ProjectSettings file by base name (<c>"TagManager"</c>): <c>ProjectSettings/TagManager.asset</c> when it exists
        /// (Unity projects, unchanged behaviour), else the section of <c>kettle.project.json</c>; null if neither has it.
        /// </summary>
        public static UnityYamlFile Load(string projectRoot, string name)
        {
            string unity = Path.Combine(projectRoot, "ProjectSettings", name + ".asset");
            if (File.Exists(unity)) return UnityYamlFile.Load(unity);
            string kettle = Path.Combine(projectRoot, KettleFormat.ProjectFileName);
            if (!File.Exists(kettle)) return null;
            lock (cacheLock)
            {
                var t = File.GetLastWriteTimeUtc(kettle);
                if (cached == null || cachedPath != kettle || cachedTime != t)
                {
                    cached = Read(File.ReadAllBytes(kettle), kettle, FormatContext.ForFile(kettle));
                    cachedPath = kettle;
                    cachedTime = t;
                }
                return cached.TryGetValue(name, out var f) ? f : null;
            }
        }
    }
}
