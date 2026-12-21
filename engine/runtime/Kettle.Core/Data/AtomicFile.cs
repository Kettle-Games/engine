using System.Text;

namespace Kettle;

/// <summary>
/// Writes a file so that a crash or a power cut leaves either the old file or the new one, never half of either: the
/// bytes go to <c>path.tmp</c>, are flushed to the disk itself (fsync / FlushFileBuffers), then the temporary file
/// replaces the old one in one rename. For scenes, the file index and other files an editor writes in place.
/// </summary>
public static class AtomicFile
{
    static readonly UTF8Encoding Utf8 = new(false);

    /// <summary>Text as UTF-8 without a byte order mark (what <see cref="File.WriteAllText(string, string)"/> writes).</summary>
    public static void Write(string path, string text) => Write(path, Utf8.GetBytes(text));

    public static void Write(string path, byte[] bytes)
    {
        string tmp = path + ".tmp";
        using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            f.Write(bytes);
            f.Flush(flushToDisk: true);
        }
        File.Move(tmp, path, overwrite: true);
    }
}
