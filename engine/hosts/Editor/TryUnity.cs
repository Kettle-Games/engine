using System.Diagnostics;
using Kettle;
using Kettle.Pipeline;

/// <summary>
/// <c>kettle try</c>: a Unity game on Kettle in one command. Reads the Unity project given (never writes it);
/// converts it into a folder of its own outside it and the engine's repository (by default the user's local app data,
/// Kettle/&lt;name&gt;), with a port's plan when <c>--port</c> names one (its port.json also names the game and where its
/// Unity project is usually found, so a port alone is enough); builds the player for this
/// machine; then plays the game or opens it in the Studio editor. A later run converts and builds again (the build
/// cache keeps that quick); <c>--reuse</c> skips both when a build is there. A game's own wrapper (a port's script)
/// passes its folder, name and port.
/// </summary>
static class TryUnity
{
    public const string Usage = "kettle try (<unity folder> | --port <folder> | both) [--name <name>] [--out <folder>] [--play | --studio | --build-only | --convert-only | --share | --join <invite link>] [--reuse]";

    /// <summary>The file that marks a folder this command made (it empties only such a folder). The older name, from
    /// when this was Bards' own command, still counts.</summary>
    public const string Marker = ".kettle-try";
    const string OldMarker = ".kettle-bards";

    public sealed record Options(string Unity, string Name, string Port, string Out, string Then, bool Reuse, string Link = null);

    /// <summary>The command's arguments (after <c>try</c>); a friendly ArgumentException for anything else.</summary>
    public static Options Parse(IReadOnlyList<string> args)
    {
        string unity = null, name = null, port = null, outDir = null, then = null, link = null;
        bool reuse = false;
        string Next(ref int i, string option, string what)
        {
            if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException($"{option} needs {what}: {Usage}");
            return args[++i];
        }
        for (int i = 0; i < args.Count; i++)
        {
            string a = args[i];
            if (a.Length == 0) continue;   // an empty argument (a wrapper passing on an unset option) is nothing
            switch (a)
            {
                case "--out": outDir = Next(ref i, "--out", "a folder"); break;
                case "--name": name = Next(ref i, "--name", "the game's name"); break;
                case "--port": port = Next(ref i, "--port", "the port's folder (its hand-written replacements)"); break;
                case "--play" or "--studio" or "--build-only" or "--convert-only" or "--share" or "--join":
                    if (then != null && then != a[2..]) throw new ArgumentException($"choose one of --play, --studio, --build-only, --convert-only, --share and --join (not --{then} and {a})");
                    then = a[2..];
                    if (a == "--join")
                    {
                        // the invite link the sharer's machine printed (kettle://join/ADDRESS/TOKEN)
                        if (i + 1 >= args.Count || Kettle.Kernel.SessionInvites.ParseLink(args[i + 1]) == null)
                            throw new ArgumentException("--join needs the invite link the other machine's `--share` printed (kettle://join/…): " + Usage);
                        link = args[++i];
                    }
                    break;
                case "--reuse": reuse = true; break;
                case var o when o.StartsWith('-'): throw new ArgumentException($"unknown option {o}: {Usage}");
                default:
                    if (unity != null) throw new ArgumentException($"one Unity project, please (got \"{unity}\" and \"{a}\"): {Usage}");
                    unity = a;
                    break;
            }
        }
        if (unity == null && port == null) throw new ArgumentException("give the Unity project's folder (the one holding Assets and ProjectSettings): " + Usage);
        return new Options(unity, name, port, outDir, then, reuse, link);
    }

    /// <summary>The Unity project given, as a full path. Throws when it isn't there or isn't one.</summary>
    public static string FindUnity(string given)
    {
        string full = Path.GetFullPath(given);
        if (!Directory.Exists(full)) throw new ArgumentException($"no folder at {full}. Give the Unity project's folder (the one holding Assets and ProjectSettings).");
        if (!IsUnityProject(full)) throw new ArgumentException($"{full} isn't a Unity project: it has no Assets and ProjectSettings folders. Give the project's folder itself.");
        return full;
    }

    static bool IsUnityProject(string dir) => Directory.Exists(Path.Combine(dir, "Assets")) && Directory.Exists(Path.Combine(dir, "ProjectSettings"));

    /// <summary>The game's name as a folder name: lower case, letters, digits and dashes.</summary>
    static string Slug(string name)
    {
        var b = new System.Text.StringBuilder();
        foreach (char ch in name.ToLowerInvariant()) b.Append(char.IsLetterOrDigit(ch) ? ch : '-');
        string s = b.ToString().Trim('-');
        return s.Length == 0 ? "game" : s;
    }

    public static string DefaultOut(string name) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "Kettle", Slug(name));

    /// <summary>Refuses an output folder that is (in) the Unity project, (in) the engine's repository, or a folder
    /// holding something this command didn't make.</summary>
    public static string CheckOut(string outDir, string unity, string repo)
    {
        string full = Path.GetFullPath(outDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (Inside(full, unity) || Inside(unity, full)) throw new ArgumentException($"the output folder {full} overlaps the Unity project ({unity}): it is only read. Choose another --out.");
        if (repo != null && (Inside(full, repo) || Inside(repo, full))) throw new ArgumentException($"the output folder {full} overlaps the engine's repository ({repo}): a converted game never goes in it. Choose another --out.");
        if (Directory.Exists(full) && Directory.EnumerateFileSystemEntries(full).Any() && !File.Exists(Path.Combine(full, Marker)) && !File.Exists(Path.Combine(full, OldMarker)))
            throw new ArgumentException($"{full} already holds files that `kettle try` didn't put there; it won't empty it. Choose another --out, or an empty folder.");
        return full;
    }

    static bool Inside(string path, string folder)
    {
        var cmp = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string f = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return path.Equals(f, cmp) || path.StartsWith(f + Path.DirectorySeparatorChar, cmp);
    }

    /// <summary>The git repository the engine is in (null if none).</summary>
    static string RepoOf(string engineRoot)
    {
        for (var d = engineRoot == null ? null : new DirectoryInfo(engineRoot); d != null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, ".git")) || File.Exists(Path.Combine(d.FullName, ".git"))) return d.FullName;
        return engineRoot;
    }

    public static int Run(string[] args)
    {
        var o = Parse(args.Skip(1).ToList());
        string engine = Builder.EngineRoot();
        string port = o.Port == null ? null : Path.GetFullPath(o.Port);
        if (port != null && !Directory.Exists(port)) throw new ArgumentException($"no port folder at {port}");
        // a port names its game and where its Unity project is usually found (port.json's name and source)
        var plan = port != null ? Kettle.Unity.Import.PortPlan.Load(port) : null;
        string unity = o.Unity != null ? FindUnity(o.Unity)
            : plan?.FindSource(engine) ?? throw new ArgumentException($"couldn't find the Unity project for the port {port}" +
                (plan?.Sources.Count > 0 ? ". Looked in: " + string.Join(", ", plan.Sources) : " (its port.json names no source)") + ". Give its folder: " + Usage);
        string name = o.Name ?? plan?.Name ?? Path.GetFileName(unity.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        string outDir = CheckOut(o.Out ?? DefaultOut(name), unity, RepoOf(engine));
        string project = Path.Combine(outDir, "project");
        string target = Targets.HostOs;
        string buildDir = Path.Combine(project, "build", target);
        Console.WriteLine($"{name}:  {unity} (only read)");
        Console.WriteLine($"output: {outDir}");

        // sharing or joining a session opens the Studio editor only: no player to build, and --reuse keeps the
        // converted project as it is
        // --convert-only (the start window) converts and stops: Studio opens the project, no player needed
        bool together = o.Then is "share" or "join" or "convert-only";
        // left by a conversion that was stopped partway (a closed window, a power cut): there is nothing whole to reuse
        string halfway = Path.Combine(outDir, ".converting");
        bool reuse = o.Reuse && !File.Exists(halfway);
        string player = reuse ? Builder.PlayerOf(buildDir) : null;
        if (o.Reuse && !reuse) Console.WriteLine("the last conversion didn't finish: converting again");
        if (together && reuse && File.Exists(Path.Combine(project, "kettle.project.json"))) Console.WriteLine($"reusing the converted project: {project}");
        else if (player != null) Console.WriteLine($"reusing the build: {player}");
        else
        {
            if (!Directory.Exists(Path.Combine(unity, "Library", "PackageCache")))
                Console.WriteLine($"note: {name} has no Library/PackageCache (it hasn't been opened in Unity here), so packages it takes from git may be missing. Open it in Unity once if the build fails.");
            string before = GitStatus(unity);
            Directory.CreateDirectory(outDir);
            File.WriteAllText(Path.Combine(outDir, Marker), "made by `kettle try`; it may empty this folder\n");
            File.WriteAllText(halfway, "a conversion is running, or was stopped before it finished\n");
            // a fresh conversion each time, keeping the build and its cache
            Directory.CreateDirectory(project);
            foreach (var e in Directory.EnumerateFileSystemEntries(project))
            {
                string entry = Path.GetFileName(e);
                if (entry is "build" or ".kettle") continue;
                if (Directory.Exists(e)) Tools.DeleteFolder(e); else Tools.DeleteFile(e);
            }
            if (FreeGb(project) is { } free && free < NeededGb)
                return Fail(FormattableString.Invariant($"converting and building {name} needs about {NeededGb} GB free on {DriveOf(project)}, and it has {free:0.0} GB. Free some space, or put the output on another drive: ") + OutHint());
            var sw = Stopwatch.StartNew();
            Console.WriteLine($"1/2 converting {name} (a few minutes the first time)…");
            var convert = new List<string> { "convert-unity", "--from", unity, "--out", project, "--name", name };
            if (port != null) { convert.Add("--port"); convert.Add(port); }
            int code = Cli.Run(convert.ToArray());
            if (code != 0) return Fail($"converting {name} failed (above)");
            File.Delete(halfway);
            if (before != null && GitStatus(unity) != before)
                Console.WriteLine($"warning: {name}'s git status changed while converting. Kettle only reads it; was Unity or something else writing to it?");
            Console.WriteLine($"   converted in {sw.Elapsed.TotalSeconds:F0} s");
            if (together) goto converted;
            sw.Restart();
            Console.WriteLine($"2/2 building the {target} player (several minutes the first time)…");
            code = Cli.Run(["build", "--project", project, "--target", target]);
            if (code != 0 && FreeGb(project) is { } left && left < 0.5)
                return Fail(FormattableString.Invariant($"building the player failed: {DriveOf(project)} is full ({left:0.00} GB free). Free some space, or put the output on another drive: ") + OutHint());
            if (code != 0)
                return Fail("building the player failed (above)." + (OperatingSystem.IsWindows()
                    ? " If it mentions the platform linker or nativeaot-prerequisites: install Visual Studio (or its Build Tools) with \"Desktop development with C++\", then run this again."
                    : ""));
            player = Builder.PlayerOf(buildDir) ?? throw new InvalidOperationException("the build made no player in " + buildDir);
            Console.WriteLine($"   built in {sw.Elapsed.TotalSeconds:F0} s: {player}");
        }
        converted:

        string then = o.Then ?? Ask(name);
        switch (then)
        {
            case "play":
                Console.WriteLine("playing (close the window to stop)…");
                using (var p = Process.Start(new ProcessStartInfo(player) { WorkingDirectory = Path.GetDirectoryName(player)!, UseShellExecute = false }))
                {
                    p!.WaitForExit();
                    Console.WriteLine($"the game ended (exit code {p.ExitCode}); its log: {Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), name, "player.log")}");
                }
                break;
            case "studio":
                Console.WriteLine("opening the Studio editor (Ctrl P plays and stops, F4 switches Editor | Game)…");
                return Cli.Run(["--project", project, "--shell", "studio"]);
            case "convert-only":
                Console.WriteLine("project: " + project);   // the start window reads this line
                return 0;
            case "share":
                Console.WriteLine($"sharing {name}: opening the Studio editor in a session others can join…");
                return Cli.Run(["share", "--project", project, "--shell", "studio"]);
            case "join":
                Console.WriteLine("joining the session: opening the Studio editor in it…");
                return Cli.Run(["join", o.Link, "--project", project, "--shell", "studio"]);
            default:
                Console.WriteLine("built. Next time:");
                Console.WriteLine($"  play:   {player}");
                // a wrapper script that started it names itself (a port's try script; its switches have one dash
                // in PowerShell), else this command as it was given
                string command = Environment.GetEnvironmentVariable("KETTLE_TRY_COMMAND") is { Length: > 0 } c ? c
                    : $"kettle try \"{unity}\"" + (o.Name != null ? $" --name \"{name}\"" : "") + (port != null ? $" --port \"{port}\"" : "");
                bool ps = command.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase);
                Console.WriteLine($"  studio: {command} {(ps ? "-Studio -Reuse" : "--studio --reuse")}{(o.Out != null ? $" {(ps ? "-Out" : "--out")} \"{outDir}\"" : "")}");
                break;
        }
        return 0;
    }

    // the converted project (about 0.6 GB for Bards), the build's intermediate files and the player (about 0.4 GB)
    const double NeededGb = 3;

    static double? FreeGb(string path)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace / (1024.0 * 1024 * 1024); }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { return null; }
    }

    static string DriveOf(string path) => Path.GetPathRoot(Path.GetFullPath(path));

    static string OutHint() =>
        "give the command an empty output folder on a drive with room (-Out D:\\Kettle with the PowerShell script, --out elsewhere).";

    static int Fail(string message)
    {
        Log.Error(message);
        return 1;
    }

    /// <summary>Play, Studio or neither, asked on the console (neither when nobody can answer).</summary>
    static string Ask(string name)
    {
        if (Console.IsInputRedirected) return "build-only";
        while (true)
        {
            Console.Write($"Play {name} [p], open it in the Studio editor [s], or quit [q]? ");
            string line = Console.ReadLine();
            switch (line?.Trim().ToLowerInvariant())
            {
                case null or "q" or "quit": return "build-only";
                case "p" or "play" or "": return "play";
                case "s" or "studio": return "studio";
            }
        }
    }

    /// <summary>The Unity project's working tree as git sees it (null without git or a repository): checked unchanged after.</summary>
    static string GitStatus(string dir)
    {
        if (!Directory.Exists(Path.Combine(dir, ".git")) && !File.Exists(Path.Combine(dir, ".git"))) return null;
        try
        {
            var psi = new ProcessStartInfo("git");
            foreach (var a in new[] { "--no-optional-locks", "-C", dir, "status", "--porcelain" }) psi.ArgumentList.Add(a);
            var ran = Tools.Run(psi);
            return ran.Code == 0 ? ran.Output : null;
        }
        catch (InvalidOperationException) { return null; }   // no git
    }
}
