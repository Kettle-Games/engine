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

    /// <summary>Returns the cached output for <paramref name="key"/>, making it with <paramref name="cook"/> on a miss.</summary>
    public string GetOrCook(string platform, string key, Func<byte[]> cook)
    {
        string path = Path.Combine(Root, platform, key[..2], key);
        if (File.Exists(path)) { Hits++; return path; }
        Misses++;
        byte[] bytes = cook();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp" + Environment.ProcessId;
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, path, overwrite: true);
        return path;
    }
}
