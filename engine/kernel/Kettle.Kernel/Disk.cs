using System.Globalization;
using System.Text.Json;

namespace Kettle.Kernel;

/// <summary>
/// Project files read and written while other programs have them too. On Windows a file another program has open (a
/// virus scanner, a sync program, an IDE, Unity) can't be replaced, moved or deleted, usually for a moment only: each
/// of these tries again for up to a second, then refuses with a <see cref="CommandError"/> that names the file, the
/// file as it was. Anything else that fails (a full disk, a read-only file) is refused the same way.
/// </summary>
static class Disk
{
    static readonly int[] Waits = [10, 20, 40, 80, 150, 300, 400];

    /// <summary>Does <paramref name="what"/>, again while another program holds the file; the last failure is thrown as it is.</summary>
    public static T Retry<T>(Func<T> what)
    {
        for (int i = 0; ; i++)
        {
            try { return what(); }
            catch (Exception e) when (i < Waits.Length && Held(e)) { Thread.Sleep(Waits[i]); }
        }
    }

    /// <summary>A failure that may pass: the file is open in another program (Windows says so as a sharing or lock
    /// violation, or as "access denied" when the file is being replaced or deleted).</summary>
    static bool Held(Exception e) => OperatingSystem.IsWindows() && (e is UnauthorizedAccessException || (e is IOException && InUse(e)));
    static bool InUse(Exception e) => (e.HResult & 0xFFFF) is 32 or 33;

    static T Try<T>(string name, string cant, Func<T> what)
    {
        long from = System.Diagnostics.Stopwatch.GetTimestamp();
        int tries = 0;
        try
        {
            var done = Retry(() => { tries++; return what(); });
            // the editor stood still for it: the log says why
            if (tries > 1 && System.Diagnostics.Stopwatch.GetElapsedTime(from).TotalMilliseconds is > 100 and var ms) Log.Warn($"{name}: another program held it for {ms:0} ms");
            return done;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw Error(name, cant, e); }
    }

    /// <summary>The refusal for a file operation that failed.</summary>
    public static CommandError Error(string name, string cant, Exception e) => new(
        e is FileNotFoundException or DirectoryNotFoundException ? $"{name} isn't on disk any more"
        : InUse(e) && OperatingSystem.IsWindows() ? $"{name} can't be {cant}: another program has it open"
        : $"{name} can't be {cant}: {e.Message}");

    public static byte[] Read(string abs, string name) => Try(name, "read", () => File.ReadAllBytes(abs));
    public static string ReadText(string abs, string name) => Try(name, "read", () => File.ReadAllText(abs));

    public static void Write(string abs, byte[] bytes, string name)
    {
        try { Try(name, "written", () => { Directory.CreateDirectory(Path.GetDirectoryName(abs)!); AtomicFile.Write(abs, bytes); return true; }); }
        catch (CommandError)
        {
            try { File.Delete(abs + ".tmp"); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    public static void Write(string abs, string text, string name) => Write(abs, new System.Text.UTF8Encoding(false).GetBytes(text), name);

    public static void Delete(string abs, string name) => Try(name, "deleted", () => { File.Delete(abs); return true; });

    public static void Move(string from, string to, string name)
        => Try(name, "moved", () => { Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.Move(from, to); return true; });

    /// <summary>Whether <paramref name="e"/> is what reading a damaged, hand-edited or unreadable file throws: not JSON, a
    /// member missing or of another kind, a value out of range, or the file itself refused.</summary>
    public static bool Unreadable(Exception e) => e is JsonException or FormatException or InvalidOperationException or NullReferenceException
        or KeyNotFoundException or ArgumentException or OverflowException or InvalidDataException or IOException or UnauthorizedAccessException or CommandError;

    /// <summary>Puts a copy of a file Kettle is about to replace or can't use in <c>.kettle/kept/</c>, so nothing of the
    /// person's is lost. Returns where (from the project's folder), or null if it couldn't be kept.</summary>
    public static string KeepAside(string root, string name, byte[] bytes)
    {
        string file = name.Replace('/', '_'), at = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        try
        {
            for (int i = 0; ; i++)
            {
                string rel = $".kettle/kept/{at}{(i == 0 ? "" : "-" + i.ToString(CultureInfo.InvariantCulture))}-{file}", abs = Path.Combine(root, rel);
                if (File.Exists(abs)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(abs)!);
                AtomicFile.Write(abs, bytes);
                return rel;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"{name}: no copy could be kept ({e.Message})"); return null; }
    }
}
