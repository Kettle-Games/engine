using System.Diagnostics;
using Kettle;

/// <summary>Hot reload patches edited method bodies into the running scripts (.NET's metadata updates), which the runtime
/// allows only in a process started with DOTNET_MODIFIABLE_ASSEMBLIES=debug. Opening a project therefore starts the
/// editor again, once, with it set (a few tens of ms). Set the variable to anything else to skip the patches.
/// <para>The first process waits for the editor, so it also sees it die in the ways the editor can't catch itself (a
/// fault in native code or a graphics driver, a stack overflow, a kill): it then writes the crash report, with the
/// last lines the editor logged and said, and Windows keeps a small memory dump beside it.</para></summary>
static class HotPatchLaunch
{
    const string Variable = "DOTNET_MODIFIABLE_ASSEMBLIES";
    /// <summary>When the first process started (ticks, UTC), so the editor's open time counts from there.</summary>
    public const string StartedVariable = "KETTLE_STARTED";
    /// <summary>The file the editor keeps its log in, chosen here so it can be read once the editor is gone.</summary>
    public const string LogVariable = "KETTLE_LOG_FILE";
    /// <summary>The user's Kettle folder: crash reports, and the logs under it.</summary>
    static string Folder => Path.GetDirectoryName(Path.GetFullPath(Kettle.Shells.EditorSettings.DefaultPath()))!;

    public static bool Needed(string[] args) =>
        Environment.GetEnvironmentVariable(Variable) == null
        && (args.Length == 0 || args[0] == "try" || args[0].StartsWith("--", StringComparison.Ordinal) && args[0] is not ("--help" or "--version"));

    /// <summary>The editor's own process, once it runs in a window: its log goes to the file the first process will read
    /// (or one of its own), and isn't handed on to programs it starts.</summary>
    public static void KeepLog()
    {
        if (kept) return;   // the start window's, and the project's it chose: one run
        kept = true;
        string file = Environment.GetEnvironmentVariable(LogVariable);
        foreach (var v in new[] { LogVariable, "DOTNET_DbgEnableMiniDump", "DOTNET_DbgMiniDumpType", "DOTNET_DbgMiniDumpName" }) Environment.SetEnvironmentVariable(v, null);
        Log.ToFolder(Path.Combine(Folder, "logs"), string.IsNullOrEmpty(file) ? null : file);
        if (!string.IsNullOrEmpty(file)) opened = file + ".open";
        again = int.TryParse(Environment.GetEnvironmentVariable(AgainVariable), out int n) ? n : 0;
        Environment.SetEnvironmentVariable(AgainVariable, null);
    }

    static bool kept;
    static string opened;   // where the project that's open is noted for the first process (null: there is none)
    static int again;

    /// <summary>The editor's exit code that asks the first process to open it again.</summary>
    public const int Again = 75;
    const string AgainVariable = "KETTLE_AGAIN";

    /// <summary>Whether <see cref="Again"/> is answered: the first process is there, and this isn't happening over and over.</summary>
    public static bool OpensAgain => opened != null && again < 3;

    /// <summary>Notes which project is open, so the first process can open it again should this one die.</summary>
    public static void Opened(string root)
    {
        if (opened == null) return;
        try { File.WriteAllText(opened, root); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>What opens the same again: the same arguments when they name the project, else the project noted. Null
    /// when nothing does (a session someone else's link leads to, a script's run, a project that never opened).</summary>
    internal static string[] ArgsAgain(string[] args, string project)
    {
        if (args.Any(a => a is "--headless" or "--script" or "--join" or "--share")) return null;
        if (args.Contains("--project")) return args;
        if (string.IsNullOrEmpty(project)) return args.All(a => a == "--start") ? args : null;   // the start window itself
        return ["--project", project, "--shell", "studio"];
    }

    public static int Run(string[] args)
    {
        for (int times = 0; ; times++)
        {
            int code = RunOnce(args, times, out string project, out string stopped);
            if (code != Again && stopped == null) return code;
            var next = ArgsAgain(args, project);
            if (code == Again) next ??= args;   // the start window's own
            else if (args.Any(a => a is "--headless" or "--script")) return code;
            else if (next == null || !Kettle.Platform.GpuDevice.Ask("Kettle", stopped, "Open again", "Close")) return code;
            args = next;
        }
    }

    static int RunOnce(string[] args, int times, out string project, out string stopped)
    {
        project = stopped = null;
        string host = Environment.ProcessPath!;
        var psi = new ProcessStartInfo(host) { UseShellExecute = false, RedirectStandardError = true };
        // `dotnet kettle.dll …` starts dotnet again with the same program
        if (Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            psi.ArgumentList.Add(typeof(HotPatchLaunch).Assembly.Location);
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment[Variable] = "debug";
        using (var self = Process.GetCurrentProcess()) psi.Environment[StartedVariable] = (times == 0 ? self.StartTime.ToUniversalTime() : DateTime.UtcNow).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string log = Log.NewFile(Path.Combine(Folder, "logs"));
        psi.Environment[LogVariable] = log;
        psi.Environment[AgainVariable] = times.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string dump = null;
        if (!args.Contains("--headless") && Environment.GetEnvironmentVariable("DOTNET_DbgEnableMiniDump") == null)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                foreach (var old in Directory.GetFiles(Folder, "crash-*.dmp").OrderDescending(StringComparer.Ordinal).Skip(2)) File.Delete(old);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            dump = Path.Combine(Folder, $"crash-{DateTime.UtcNow:yyyyMMdd-HHmmss}.dmp");
            psi.Environment["DOTNET_DbgEnableMiniDump"] = "1";
            psi.Environment["DOTNET_DbgMiniDumpType"] = "1";   // threads and stacks only: small
            psi.Environment["DOTNET_DbgMiniDumpName"] = dump;
        }
        if (times == 0) Console.CancelKeyPress += (_, e) => e.Cancel = true;   // Ctrl C reaches the editor itself, which ends; this waits for it
        var began = DateTime.UtcNow;
        using var editor = Process.Start(psi)!;
        // what it says on stderr still shows, and its last lines are kept: a stack overflow's trace comes only there. Read
        // on a thread of its own, not waited for: a program the editor started may hold the pipe open after it
        var said = new Queue<string>();
        var errors = editor.StandardError;
        new Thread(() =>
        {
            try
            {
                while (errors.ReadLine() is { } line)
                {
                    Console.Error.WriteLine(line);
                    lock (said) { said.Enqueue(line); if (said.Count > 120) said.Dequeue(); }
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
        }) { IsBackground = true, Name = "kettle stderr" }.Start();
        editor.WaitForExit();
        int code = editor.ExitCode;
        try { if (File.Exists(log + ".open")) { project = File.ReadAllText(log + ".open"); File.Delete(log + ".open"); } }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (Died(code)) stopped = Report(code, began, log, dump, said);
        return code;
    }

    /// <summary>An exit no code of the editor's asked for: it says 0 to 9; Windows' faults are its large negative numbers,
    /// Unix's signals 128 and up.</summary>
    internal static bool Died(int code) => code < 0 || code >= 128;

    static string Why(int code) => unchecked((uint)code) switch
    {
        0xC0000005 => "a fault in native code (access violation)",
        0xC00000FD => "a stack overflow (code that calls itself without end)",
        0xC0000409 or 0x80131623 or 0x80131506 => "a fault the runtime can't go on from",
        0xC0000374 => "a corrupted heap (native code)",
        0xC000013A => null,   // closed with its console window, or Ctrl C
        0xE0434352 => "an exception nothing caught",
        0xFFFFFFFF => "ended from outside (Task Manager, or another program)",
        130 or 143 or 129 => null,   // Ctrl C, asked to end, its terminal closed
        _ => "it ended with code " + (code < 0 ? "0x" + code.ToString("X8", System.Globalization.CultureInfo.InvariantCulture) : code.ToString(System.Globalization.CultureInfo.InvariantCulture)),
    };

    /// <summary>Writes the report; what to tell the person, or null when it was meant (closed, or ended from outside).</summary>
    static string Report(int code, DateTime began, string log, string dump, Queue<string> said)
    {
        if (Why(code) is not { } why) return null;
        Thread.Sleep(100);   // its last words on stderr
        CrashReport.Install("kettle", Folder);
        try
        {
            // it managed to write its own (an exception nothing caught): that says more
            if (Directory.Exists(Folder) && Directory.GetFiles(Folder, "crash-*.txt").FirstOrDefault(f => File.GetLastWriteTimeUtc(f) >= began) is { } own) return Said(own);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var text = new System.Text.StringBuilder(why).Append('\n');
        if (dump != null && File.Exists(dump)) text.Append("memory dump: ").Append(dump).Append('\n');
        lock (said) if (said.Count > 0) { text.Append("\nwhat it said last:\n"); foreach (var l in said) text.Append(l).Append('\n'); }
        try
        {
            if (File.Exists(log))
            {
                using var read = new StreamReader(new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                var lines = read.ReadToEnd().Split('\n');
                text.Append("\nits log (").Append(log).Append("), the last lines:\n").AppendJoin('\n', lines.TakeLast(200)).Append('\n');
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        string file = CrashReport.Write(text.ToString());
        if (file != null) Console.Error.WriteLine($"Kettle stopped: {why}. The report is {file}");
        return unchecked((uint)code) == 0xFFFFFFFF ? null : Said(file);

        string Said(string report) => $"Kettle stopped: {why}.\n\nYour edits are kept." + (report != null ? $"\n\nReport: {report}" : "");
    }
}
