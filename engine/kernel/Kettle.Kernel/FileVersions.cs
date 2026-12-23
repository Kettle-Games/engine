using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Kettle.Kernel;

/// <summary>
/// Project files changed outside Kettle (a texture saved in another program, a sound re-exported): picked up as one
/// undoable step each, "changed outside Kettle", with the version before kept so undo puts it back (goal 6).
/// <list type="bullet">
/// <item>Versions are kept by their content's hash in <c>.kettle/history/files/</c>. Each version Kettle sees is kept
/// there; <c>.kettle/history/files.json</c> remembers each file's last known version.</item>
/// <item>The version before a file's first change Kettle sees comes from the last checkpoint (git's HEAD), when that is
/// the content Kettle last saw there (its fingerprint matches). With automatic checkpoints that is the usual case;
/// otherwise the change is picked up but undo can't go behind it (said in the log).</item>
/// <item>Changes are found when the project opens (files changed while Kettle was closed), when a host's watcher
/// reports them (<see cref="Watch"/>, drained by <see cref="Kernel.CheckOutside"/>), and by the <c>outside</c> command.</item>
/// <item>Scenes have their own seam step (HistoryStore); Kettle's own writes are known and not taken for outside ones.</item>
/// </list>
/// The store keeps at most <see cref="Budget"/> bytes: the oldest versions no file has now go first.
/// </summary>
public sealed class FileVersions : IDisposable
{
    public const long Budget = 2L << 30;
    readonly string dir, knownFile;
    readonly Dictionary<string, string> known = new(StringComparer.Ordinal);
    readonly Dictionary<string, (long size, long time)> seen = new(StringComparer.Ordinal);
    readonly ConcurrentQueue<string> reported = new();
    FileSystemWatcher watcher;
    readonly string root;

    public FileVersions(string projectRoot)
    {
        root = projectRoot;
        dir = Path.Combine(projectRoot, ".kettle", "history", "files");
        knownFile = Path.Combine(projectRoot, ".kettle", "history", "files.json");
        try
        {
            if (File.Exists(knownFile))
                foreach (var m in Value.ParseJson(File.ReadAllText(knownFile)).Members) known[m.Key] = m.Value.AsString;
        }
        catch (Exception e) when (Disk.Unreadable(e)) { known.Clear(); }
    }

    public static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    /// <summary>Keeps <paramref name="bytes"/> (once per content); returns its hash.</summary>
    public string Keep(byte[] bytes)
    {
        string hash = Hash(bytes);
        string file = Path.Combine(dir, hash);
        if (!File.Exists(file)) { Directory.CreateDirectory(dir); AtomicFile.Write(file, bytes); Prune(); }
        return hash;
    }

    /// <summary>A kept version's bytes, or null if it isn't kept (never, or pruned).</summary>
    public byte[] Bytes(string hash) => hash != null && File.Exists(Path.Combine(dir, hash)) ? File.ReadAllBytes(Path.Combine(dir, hash)) : null;

    /// <summary>The file's last known version (null: none yet).</summary>
    public string Known(string path) => known.TryGetValue(path, out var h) ? h : null;

    /// <summary>Kettle wrote <paramref name="path"/> itself (or saw it): its watcher event isn't an outside change.</summary>
    public void Wrote(string path, string hash)
    {
        if (known.TryGetValue(path, out var was) && was == hash) { Saw(path); return; }
        known[path] = hash;
        Saw(path);
        SaveKnown();
    }

    /// <summary>Notes the file's size and time as Kettle last saw them (a later event with the same is nothing new).</summary>
    internal void Saw(string path)
    {
        var info = new FileInfo(Path.Combine(root, path));
        if (info.Exists) seen[path] = (info.Length, info.LastWriteTimeUtc.Ticks);
        else seen.Remove(path);
    }

    /// <summary>Whether the file's size or time differ from when Kettle last saw it (or it was never seen).</summary>
    internal bool Touched(string path)
    {
        var info = new FileInfo(Path.Combine(root, path));
        if (!info.Exists) return false;
        return !seen.TryGetValue(path, out var s) || s.size != info.Length || s.time != info.LastWriteTimeUtc.Ticks;
    }

    internal bool Seen(string path) => seen.ContainsKey(path);

    void SaveKnown()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(knownFile)!);
            AtomicFile.Write(knownFile, Value.Object(known.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => (k.Key, Value.Of(k.Value))).ToArray()).ToJson());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"{knownFile}: {e.Message}"); }
    }

    void Prune()
    {
        try
        {
            var files = new DirectoryInfo(dir).GetFiles();
            long total = files.Sum(f => f.Length);
            if (total <= Budget) return;
            var current = known.Values.ToHashSet();
            foreach (var f in files.OrderBy(f => f.LastWriteTimeUtc))
            {
                if (total <= Budget) break;
                if (current.Contains(f.Name)) continue;
                total -= f.Length;
                f.Delete();
            }
        }
        catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // ---- the watcher a host turns on ----

    /// <summary>Watches the project folder: changed files queue up for <see cref="Kernel.CheckOutside"/> (on the main
    /// thread). Off by default: a kernel a check or a tool opens has no watcher to close.</summary>
    public void Watch()
    {
        if (watcher != null) return;
        try
        {
            watcher = new FileSystemWatcher(root) { IncludeSubdirectories = true, InternalBufferSize = 64 * 1024, NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
            FileSystemEventHandler on = (_, e) => Report(e.FullPath);
            watcher.Changed += on; watcher.Created += on;
            watcher.Renamed += (_, e) => Report(e.FullPath);   // a program that saves to a temporary file and renames it in
            watcher.Error += (_, e) => { if (e.GetException() is not InternalBufferOverflowException) broken = true; lost = true; };
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            Dispose();
            Log.Warn($"files changed outside Kettle won't be noticed until the project is opened again (the folder can't be watched: {e.Message})");
        }
    }

    volatile bool lost, broken;

    /// <summary>Whether the watcher missed changes since the last call (more at once than the system passes on, as a git
    /// checkout makes; or the folder went for a moment): every file has to be looked at. A watcher that stopped starts again.</summary>
    internal bool Missed()
    {
        if (!lost) return false;
        lost = false;
        if (broken) { broken = false; Dispose(); Watch(); }
        return true;
    }

    void Report(string full)
    {
        string rel = Path.GetRelativePath(root, full).Replace('\\', '/');
        if (!FileIndex.Ignored(rel)) reported.Enqueue(rel);
    }

    /// <summary>Paths the watcher reported since the last call (nothing allocated when there are none).</summary>
    internal bool NextReported(out string path) => reported.TryDequeue(out path);

    public void Dispose() { watcher?.Dispose(); watcher = null; }
}

/// <summary><c>file-bytes</c>: a project file's whole content set to a kept version (by its hash). The step a change
/// made outside Kettle becomes, and its undo; the version the file held before is kept first.</summary>
public sealed class SetFileBytes : Command
{
    public readonly string Path, Hash;
    public SetFileBytes(string path, string hash) { Path = path; Hash = hash; }
    public override string Op => "file-bytes";

    public override Command Apply(Workspace w, List<Delta> deltas)
    {
        var v = w.Versions ?? throw new CommandError("this workspace keeps no file versions");
        var e = w.Files.Get(Path) ?? throw new CommandError($"no file {Path}");
        string abs = w.Abs(Path);
        string was;
        byte[] bytes;
        try
        {
            // deleted outside since: what it last held is what the inverse puts back
            was = File.Exists(abs) ? v.Keep(Disk.Read(abs, Path)) : v.Known(Path);
            bytes = v.Bytes(Hash);
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { throw Disk.Error(Path, "changed (its versions can't be kept)", x); }
        if (bytes == null) throw new CommandError($"the version of {Path} this needs is no longer kept");
        if (was == Hash && File.Exists(abs)) return new SetFileBytes(Path, was);
        Disk.Write(abs, bytes, Path);
        v.Wrote(Path, Hash);
        deltas.Add(new Delta(DeltaKind.FileMoved, null, e.Id, Field: "content", Path: Path, OldPath: Path));
        return new SetFileBytes(Path, was);
    }

    public override string Describe(Workspace w) => "change " + Path;
    public override Value ToValue() => Obj(("op", S(Op)), ("path", S(Path)), ("hash", S(Hash)));
    internal static Command From(Value v) => new SetFileBytes(v.Get("path").AsString, v.Get("hash") is { Kind: ValueKind.String } h ? h.AsString : null);
}
