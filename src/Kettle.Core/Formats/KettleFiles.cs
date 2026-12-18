using System;
using System.Collections.Generic;
using System.IO;
using Kettle.Serialization;

namespace Kettle.Formats
{
    /// <summary>Entry points for code that loads project files: Unity YAML and Kettle JSON alike come back as <see cref="UnityYamlFile"/>.</summary>
    public static class KettleFiles
    {
        /// <summary>guid → asset path, used to restore references' Unity <c>type</c> (set it to the asset database's lookup).
        /// Unset, references to non-built-in assets get <c>type: 3</c> (the engine doesn't read the type).</summary>
        public static Func<string, string> AssetPathOfGuid;

        /// <summary>True if the bytes are a Kettle JSON file (a JSON object whose first member is <c>"kettle"</c>).</summary>
        public static bool IsKettle(ReadOnlySpan<byte> bytes)
        {
            int i = 0;
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) i = 3;
            while (i < bytes.Length && (bytes[i] == ' ' || bytes[i] == '\t' || bytes[i] == '\r' || bytes[i] == '\n')) i++;
            if (i >= bytes.Length || bytes[i] != '{') return false;
            i++;
            while (i < bytes.Length && (bytes[i] == ' ' || bytes[i] == '\t' || bytes[i] == '\r' || bytes[i] == '\n')) i++;
            return bytes.Slice(i).StartsWith("\"kettle\""u8);
        }

        /// <summary>A scene, prefab or native asset file in either format.</summary>
        public static UnityYamlFile Load(string path) => Parse(File.ReadAllBytes(path), path);

        public static UnityYamlFile Parse(byte[] bytes, string path)
        {
            if (!IsKettle(bytes)) return UnityYaml.Parse(bytes, path);
            return DocumentReader.Read(bytes, path, FormatContext.ForFile(path));
        }

        /// <summary>The bytes to write for a file edited as YAML text: Kettle JSON when the file it came from
        /// (<paramref name="sourcePath"/>) is a Kettle file, so saving keeps a project's format; otherwise the YAML.</summary>
        public static byte[] InFormatOf(string sourcePath, string yamlText, byte[] yamlBytes, string assetPath)
        {
            Span<byte> head = stackalloc byte[64];
            int n = 0;
            try { if (File.Exists(sourcePath)) using (var s = File.OpenRead(sourcePath)) n = s.Read(head); } catch (IOException) { }
            if (n == 0 || !IsKettle(head.Slice(0, n))) return yamlBytes;
            var file = UnityYaml.Parse(yamlText, assetPath, false);
            var ctx = new FormatContext { AssetPathOfGuid = AssetPathOfGuid };
            return System.Text.Encoding.UTF8.GetBytes(DocumentWriter.Write(file, KettleFormat.KindForPath(assetPath), ctx));
        }

        /// <summary>True if the file is Unity YAML or Kettle JSON (what <see cref="Load"/> reads), false for binary data.</summary>
        public static bool IsDocumentFile(ReadOnlySpan<byte> head) => UnityYaml.HasYamlHeader(head) || IsKettle(head);
    }

    /// <summary>Compares two parsed files document by document, field by field (the converter's round-trip check).</summary>
    public static class YamlCompare
    {
        /// <summary>Appends differences as readable lines (at most <paramref name="max"/>); returns how many were found.</summary>
        public static int Compare(UnityYamlFile a, UnityYamlFile b, List<string> diffs, int max = 20)
        {
            int found = 0;
            void Diff(string s) { found++; if (diffs != null && diffs.Count < max) diffs.Add(s); }
            if (a.Documents.Count != b.Documents.Count) Diff($"{a.Documents.Count} documents vs {b.Documents.Count}");
            int n = Math.Min(a.Documents.Count, b.Documents.Count);
            for (int i = 0; i < n; i++)
            {
                var x = a.Documents[i];
                var y = b.Documents[i];
                string where = $"&{x.FileId}";
                if (x.ClassId != y.ClassId || x.FileId != y.FileId || x.Stripped != y.Stripped || x.TypeName != y.TypeName)
                {
                    Diff($"{where}: header {x} vs {y}");
                    continue;
                }
                CompareNode(x.Root, y.Root, where + " " + x.TypeName, Diff);
            }
            return found;
        }

        public static int CompareNodes(YamlNode a, YamlNode b, string where, List<string> diffs, int max = 20)
        {
            int found = 0;
            CompareNode(a, b, where, s => { found++; if (diffs != null && diffs.Count < max) diffs.Add(s); });
            return found;
        }

        static void CompareNode(YamlNode a, YamlNode b, string path, Action<string> diff)
        {
            if (a == null || b == null)
            {
                if (a != b) diff($"{path}: {(a == null ? "missing" : "present")} vs {(b == null ? "missing" : "present")}");
                return;
            }
            if (a.Kind != b.Kind) { diff($"{path}: {a.Kind} vs {b.Kind}"); return; }
            if (a.IsScalar)
            {
                if (!string.Equals(a.Value, b.Value, StringComparison.Ordinal)) diff($"{path}: '{Short(a.Value)}' vs '{Short(b.Value)}'");
                return;
            }
            if (a.Count != b.Count) diff($"{path}: {a.Count} entries vs {b.Count}");
            int n = Math.Min(a.Count, b.Count);
            for (int i = 0; i < n; i++)
            {
                if (a.IsMapping)
                {
                    if (!string.Equals(a.KeyAt(i), b.KeyAt(i), StringComparison.Ordinal)) { diff($"{path}: key #{i} '{a.KeyAt(i)}' vs '{b.KeyAt(i)}'"); return; }
                    CompareNode(a[i], b[i], path + "." + a.KeyAt(i), diff);
                }
                else CompareNode(a[i], b[i], path + "[" + i + "]", diff);
            }
        }

        static string Short(string s) => s.Length <= 60 ? s : s.Substring(0, 57) + "...";
    }
}
