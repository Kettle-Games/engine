using System.Diagnostics;
using System.Reflection;
using Kettle.Checks;

// The headless check runner. Usage: Kettle.Checks [name-filter ...] [--slow] [--list] [--part 2/4]
// --part runs every fourth check from the second, so four runners at once cover the suite; each takes its own scratch folder.
// Every check is a static method marked [Check]; it passes unless it throws. Slow checks (builds, GPU) run with --slow.
bool slow = args.Contains("--slow");
foreach (var c in Kettle.Render.Import.RenderCookers.ForTargets()) Kettle.Pipeline.Cookers.Register(c.Extension, c.Settings, c.Cook);
int partAt = Array.IndexOf(args, "--part"), part = 1, parts = 1;
if (partAt >= 0 && (partAt + 1 >= args.Length || args[partAt + 1].Split('/') is not [var one, var of] || !int.TryParse(one, out part) || !int.TryParse(of, out parts) || part < 1 || part > parts))
{
    Console.Error.WriteLine("--part takes a number of a number: --part 2/4");
    return 2;
}
Paths.Part = parts > 1 ? "-" + part : "";
var filters = args.Where((a, i) => !a.StartsWith("--") && (partAt < 0 || i != partAt + 1)).ToArray();
var checks = typeof(Check).Assembly.GetTypes()
    .SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
    .Select(m => (m, a: m.GetCustomAttribute<Check>()))
    .Where(x => x.a != null)
    .OrderBy(x => x.a.Order).ThenBy(x => x.a.Name)
    .ToList();
if (parts > 1) checks = checks.Where((_, i) => i % parts == part - 1).ToList();
if (args.Contains("--list")) { foreach (var (m, a) in checks) Console.WriteLine($"{a.Name}{(a.Slow ? " (slow)" : "")}"); return 0; }
Kettle.Log.Echo = false;
// A check fails on any error line it logs (or a crash on another thread while it runs) unless it names the line as
// expected: [Check(Errors = ["what"])] or ExpectLog.Error("what") while running
var errors = new List<string>();
Kettle.Log.Written += (level, message) => { if (level == "error") lock (errors) errors.Add(message); };
AppDomain.CurrentDomain.UnhandledException += (_, e) => { lock (errors) errors.Add("crashed: " + e.ExceptionObject); };
TaskScheduler.UnobservedTaskException += (_, e) => { lock (errors) errors.Add("a task's exception went unobserved: " + e.Exception); e.SetObserved(); };
int passed = 0, failed = 0, skipped = 0;
var total = Stopwatch.StartNew();
foreach (var (m, a) in checks)
{
    if (filters.Length > 0 && !filters.Any(f => a.Name.Contains(f, StringComparison.OrdinalIgnoreCase))) continue;
    if (a.Slow && !slow && filters.Length == 0) { skipped++; continue; }
    var sw = Stopwatch.StartNew();
    lock (errors) errors.Clear();
    ExpectLog.Start(a.Errors);
    var aliveBefore = Kettle.Platform.Leaks.Counts();
    try
    {
        m.Invoke(null, null);
        if (ExpectLog.Unexpected(errors) is { } bad) throw new TargetInvocationException(new CheckFailed(bad));
        // the leak report (L21): what the check made and didn't free
        // (the checks' shared GPU device and renderer, made by the first check that draws, are the runner's, not its)
        if (Kettle.Checks.RenderChecks.TakeShared() is { } shared)
        {
            if (aliveBefore.Length < shared.Length) Array.Resize(ref aliveBefore, shared.Length);
            for (int i = 0; i < shared.Length; i++) aliveBefore[i] += shared[i];
        }
        if (Kettle.Platform.Leaks.Since(aliveBefore, a.Leaks) is { } leak) throw new TargetInvocationException(new CheckFailed("leaked: " + leak));
        passed++;
        Console.WriteLine($"ok    {a.Name} ({sw.ElapsedMilliseconds} ms){Note.Take()}");
    }
    catch (TargetInvocationException e) when (e.InnerException is SkipCheck s)
    {
        skipped++;
        Console.WriteLine($"skip  {a.Name}: {s.Message}");
    }
    catch (TargetInvocationException e)
    {
        failed++;
        var inner = e.InnerException!;
        Console.WriteLine($"FAIL  {a.Name}: {(inner is CheckFailed ? inner.Message : inner.ToString())}");
        if (inner is not CheckFailed) Kettle.Checks.RenderChecks.AfterFault(inner);
    }
}
Kettle.Checks.RenderChecks.Release();   // the shared renderer and device: the runner's, freed before the report
if (Kettle.Platform.Leaks.Report() is { } left) { failed++; Console.WriteLine("FAIL  leak report at exit: " + left); if (Environment.GetEnvironmentVariable("KETTLE_LEAK_WHO") == "1") Console.WriteLine(Kettle.Checks.WhoHolds.Report()); }
// KETTLE_LEAK_PAUSE=1: wait at exit (10 min) so a heap dump can show what holds a leak (dotnet-dump collect -p <pid>)
if (Environment.GetEnvironmentVariable("KETTLE_LEAK_PAUSE") == "1") { Console.WriteLine("PAUSE " + Environment.ProcessId); Thread.Sleep(600000); }
Console.WriteLine($"{passed} passed, {failed} failed, {skipped} skipped in {total.Elapsed.TotalSeconds:F1} s");
return failed == 0 ? 0 : 1;

namespace Kettle.Checks
{
    [AttributeUsage(AttributeTargets.Method)]
    sealed class Check : Attribute
    {
        public readonly string Name;
        public bool Slow { get; init; }
        /// <summary>Error lines this check logs on purpose (each text is found in the line); any other fails it.</summary>
        public string[] Errors { get; init; }
        /// <summary>Kinds of native thing (Leaks.Of's names, e.g. "GPU texture") this check may leave alive on purpose,
        /// for the checks after it (a shared renderer); the leak report at exit still counts them.</summary>
        public string[] Leaks { get; init; }
        public int Order { get; init; }
        public Check(string name) { Name = name; }
    }

    sealed class CheckFailed : Exception { public CheckFailed(string m) : base(m) { } }
    sealed class SkipCheck : Exception { public SkipCheck(string m) : base(m) { } }

    static class Expect
    {
        public static void That(bool condition, string what) { if (!condition) throw new CheckFailed(what); }
        public static void Equal<T>(T expected, T actual, string what)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new CheckFailed($"{what}: expected {expected}, got {actual}");
        }
        public static void Throws<TE>(Action a, string what, string messageContains = null) where TE : Exception
        {
            try { a(); }
            catch (TE e)
            {
                if (messageContains != null && !e.Message.Contains(messageContains)) throw new CheckFailed($"{what}: threw \"{e.Message}\", expected it to mention \"{messageContains}\"");
                return;
            }
            throw new CheckFailed(what + ": expected " + typeof(TE).Name);
        }
    }

    /// <summary>Error log lines a check expects: any other error it logs fails it (see the runner).</summary>
    static class ExpectLog
    {
        static readonly List<string> allowed = new();
        public static void Start(string[] fromAttribute) { lock (allowed) { allowed.Clear(); if (fromAttribute != null) allowed.AddRange(fromAttribute); } }
        /// <summary>An error line containing <paramref name="text"/> is expected from here to the check's end.</summary>
        public static void Error(string text) { lock (allowed) allowed.Add(text); }
        /// <summary>The first logged error no expectation covers, as a failure message; null when all were expected.</summary>
        public static string Unexpected(List<string> logged)
        {
            lock (logged) lock (allowed)
            {
                var bad = logged.Where(l => !allowed.Any(a => l.Contains(a, StringComparison.Ordinal))).ToList();
                return bad.Count == 0 ? null : $"logged {bad.Count} unexpected error(s), first: {bad[0]}";
            }
        }
    }

    /// <summary>A short note a check adds to its "ok" line (sizes, times).</summary>
    static class Note
    {
        static string text = "";
        public static void Add(string s) => text += (text.Length == 0 ? " — " : "; ") + s;
        public static string Take() { var t = text; text = ""; return t; }
    }

    static class Paths
    {
        public static readonly string Engine = Kettle.Pipeline.Builder.EngineRoot();
        public static string Of(string rel) => Path.Combine(Engine, rel);

        /// <summary>The folder that holds the engine's repository and the games' repositories beside it
        /// (C:\Projects: engine, engine-meadow, …).</summary>
        public static readonly string Beside = Path.GetFullPath(Path.Combine(Engine, "..", ".."));

        /// <summary>A game kept in its own repository: the folder <paramref name="variable"/> names, else the one a
        /// game's checks were built from (its checks/kettle-checks.props), else <paramref name="folder"/> beside the
        /// engine's repository; null when none is there.</summary>
        public static string Game(string variable, string folder)
        {
            string env = Environment.GetEnvironmentVariable(variable);
            if (!string.IsNullOrEmpty(env)) return Directory.Exists(env) ? Path.GetFullPath(env) : null;
            foreach (var m in typeof(Paths).Assembly.GetCustomAttributes<System.Reflection.AssemblyMetadataAttribute>())
                if (m.Key == "kettle-game:" + folder && Directory.Exists(m.Value)) return Path.GetFullPath(m.Value);
            string beside = Path.Combine(Beside, folder);
            return Directory.Exists(beside) ? beside : null;
        }

        /// <summary>Meadow, the engine's test game (Kettle-Games/engine-meadow): KETTLE_MEADOW, else ../engine-meadow beside the
        /// engine's repository (CI checks it out there at engine/checks/meadow.ref). A check that needs it skips without.</summary>
        public static string Meadow => meadow ??= Game("KETTLE_MEADOW", "engine-meadow") is { } m && File.Exists(Path.Combine(m, Kettle.Project.FileName)) ? m
            : throw new SkipCheck($"no Meadow: set KETTLE_MEADOW or clone Kettle-Games/engine-meadow beside the engine ({Path.Combine(Beside, "engine-meadow")})");
        static string meadow;

        /// <summary>A file in Meadow (<see cref="Meadow"/>).</summary>
        public static string InMeadow(string rel) => Path.Combine(Meadow, rel);
        public static string Part = "";
        /// <summary>A folder that is another folder: on Windows a junction, which needs no administrator (a symbolic link
        /// does, outside developer mode).</summary>
        public static void Link(string at, string folder)
        {
            if (!OperatingSystem.IsWindows()) { Directory.CreateSymbolicLink(at, folder); return; }
            var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{Path.GetFullPath(at)}\" \"{Path.GetFullPath(folder)}\"") { RedirectStandardOutput = true, RedirectStandardError = true };
            var ran = Kettle.Pipeline.Tools.Run(psi);
            if (!Directory.Exists(at)) throw new IOException($"no junction from {at} to {folder}: {ran.Output}");
        }
        public static string Scratch(string name)
        {
            string d = Path.Combine(Path.GetTempPath(), "kettle-checks" + Part, name);
            if (Directory.Exists(d)) Directory.Delete(d, true);
            Directory.CreateDirectory(d);
            return d;
        }
    }
}
