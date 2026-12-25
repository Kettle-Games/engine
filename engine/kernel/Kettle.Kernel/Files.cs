using System.Text;
using System.Text.Json;

namespace Kettle.Kernel;

/// <summary>
/// The project's files and their IDs (<c>kettle.assets.json</c>, version 2): one line per file, sorted by path. A file
/// keeps its ID through renames and moves, so references (<c>{"$asset": id, "path": …}</c>) survive. Types come from
/// the file name; labels are the project's own tags.
/// </summary>
public sealed class FileIndex
{
    public const string FileName = "kettle.assets.json";
    public const int Version = 2;

    public sealed class Entry
    {
        public ObjectId Id;
        public string Path;
        public string Type;
        public List<string> Labels = new();
    }

    readonly string root;
    readonly SortedDictionary<string, Entry> byPath = new(StringComparer.Ordinal);
    readonly Dictionary<ObjectId, Entry> byId = new();
    public bool Dirty;

    public FileIndex(string root) { this.root = root; }

    public IEnumerable<Entry> All => byPath.Values;
    public Entry Get(string path) => byPath.TryGetValue(path, out var e) ? e : null;
    public Entry Get(ObjectId id) => byId.TryGetValue(id, out var e) ? e : null;
    public string PathOf(ObjectId id) => Get(id)?.Path;

    public static string TypeOf(string path)
    {
        string p = path.ToLowerInvariant();
        if (p.EndsWith(".scene.json")) return "scene";
        if (p.EndsWith(".mat.json")) return "material";
        if (p.EndsWith(".prefab.json")) return "prefab";
        if (p.EndsWith(".json")) return "data";
        return System.IO.Path.GetExtension(p) switch
        {
            ".png" or ".jpg" or ".jpeg" or ".tga" or ".ktx2" or ".exr" or ".hdr" => "texture",
            // .kmodel and .mat: a converted Unity project's own (bards-convert); .mid: its music
            ".gltf" or ".glb" or ".fbx" or ".obj" or ".kmodel" => "model",
            ".mat" => "material",
            ".wav" or ".ogg" or ".flac" or ".mp3" or ".mid" => "audio",
            ".cs" => "script",
            ".slang" or ".hlsl" => "shader",
            ".ttf" or ".otf" => "font",
            ".kcmd" => "commands",
            _ => "file",
        };
    }

    public Entry Add(string path, ObjectId id, IEnumerable<string> labels = null)
    {
        if (byPath.ContainsKey(path)) throw new CommandError($"{path} is already in the index");
        if (byId.ContainsKey(id)) throw new CommandError($"file ID {id} is already in use");
        var e = new Entry { Id = id, Path = path, Type = TypeOf(path) };
        if (labels != null) e.Labels.AddRange(labels);
        byPath[path] = e; byId[id] = e;
        Dirty = true;
        return e;
    }

    public Entry Remove(string path)
    {
        var e = Get(path) ?? throw new CommandError($"no file {path}");
        byPath.Remove(path); byId.Remove(e.Id);
        Dirty = true;
        return e;
    }

    public void Move(string from, string to)
    {
        var e = Remove(from);
        e.Path = to; e.Type = TypeOf(to);
        byPath[to] = e; byId[e.Id] = e;
        Dirty = true;
    }

    /// <summary>Folders and files that are never project content.</summary>
    public static bool Ignored(string rel)
    {
        string top = rel.Split('/')[0];
        return top is "build" or ".kettle" or ".git" or ".svn" or ".hg" or "bin" or "obj" || rel == FileName || rel == "kettle.project.json" || rel is ".gitattributes" or ".gitignore" || rel.EndsWith(".tmp", StringComparison.Ordinal);
    }

    /// <summary>Reads the index, then adds any file on disk it doesn't know (new files from outside get an ID) and drops
    /// entries whose file is gone. Returns the paths added and removed.</summary>
    public (List<string> added, List<string> removed) Load()
    {
        string file = System.IO.Path.Combine(root, FileName);
        var entries = File.Exists(file) ? ReadIndex(file) : [];   // read whole first: a file that can't be used leaves the index as it was
        byPath.Clear(); byId.Clear();
        foreach (var e in entries)
        {
            // two files with one ID (a merge, a hand edit): the first keeps it, the other gets a new one below
            if (byPath.ContainsKey(e.Path) || byId.ContainsKey(e.Id)) { Log.Warn($"{FileName}: a second entry for {e.Path} ({e.Id}) was dropped"); continue; }
            byPath[e.Path] = e; byId[e.Id] = e;
        }
        var onDisk = new List<string>();
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            string rel = System.IO.Path.GetRelativePath(root, f).Replace('\\', '/');
            if (!Ignored(rel)) onDisk.Add(rel);
        }
        var onDiskSet = new HashSet<string>(onDisk, StringComparer.Ordinal);
        var added = onDisk.Where(p => !byPath.ContainsKey(p)).ToList();
        var removed = byPath.Keys.Where(p => !onDiskSet.Contains(p)).ToList();

        // A file moved or renamed outside the editor (git, the file manager, an agent) keeps its ID, so references to
        // it survive: first by content (the local fingerprint cache remembers what each path held), then by name.
        var prints = Prints.Load(root);
        // indexed files whose size or time changed since the cache saw them: changed outside Kettle, perhaps (FileVersions)
        Touched.Clear(); before.Clear();
        foreach (var p in onDisk)
            if (byPath.ContainsKey(p) && prints.Cached(p) is { } c)
            {
                var info = new FileInfo(System.IO.Path.Combine(root, p));
                if (info.Length != c.Size || info.LastWriteTimeUtc.Ticks != c.Time) { Touched.Add(p); before[p] = (c.Size, c.Hash); }
            }
        Moved.Clear();
        if (added.Count > 0 && removed.Count > 0)
        {
            foreach (var (from, to) in MatchMoves(removed, added, prints))
            {
                Move(from, to);
                Moved.Add((from, to));
                removed.Remove(from); added.Remove(to);
            }
        }
        foreach (var p in added) Add(p, ObjectId.New());
        foreach (var p in removed) Remove(p);
        prints.Refresh(onDisk);
        atOpen = prints;
        Dirty |= added.Count > 0 || removed.Count > 0 || Moved.Count > 0;
        return (added, removed);
    }

    /// <summary>The entries of the index file. One a merge left conflict marks in, or that was cut short or edited by
    /// hand, gives every entry that can still be read (it holds one a line), with a copy of it kept: the files' IDs are
    /// what references go by, so as many as possible live.</summary>
    List<Entry> ReadIndex(string file)
    {
        string text = Disk.ReadText(file, FileName);
        var list = new List<Entry>();
        int dropped = 0;
        void Take(Value assets)
        {
            foreach (var m in assets.Members)
            {
                if (m.Value.Get("id") is not { Kind: ValueKind.String } id || !ObjectId.TryParse(id.AsString, out var oid) || oid.IsNone) { dropped++; continue; }
                var e = new Entry { Path = m.Key, Id = oid, Type = TypeOf(m.Key) };
                if (m.Value.Get("labels") is { } l) e.Labels.AddRange(l.Items.Where(x => x.Kind == ValueKind.String).Select(x => x.AsString));
                list.Add(e);
            }
        }
        Value doc = null;
        try { doc = Value.ParseJson(text); }
        catch (JsonException)
        {
            foreach (var line in text.Split('\n'))
            {
                string l = line.Trim().TrimEnd(',');
                if (!l.StartsWith('"') || !l.EndsWith('}')) continue;
                try { Take(Value.ParseJson("{" + l + "}")); } catch (JsonException) { dropped++; }
            }
            dropped++;
        }
        if (doc != null)
        {
            int v = doc.Get("version") is { Kind: ValueKind.Number } n ? (int)n.AsNumber : 0;
            if (doc.Get("kettle") is not { Kind: ValueKind.String, AsString: "assets" } || v != Version) throw new FormatException($"{file}: expected a version {Version} file index");
            Take(doc.Get("assets") ?? Value.Null);
        }
        if (dropped == 0) return list;
        Dirty = true;
        string kept = Disk.KeepAside(root, FileName, Encoding.UTF8.GetBytes(text));
        Log.Warn($"{FileName} is damaged (a merge's marks, or cut short): {list.Count} entries read from it; files without one get new IDs{(kept == null ? "" : $"; the file as it was is {kept}")}");
        return list;
    }

    /// <summary>Indexed files <see cref="Load"/> found with another size or time than when last seen (their content
    /// may have changed outside Kettle), with their size and fingerprint then.</summary>
    public readonly List<string> Touched = new();
    readonly Dictionary<string, (long Size, string Print)> before = new(StringComparer.Ordinal);
    public (long Size, string Print)? Before(string path) => before.TryGetValue(path, out var b) ? b : null;
    Prints atOpen;
    /// <summary>The file's size, time and fingerprint when <see cref="Load"/> last read the folder (null: not there then).</summary>
    public (long Size, long Time, string Print)? AtLoad(string path) => atOpen?.Seen(path) is { } p ? (p.Size, p.Time, p.Hash) : null;

    /// <summary>The fingerprint the file cache keeps (SHA-256 of the first and last 16 KB, its first 16 bytes in hex).</summary>
    public static string Fingerprint(byte[] bytes)
    {
        const int Sample = 16 * 1024;
        int head = Math.Min(bytes.Length, Sample), tail = bytes.Length > Sample ? Math.Min(bytes.Length - Sample, Sample) : 0;
        var buf = new byte[head + tail];
        Array.Copy(bytes, 0, buf, 0, head);
        if (tail > 0) Array.Copy(bytes, bytes.Length - tail, buf, head, tail);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(buf), 0, 16);
    }

    /// <summary>Files <see cref="Load"/> found moved or renamed outside the editor (old path, new path); their IDs were
    /// kept.</summary>
    public readonly List<(string From, string To)> Moved = new();

    /// <summary>Pairs files that went with files that appeared. Same content (size and fingerprint, from the cache of
    /// what each path last held) wins; a file with no cached fingerprint pairs with one of the same name and type when
    /// that name is unique among both the gone and the new files. Anything ambiguous stays unpaired: a new ID is
    /// safer than the wrong one.</summary>
    static List<(string From, string To)> MatchMoves(List<string> gone, List<string> appeared, Prints prints)
    {
        var pairs = new List<(string, string)>();
        var freeGone = new List<string>(gone);
        var freeNew = new List<string>(appeared);

        var newByPrint = new Dictionary<(long, string), List<string>>();
        var sizes = new HashSet<long>();
        foreach (var g in freeGone) if (prints.Cached(g) is { } c) sizes.Add(c.Size);
        foreach (var a in freeNew)
        {
            var p = prints.Compute(a, sizes);
            if (p == null) continue;
            if (!newByPrint.TryGetValue((p.Size, p.Hash), out var l)) newByPrint[(p.Size, p.Hash)] = l = new List<string>();
            l.Add(a);
        }
        var goneByPrint = freeGone.Where(g => prints.Cached(g) != null).GroupBy(g => (prints.Cached(g).Size, prints.Cached(g).Hash)).ToDictionary(x => x.Key, x => x.ToList());
        foreach (var (key, gs) in goneByPrint)
        {
            if (!newByPrint.TryGetValue(key, out var ns)) continue;
            if (gs.Count == 1 && ns.Count == 1) { pairs.Add((gs[0], ns[0])); freeGone.Remove(gs[0]); freeNew.Remove(ns[0]); continue; }
            // identical copies moved together: pair those that kept their file name, if that's unambiguous
            foreach (var g in gs.ToList())
            {
                var same = ns.Where(n => System.IO.Path.GetFileName(n) == System.IO.Path.GetFileName(g)).ToList();
                if (same.Count == 1 && gs.Count(x => System.IO.Path.GetFileName(x) == System.IO.Path.GetFileName(g)) == 1)
                { pairs.Add((g, same[0])); freeGone.Remove(g); freeNew.Remove(same[0]); ns.Remove(same[0]); }
            }
        }

        // no fingerprint (a fresh clone, or the content changed in the same step): a unique file name moved folders
        static string Name(string p) => System.IO.Path.GetFileName(p);
        foreach (var g in freeGone.ToList())
        {
            if (freeGone.Count(x => Name(x) == Name(g)) != 1) continue;
            var cands = freeNew.Where(n => Name(n) == Name(g) && TypeOf(n) == TypeOf(g)).ToList();
            if (cands.Count != 1) continue;
            pairs.Add((g, cands[0])); freeGone.Remove(g); freeNew.Remove(cands[0]);
        }
        return pairs;
    }

    /// <summary>The local cache of what each project file held (<c>.kettle/cache/files.json</c>, never committed): size,
    /// modified time and a fingerprint of the first and last 16 KB. Only fingerprints of files whose size or time changed
    /// are recomputed.</summary>
    sealed class Prints
    {
        public sealed record Print(long Size, long Time, string Hash);
        const int Sample = 16 * 1024;
        readonly string root, file;
        readonly Dictionary<string, Print> cached = new(StringComparer.Ordinal);
        readonly Dictionary<string, Print> fresh = new(StringComparer.Ordinal);

        Prints(string root)
        {
            this.root = root;
            file = System.IO.Path.Combine(root, ".kettle", "cache", "files.json");
        }

        public static Prints Load(string root)
        {
            var p = new Prints(root);
            try
            {
                if (File.Exists(p.file))
                    foreach (var m in Value.ParseJson(File.ReadAllText(p.file)).Get("files").Members)
                        p.cached[m.Key] = new Print((long)m.Value.Get("size").AsNumber, (long)m.Value.Get("time").AsNumber, m.Value.Get("hash").AsString);
            }
            catch (Exception e) when (Disk.Unreadable(e))
            {
                p.cached.Clear();   // a cache: rebuilt below
            }
            return p;
        }

        public Print Cached(string path) => cached.TryGetValue(path, out var c) ? c : null;
        /// <summary>The print taken by the last <see cref="Refresh"/> (no disk read).</summary>
        public Print Seen(string path) => fresh.TryGetValue(path, out var f) ? f : null;

        /// <summary>The file's print now, reusing the cached one when size and time match. With <paramref name="onlySizes"/>
        /// a file of another size isn't read (it can't match anything). Null too for one another program holds.</summary>
        public Print Compute(string path, HashSet<long> onlySizes = null)
        {
            if (fresh.TryGetValue(path, out var f)) return f;
            var info = new FileInfo(System.IO.Path.Combine(root, path));
            if (!info.Exists) return null;
            long size = info.Length, time = info.LastWriteTimeUtc.Ticks;
            if (cached.TryGetValue(path, out var c) && c.Size == size && c.Time == time) return fresh[path] = c;
            if (onlySizes != null && !onlySizes.Contains(size)) return null;
            try { return fresh[path] = new Print(size, time, Hash(info.FullName, size)); }
            catch (IOException) { return null; }   // held by another program, or cut shorter since: known the next time
            catch (UnauthorizedAccessException) { return null; }
        }

        static string Hash(string abs, long size)
        {
            using var s = new FileStream(abs, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buf = new byte[(int)Math.Min(size, 2L * Sample)];
            int head = (int)Math.Min(size, Sample);
            s.ReadExactly(buf, 0, head);
            if (size > Sample)
            {
                int tail = (int)Math.Min(size - Sample, Sample);
                s.Seek(size - tail, SeekOrigin.Begin);
                s.ReadExactly(buf, head, tail);
            }
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(buf), 0, 16);
        }

        /// <summary>Records every file on disk now and writes the cache. A failure to write only costs a later match.</summary>
        public void Refresh(List<string> onDisk)
        {
            bool changed = cached.Count != onDisk.Count;
            var sb = new StringBuilder("{\"kettle\": \"file-prints\", \"files\": {\n");
            int i = 0;
            foreach (var path in onDisk.OrderBy(x => x, StringComparer.Ordinal))
            {
                var p = Compute(path);
                if (p == null) continue;
                if (!cached.TryGetValue(path, out var c) || c != p) changed = true;
                if (i++ > 0) sb.Append(",\n");
                Value.WriteString(sb, path);
                sb.Append(": {\"size\": ").Append(p.Size).Append(", \"time\": ").Append(p.Time).Append(", \"hash\": \"").Append(p.Hash).Append("\"}");
            }
            sb.Append("\n}}\n");
            if (!changed) return;
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
                File.WriteAllText(file + ".tmp", sb.ToString());
                File.Move(file + ".tmp", file, overwrite: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public void Save()
    {
        var sb = new StringBuilder();
        sb.Append("{\n  \"kettle\": \"assets\",\n  \"version\": ").Append(Version).Append(",\n  \"assets\": {\n");
        int i = 0;
        foreach (var e in byPath.Values)
        {
            sb.Append("    ");
            Value.WriteString(sb, e.Path);
            sb.Append(": {\"id\": \"").Append(e.Id).Append('"');
            if (e.Labels.Count > 0) { sb.Append(", \"labels\": "); Value.Array(e.Labels.Select(Value.Of)).WriteJson(sb); }
            sb.Append('}').Append(++i < byPath.Count ? ",\n" : "\n");
        }
        sb.Append("  }\n}\n");
        Disk.Write(System.IO.Path.Combine(root, FileName), sb.ToString(), FileName);
        Dirty = false;
    }
}

/// <summary>File commands: create, move (and rename), duplicate, delete, label. They change the disk at once (the
/// kernel saves right after, so a file command never waits in the command log), and undo puts things back.</summary>
public static class Files
{
    public static Command FromValue(string op, Value v) => op switch
    {
        "file-create" => new CreateFile(v.Get("path").AsString, Convert.FromBase64String(v.Get("bytes").AsString), v.Get("id") is { Kind: ValueKind.String } i ? ObjectId.Parse(i.AsString) : ObjectId.None,
            v.Get("labels")?.Items.Select(x => x.AsString).ToList()),
        "file-move" => new MoveFile(v.Get("from").AsString, v.Get("to").AsString),
        "file-duplicate" => new DuplicateFile(v.Get("from").AsString, v.Get("to").AsString, ObjectId.Parse(v.Get("id").AsString)),
        "file-delete" => new DeleteFile(v.Get("path").AsString),
        "file-set" => SetFileField.From(v),
        "file-terrain-stroke" => TerrainStrokeEdit.From(v),
        "file-terrain-entry" => TerrainEntryEdit.From(v),
        "file-terrain-layer" => TerrainLayerEdit.From(v),
        "file-label" => new LabelFile(v.Get("path").AsString, v.Get("labels").Items.Select(x => x.AsString).ToList()),
        "file-bytes" => SetFileBytes.From(v),
        _ => null,
    };

    static readonly System.Buffers.SearchValues<char> NotInNames = System.Buffers.SearchValues.Create(System.IO.Path.GetInvalidFileNameChars());

    internal static string CheckPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith('/') || path.Contains('\\') || path.Contains('\0') || path.Split('/').Any(p => p is "" or "." or ".."))
            throw new CommandError($"\"{path}\" isn't a project path (relative, '/' separators, no '..')");
        // Windows: "C:/x" is another place altogether, "a.txt:b" a hidden stream of a.txt, and the rest no file can have
        if (OperatingSystem.IsWindows() && path.Split('/').Any(p => p.AsSpan().IndexOfAny(NotInNames) >= 0))
            throw new CommandError($"\"{path}\" isn't a project path (a file's name can't have any of < > : \" | ? *)");
        if (FileIndex.Ignored(path)) throw new CommandError($"{path} is not project content");
        return path;
    }
}

public sealed class CreateFile : Command
{
    public readonly string Path;
    public readonly byte[] Bytes;
    public readonly ObjectId FileId;
    public readonly List<string> Labels;
    public CreateFile(string path, byte[] bytes, ObjectId id = default, List<string> labels = null) { Path = path; Bytes = bytes; FileId = id.IsNone ? ObjectId.New() : id; Labels = labels; }
    public override string Op => "file-create";

    public override Command Apply(Workspace w, List<Delta> deltas)
    {
        Files.CheckPath(Path);
        string abs = w.Abs(Path);
        if (File.Exists(abs) || w.Files.Get(Path) != null) throw new CommandError($"{Path} already exists");
        if (w.Files.Get(FileId) != null) throw new CommandError($"file ID {FileId} is already in use");
        Disk.Write(abs, Bytes, Path);
        w.Files.Add(Path, FileId, Labels);
        deltas.Add(new Delta(DeltaKind.FileCreated, null, FileId, Path: Path));
        return new DeleteFile(Path);
    }

    public override string Describe(Workspace w) => "create " + Path;
    public override Value ToValue() => Obj(("op", S(Op)), ("path", S(Path)), ("bytes", S(Convert.ToBase64String(Bytes))), ("id", Id(FileId)),
        ("labels", Value.Array((Labels ?? new()).Select(Value.Of))));
}

public sealed class DeleteFile : Command
{
    public readonly string Path;
    public DeleteFile(string path) { Path = path; }
    public override string Op => "file-delete";

    public override Command Apply(Workspace w, List<Delta> deltas)
    {
        var e = w.Files.Get(Path) ?? throw new CommandError($"no file {Path}");
        if (w.Scenes.ContainsKey(Path)) throw new CommandError($"{Path} is open; close it first");
        string abs = w.Abs(Path);
        byte[] bytes = Disk.Read(abs, Path);
        Disk.Delete(abs, Path);
        w.Files.Remove(Path);
        deltas.Add(new Delta(DeltaKind.FileDeleted, null, e.Id, Path: Path));
        return new CreateFile(Path, bytes, e.Id, e.Labels.ToList());
    }

    public override string Describe(Workspace w) => "delete " + Path;
    public override Value ToValue() => Obj(("op", S(Op)), ("path", S(Path)));
}

public sealed class MoveFile : Command
{
    public readonly string From, To;
    public MoveFile(string from, string to) { From = from; To = to; }
    public override string Op => "file-move";

    public override Command Apply(Workspace w, List<Delta> deltas)
    {
        Files.CheckPath(To);
        var e = w.Files.Get(From) ?? throw new CommandError($"no file {From}");
        string a = w.Abs(From), b = w.Abs(To);
        if (File.Exists(b) || w.Files.Get(To) != null) throw new CommandError($"{To} already exists");
        Disk.Move(a, b, From);
        w.Files.Move(From, To);
        w.Renamed(From, To);
        foreach (var d in w.Scenes.Values) d.Dirty |= UsesFile(d.Data, e.Id); // their stored paths need refreshing
        deltas.Add(new Delta(DeltaKind.FileMoved, null, e.Id, Path: To, OldPath: From));
        return new MoveFile(To, From);
    }

    static bool UsesFile(SceneData s, ObjectId id)
    {
        foreach (var o in s.Objects) foreach (var c in o.Components) foreach (var f in c.Fields) if (Query.Mentions(f.Value, id)) return true;
        return false;
    }

    public override string Describe(Workspace w) => System.IO.Path.GetDirectoryName(From) == System.IO.Path.GetDirectoryName(To) ? $"rename {From} to {System.IO.Path.GetFileName(To)}" : $"move {From} to {To}";
    public override Value ToValue() => Obj(("op", S(Op)), ("from", S(From)), ("to", S(To)));
}

public sealed class DuplicateFile : Command
{
    public readonly string From, To;
    public readonly ObjectId NewId;
    public DuplicateFile(string from, string to, ObjectId newId = default) { From = from; To = to; NewId = newId.IsNone ? ObjectId.New() : newId; }
    public override string Op => "file-duplicate";

    public override Command Apply(Workspace w, List<Delta> deltas)
    {
        var e = w.Files.Get(From) ?? throw new CommandError($"no file {From}");
        var create = new CreateFile(To, Disk.Read(w.Abs(From), From), NewId, e.Labels.ToList());
        return create.Apply(w, deltas);
    }

    public override string Describe(Workspace w) => $"duplicate {From} as {To}";
    public override Value ToValue() => Obj(("op", S(Op)), ("from", S(From)), ("to", S(To)), ("id", Id(NewId)));
}

public sealed class LabelFile : Command
{
    public readonly string Path;
    public readonly List<string> Labels;
    public LabelFile(string path, List<string> labels) { Path = path; Labels = labels; }
    public override string Op => "file-label";

    public override Command Apply(Workspace w, List<Delta> deltas)
    {
        var e = w.Files.Get(Path) ?? throw new CommandError($"no file {Path}");
        var old = e.Labels.ToList();
        e.Labels.Clear(); e.Labels.AddRange(Labels);
        w.Files.Dirty = true;
        deltas.Add(new Delta(DeltaKind.FileMoved, null, e.Id, Path: Path, OldPath: Path));
        return new LabelFile(Path, old);
    }

    public override string Describe(Workspace w) => $"label {Path}: {string.Join(", ", Labels)}";
    public override Value ToValue() => Obj(("op", S(Op)), ("path", S(Path)), ("labels", Value.Array(Labels.Select(Value.Of))));
}
