using System.Runtime.InteropServices;

/// <summary>
/// <c>kettle install-cli [--dir DIR] [--no-path]</c>: puts a <c>kettle</c> command on PATH that runs this build, so an
/// agent's config says <c>kettle mcp …</c> instead of <c>dotnet &lt;long path&gt;/kettle.dll mcp …</c> (and no Windows
/// backslashes in TOML). It writes a small launcher into one folder of the user's own (Windows:
/// <c>%LOCALAPPDATA%\Kettle\bin\kettle.cmd</c>; elsewhere <c>~/.local/bin/kettle</c>) and, on Windows, adds that folder to
/// the user's PATH once. Running it again from another build points the launcher there.
/// </summary>
static class InstallCliVerb
{
    public static int Run(string[] args)
    {
        bool windows = OperatingSystem.IsWindows();
        string dir = Cli.Arg(args, "--dir") ?? (windows
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kettle", "bin")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"));
        dir = Path.GetFullPath(dir);
        Directory.CreateDirectory(dir);
        string here = AppContext.BaseDirectory;
        string apphost = Path.Combine(here, windows ? "kettle.exe" : "kettle");
        string dll = Path.Combine(here, "kettle.dll");
        string launcher;
        if (windows)
        {
            launcher = Path.Combine(dir, "kettle.cmd");
            string run = File.Exists(apphost) ? $"\"{apphost}\"" : $"dotnet \"{dll}\"";
            File.WriteAllText(launcher, $"@echo off\r\n{run} %*\r\n");
        }
        else
        {
            launcher = Path.Combine(dir, "kettle");
            string run = File.Exists(apphost) ? $"'{apphost.Replace("'", "'\\''")}'" : $"dotnet '{dll.Replace("'", "'\\''")}'";
            File.WriteAllText(launcher, $"#!/bin/sh\nexec {run} \"$@\"\n");
            File.SetUnixFileMode(launcher, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        Console.WriteLine($"kettle install-cli: {launcher} runs {(File.Exists(apphost) ? apphost : dll)}");

        var sep = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? ';' : ':';
        bool onPath(string path) => (path ?? "").Split(sep, StringSplitOptions.RemoveEmptyEntries)
            .Any(p => string.Equals(Path.GetFullPath(p.Trim().Trim('"')).TrimEnd(Path.DirectorySeparatorChar), dir.TrimEnd(Path.DirectorySeparatorChar), windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        if (windows && !args.Contains("--no-path"))
        {
            string user = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? "";
            if (!onPath(user))
            {
                Environment.SetEnvironmentVariable("Path", user.Length == 0 ? dir : user.TrimEnd(';') + ";" + dir, EnvironmentVariableTarget.User);
                Console.WriteLine($"kettle install-cli: added {dir} to your PATH; open a new terminal (or restart the app) to use `kettle`");
            }
            else Console.WriteLine("kettle install-cli: already on your PATH");
        }
        else if (!onPath(Environment.GetEnvironmentVariable("PATH")))
            Console.WriteLine($"kettle install-cli: {dir} isn't on your PATH; add it (e.g. in your shell's profile)");
        Console.WriteLine("then, e.g.: claude mcp add kettle -- kettle mcp --attach --project <folder> --name voice");
        return 0;
    }
}
