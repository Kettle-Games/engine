// Convert: moves a Unity project to Kettle's own formats (PLAN.md M11, docs/Formats.md).
//
//   dotnet run --project tools/Convert -- <projectRoot> [--apply] [--delete] [--out <dir>] [--report <file>]
//                                         [--verify] [--force] [--package-cache <dir>]
//
// Dry run by default: reads the project, converts everything in memory and writes only the report.
// --apply converts in place (refused for protected projects, git clones of them and folders with Library/ unless
// --force); --out <dir> writes a converted copy instead and leaves the project alone; --delete (with --apply) also
// removes what the report lists for deletion. --verify reads every converted file back and compares it with the
// original document by document, field by field.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Kettle.Assets;
using Kettle.Formats;
using Kettle.Serialization;

namespace Kettle.Convert
{
    enum Action { Keep, Convert, Delete, Review, Already }

    sealed class FileItem
    {
        public string Rel;          // project-relative, forward slashes (directories end in '/')
        public string Full;
        public Action Action;
        public string What;         // category
        public string Note;
        public long Size;
        public int FileCount = 1;   // directories
        public KettleKind Kind;
        public bool IsDirectory;
        // conversion results
        public byte[] Output;
        public List<(string name, byte[] data)> Sidecars;
        public WriteStats Stats;
        public int Mismatches;
        public List<string> Diffs;
        public string Error;
        public double Ms;
        public bool Font;
        public bool Vendored;       // a Unity package file the project uses, copied in (converted)
    }

    static class Program
    {
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        sealed class Options
        {
            public string Root, Out, Report, PackageCache;
            public bool Apply, Delete, Force, Verify;
            public string Bench;
        }

        static int Main(string[] args)
        {
            Options o;
            try { o = ParseArgs(args); }
            catch (ArgumentException e) { Console.Error.WriteLine(e.Message); Usage(); return 2; }
            if (o == null) { Usage(); return 2; }
            try { return Run(o); }
            catch (UnauthorizedAccessException e) { Console.Error.WriteLine("REFUSED: " + e.Message); return 3; }
        }

        static void Usage() => Console.Error.WriteLine(
            "usage: Convert <projectRoot> [--apply] [--delete] [--out <dir>] [--report <file>] [--verify] [--force] [--package-cache <dir>]\n" +
            "       Convert <projectRoot> --bench <file>\n" +
            "  (default)          dry run: reads everything, writes only the report (convert-report.md)\n" +
            "  --apply            convert in place (refused on protected projects, git clones of them, and folders with Library/)\n" +
            "  --delete           with --apply: also delete what the report lists for deletion\n" +
            "  --out <dir>        write the converted project to <dir> instead (the source is only read)\n" +
            "  --verify           read every converted file back and compare it field by field with the original\n" +
            "  --force            allow --apply on a folder that has Library/ or shares a remote with a protected project\n" +
            "  --package-cache    where Unity's package cache is (default <projectRoot>/Library/PackageCache)\n" +
            "  --bench <file>     time Unity YAML parse vs Kettle write/read for one file (nothing written)\n" +
            "  KETTLE_CONVERT_PROTECT=<dir;dir>  more folders the converter never writes to (C:\\Projects\\bards always)\n" +
            "  See docs/Formats.md.");

        static Options ParseArgs(string[] args)
        {
            var o = new Options();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value");
                switch (a)
                {
                    case "--apply": o.Apply = true; break;
                    case "--delete": o.Delete = true; break;
                    case "--force": o.Force = true; break;
                    case "--verify": o.Verify = true; break;
                    case "--out": o.Out = Next(); break;
                    case "--report": o.Report = Next(); break;
                    case "--package-cache": o.PackageCache = Next(); break;
                    case "--bench": o.Bench = Next(); break;
                    case "-h": case "--help": return null;
                    default:
                        if (a.StartsWith("--")) throw new ArgumentException("unknown option " + a);
                        if (o.Root != null) throw new ArgumentException("one project root only");
                        o.Root = a;
                        break;
                }
            }
            if (o.Root == null) return null;
            if (o.Delete && !o.Apply) throw new ArgumentException("--delete only works with --apply");
            if (o.Delete && o.Out != null) throw new ArgumentException("--delete doesn't apply to --out (the copy never contains the deleted files)");
            o.Root = Path.GetFullPath(o.Root).TrimEnd('\\', '/');
            return o;
        }

        // ================================================================== run

        // --bench <file>: times parsing the Unity file and reading its Kettle form (in memory, nothing written)
        static int Bench(Options o)
        {
            string path = Path.IsPathRooted(o.Bench) ? o.Bench : Path.Combine(o.Root, o.Bench);
            var db = new AssetDatabase(o.Root);
            KettleFiles.AssetPathOfGuid = db.GetPath;
            byte[] bytes = File.ReadAllBytes(path);
            var sidecars = new Dictionary<string, byte[]>();
            var ctx = new FormatContext { AssetPathOfGuid = db.GetPath, SidecarBase = Path.GetFileNameWithoutExtension(path), WriteSidecar = (n, b) => sidecars[n] = b };
            var unity = UnityYaml.Parse(bytes, path);
            byte[] json = Utf8.GetBytes(DocumentWriter.Write(unity, KettleFormat.KindForPath(path), ctx));
            var rctx = new FormatContext { AssetPathOfGuid = db.GetPath, ReadSidecar = n => sidecars[n] };
            for (int run = 0; run < 3; run++)
            {
                var sw = Stopwatch.StartNew();
                UnityYaml.Parse(bytes, path);
                double yamlMs = sw.Elapsed.TotalMilliseconds;
                sw.Restart();
                DocumentWriter.Write(unity, KettleFormat.KindForPath(path), new FormatContext { AssetPathOfGuid = db.GetPath });
                double writeMs = sw.Elapsed.TotalMilliseconds;
                sw.Restart();
                DocumentReader.Read(json, path, rctx);
                double readMs = sw.Elapsed.TotalMilliseconds;
                Console.WriteLine($"{Path.GetFileName(path)}: Unity YAML {bytes.Length / 1024} KB parse {yamlMs:F0} ms | Kettle {json.Length / 1024} KB write {writeMs:F0} ms, read {readMs:F0} ms");
            }
            return 0;
        }

        static int Run(Options o)
        {
            if (o.Bench != null) return Bench(o);
            var total = Stopwatch.StartNew();
            if (!Directory.Exists(Path.Combine(o.Root, "Assets"))) { Console.Error.WriteLine($"{o.Root}: no Assets/ folder"); return 2; }
            bool inPlace = o.Apply && o.Out == null;
            string mode = inPlace ? (o.Delete ? "apply in place, with deletes" : "apply in place") : o.Out != null ? "write a converted copy to " + o.Out : "dry run";

            // ---- guards before anything is read: refuse early
            if (inPlace)
            {
                string why = Guard.CheckApplyTarget(o.Root, o.Force);
                if (why != null) { Console.Error.WriteLine("REFUSED: " + why); return 3; }
            }
            if (o.Out != null)
            {
                o.Out = Path.GetFullPath(o.Out).TrimEnd('\\', '/');
                Guard.CheckWrite(o.Out, null);
                if (Guard.IsInside(Guard.Physical(o.Out), Guard.Physical(o.Root))) { Console.Error.WriteLine("REFUSED: --out is inside the project"); return 3; }
                if (Directory.Exists(o.Out) && Directory.EnumerateFileSystemEntries(o.Out).Any()
                    && !File.Exists(Path.Combine(o.Out, KettleFormat.AssetIndexFileName)) && !o.Force)
                { Console.Error.WriteLine($"REFUSED: {o.Out} is not empty and is not an earlier converter output (use --force)"); return 3; }
            }
            o.Report ??= o.Out != null ? Path.Combine(o.Out, "convert-report.md") : inPlace ? Path.Combine(o.Root, "convert-report.md") : Path.GetFullPath("convert-report.md");
            Guard.CheckWrite(o.Report, null);

            // ---- asset database (metas, an existing kettle.assets.json, the package cache)
            var sw = Stopwatch.StartNew();
            var db = new AssetDatabase(o.Root);
            string cache = o.PackageCache ?? Path.Combine(o.Root, "Library", "PackageCache");
            var cachePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // asset paths found in the package cache
            if (Directory.Exists(cache))
            {
                var before = new HashSet<string>(db.AssetPaths, StringComparer.OrdinalIgnoreCase);
                foreach (var dir in Directory.GetDirectories(cache))
                {
                    string name = Path.GetFileName(dir);
                    int at = name.IndexOf('@');
                    if (at > 0) name = name.Substring(0, at);
                    if (Directory.Exists(Path.Combine(o.Root, "Packages", name))) continue;
                    db.ScanFolder(dir, "Packages/" + name);
                }
                foreach (var p in db.AssetPaths) if (!before.Contains(p)) cachePaths.Add(p);
            }
            var oldIndex = new Dictionary<string, AssetIndexEntry>(StringComparer.OrdinalIgnoreCase);
            string indexPath = Path.Combine(o.Root, KettleFormat.AssetIndexFileName);
            if (File.Exists(indexPath)) foreach (var e in AssetIndex.Load(indexPath)) oldIndex[e.Guid] = e;
            KettleFiles.AssetPathOfGuid = db.GetPath;
            double dbMs = sw.Elapsed.TotalMilliseconds;
            Console.WriteLine($"{o.Root}: {db.Count} asset IDs ({cachePaths.Count} from the package cache {(Directory.Exists(cache) ? cache : "(none)")}) in {dbMs:F0} ms; mode: {mode}");

            // ---- plan
            var items = new List<FileItem>();
            var problems = new List<string>();
            PlanAssets(o, items, problems);
            PlanPackages(o, db, items);
            var settingsItems = PlanProjectSettings(o, items);
            PlanRoot(o, items);

            // ---- convert (in memory)
            sw.Restart();
            var refGuids = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var conv = items.Where(i => i.Action == Action.Convert && !i.Rel.StartsWith("ProjectSettings/")).ToList();
            string ScriptName(string guid)
            {
                string p = db.GetPath(guid);
                return p != null && p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(p) : null;
            }
            Parallel.ForEach(conv, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, it => ConvertFile(it, db, ScriptName, o.Verify, refGuids));
            foreach (var it in items.Where(i => i.Action == Action.Already)) CollectRefsOfKettleFile(it, refGuids, problems);
            // Unity package data the project uses (URP's default materials...): the engine reads their content, so they
            // come into the project under the same asset path, converted. Scripts, shaders and textures of packages stay IDs only.
            var vendoredPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (true)
            {
                var batch = new List<FileItem>();
                foreach (var g in refGuids.Keys.ToList())
                {
                    string path = db.GetPath(g);
                    if (path == null || !cachePaths.Contains(path) || vendoredPaths.Contains(path)) continue;
                    if (!IsUnityNativeExtension(Path.GetExtension(path))) continue;
                    string full = db.GetProjectPath(g);
                    if (full == null || !File.Exists(full) || !UnityYaml.HasYamlHeader(ReadHead(full, 16))) continue;
                    vendoredPaths.Add(path);
                    batch.Add(new FileItem
                    {
                        Rel = path, Full = full, Size = new FileInfo(full).Length, Action = Action.Convert, Kind = KettleFormat.KindForPath(path),
                        What = "package asset " + Path.GetExtension(path).ToLowerInvariant(), Vendored = true,
                        Note = "copied in from Unity's package cache (the project uses it); the package's licence applies: review",
                    });
                }
                if (batch.Count == 0) break;
                Parallel.ForEach(batch, it => ConvertFile(it, db, ScriptName, o.Verify, refGuids));
                items.AddRange(batch);
                conv.AddRange(batch);
            }
            double convMs = sw.Elapsed.TotalMilliseconds;

            // ---- project settings
            sw.Restart();
            var settings = ConvertProjectSettings(o, settingsItems, db, refGuids, problems, out var settingsMismatches, out var settingsDiffs);
            double settingsMs = sw.Elapsed.TotalMilliseconds;

            // ---- asset index (every meta of the project + the package files that are referenced)
            sw.Restart();
            var index = BuildIndex(o, db, cachePaths, vendoredPaths, oldIndex, refGuids, problems, out var indexInfo);
            int indexMismatches = o.Verify ? VerifyIndex(index.bytes, db, cachePaths, oldIndex, index.sources, problems, out indexInfo.Diffs) : 0;
            double indexMs = sw.Elapsed.TotalMilliseconds;

            foreach (var it in conv) if (it.Error != null) problems.Add($"{it.Rel}: not converted ({it.Error}); the file is kept as it is");

            // ---- write
            var written = new List<string>();
            if (o.Apply || o.Out != null)
            {
                sw.Restart();
                Write(o, inPlace, items, index.bytes, settings, written);
                if (inPlace && o.Delete) Delete(o, items, written);
                Console.WriteLine($"wrote {written.Count} files/actions in {sw.Elapsed.TotalMilliseconds:F0} ms");
                if (o.Verify) VerifyOnDisk(o, inPlace, items, problems);
            }

            // ---- report
            var r = new ReportData
            {
                O = o, Mode = mode, Items = items, Problems = problems, Index = indexInfo, IndexMismatches = indexMismatches,
                SettingsMismatches = settingsMismatches, SettingsDiffs = settingsDiffs, SettingsSections = settings.sections,
                Times = new[] { ("asset database", dbMs), ("convert" + (o.Verify ? " + verify" : ""), convMs), ("project settings", settingsMs), ("asset index", indexMs), ("total", total.Elapsed.TotalMilliseconds) },
                Written = written,
            };
            string report = Report.Build(r);
            string reportDir = Path.GetDirectoryName(o.Report);
            if (!string.IsNullOrEmpty(reportDir)) Directory.CreateDirectory(reportDir);
            Guard.CheckWrite(o.Report, null);
            File.WriteAllText(o.Report, report, Utf8);
            Console.WriteLine(Report.Summary(r));
            Console.WriteLine($"report: {o.Report}");
            int mismatches = conv.Sum(i => i.Mismatches) + indexMismatches + settingsMismatches;
            return o.Verify && mismatches > 0 ? 1 : 0;
        }

        // ================================================================== planning

        static readonly Dictionary<string, string> KeepKinds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { ".cs", "code" }, { ".inputactions", "input actions (JSON)" },
            { ".shader", "shader source" }, { ".hlsl", "shader source" }, { ".cginc", "shader source" }, { ".compute", "shader source" },
            { ".png", "image" }, { ".jpg", "image" }, { ".jpeg", "image" }, { ".tga", "image" }, { ".bmp", "image" }, { ".psd", "image" }, { ".exr", "image" },
            { ".wav", "audio" }, { ".ogg", "audio" }, { ".mp3", "audio" }, { ".aiff", "audio" },
            { ".sf2", "sound font" }, { ".mid", "MIDI" }, { ".midi", "MIDI" },
            { ".json", "data (JSON)" }, { ".txt", "text" }, { ".bytes", "data" }, { ".csv", "data" }, { ".xml", "data" },
            { ".glb", "model" }, { ".gltf", "model" }, { ".fbx", "model" }, { ".obj", "model" },
            { ".ttf", "font file" }, { ".otf", "font file" },
            { ".dll", "plugin (DLL)" },
            { ".shadergraph", "Shader Graph (Unity-only: Kettle doesn't read it)" }, { ".shadersubgraph", "Shader Graph (Unity-only: Kettle doesn't read it)" },
        };

        static void PlanAssets(Options o, List<FileItem> items, List<string> problems)
        {
            string assets = Path.Combine(o.Root, "Assets");
            var opts = new EnumerationOptions { RecurseSubdirectories = false, AttributesToSkip = 0, IgnoreInaccessible = true };
            var stack = new Stack<string>();
            stack.Push(assets);
            while (stack.Count > 0)
            {
                string dir = stack.Pop();
                foreach (var sub in Directory.EnumerateDirectories(dir, "*", opts))
                {
                    var di = new DirectoryInfo(sub);
                    string rel = Rel(o.Root, sub) + "/";
                    if (di.LinkTarget != null) { items.Add(new FileItem { Rel = rel, Full = sub, Action = Action.Keep, What = "link", Note = "junction/symlink to " + di.LinkTarget + ": not followed, not converted", IsDirectory = true }); continue; }
                    string name = di.Name;
                    if (name.StartsWith(".") || name.EndsWith("~")) { items.Add(new FileItem { Rel = rel, Full = sub, Action = Action.Keep, What = "hidden folder", Note = "ignored by Unity; kept", IsDirectory = true }); continue; }
                    stack.Push(sub);
                }
                foreach (var f in Directory.EnumerateFiles(dir, "*", opts))
                {
                    var fi = new FileInfo(f);
                    var it = new FileItem { Rel = Rel(o.Root, f), Full = f, Size = fi.Length };
                    items.Add(it);
                    string ext = Path.GetExtension(f);
                    if (ext.Equals(".meta", StringComparison.OrdinalIgnoreCase))
                    {
                        string asset = f.Substring(0, f.Length - 5);
                        it.Action = Action.Delete;
                        it.What = "meta";
                        it.Note = File.Exists(asset) || Directory.Exists(asset) ? "ID and kept import settings moved to kettle.assets.json" : "orphan .meta (its asset is gone)";
                        continue;
                    }
                    byte[] head = ReadHead(f, 64);
                    if (KettleFiles.IsKettle(head)) { it.Action = Action.Already; it.What = "Kettle file"; it.Kind = KindOf(f); it.Note = "already converted"; continue; }
                    if (UnityYaml.HasYamlHeader(head))
                    {
                        it.Action = Action.Convert;
                        it.Kind = KettleFormat.KindForPath(f);
                        it.What = it.Kind == KettleKind.Scene ? "scene" : it.Kind == KettleKind.Prefab ? "prefab" : "asset " + ext.ToLowerInvariant();
                        continue;
                    }
                    if (IsUnityNativeExtension(ext) && LooksBinarySerialized(head))
                    {
                        it.Action = Action.Keep;
                        it.What = "binary Unity asset";
                        it.Note = "Unity binary serialization (read by Kettle's binary reader); not converted yet";
                        continue;
                    }
                    it.Action = Action.Keep;
                    it.What = KeepKinds.TryGetValue(ext, out var k) ? k : "other";
                    if (!File.Exists(f + ".meta") && ext.Equals(".png", StringComparison.OrdinalIgnoreCase) && f.Contains(".", StringComparison.Ordinal))
                        it.Note = "no .meta (a texture sidecar of a converted file?)";
                }
            }
        }

        static KettleKind KindOf(string path) => KettleFormat.KindForPath(path);

        static bool IsUnityNativeExtension(string ext) =>
            KettleFormat.IsNativeExtension(ext) || ext.Equals(".unity", StringComparison.OrdinalIgnoreCase) || ext.Equals(".prefab", StringComparison.OrdinalIgnoreCase);

        // Unity's binary SerializedFile header: no text, small big-endian sizes in the first bytes
        static bool LooksBinarySerialized(byte[] head)
        {
            if (head.Length < 20) return false;
            int zeros = 0;
            for (int i = 0; i < head.Length; i++) if (head[i] == 0) zeros++;
            return zeros > 4;
        }

        static void PlanPackages(Options o, AssetDatabase db, List<FileItem> items)
        {
            string pk = Path.Combine(o.Root, "Packages");
            if (!Directory.Exists(pk)) return;
            foreach (var f in Directory.GetFiles(pk))
            {
                string name = Path.GetFileName(f);
                items.Add(new FileItem
                {
                    Rel = Rel(o.Root, f), Full = f, Size = new FileInfo(f).Length,
                    Action = name == "manifest.json" || name == "packages-lock.json" ? Action.Delete : Action.Review,
                    What = "package manifest",
                    Note = name == "manifest.json" || name == "packages-lock.json" ? "Unity Package Manager list; package scripts the project references keep their IDs in kettle.assets.json (external)" : "not Unity's: check",
                });
            }
            foreach (var d in Directory.GetDirectories(pk))
            {
                var di = new DirectoryInfo(d);
                string prefix = "Packages/" + di.Name + "/";
                int assets = db.AssetPaths.Count(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
                if (di.LinkTarget == null)
                {
                    int kettle = 0, other = 0;
                    foreach (var f in Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
                    {
                        if (!KettleFiles.IsKettle(ReadHead(f, 64))) { if (!f.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) other++; continue; }
                        kettle++;
                        items.Add(new FileItem { Rel = Rel(o.Root, f), Full = f, Size = new FileInfo(f).Length, Action = Action.Already, What = "Kettle file", Kind = KindOf(f), Note = "package file copied in by an earlier run", Vendored = true });
                    }
                    if (kettle > 0 && other == 0) continue;   // only files an earlier run copied in
                }
                items.Add(new FileItem
                {
                    Rel = prefix, Full = d, IsDirectory = true, Action = Action.Review, What = "embedded package",
                    Note = (di.LinkTarget != null ? $"junction to {di.LinkTarget} (another repository): never converted or deleted here. " : "embedded package: not converted (move it into Assets/ to convert it). ")
                           + $"{assets} asset IDs from its .meta files are copied into kettle.assets.json.",
                });
            }
        }

        static List<FileItem> PlanProjectSettings(Options o, List<FileItem> items)
        {
            var result = new List<FileItem>();
            string ps = Path.Combine(o.Root, "ProjectSettings");
            if (!Directory.Exists(ps)) return result;
            foreach (var f in Directory.GetFiles(ps, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                string name = Path.GetFileNameWithoutExtension(f);
                bool section = Path.GetExtension(f).Equals(".asset", StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(f) == ps
                               && Array.IndexOf(ProjectSettingsFile.Sections, name) >= 0;
                var it = new FileItem
                {
                    Rel = Rel(o.Root, f), Full = f, Size = new FileInfo(f).Length, Action = Action.Delete,
                    What = section ? "project settings" : "Unity settings",
                    Note = section ? "converted into kettle.project.json, then deletable" : "not read by Kettle",
                };
                items.Add(it);
                if (section) result.Add(it);
            }
            return result;
        }

        static void PlanRoot(Options o, List<FileItem> items)
        {
            foreach (var name in new[] { "Library", "Temp", "Logs", "obj", "UserSettings" })
            {
                string d = Path.Combine(o.Root, name);
                if (!Directory.Exists(d)) continue;
                var it = new FileItem { Rel = name + "/", Full = d, IsDirectory = true, Action = Action.Delete, What = "Unity folder" };
                it.Note = name switch
                {
                    "Library" => "Unity's import cache (regenerated by Unity)",
                    "Temp" => "Unity's temporary files",
                    "Logs" => "Unity's logs",
                    "obj" => "IDE build output of the generated projects",
                    _ => "per-user editor settings",
                };
                (it.FileCount, it.Size) = DirStats(d);
                items.Add(it);
            }
            foreach (var f in Directory.GetFiles(o.Root))
            {
                string ext = Path.GetExtension(f);
                if (ext.Equals(".csproj", StringComparison.OrdinalIgnoreCase))
                {
                    bool generated = Encoding.UTF8.GetString(ReadHead(f, 512)).Contains("Generated file, do not modify", StringComparison.Ordinal);
                    items.Add(new FileItem
                    {
                        Rel = Rel(o.Root, f), Full = f, Size = new FileInfo(f).Length, What = "IDE project",
                        Action = generated ? Action.Delete : Action.Review,
                        Note = generated ? "generated by Unity for IDEs" : "not marked as generated: check",
                    });
                }
                else if (ext.Equals(".sln", StringComparison.OrdinalIgnoreCase) || ext.Equals(".slnx", StringComparison.OrdinalIgnoreCase))
                    items.Add(new FileItem { Rel = Rel(o.Root, f), Full = f, Size = new FileInfo(f).Length, What = "IDE solution", Action = Action.Review, Note = "probably generated by Unity (lists the generated projects): check, not deleted" });
            }
        }

        static (int, long) DirStats(string d)
        {
            int n = 0; long size = 0;
            var opts = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
            try { foreach (var f in new DirectoryInfo(d).EnumerateFiles("*", opts)) { n++; size += f.Length; } }
            catch (IOException) { }
            return (n, size);
        }

        // ================================================================== converting

        static void ConvertFile(FileItem it, AssetDatabase db, Func<string, string> scriptName, bool verify, ConcurrentDictionary<string, int> refGuids)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                byte[] bytes = File.ReadAllBytes(it.Full);
                var file = UnityYaml.Parse(bytes, it.Full);
                CollectRefs(file, refGuids);
                it.Font = file.Documents.Any(d => d.ClassId == 114 && d.Root?["m_FaceInfo"] != null && d.Root?["m_AtlasTextures"] != null);
                var sidecars = new List<(string, byte[])>();
                var ctx = new FormatContext
                {
                    AssetPathOfGuid = db.GetPath, ScriptName = scriptName, Stats = new WriteStats(),
                    SidecarBase = Path.GetFileNameWithoutExtension(it.Full),
                    WriteSidecar = (n, b) => sidecars.Add((n, b)),
                };
                string json = DocumentWriter.Write(file, it.Kind, ctx);
                it.Output = Utf8.GetBytes(json);
                it.Sidecars = sidecars;
                it.Stats = ctx.Stats;
                if (verify)
                {
                    var map = sidecars.ToDictionary(s => s.Item1, s => s.Item2, StringComparer.OrdinalIgnoreCase);
                    var rctx = new FormatContext { AssetPathOfGuid = db.GetPath, ReadSidecar = n => map[n] };
                    var back = DocumentReader.Read(it.Output, it.Full, rctx);
                    it.Diffs = new List<string>();
                    it.Mismatches = YamlCompare.Compare(file, back, it.Diffs, 10);
                }
            }
            catch (Exception e) when (e is NotSupportedException || e is UnityYamlException || e is IOException || e is InvalidDataException || e is System.Text.Json.JsonException)
            {
                it.Error = e.Message;
                it.Output = null;
            }
            it.Ms = sw.Elapsed.TotalMilliseconds;
        }

        static void CollectRefsOfKettleFile(FileItem it, ConcurrentDictionary<string, int> refGuids, List<string> problems)
        {
            try { CollectRefs(KettleFiles.Load(it.Full), refGuids); }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is System.Text.Json.JsonException || e is UnityYamlException)
            { problems.Add($"{it.Rel}: unreadable Kettle file ({e.Message})"); }
        }

        static void CollectRefs(UnityYamlFile file, ConcurrentDictionary<string, int> refGuids)
        {
            foreach (var d in file.Documents) if (d.Root != null) CollectRefs(d.Root, refGuids);
        }

        static void CollectRefs(YamlNode n, ConcurrentDictionary<string, int> refGuids)
        {
            if (n.IsScalar) return;
            if (n.IsMapping && n.Count == 3 && n.KeyAt(0) == "fileID" && n.KeyAt(1) == "guid")
            {
                string g = n[1].Value;
                if (!string.IsNullOrEmpty(g) && g != BuiltinGuids.ExtraResources && g != BuiltinGuids.DefaultResources && !IsZeroGuid(g))
                    refGuids.AddOrUpdate(g.ToLowerInvariant(), 1, (_, c) => c + 1);
                return;
            }
            for (int i = 0; i < n.Count; i++) CollectRefs(n[i], refGuids);
        }

        static bool IsZeroGuid(string g) { foreach (char c in g) if (c != '0') return false; return true; }

        // ================================================================== project settings

        static (byte[] bytes, List<string> sections) ConvertProjectSettings(Options o, List<FileItem> settingsItems, AssetDatabase db,
            ConcurrentDictionary<string, int> refGuids, List<string> problems, out int mismatches, out List<string> diffs)
        {
            mismatches = 0;
            diffs = new List<string>();
            var sections = new List<(string, UnityYamlFile)>();
            foreach (var name in ProjectSettingsFile.Sections)
            {
                var it = settingsItems.FirstOrDefault(i => Path.GetFileNameWithoutExtension(i.Full) == name);
                if (it == null) continue;
                try
                {
                    var f = UnityYamlFile.Load(it.Full);
                    CollectRefs(f, refGuids);
                    sections.Add((name, f));
                }
                catch (Exception e) when (e is UnityYamlException || e is IOException)
                {
                    problems.Add($"{it.Rel}: unreadable ({e.Message}); left out of kettle.project.json");
                    it.Action = Action.Keep;
                    it.Note = "unreadable: kept";
                }
            }
            if (sections.Count == 0)
            {
                // nothing to convert (already converted, or not a Unity project)
                string existing = Path.Combine(o.Root, KettleFormat.ProjectFileName);
                if (File.Exists(existing))
                {
                    try { foreach (var f in ProjectSettingsFile.Read(File.ReadAllBytes(existing), existing, new FormatContext { AssetPathOfGuid = db.GetPath }).Values) CollectRefs(f, refGuids); }
                    catch (Exception e) { problems.Add($"{KettleFormat.ProjectFileName}: unreadable ({e.Message})"); }
                }
                return (null, new List<string>());
            }
            var ctx = new FormatContext { AssetPathOfGuid = db.GetPath, Stats = new WriteStats() };
            byte[] bytes = Utf8.GetBytes(ProjectSettingsFile.Write(sections, ctx));
            if (o.Verify)
            {
                var back = ProjectSettingsFile.Read(bytes, Path.Combine(o.Root, KettleFormat.ProjectFileName), new FormatContext { AssetPathOfGuid = db.GetPath });
                foreach (var (name, f) in sections)
                {
                    if (!back.TryGetValue(name, out var b)) { mismatches++; diffs.Add($"{name}: missing"); continue; }
                    var local = new List<string>();
                    mismatches += YamlCompare.Compare(f, b, local, 10);
                    foreach (var d in local) diffs.Add($"{name} {d}");
                }
            }
            return (bytes, sections.Select(s => s.Item1).ToList());
        }

        // ================================================================== asset index

        sealed class IndexInfo
        {
            public int Assets, Folders, Packages, External, Vendored, WithSettings;
            public List<string> Diffs = new List<string>();
            public Dictionary<string, int> DroppedKeys = new Dictionary<string, int>(StringComparer.Ordinal);
            public Dictionary<string, int> Importers = new Dictionary<string, int>(StringComparer.Ordinal);
            public List<(string guid, int refs)> Dangling = new List<(string, int)>();
        }

        static (byte[] bytes, List<AssetIndex.Source> sources) BuildIndex(Options o, AssetDatabase db, HashSet<string> cachePaths, HashSet<string> vendoredPaths,
            Dictionary<string, AssetIndexEntry> oldIndex, ConcurrentDictionary<string, int> refGuids, List<string> problems, out IndexInfo info)
        {
            var inf = info = new IndexInfo();
            var sources = new List<AssetIndex.Source>();
            var ctx = new FormatContext { AssetPathOfGuid = db.GetPath };
            // references inside the kept import settings (a ScriptedImporter's script) count as used too; a package file
            // the project uses can name another one, so this repeats until nothing new turns up
            bool IsExternal(string g, string path) => (cachePaths.Contains(path) && !vendoredPaths.Contains(path)) || (oldIndex.TryGetValue(g, out var oe) && oe.External);
            var scanned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (bool more = true; more;)
            {
                more = false;
                foreach (var g in db.Guids.ToList())
                {
                    if (scanned.Contains(g) || (IsExternal(g, db.GetPath(g)) && !refGuids.ContainsKey(g))) continue;
                    scanned.Add(g);
                    var imp = AssetIndex.ImporterOf(db.GetMeta(g), out string type);
                    if (imp == null) continue;
                    int before = refGuids.Count;
                    foreach (var (key, _) in AssetIndex.KeptSettings(type, imp, ctx)) CollectRefs(imp[key], refGuids);
                    if (refGuids.Count != before) more = true;
                }
            }
            foreach (var g in db.Guids.ToList())
            {
                string path = db.GetPath(g);
                bool external = IsExternal(g, path);
                if (external && !refGuids.ContainsKey(g)) continue;   // package files: only the ones the project references
                var meta = db.GetMeta(g);
                var s = new AssetIndex.Source { Path = path, Guid = g, External = external, Meta = meta };
                sources.Add(s);
                var imp = AssetIndex.ImporterOf(meta, out string type);
                type ??= "DefaultImporter";
                info.Importers[type] = info.Importers.GetValueOrDefault(type) + 1;
                if (external) info.External++;
                else if (vendoredPaths.Contains(path)) info.Vendored++;
                else if (AssetIndex.IsFolder(meta)) info.Folders++;
                else if (path.StartsWith("Packages/", StringComparison.Ordinal)) info.Packages++;
                else info.Assets++;
                var kept = AssetIndex.KeptSettings(type, imp, ctx, k => inf.DroppedKeys[type + "." + k] = inf.DroppedKeys.GetValueOrDefault(type + "." + k) + 1);
                if (kept.Count > 0) info.WithSettings++;
            }
            foreach (var kv in refGuids)
            {
                if (db.Contains(kv.Key)) continue;
                info.Dangling.Add((kv.Key, kv.Value));
            }
            info.Dangling.Sort((a, b) => b.refs.CompareTo(a.refs));
            byte[] bytes = Utf8.GetBytes(AssetIndex.Write(sources, ctx));
            return (bytes, sources);
        }

        static int VerifyIndex(byte[] bytes, AssetDatabase db, HashSet<string> cachePaths, Dictionary<string, AssetIndexEntry> oldIndex,
            List<AssetIndex.Source> sources, List<string> problems, out List<string> diffs)
        {
            diffs = new List<string>();
            int mismatches = 0;
            var entries = AssetIndex.Read(bytes, KettleFormat.AssetIndexFileName, new FormatContext { AssetPathOfGuid = db.GetPath });
            var byGuid = entries.ToDictionary(e => e.Guid, StringComparer.OrdinalIgnoreCase);
            var ctx = new FormatContext { AssetPathOfGuid = db.GetPath };
            foreach (var s in sources)
            {
                if (!byGuid.TryGetValue(s.Guid, out var e)) { mismatches++; diffs.Add($"{s.Path}: missing from the index"); continue; }
                if (e.Path != s.Path) { mismatches++; diffs.Add($"{s.Guid}: path {e.Path} vs {s.Path}"); }
                if (e.External != s.External) { mismatches++; diffs.Add($"{s.Path}: external flag"); }
                var meta = e.ParseMeta();
                if (meta.First?.Root?.GetString("guid") != s.Guid) { mismatches++; diffs.Add($"{s.Path}: guid in the synthesized meta"); }
                if (AssetIndex.IsFolder(meta) != AssetIndex.IsFolder(s.Meta)) { mismatches++; diffs.Add($"{s.Path}: folder flag"); }
                var a = AssetIndex.ImporterOf(s.Meta, out string ta);
                var b = AssetIndex.ImporterOf(meta, out string tb);
                if ((ta ?? "DefaultImporter") != tb) { mismatches++; diffs.Add($"{s.Path}: importer {ta} vs {tb}"); continue; }
                // the kept settings, rendered the same way from both sides, must match exactly
                string ka = string.Join(", ", AssetIndex.KeptSettings(tb, a, ctx).Select(x => x.key + ": " + x.json));
                string kb = string.Join(", ", AssetIndex.KeptSettings(tb, b, ctx).Select(x => x.key + ": " + x.json));
                if (ka != kb) { mismatches++; if (diffs.Count < 20) diffs.Add($"{s.Path}: settings\n    {Trim(ka)}\n    {Trim(kb)}"); }
            }
            return mismatches;
        }

        static string Trim(string s) => s.Length <= 200 ? s : s.Substring(0, 197) + "...";

        // ================================================================== writing

        static void Write(Options o, bool inPlace, List<FileItem> items, byte[] index, (byte[] bytes, List<string> sections) settings, List<string> written)
        {
            string target = inPlace ? o.Root : o.Out;
            string allowed = target;
            Directory.CreateDirectory(target);
            void Put(string rel, byte[] data)
            {
                string full = Path.Combine(target, rel.Replace('/', Path.DirectorySeparatorChar));
                Guard.CheckWrite(full, allowed);
                Directory.CreateDirectory(Path.GetDirectoryName(full));
                if (File.Exists(full) && FileEquals(full, data)) return;   // idempotent: unchanged files keep their timestamps
                File.WriteAllBytes(full, data);
                written.Add(rel);
            }
            foreach (var it in items)
            {
                if (it.IsDirectory) continue;
                bool assets = it.Rel.StartsWith("Assets/", StringComparison.Ordinal) || it.Vendored
                              || (it.Action == Action.Already && it.Rel.StartsWith("Packages/", StringComparison.Ordinal));
                if (it.Action == Action.Convert && it.Output != null && assets)
                {
                    Put(it.Rel, it.Output);
                    string dir = Path.GetDirectoryName(it.Rel)?.Replace('\\', '/');
                    foreach (var (name, data) in it.Sidecars) Put(string.IsNullOrEmpty(dir) ? name : dir + "/" + name, data);
                }
                else if (!inPlace && assets && (it.Action == Action.Keep || it.Action == Action.Already || (it.Action == Action.Convert && it.Output == null)))
                {
                    string full = Path.Combine(target, it.Rel.Replace('/', Path.DirectorySeparatorChar));
                    Guard.CheckWrite(full, allowed);
                    Directory.CreateDirectory(Path.GetDirectoryName(full));
                    var src = new FileInfo(it.Full);
                    var dst = new FileInfo(full);
                    if (dst.Exists && dst.Length == src.Length && dst.LastWriteTimeUtc == src.LastWriteTimeUtc) continue;
                    File.Copy(it.Full, full, true);
                    written.Add(it.Rel);
                }
            }
            // a converted copy also gets the embedded packages as they are (they keep their .meta files)
            if (!inPlace)
                foreach (var it in items.Where(i => i.IsDirectory && i.What == "embedded package"))
                    foreach (var f in Directory.EnumerateFiles(it.Full, "*", SearchOption.AllDirectories))
                    {
                        string rel = Rel(o.Root, f);
                        if (items.Any(i => i.Rel == rel)) continue;
                        string full = Path.Combine(target, rel.Replace('/', Path.DirectorySeparatorChar));
                        Guard.CheckWrite(full, allowed);
                        Directory.CreateDirectory(Path.GetDirectoryName(full));
                        var src = new FileInfo(f);
                        var dst = new FileInfo(full);
                        if (dst.Exists && dst.Length == src.Length && dst.LastWriteTimeUtc == src.LastWriteTimeUtc) continue;
                        File.Copy(f, full, true);
                        written.Add(rel);
                    }
            Put(KettleFormat.AssetIndexFileName, index);
            if (settings.bytes != null) Put(KettleFormat.ProjectFileName, settings.bytes);
        }

        static bool FileEquals(string path, byte[] data)
        {
            var fi = new FileInfo(path);
            if (fi.Length != data.Length) return false;
            return File.ReadAllBytes(path).AsSpan().SequenceEqual(data);
        }

        static void Delete(Options o, List<FileItem> items, List<string> written)
        {
            foreach (var it in items)
            {
                if (it.Action != Action.Delete) continue;
                Guard.CheckWrite(it.Full, o.Root);
                if (it.IsDirectory)
                {
                    if (!Directory.Exists(it.Full)) continue;
                    if (new DirectoryInfo(it.Full).LinkTarget != null) { Directory.Delete(it.Full); written.Add("removed link " + it.Rel); continue; }
                    Directory.Delete(it.Full, true);
                }
                else
                {
                    if (!File.Exists(it.Full)) continue;
                    File.Delete(it.Full);
                }
                written.Add("deleted " + it.Rel);
            }
            string ps = Path.Combine(o.Root, "ProjectSettings");
            if (Directory.Exists(ps) && !Directory.EnumerateFileSystemEntries(ps, "*", SearchOption.AllDirectories).Any(File.Exists))
            {
                Guard.CheckWrite(ps, o.Root);
                Directory.Delete(ps, true);
                written.Add("deleted ProjectSettings/");
            }
        }

        // after writing: every converted file read back from disk through the engine's entry point
        static void VerifyOnDisk(Options o, bool inPlace, List<FileItem> items, List<string> problems)
        {
            string target = inPlace ? o.Root : o.Out;
            int bad = 0;
            foreach (var it in items)
            {
                if (it.Action != Action.Convert || it.Output == null || !(it.Rel.StartsWith("Assets/") || it.Vendored)) continue;
                string full = Path.Combine(target, it.Rel.Replace('/', Path.DirectorySeparatorChar));
                try
                {
                    var f = KettleFiles.Load(full);
                    if (f.Documents.Count == 0 && it.Stats.Documents > 0) throw new InvalidDataException("no documents");
                }
                catch (Exception e) { bad++; problems.Add($"{it.Rel}: reading the written file failed: {e.Message}"); }
            }
            Console.WriteLine($"on-disk check: {bad} unreadable converted files");
        }

        // ================================================================== helpers

        internal static string Rel(string root, string full) => Path.GetRelativePath(root, full).Replace('\\', '/');

        static byte[] ReadHead(string path, int n)
        {
            try
            {
                using var fs = File.OpenRead(path);
                var b = new byte[Math.Min(n, (int)Math.Min(int.MaxValue, fs.Length))];
                int read = fs.Read(b, 0, b.Length);
                return read == b.Length ? b : b.AsSpan(0, read).ToArray();
            }
            catch (IOException) { return Array.Empty<byte>(); }
        }

        sealed class ReportData
        {
            public Options O;
            public string Mode;
            public List<FileItem> Items;
            public List<string> Problems;
            public IndexInfo Index;
            public int IndexMismatches, SettingsMismatches;
            public List<string> SettingsDiffs, SettingsSections;
            public (string, double)[] Times;
            public List<string> Written;
        }

        static class Report
        {
            public static string Summary(ReportData r)
            {
                var c = r.Items.GroupBy(i => i.Action).ToDictionary(g => g.Key, g => g.Count());
                var conv = r.Items.Where(i => i.Action == Action.Convert && i.Output != null).ToList();
                int mism = conv.Sum(i => i.Mismatches) + r.IndexMismatches + r.SettingsMismatches;
                return $"keep {c.GetValueOrDefault(Action.Keep)}, convert {c.GetValueOrDefault(Action.Convert)} ({conv.Count} ok), delete {c.GetValueOrDefault(Action.Delete)}, " +
                       $"review {c.GetValueOrDefault(Action.Review)}, already converted {c.GetValueOrDefault(Action.Already)}; problems {r.Problems.Count}" +
                       (r.O.Verify ? $"; round-trip mismatches {mism}" : "");
            }

            static string Size(long b) => b >= 1 << 30 ? $"{b / (double)(1 << 30):F1} GB" : b >= 1 << 20 ? $"{b / (double)(1 << 20):F1} MB" : b >= 1024 ? $"{b / 1024.0:F0} KB" : $"{b} B";
            static string Esc(string s) => s.Replace("|", "\\|");

            public static string Build(ReportData r)
            {
                var o = r.O;
                var sb = new StringBuilder(64 * 1024);
                sb.Append("# Unity → Kettle conversion report\n\n");
                sb.Append($"- Project: `{o.Root}`\n- Mode: **{r.Mode}**{(o.Verify ? " + round-trip verify" : "")}\n- Date: {DateTime.Now:yyyy-MM-dd HH:mm}\n");
                sb.Append($"- Format: docs/Formats.md (Kettle format version {KettleFormat.Version})\n\n");
                if (!o.Apply && o.Out == null) sb.Append("Nothing was written except this report. Run with `--apply` on a copy (or `--out <dir>`) to convert.\n\n");

                // ---- summary
                sb.Append("## Summary\n\n| Action | Files | Size |\n|---|---:|---:|\n");
                foreach (Action a in Enum.GetValues(typeof(Action)))
                {
                    var l = r.Items.Where(i => i.Action == a).ToList();
                    if (l.Count == 0) continue;
                    sb.Append($"| {Name(a)} | {l.Sum(i => i.FileCount)} | {Size(l.Sum(i => i.Size))} |\n");
                }
                sb.Append($"\nProblems: **{r.Problems.Count}**.");
                if (o.Verify)
                {
                    int m = r.Items.Sum(i => i.Mismatches);
                    sb.Append($" Round trip: **{m}** document mismatches in converted files, **{r.SettingsMismatches}** in project settings, **{r.IndexMismatches}** in the asset index.");
                }
                sb.Append("\n\nTimes: ").Append(string.Join(", ", r.Times.Select(t => $"{t.Item1} {t.Item2:F0} ms"))).Append(".\n\n");

                // ---- conversions
                var conv = r.Items.Where(i => i.Action == Action.Convert && !i.Rel.StartsWith("ProjectSettings/")).ToList();
                sb.Append("## Converted\n\n| Kind | Files | Objects | Unity size | Kettle size | Verbatim objects | Overrides as paths | Atlas PNGs | Time |\n|---|---:|---:|---:|---:|---:|---:|---:|---:|\n");
                foreach (var g in conv.GroupBy(i => i.Font ? "font (TMP)" : i.What).OrderBy(g => g.Key))
                {
                    var ok = g.Where(i => i.Output != null).ToList();
                    var st = new WriteStats();
                    foreach (var i in ok) st.Add(i.Stats);
                    long outSize = ok.Sum(i => (long)i.Output.Length + i.Sidecars.Sum(s => (long)s.data.Length));
                    sb.Append($"| {g.Key} | {g.Count()}{(ok.Count < g.Count() ? $" ({g.Count() - ok.Count} failed)" : "")} | {st.Documents} | {Size(g.Sum(i => i.Size))} | {Size(outSize)} | {st.VerbatimDocuments} | " +
                              $"{st.ModificationLists - st.ModificationFallbacks}/{st.ModificationLists} | {st.Sidecars} | {g.Sum(i => i.Ms):F0} ms |\n");
                }
                var slow = conv.OrderByDescending(i => i.Ms).FirstOrDefault();
                if (slow != null) sb.Append($"\nSlowest: `{slow.Rel}` ({Size(slow.Size)}, {slow.Stats?.Documents} objects) {slow.Ms:F0} ms{(o.Verify ? " including read-back and compare" : "")}.\n");
                sb.Append($"\nProject settings → `{KettleFormat.ProjectFileName}`: {(r.SettingsSections.Count > 0 ? string.Join(", ", r.SettingsSections) : "nothing to convert")}.\n\n");

                // ---- verify
                if (o.Verify)
                {
                    sb.Append("## Round-trip verify\n\nEvery converted file was read back through `Kettle.Formats` and compared with the original parsed YAML: same documents (class ID, file ID, stripped flag, type), same keys in the same order, same scalar values.\n\n");
                    var bad = conv.Where(i => i.Mismatches > 0).ToList();
                    sb.Append($"- Files checked: {conv.Count(i => i.Output != null)}, documents: {conv.Where(i => i.Stats != null).Sum(i => i.Stats.Documents)}, files with mismatches: {bad.Count}\n");
                    sb.Append($"- Project settings sections: {r.SettingsSections.Count}, mismatches: {r.SettingsMismatches}\n");
                    sb.Append($"- Asset index entries: {r.Index.Assets + r.Index.Folders + r.Index.Packages + r.Index.External}, mismatches (ID, path, importer, kept settings): {r.IndexMismatches}\n\n");
                    foreach (var i in bad.Take(30))
                    {
                        sb.Append($"`{i.Rel}`: {i.Mismatches}\n");
                        foreach (var d in i.Diffs) sb.Append($"    {d}\n");
                    }
                    foreach (var d in r.SettingsDiffs.Take(20)) sb.Append($"    {d}\n");
                    foreach (var d in r.Index.Diffs.Take(20)) sb.Append($"    {d}\n");
                    sb.Append('\n');
                }

                // ---- asset IDs
                var ix = r.Index;
                sb.Append($"## Asset IDs → `{KettleFormat.AssetIndexFileName}`\n\n");
                sb.Append($"- {ix.Assets} assets and {ix.Folders} folders from `Assets/`, {ix.Packages} from embedded packages, {ix.Vendored} Unity package data files copied into the project (converted, same path), {ix.External} package files the project references that stay in Unity's package cache (scripts, shaders, textures Kettle provides itself: kept as IDs only, `external`).\n");
                sb.Append($"- {ix.WithSettings} entries keep import settings. Importers: {string.Join(", ", ix.Importers.OrderByDescending(k => k.Value).Select(k => $"{k.Key} {k.Value}"))}.\n");
                if (ix.Dangling.Count > 0)
                    sb.Append($"- {ix.Dangling.Count} referenced GUIDs resolve to no file (already missing in the Unity project; references stay as they are): " +
                              string.Join(", ", ix.Dangling.Take(15).Select(d => $"`{d.guid}` ×{d.refs}")) + (ix.Dangling.Count > 15 ? ", ..." : "") + "\n");
                sb.Append("\nImport settings left out (Unity-only), by importer and key — number of assets:\n\n<details><summary>show</summary>\n\n");
                foreach (var kv in ix.DroppedKeys.OrderBy(k => k.Key, StringComparer.Ordinal)) sb.Append($"- `{kv.Key}`: {kv.Value}\n");
                sb.Append("\n</details>\n\n");

                // ---- problems
                sb.Append("## Problems\n\n");
                if (r.Problems.Count == 0) sb.Append("None.\n\n");
                foreach (var p in r.Problems) sb.Append($"- {p}\n");
                if (r.Problems.Count > 0) sb.Append('\n');

                // ---- per action lists
                foreach (Action a in new[] { Action.Convert, Action.Delete, Action.Review, Action.Keep, Action.Already })
                {
                    var l = r.Items.Where(i => i.Action == a).OrderBy(i => i.Rel, StringComparer.OrdinalIgnoreCase).ToList();
                    if (l.Count == 0) continue;
                    sb.Append($"## {Name(a)} ({l.Sum(i => i.FileCount)} files)\n\n");
                    foreach (var g in l.GroupBy(i => i.What).OrderByDescending(g => g.Count()))
                        sb.Append($"- {g.Key}: {g.Sum(i => i.FileCount)} ({Size(g.Sum(i => i.Size))})\n");
                    sb.Append("\n<details><summary>every file</summary>\n\n| Path | What | Size | Note |\n|---|---|---:|---|\n");
                    foreach (var i in l)
                    {
                        string note = i.Note ?? "";
                        if (a == Action.Convert && i.Output != null)
                            note = $"→ {Size(i.Output.Length)}" + (i.Sidecars.Count > 0 ? " + " + string.Join(", ", i.Sidecars.Select(s => $"`{s.name}`")) : "") + (note.Length > 0 ? "; " + note : "");
                        if (i.Error != null) note = "NOT CONVERTED: " + i.Error;
                        sb.Append($"| `{Esc(i.Rel)}` | {Esc(i.Font ? "font (TMP)" : i.What)} | {(i.IsDirectory ? $"{i.FileCount} files, " : "")}{Size(i.Size)} | {Esc(note)} |\n");
                    }
                    sb.Append("\n</details>\n\n");
                }

                if (r.Written.Count > 0)
                {
                    sb.Append($"## Written ({r.Written.Count})\n\n<details><summary>show</summary>\n\n");
                    foreach (var w in r.Written) sb.Append($"- `{w}`\n");
                    sb.Append("\n</details>\n");
                }
                return sb.ToString();
            }

            static string Name(Action a) => a switch
            {
                Action.Keep => "Keep as is",
                Action.Convert => "Convert",
                Action.Delete => "Delete (only with --apply --delete)",
                Action.Review => "Review (listed, never deleted)",
                _ => "Already converted",
            };
        }
    }
}
