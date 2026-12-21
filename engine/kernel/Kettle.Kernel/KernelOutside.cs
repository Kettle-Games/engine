namespace Kettle.Kernel;

/// <summary>Project files (not scenes) changed outside Kettle become steps on the history (FileVersions.cs).</summary>
public sealed partial class Kernel
{
    readonly HashSet<string> outsideNow = new(StringComparer.Ordinal);
    long outsideAt;

    /// <summary>How long the watcher's reports must be quiet before the files are read: a program still writing one
    /// (several events for one save) is left to finish.</summary>
    public int OutsideQuietMs = 250;

    /// <summary>Picks up files changed outside Kettle: those the watcher reported (<see cref="FileVersions.Watch"/>),
    /// or, with <paramref name="all"/>, every indexed file whose size or time changed. Each becomes one undoable step,
    /// "path changed outside Kettle". Returns how many. A host calls it each frame: with nothing reported it does nothing
    /// and allocates nothing. Not while a group is open (the step would land inside it).</summary>
    public int CheckOutside(bool all = false)
    {
        var v = Workspace.Versions;
        if (v == null || group != null) return 0;
        int n = 0;
        if (all)
        {
            foreach (var path in Workspace.Files.All.Select(f => f.Path).ToList())
                if (Outside(path, null)) n++;
            return n;
        }
        while (v.NextReported(out var path)) { outsideNow.Add(path); outsideAt = Environment.TickCount64; }   // one save, several events
        if (outsideNow.Count == 0 || Environment.TickCount64 - outsideAt < OutsideQuietMs) return 0;
        foreach (var path in outsideNow) if (Outside(path, null)) n++;
        outsideNow.Clear();
        return n;
    }

    /// <summary>Files changed while Kettle was closed (the index found their size or time changed): picked up at open.</summary>
    void OutsideSinceLastOpen()
    {
        if (Workspace.Versions == null) return;
        foreach (var path in Workspace.Files.Touched)
            if (Workspace.Files.Before(path) is { } was) Outside(path, was);
    }

    bool Same(string path, long size, long time)
    {
        var info = new FileInfo(Workspace.Abs(path));
        return info.Exists && info.Length == size && info.LastWriteTimeUtc.Ticks == time;
    }

    bool Outside(string path, (long Size, string Print)? was)
    {
        var v = Workspace.Versions;
        if (FileIndex.TypeOf(path) == "scene" || Workspace.Scenes.ContainsKey(path) || Workspace.Files.Get(path) is not { } file) return false;
        if (v.Seen(path)) { if (!v.Touched(path)) return false; }   // nothing new since Kettle last looked
        else if (was == null && Workspace.Files.AtLoad(path) is { } at && Same(path, at.Size, at.Time)) { v.Saw(path); return false; }   // as at open
        byte[] bytes;
        try { bytes = File.ReadAllBytes(Workspace.Abs(path)); }
        catch (IOException) { return false; }   // still being written: the next event brings it
        catch (UnauthorizedAccessException) { return false; }
        string now = FileVersions.Hash(bytes);
        string old = v.Known(path);
        if (old == now) { v.Saw(path); return false; }
        if (old == null || v.Bytes(old) == null)
        {
            // never seen changing: the version before is the one Kettle saw last (by its fingerprint), if the last
            // checkpoint holds it
            var seen = was ?? (Workspace.Files.AtLoad(path) is { } a ? (a.Size, a.Print) : null);
            old = null;
            if (seen is { } t && HeadGit()?.ShowBytes("HEAD", path) is { } head && head.Length == t.Size && FileIndex.Fingerprint(head) == t.Print)
            {
                if (FileVersions.Hash(head) == now) { v.Wrote(path, now); return false; }   // touched, not changed
                old = v.Keep(head);
            }
            else if (seen is { } u && u.Size == bytes.Length && u.Print == FileIndex.Fingerprint(bytes)) { v.Wrote(path, now); return false; }   // as far as can be told
        }
        v.Keep(bytes);
        v.Wrote(path, now);
        if (old == null)
        {
            Kettle.Log.Warn($"{path} changed outside Kettle; no copy of it as it was is kept (a checkpoint keeps one), so undo can't take this change back");
            Context(Who.Disk, $"{path} changed outside Kettle (no earlier version kept)");
            Live?.Take([Content(file.Id, path)]);   // not undoable, but the running game still loads the new one
            return false;
        }
        var delta = Content(file.Id, path);
        var e = History.NewEntry(EntryKind.Do, Who.Disk, $"{path} changed outside Kettle");
        e.Forward = new SetFileBytes(path, now); e.Inverse = e.Reverse = new SetFileBytes(path, old);
        e.Deltas = new[] { delta }; e.Keys = new HashSet<string> { delta.Key }; e.Frame = Frame;
        History.Pushed(e);
        Publish(e);
        Kettle.Log.Info($"{path} changed outside Kettle: one step in the history (undo puts back the version before)");
        return true;
    }

    bool noGit;

    /// <summary>The project's git, or null when it has none (an outside change then has no checkpoint to go back to).</summary>
    SourceControl HeadGit()
    {
        if (noGit) return null;
        try { return Changes.Git; }
        catch (CommandError) { noGit = true; return null; }
    }

    static Delta Content(ObjectId file, string path) => new(DeltaKind.FileMoved, null, file, Field: "content", Path: path, OldPath: path);
}
