using System.IO.Hashing;
using System.Text;

namespace Kettle.Pipeline;

/// <summary>Converted files, kept per platform and keyed by content hash: the source bytes, the cook settings and the
/// cooker's version. Switching targets never re-imports; the same folder can be shared with CI.</summary>
public sealed class ContentCache
{
    public readonly string Root;
    public int Hits, Misses;

    public ContentCache(string root) { Root = root; }

    public static string Key(ReadOnlySpan<byte> source, string settings, string cookerVersion)
    {
        var h = new XxHash128();
        h.Append(source);
        h.Append(Encoding.UTF8.GetBytes("\0" + settings + "\0" + cookerVersion));
        return Convert.ToHexStringLower(h.GetCurrentHash());
    }

    /// <summary>Returns the cached output for <paramref name="key"/>, making it with <paramref name="cook"/> on a miss.
    /// An entry is used only when it is whole: its length and hash are kept beside it (<c>KEY.sum</c>), so one a power cut
    /// or a full disk damaged is made again. A cache that can't be written still gives what was cooked, in a temporary
    /// folder.</summary>
    public string GetOrCook(string platform, string key, Func<byte[]> cook)
    {
        string path = Path.Combine(Root, platform, key[..2], key);
        if (Whole(path)) { Interlocked.Increment(ref Hits); return path; }
        Interlocked.Increment(ref Misses);
        byte[] bytes = cook();
        try { Keep(path, bytes); return path; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (Whole(path)) return path;   // another program made it first, and is reading it
            if (Interlocked.Exchange(ref told, 1) == 0) Log.Warn($"the content cache at {Root} can't be written ({e.Message.TrimEnd()}): nothing is kept for next time");
            string aside = Path.Combine(Path.GetTempPath(), "kettle-uncached", Path.GetRandomFileName(), key);
            Directory.CreateDirectory(Path.GetDirectoryName(aside)!);
            File.WriteAllBytes(aside, bytes);
            return aside;
        }
    }

    int told;

    static string Sum(ReadOnlySpan<byte> bytes) => bytes.Length + " " + Convert.ToHexStringLower(XxHash128.Hash(bytes));

    static bool Whole(string path)
    {
        try { return File.Exists(path) && File.Exists(path + ".sum") && File.ReadAllText(path + ".sum") == Sum(File.ReadAllBytes(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    static void Keep(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Replace(path, bytes);
        Replace(path + ".sum", Encoding.UTF8.GetBytes(Sum(bytes)));
    }

    /// <summary>Writes a file beside its place and moves it in, so no reader sees half of it. The name beside it is this
    /// writer's own: two threads or two programs may be writing the same entry.</summary>
    internal static void Replace(string path, byte[] bytes)
    {
        string tmp = path + ".tmp" + Path.GetRandomFileName();
        try
        {
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }
}
