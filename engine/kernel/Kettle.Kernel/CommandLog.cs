namespace Kettle.Kernel;

/// <summary>
/// Every change, written to disk as it happens (<c>.kettle/session.log</c>, one JSON line each), so a killed editor
/// reopens with nothing lost. Each line is the concrete command that was applied (for an undo, the inverse it ran),
/// so replaying the lines over the saved files rebuilds the same data. Saving empties it.
/// </summary>
public sealed class CommandLog : IDisposable
{
    public readonly string Path;
    StreamWriter writer;

    public CommandLog(string path) { Path = path; }

    /// <summary>The lines left by a session that didn't save (empty when the last one ended cleanly).</summary>
    public List<Value> Pending()
    {
        var list = new List<Value>();
        if (!File.Exists(Path)) return list;
        foreach (var line in SharedLines(Path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try { list.Add(Value.ParseJson(line)); }
            catch (Exception) { Log.Warn($"{Path}: an unreadable last line was dropped (the session was killed while writing it)"); }
        }
        return list;
    }

    /// <summary>While set, nothing is appended (an edit that is already in the files: the history's step for a scene
    /// changed outside Kettle).</summary>
    internal bool Paused;

    public void Append(Who who, string label, Command applied)
    {
        if (Paused) return;
        if (writer == null)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            // shared for reading, writing and deleting: another kernel on the project (a recovery, a check) may read it
            // while this one writes, which Windows refuses unless both sides allow it
            var f = new FileStream(Path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            writer = new StreamWriter(f) { AutoFlush = true };
            Open.Made();
            if (f.Length > 0 && !EndsWithNewline(Path)) writer.WriteLine();   // a line a kill cut short stays alone on its line

        }
        writer.WriteLine(Value.Object(("who", Value.Of(who.ToString().ToLowerInvariant())), ("label", Value.Of(label)), ("cmd", applied.ToValue())).ToJson());
        Durable.Soon(Path);   // on the disk itself once edits pause, within a second (a power cut, not just a kill)
    }

    internal static bool EndsWithNewline(string path)
    {
        using var r = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (r.Length == 0) return true;
        r.Seek(-1, SeekOrigin.End);
        return r.ReadByte() == '\n';
    }

    /// <summary>A log's lines, read while another handle may still be writing it (Windows needs the share said).</summary>
    public static List<string> SharedLines(string path)
    {
        var lines = new List<string>();
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        while (reader.ReadLine() is { } line) lines.Add(line);
        return lines;
    }

    public void Clear()
    {
        Close();
        if (File.Exists(Path)) File.Delete(Path);
    }

    static readonly Kettle.Platform.Leaks.Kind Open = Kettle.Platform.Leaks.Of("open command log");

    void Close()
    {
        if (writer == null) return;
        writer.Dispose();
        writer = null;
        Open.Freed();
    }

    public void Dispose() => Close();
}

/// <summary>
/// One stream of inputs, commands and random seeds, by frame: for replays, bug repro, offline renders and later
/// netcode. The kernel writes commands; the runtime adds seeds and inputs (milestone 3). One JSON line per event:
/// <c>{"f": 12, "k": "cmd", "who": "mouse", "cmd": {…}}</c>, <c>{"f": 0, "k": "seed", "scene": "…", "seed": 42}</c>,
/// <c>{"f": 30, "k": "input", "data": …}</c>.
/// </summary>
public sealed class Recorder : IDisposable
{
    readonly StreamWriter writer;
    public readonly string Path;
    public int Events;

    public Recorder(string path)
    {
        Path = path;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        writer = new StreamWriter(path, append: false) { AutoFlush = true };
        writer.WriteLine("{\"kettle\": \"recording\", \"version\": 1}");
    }

    public void Command(long frame, Who who, Command applied) => Write(frame, "cmd", ("who", Value.Of(who.ToString().ToLowerInvariant())), ("cmd", applied.ToValue()));
    public void Seed(long frame, string scene, ulong seed) => Write(frame, "seed", ("scene", Value.Of(scene)), ("seed", Value.Of(seed.ToString())));
    public void Input(long frame, Value data) => Write(frame, "input", ("data", data));

    void Write(long frame, string kind, params (string, Value)[] rest)
    {
        var m = new List<(string, Value)> { ("f", Value.Of(frame)), ("k", Value.Of(kind)) };
        m.AddRange(rest);
        writer.WriteLine(Value.Object(m.ToArray()).ToJson());
        Events++;
    }

    public static List<Value> Read(string path)
    {
        var lines = File.ReadAllLines(path);
        var head = Value.ParseJson(lines[0]);
        if (head.Get("kettle")?.AsString != "recording") throw new FormatException(path + ": not a Kettle recording");
        return lines.Skip(1).Where(l => l.Length > 0).Select(Value.ParseJson).ToList();
    }

    public void Dispose() => writer.Dispose();
}
