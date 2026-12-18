using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;
using System.Threading.Tasks;
using Kettle.Serialization;
using Microsoft.Win32.SafeHandles;

namespace Kettle.Assets
{
    /// <summary>
    /// Maps GUIDs to asset paths by reading a Unity project's <c>.meta</c> files in place. The scan reads
    /// only each meta's <c>guid:</c> line; the rest (the importer settings) is parsed on first request.
    /// Asset paths are Unity-style: relative to the project root, forward slashes
    /// (<c>Assets/Tuning/Player/Player Movement.asset</c>, <c>Packages/com.kettle.editor/...</c>).
    /// </summary>
    public sealed class AssetDatabase
    {
        sealed class Entry
        {
            public string Guid;
            public string AssetPath;
            public string MetaFile; // absolute
            public UnityYamlFile Meta;
            public string MetaText; // from kettle.assets.json (no .meta file on disk)
        }

        readonly Dictionary<string, Entry> byGuid = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Entry> byPath = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        readonly List<string> problems = new List<string>();

        public readonly string ProjectRoot;
        /// <summary>How long the constructor's scan took.</summary>
        public TimeSpan ScanTime { get; private set; }
        public int Count => byGuid.Count;
        /// <summary>Duplicate GUIDs and unreadable metas met while scanning.</summary>
        public IReadOnlyList<string> Problems => problems;
        public IEnumerable<string> Guids => byGuid.Keys;
        public IEnumerable<string> AssetPaths => byPath.Keys;

        /// <summary>
        /// Scans <c>Assets/**</c> and <c>Packages/**</c> (following junctions) under <paramref name="projectRoot"/>.
        /// With <paramref name="includePackageCache"/> also the registry packages Unity unpacked into
        /// <c>Library/PackageCache</c> (NGO, TMP, URP, Input System…: their scripts are what many
        /// <c>m_Script</c> GUIDs point at).
        /// </summary>
        public AssetDatabase(string projectRoot, bool includePackageCache = false)
        {
            ProjectRoot = AssetFiles.Use(Path.GetFullPath(projectRoot).TrimEnd('\\', '/'));
            var sw = Stopwatch.StartNew();
            ScanFolder(Path.Combine(ProjectRoot, "Assets"), "Assets");
            ScanFolder(Path.Combine(ProjectRoot, "Packages"), "Packages");
            if (includePackageCache) ScanPackageCache();
            AddKettleIndex();
            ScanTime = sw.Elapsed;
        }

        /// <summary>Adds <c>Library/PackageCache/name@hash</c> folders as <c>Packages/name</c> (skipping ones already in Packages/).</summary>
        public void ScanPackageCache()
        {
            string cache = Path.Combine(ProjectRoot, "Library", "PackageCache");
            if (!Directory.Exists(cache)) return;
            foreach (var dir in Directory.GetDirectories(cache))
            {
                string name = Path.GetFileName(dir);
                int at = name.IndexOf('@');
                if (at > 0) name = name.Substring(0, at);
                if (Directory.Exists(Path.Combine(ProjectRoot, "Packages", name))) continue;
                ScanFolder(dir, "Packages/" + name);
            }
        }

        /// <summary>
        /// Adds every <c>.meta</c> under <paramref name="folder"/>, naming assets <paramref name="assetPathPrefix"/>/relative/path
        /// (e.g. a <c>Library/PackageCache/com.unity.textmeshpro@x</c> folder as <c>Packages/com.unity.textmeshpro</c>).
        /// Skips hidden folders and those ending in <c>~</c>, as Unity does.
        /// </summary>
        public void ScanFolder(string folder, string assetPathPrefix)
        {
            if (!Directory.Exists(folder)) return;
            folder = Path.GetFullPath(folder).TrimEnd('\\', '/');
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = true };
            var metas = new FileSystemEnumerable<string>(folder, (ref FileSystemEntry e) => e.ToFullPath(), options)
            {
                ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory && e.FileName.EndsWith(".meta", StringComparison.OrdinalIgnoreCase),
                ShouldRecursePredicate = (ref FileSystemEntry e) => e.FileName.Length > 0 && e.FileName[0] != '.' && e.FileName[^1] != '~',
            };
            var files = new List<string>(metas);
            var guids = new string[files.Count];
            Parallel.For(0, files.Count, i => guids[i] = ReadGuid(files[i]));

            for (int i = 0; i < files.Count; i++)
            {
                string meta = files[i];
                if (guids[i] == null) { problems.Add("no guid: " + meta); continue; }
                string rel = meta.Substring(folder.Length, meta.Length - folder.Length - ".meta".Length).Replace('\\', '/');
                var e = new Entry { Guid = guids[i], AssetPath = assetPathPrefix + rel, MetaFile = meta };
                if (!byGuid.TryAdd(e.Guid, e)) { problems.Add($"duplicate guid {e.Guid}: {e.AssetPath} and {byGuid[e.Guid].AssetPath}"); continue; }
                byPath[e.AssetPath] = e;
            }
        }

        /// <summary>Assets listed in the project's <c>kettle.assets.json</c> (a project converted from Unity, whose IDs moved out of
        /// the .meta files) that no .meta file has already provided. Without that file nothing changes.</summary>
        void AddKettleIndex()
        {
            string index = Path.Combine(ProjectRoot, Kettle.Formats.KettleFormat.AssetIndexFileName);
            if (!File.Exists(index)) return;
            List<Kettle.Formats.AssetIndexEntry> entries;
            try { entries = Kettle.Formats.AssetIndex.Load(index); }
            catch (Exception ex) when (ex is IOException || ex is System.Text.Json.JsonException || ex is InvalidDataException || ex is KeyNotFoundException)
            {
                problems.Add($"{index}: {ex.Message}");
                return;
            }
            foreach (var ie in entries)
            {
                if (byGuid.ContainsKey(ie.Guid) || byPath.ContainsKey(ie.Path)) continue;
                string full = Path.Combine(ProjectRoot, ie.Path.Replace('/', Path.DirectorySeparatorChar));
                var e = new Entry { Guid = ie.Guid, AssetPath = ie.Path, MetaFile = full + ".meta", MetaText = ie.MetaYaml };
                byGuid[e.Guid] = e;
                byPath[e.AssetPath] = e;
            }
        }

        // Reads "guid: <32 hex>" from the first bytes of a .meta (it's the second line).
        static string ReadGuid(string metaPath)
        {
            Span<byte> buf = stackalloc byte[512];
            int len;
            try
            {
                using SafeFileHandle h = File.OpenHandle(metaPath);
                len = RandomAccess.Read(h, buf, 0);
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            var data = buf.Slice(0, len);
            int at = data.IndexOf("guid:"u8);
            while (at > 0 && data[at - 1] != (byte)'\n') at = NextGuid(data, at);
            if (at < 0) return GuidFromFullParse(metaPath);
            int p = at + 5;
            while (p < data.Length && data[p] == (byte)' ') p++;
            if (p + 32 > data.Length) return GuidFromFullParse(metaPath);
            var hex = data.Slice(p, 32);
            foreach (byte b in hex) if (!Uri.IsHexDigit((char)b)) return GuidFromFullParse(metaPath);
            return System.Text.Encoding.ASCII.GetString(hex).ToLowerInvariant();
        }

        static int NextGuid(ReadOnlySpan<byte> data, int at)
        {
            int next = data.Slice(at + 1).IndexOf("guid:"u8);
            return next < 0 ? -1 : at + 1 + next;
        }

        static string GuidFromFullParse(string metaPath)
        {
            try { return UnityYamlFile.Load(metaPath).First?.Root?.GetString("guid")?.ToLowerInvariant(); }
            catch (Exception) { return null; }
        }

        static string Normalize(string assetPath) => assetPath.Replace('\\', '/').TrimEnd('/');

        // ------------------------------------------------------------------ lookups

        public bool TryGetGuid(string assetPath, out string guid)
        {
            guid = byPath.TryGetValue(Normalize(assetPath), out var e) ? e.Guid : null;
            return guid != null;
        }

        /// <summary>The asset path for a GUID, or null.</summary>
        public string GetPath(string guid) => guid != null && byGuid.TryGetValue(guid, out var e) ? e.AssetPath : null;

        /// <summary>The absolute file path for a GUID (via the meta's location, so junctions resolve), or null. An asset with
        /// a copy in the edit layer (<see cref="EditRoot"/>) resolves to that copy.</summary>
        public string GetFullPath(string guid)
        {
            if (guid == null || !byGuid.TryGetValue(guid, out var e)) return null;
            if (edited.Contains(e.AssetPath)) return Path.Combine(EditRoot, e.AssetPath);
            return AssetFiles.Use(e.MetaFile.Substring(0, e.MetaFile.Length - ".meta".Length));
        }

        /// <summary>The original file in the project, ignoring the edit layer.</summary>
        public string GetProjectPath(string guid) =>
            guid != null && byGuid.TryGetValue(guid, out var e) ? AssetFiles.Use(e.MetaFile.Substring(0, e.MetaFile.Length - ".meta".Length)) : null;

        // ---- edit layer: changed copies of project files, kept outside the project (the project itself is never written) ----
        readonly HashSet<string> edited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Folder holding edited copies, by asset path (EditRoot/Assets/...), or null for none.</summary>
        public string EditRoot { get; private set; }

        /// <summary>Uses `root` as the edit layer and indexes the copies already there.</summary>
        public void SetEditRoot(string root)
        {
            edited.Clear();
            EditRoot = root == null ? null : Path.GetFullPath(root);
            if (EditRoot == null || !Directory.Exists(EditRoot)) return;
            foreach (var f in Directory.EnumerateFiles(EditRoot, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(EditRoot, f).Replace('\\', '/');
                if (byPath.ContainsKey(rel)) edited.Add(rel);
                else if (rel.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) AddNew(f);
            }
        }

        /// <summary>Indexes an asset that exists only in the edit layer (a script made in the editor), by its .meta. Its
        /// own GUID must not clash with the project's. Returns its asset path, or null.</summary>
        public string AddNew(string metaFile)
        {
            if (EditRoot == null || !File.Exists(metaFile)) return null;
            string guid = ReadGuid(metaFile);
            string rel = Path.GetRelativePath(EditRoot, metaFile).Replace('\\', '/');
            rel = rel.Substring(0, rel.Length - ".meta".Length);
            if (guid == null || byPath.ContainsKey(rel)) return null;
            var e = new Entry { Guid = guid, AssetPath = rel, MetaFile = Path.GetFullPath(metaFile) };
            if (!byGuid.TryAdd(guid, e)) { problems.Add($"duplicate guid {guid}: {rel} and {byGuid[guid].AssetPath}"); return null; }
            byPath[rel] = e;
            return rel;
        }

        /// <summary>Indexes an asset listed in the project's kettle.assets.json after it was made (no .meta file). Returns
        /// false if its path or ID is taken.</summary>
        public bool AddIndexed(Kettle.Formats.AssetIndexEntry ie)
        {
            if (byGuid.ContainsKey(ie.Guid) || byPath.ContainsKey(ie.Path)) return false;
            string full = Path.Combine(ProjectRoot, ie.Path.Replace('/', Path.DirectorySeparatorChar));
            var e = new Entry { Guid = ie.Guid, AssetPath = ie.Path, MetaFile = full + ".meta", MetaText = ie.MetaYaml };
            byGuid[e.Guid] = e;
            byPath[e.AssetPath] = e;
            return true;
        }

        /// <summary>Whether `assetPath` has a copy in the edit layer.</summary>
        public bool IsEdited(string assetPath) => assetPath != null && edited.Contains(assetPath);

        /// <summary>Records that the edit layer now has a copy of `assetPath` (after writing it).</summary>
        public void MarkEdited(string assetPath) { if (EditRoot != null && byPath.ContainsKey(assetPath)) edited.Add(assetPath); }

        public bool Contains(string guid) => guid != null && byGuid.ContainsKey(guid);

        /// <summary>The parsed .meta file for a GUID (parsed once, then cached), or null.</summary>
        public UnityYamlFile GetMeta(string guid)
        {
            if (guid == null || !byGuid.TryGetValue(guid, out var e)) return null;
            lock (e)
            {
                if (e.Meta == null)
                {
                    try { e.Meta = e.MetaText != null ? UnityYaml.Parse(e.MetaText, e.MetaFile, false) : UnityYamlFile.Load(e.MetaFile); }
                    catch (Exception ex) when (ex is IOException || ex is UnityYamlException) { return null; }
                }
                return e.Meta;
            }
        }

        /// <summary>The importer section of a meta (the value of <c>TextureImporter:</c>, <c>MonoImporter:</c>…), or null.</summary>
        public YamlNode GetImporter(string guid) => GetImporter(guid, out _);

        public YamlNode GetImporter(string guid, out string importerType)
        {
            importerType = null;
            var root = GetMeta(guid)?.First?.Root;
            if (root == null || !root.IsMapping) return null;
            for (int i = 0; i < root.Count; i++)
            {
                string key = root.KeyAt(i);
                if (key.EndsWith("Importer", StringComparison.Ordinal)) { importerType = key; return root[i]; }
            }
            return null;
        }

        public string GetImporterType(string guid)
        {
            GetImporter(guid, out string type);
            return type;
        }

        /// <summary>
        /// Resolves a reference to (asset path, file ID). Local references (no guid) resolve to
        /// <paramref name="localAssetPath"/>. Built-in references resolve to the GUID constant as path
        /// (check <see cref="ObjectRef.IsBuiltin"/>). False for null refs and unknown GUIDs.
        /// </summary>
        public bool TryResolve(ObjectRef r, out string assetPath, out long fileId, string localAssetPath = null)
        {
            fileId = r.FileId;
            assetPath = null;
            if (r.IsNull) return false;
            if (r.Guid == null) { assetPath = localAssetPath; return true; }
            if (r.IsBuiltin) { assetPath = r.Guid; return true; }
            assetPath = GetPath(r.Guid);
            return assetPath != null;
        }

        public bool TryResolve(YamlNode refNode, out string assetPath, out long fileId, string localAssetPath = null)
        {
            if (!ObjectRef.TryParse(refNode, out var r)) { assetPath = null; fileId = 0; return false; }
            return TryResolve(r, out assetPath, out fileId, localAssetPath);
        }
    }
}
