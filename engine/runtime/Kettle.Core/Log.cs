namespace Kettle;

/// <summary>The engine's log: one line per message to stdout, and to a file once <see cref="ToFile"/> is set. Not for
/// per-frame use (it formats strings).</summary>
public static class Log
{
    static readonly object gate = new();
    static StreamWriter file;
    static bool fileFailed, telling;
    public static int Warnings, Errors;

    public static void ToFile(string path)
    {
        lock (gate)
        {
            file?.Dispose();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            // others may read it while it's written (the crash supervisor, a person, an agent)
            file = new StreamWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { AutoFlush = true };
            fileFailed = false;
            FilePath = Path.GetFullPath(path);
        }
    }

    /// <summary>The file it's kept in, or null.</summary>
    public static string FilePath { get; private set; }

    /// <summary>Keeps this run's log as a file of its own in <paramref name="folder"/>, the newest <paramref name="keep"/>
    /// runs' kept. Without a writable folder it goes to the console only.</summary>
    public static void ToFolder(string folder, string file = null, int keep = 20)
    {
        try
        {
            Directory.CreateDirectory(folder);
            foreach (var old in Directory.GetFiles(folder, "kettle-*.log").OrderDescending(StringComparer.Ordinal).Skip(keep - 1))
                try { File.Delete(old); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            ToFile(file ?? NewFile(folder));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { Console.Error.WriteLine("no log file: " + e.Message); }
    }

    /// <summary>A name for this run's log: when it started, and its process (two may start in one second).</summary>
    public static string NewFile(string folder) => Path.Combine(folder, $"kettle-{DateTime.Now:yyyyMMdd-HHmmss}-{Environment.ProcessId}.log");

    public static void Info(string message) => Write("info", message);
    public static void Warn(string message) { Interlocked.Increment(ref Warnings); Write("warn", message); }
    public static void Error(string message) { Interlocked.Increment(ref Errors); Write("error", message); }

    /// <summary>Every line as it's written (level: info, warn or error), for an editor's console. Called under the
    /// log's lock: a listener must be quick and must not log.</summary>
    public static event Action<string, string> Written;

    static readonly string[] recent = new string[200];
    static long recentNext;

    /// <summary>The last lines written (up to 200, oldest first), for a crash report.</summary>
    public static string[] Recent()
    {
        lock (gate)
        {
            long from = Math.Max(0, recentNext - recent.Length);
            var lines = new string[recentNext - from];
            for (long i = from; i < recentNext; i++) lines[i - from] = recent[i % recent.Length];
            return lines;
        }
    }

    /// <summary>When false, info lines go only to the file (checks keep their output short).</summary>
    public static bool Echo = true;

    static void Write(string level, string message)
    {
        lock (gate)
        {
            string line = level == "info" ? message : level + ": " + message;
            recent[recentNext++ % recent.Length] = line;
            // saying something never fails what said it: a console whose window closed, a full disk or a listener's fault
            // costs that output only
            if (Echo || level != "info") try { Console.WriteLine(line); } catch (Exception e) when (e is IOException or ObjectDisposedException) { }
            if (file != null)
                try { file.WriteLine(line); }
                catch (Exception e) when (e is IOException or ObjectDisposedException) { if (!fileFailed) { fileFailed = true; Console.Error.WriteLine("the log file can't be written: " + e.Message); } }
            if (!telling && Written is { } told)   // a listener that logs isn't told of its own line, without end
            {
                telling = true;
                foreach (var h in told.GetInvocationList())
                    try { ((Action<string, string>)h)(level, message); }
                    catch (Exception e) { try { file?.WriteLine($"error: a log listener threw: {e}"); } catch (Exception f) when (f is IOException or ObjectDisposedException) { } }
                telling = false;
            }
        }
    }
}
