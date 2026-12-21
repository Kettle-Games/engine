using System.Text;

namespace Kettle;

/// <summary>
/// A crash file: when the program dies of an exception nothing caught, a text file in the user's folder for this
/// program says what, where, on what machine and what the log said last. The next launch finds it with
/// <see cref="Unseen"/> and offers it (log line, editor toast). Files are <c>crash-&lt;utc time&gt;.txt</c>; one shown
/// is renamed <c>….seen.txt</c>. Writing it never throws.
/// </summary>
public static class CrashReport
{
    static bool installed;
    /// <summary>The folder crash files go in (null until <see cref="Install"/>).</summary>
    public static string Folder { get; private set; }
    public static string App { get; private set; }
    /// <summary>The graphics device, as its renderer describes it once open (shown in the report).</summary>
    public static string Gpu;

    /// <summary>Writes a crash file when the process dies of an unhandled exception.</summary>
    public static void Install(string app, string folder)
    {
        App = app; Folder = folder;
        if (installed) return;
        installed = true;
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            var ex = e.ExceptionObject as Exception;
            Log.Error("crashed: " + (ex?.ToString() ?? e.ExceptionObject?.ToString()));
            if (Write(ex?.ToString() ?? e.ExceptionObject?.ToString()) is { } file) Console.Error.WriteLine("crash report: " + file);
        };
    }

    /// <summary>Writes a crash file now; its path, or null when it couldn't be written.</summary>
    public static string Write(string what)
    {
        if (Folder == null) return null;
        try
        {
            var sb = new StringBuilder();
            sb.Append(App ?? "kettle").Append(' ').Append(KettleInfo.Version).Append(" crashed at ").Append(DateTime.UtcNow.ToString("u")).Append('\n');
            sb.Append("machine: ").Append(Kettle.Platform.PlatformInfo.Describe()).Append('\n');
            if (Gpu != null) sb.Append("gpu: ").Append(Gpu).Append('\n');
            sb.Append("\n").Append(what).Append("\n\nthe log's last lines:\n");
            foreach (var l in Log.Recent()) sb.Append(l).Append('\n');
            Directory.CreateDirectory(Folder);
            string file = Path.Combine(Folder, $"crash-{DateTime.UtcNow:yyyyMMdd-HHmmss}.txt");
            File.WriteAllText(file, sb.ToString());
            return file;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <summary>The newest crash file not yet shown, marked shown (renamed); null for none.</summary>
    public static string Unseen()
    {
        if (Folder == null || !Directory.Exists(Folder)) return null;
        try
        {
            var files = Directory.GetFiles(Folder, "crash-*.txt").Where(f => !f.EndsWith(".seen.txt", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();
            if (files.Count == 0) return null;
            string shown = null;
            foreach (var f in files)
            {
                string to = f[..^4] + ".seen.txt";
                File.Move(f, to, overwrite: true);
                shown = to;
            }
            return shown;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
