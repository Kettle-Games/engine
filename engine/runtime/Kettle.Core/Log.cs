namespace Kettle;

/// <summary>The engine's log: one line per message to stdout, and to a file once <see cref="ToFile"/> is set. Not for
/// per-frame use (it formats strings).</summary>
public static class Log
{
    static readonly object gate = new();
    static StreamWriter file;
    public static int Warnings, Errors;

    public static void ToFile(string path)
    {
        lock (gate)
        {
            file?.Dispose();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            file = new StreamWriter(path, append: false) { AutoFlush = true };
        }
    }

    public static void Info(string message) => Write("info", message);
    public static void Warn(string message) { Interlocked.Increment(ref Warnings); Write("warn", message); }
    public static void Error(string message) { Interlocked.Increment(ref Errors); Write("error", message); }

    /// <summary>Every line as it's written (level: info, warn or error), for an editor's console. Called under the
    /// log's lock: a listener must be quick and must not log.</summary>
    public static event Action<string, string> Written;

    /// <summary>When false, info lines go only to the file (checks keep their output short).</summary>
    public static bool Echo = true;

    static void Write(string level, string message)
    {
        lock (gate)
        {
            string line = level == "info" ? message : level + ": " + message;
            if (Echo || level != "info") Console.WriteLine(line);
            file?.WriteLine(line);
            Written?.Invoke(level, message);
        }
    }
}
