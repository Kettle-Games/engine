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
        byPath.Clear(); byId.Clear();
        string file = System.IO.Path.Combine(root, FileName);
        if (File.Exists(file))
        {
            var doc = Value.ParseJson(File.ReadAllText(file));
            int v = doc.Get("version") is { Kind: ValueKind.Number } n ? (int)n.AsNumber : 0;
            if (doc.Get("kettle")?.AsString != "assets" || v != Version) throw new FormatException($"{file}: expected a version {Version} file index");
            foreach (var m in doc.Get("assets").Members)
            {
                var e = new Entry { Path = m.Key, Id = ObjectId.Parse(m.Value.Get("id").AsString), Type = TypeOf(m.Key) };
                if (m.Value.Get("labels") is { } l) e.Labels.AddRange(l.Items.Select(x => x.AsString));
                byPath[e.Path] = e; byId[e.Id] = e;
            }
        }
        var added = new List<string>();
        var onDisk = new HashSet<string>();
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            string rel = System.IO.Path.GetRelativePath(root, f).Replace('\\', '/');
            if (Ignored(rel)) continue;
            onDisk.Add(rel);
            if (!byPath.ContainsKey(rel)) { Add(rel, ObjectId.New()); added.Add(rel); }
        }
        var removed = byPath.Keys.Where(p => !onDisk.Contains(p)).ToList();
        foreach (var p in removed) Remove(p);
        Dirty |= added.Count > 0 || removed.Count > 0;
        return (added, removed);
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
        string file = System.IO.Path.Combine(root, FileName);
        File.WriteAllText(file + ".tmp", sb.ToString());
        File.Move(file + ".tmp", file, overwrite: true);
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
        "file-label" => new LabelFile(v.Get("path").AsString, v.Get("labels").Items.Select(x => x.AsString).ToList()),
        _ => null,
    };

    internal static string CheckPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith('/') || path.Contains('\\') || path.Split('/').Any(p => p is "" or "." or ".."))
            throw new CommandError($"\"{path}\" isn't a project path (relative, '/' separators, no '..')");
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
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(abs)!);
        File.WriteAllBytes(abs, Bytes);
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
        byte[] bytes = File.ReadAllBytes(abs);
        File.Delete(abs);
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
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(b)!);
        File.Move(a, b);
        w.Files.Move(From, To);
        if (w.Scenes.Remove(From, out var doc)) { doc.Path = To; w.Scenes[To] = doc; }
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
        var create = new CreateFile(To, File.ReadAllBytes(w.Abs(From)), NewId, e.Labels.ToList());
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
