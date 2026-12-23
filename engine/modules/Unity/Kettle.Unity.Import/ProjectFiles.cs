namespace Kettle.Unity.Import;

/// <summary>Reading and copying a Unity project's files, whatever state someone's project is in: folders that can't be
/// opened are passed over, read-only marks (a version control system's) aren't carried into the converted project.</summary>
static class ProjectFiles
{
    public static IEnumerable<string> Under(string folder, string pattern) => !Directory.Exists(folder) ? []
        : Directory.EnumerateFiles(folder, pattern, new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 });

    /// <summary>Copies a file over whatever is there. The copy can be written and deleted even when the source is
    /// read-only: the next conversion replaces it.</summary>
    public static void Copy(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        Writable(to);
        File.Copy(from, to, overwrite: true);
        Writable(to);
    }

    static void Writable(string file)
    {
        if (!File.Exists(file)) return;
        var had = File.GetAttributes(file);
        if ((had & FileAttributes.ReadOnly) != 0) File.SetAttributes(file, had & ~FileAttributes.ReadOnly);
    }

    /// <summary>A file's text, or null (told through <paramref name="problem"/>) when it can't be read: locked, no
    /// permission, or gone since the folder was listed.</summary>
    public static string Text(string file, Action<string> problem = null)
    {
        try { return File.ReadAllText(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { problem?.Invoke(e.Message); return null; }
    }

    /// <summary>Whether a failure is one file's own (skipped, and said in the report), not the whole conversion's: with
    /// the drive full or memory gone nothing more can be written, so it stops.</summary>
    public static bool OneFiles(Exception e) => e is not OutOfMemoryException && !(e is IOException && (e.HResult & 0xFFFF) is 0x70 or 0x27 or 28);
}
