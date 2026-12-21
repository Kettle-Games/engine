using System.Diagnostics;

/// <summary>Hot reload patches edited method bodies into the running scripts (.NET's metadata updates), which the runtime
/// allows only in a process started with DOTNET_MODIFIABLE_ASSEMBLIES=debug. Opening a project therefore starts the
/// editor again, once, with it set (a few tens of ms). Set the variable to anything else to skip the patches.</summary>
static class HotPatchLaunch
{
    const string Variable = "DOTNET_MODIFIABLE_ASSEMBLIES";
    /// <summary>When the first process started (ticks, UTC), so the editor's open time counts from there.</summary>
    public const string StartedVariable = "KETTLE_STARTED";

    public static bool Needed(string[] args) =>
        Environment.GetEnvironmentVariable(Variable) == null && args.Length > 0
        && (args[0] == "try" || args[0].StartsWith("--", StringComparison.Ordinal) && args[0] is not ("--help" or "--version"));

    public static int Run(string[] args)
    {
        string host = Environment.ProcessPath!;
        var psi = new ProcessStartInfo(host) { UseShellExecute = false };
        // `dotnet kettle.dll …` starts dotnet again with the same program
        if (Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            psi.ArgumentList.Add(typeof(HotPatchLaunch).Assembly.Location);
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment[Variable] = "debug";
        using (var self = Process.GetCurrentProcess()) psi.Environment[StartedVariable] = self.StartTime.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Console.CancelKeyPress += (_, e) => e.Cancel = true;   // Ctrl C reaches the editor itself, which ends; this waits for it
        using var editor = Process.Start(psi)!;
        editor.WaitForExit();
        return editor.ExitCode;
    }
}
