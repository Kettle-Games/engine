using System.Diagnostics;
using Kettle;
using Kettle.Pipeline;

/// <summary>
/// <c>kettle bards</c>: Bards on Kettle in one command. Finds the Bards Unity project (a path given, else
/// KETTLE_BARDS, else C:\Projects\bards, else a <c>bards</c> folder beside the engine's repository) and only reads it;
/// converts it into a folder of its own outside both (by default the user's local app data, Kettle/bards); builds
/// the player for this machine; then plays the game or opens it in the Studio editor. A later run converts and
/// builds again (the build cache keeps that quick); <c>--reuse</c> skips both when a build is there.
/// </summary>
static class TryBards
{
    public const string Usage = "kettle bards [<bards folder>] [--out <folder>] [--play | --studio | --build-only | --share | --join <invite link>] [--reuse]";

    /// <summary>The file that marks a folder this command made (it empties only such a folder).</summary>
    public const string Marker = ".kettle-bards";

    public sealed record Options(string Bards, string Out, string Then, bool Reuse, string Link = null);

    /// <summary>The command's arguments (after <c>bards</c>); a friendly ArgumentException for anything else.</summary>
    public static Options Parse(IReadOnlyList<string> args)
    {
        string bards = null, outDir = null, then = null, link = null;
        bool reuse = false;
        for (int i = 0; i < args.Count; i++)
        {
            string a = args[i];
            if (a.Length == 0) continue;   // an empty argument (a wrapper passing on an unset folder) is no folder
            switch (a)
            {
                case "--out":
                    if (i + 1 >= args.Count) throw new ArgumentException("--out needs a folder: " + Usage);
                    outDir = args[++i];
                    break;
                case "--play" or "--studio" or "--build-only" or "--share" or "--join":
                    if (then != null && then != a[2..]) throw new ArgumentException($"choose one of --play, --studio, --build-only, --share and --join (not --{then} and {a})");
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
                    if (bards != null) throw new ArgumentException($"one Bards folder, please (got \"{bards}\" and \"{a}\"): {Usage}");
                    bards = a;
                    break;
            }
        }
        return new Options(bards, outDir, then, reuse, link);
    }

    /// <summary>The Bards project: the folder given, else the usual places. Throws with what was tried.</summary>
    public static string FindBards(string given, string engineRoot)
    {
        if (given != null)
        {
            string full = Path.GetFullPath(given);
            if (!Directory.Exists(full)) throw new ArgumentException($"no folder at {full}. Give the Bards Unity project's folder (the one holding Assets and ProjectSettings).");
            if (!IsUnityProject(full)) throw new ArgumentException($"{full} isn't a Unity project: it has no Assets and ProjectSettings folders. Give the Bards folder itself.");
            return full;
        }
        var tried = new List<string>();
        foreach (var c in Candidates(engineRoot))
        {
            string full = Path.GetFullPath(c);
            if (tried.Contains(full)) continue;
            tried.Add(full);
            if (IsUnityProject(full)) return full;
        }
        throw new ArgumentException("couldn't find Bards. Looked in:\n  " + string.Join("\n  ", tried) +
            "\nGive its folder: kettle bards <folder>   (or set KETTLE_BARDS)");
    }

    static IEnumerable<string> Candidates(string engineRoot)
    {
        if (Environment.GetEnvironmentVariable("KETTLE_BARDS") is { Length: > 0 } env) yield return env;
        if (OperatingSystem.IsWindows()) yield return @"C:\Projects\bards";
        // beside the engine's repository (engine/ is one folder down in it)
        if (engineRoot != null) yield return Path.Combine(engineRoot, "..", "..", "bards");
    }

    static bool IsUnityProject(string dir) => Directory.Exists(Path.Combine(dir, "Assets")) && Directory.Exists(Path.Combine(dir, "ProjectSettings"));

    public static string DefaultOut() => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "Kettle", "bards");

    /// <summary>Refuses an output folder that is (in) Bards, (in) the engine's repository, or a folder holding
    /// something this command didn't make.</summary>
    public static string CheckOut(string outDir, string bards, string repo)
    {
        string full = Path.GetFullPath(outDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (Inside(full, bards) || Inside(bards, full)) throw new ArgumentException($"the output folder {full} overlaps Bards ({bards}): Bards is only read. Choose another --out.");
        if (repo != null && (Inside(full, repo) || Inside(repo, full))) throw new ArgumentException($"the output folder {full} overlaps the engine's repository ({repo}): converted Bards never goes in it. Choose another --out.");
        if (Directory.Exists(full) && Directory.EnumerateFileSystemEntries(full).Any() && !File.Exists(Path.Combine(full, Marker)))
            throw new ArgumentException($"{full} already holds files that `kettle bards` didn't put there; it won't empty it. Choose another --out, or an empty folder.");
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
        string bards = FindBards(o.Bards, engine);
        string outDir = CheckOut(o.Out ?? DefaultOut(), bards, RepoOf(engine));
        string project = Path.Combine(outDir, "project");
        string target = Targets.HostOs;
        string buildDir = Path.Combine(project, "build", target);
        Console.WriteLine($"Bards:  {bards} (only read)");
        Console.WriteLine($"output: {outDir}");

        // sharing or joining a session opens the Studio editor only: no player to build, and --reuse keeps the
        // converted project as it is
        bool together = o.Then is "share" or "join";
        string player = o.Reuse ? Builder.PlayerOf(buildDir) : null;
        if (together && o.Reuse && File.Exists(Path.Combine(project, "kettle.project.json"))) Console.WriteLine($"reusing the converted project: {project}");
        else if (player != null) Console.WriteLine($"reusing the build: {player}");
        else
        {
            if (!Directory.Exists(Path.Combine(bards, "Library", "PackageCache")))
                Console.WriteLine("note: Bards has no Library/PackageCache (it hasn't been opened in Unity here), so packages it takes from git may be missing. Open it in Unity once if the build fails.");
            string before = GitStatus(bards);
            Directory.CreateDirectory(outDir);
            File.WriteAllText(Path.Combine(outDir, Marker), "made by `kettle bards`; it may empty this folder\n");
            // a fresh conversion each time, keeping the build and its cache
            Directory.CreateDirectory(project);
            foreach (var e in Directory.EnumerateFileSystemEntries(project))
            {
                string name = Path.GetFileName(e);
                if (name is "build" or ".kettle") continue;
                if (Directory.Exists(e)) Directory.Delete(e, true); else File.Delete(e);
            }
            var sw = Stopwatch.StartNew();
            Console.WriteLine("1/2 converting Bards (a few minutes the first time)…");
            int code = Cli.Run(["convert-unity", "--from", bards, "--out", project, "--name", "Bards", "--port", Path.Combine(engine, "ports", "bards")]);
            if (code != 0) return Fail("converting Bards failed (above)");
            if (before != null && GitStatus(bards) != before)
                Console.WriteLine("warning: Bards' git status changed while converting. Kettle only reads it; was Unity or something else writing to it?");
            Console.WriteLine($"   converted in {sw.Elapsed.TotalSeconds:F0} s");
            if (together) goto converted;
            sw.Restart();
            Console.WriteLine($"2/2 building the {target} player (several minutes the first time)…");
            code = Cli.Run(["build", "--project", project, "--target", target]);
            if (code != 0)
                return Fail("building the player failed (above)." + (OperatingSystem.IsWindows()
                    ? " If it mentions the platform linker or nativeaot-prerequisites: install Visual Studio (or its Build Tools) with \"Desktop development with C++\", then run this again."
                    : ""));
            player = Builder.PlayerOf(buildDir) ?? throw new InvalidOperationException("the build made no player in " + buildDir);
            Console.WriteLine($"   built in {sw.Elapsed.TotalSeconds:F0} s: {player}");
        }
        converted:

        string then = o.Then ?? Ask();
        switch (then)
        {
            case "play":
                Console.WriteLine("playing (close the window to stop)…");
                using (var p = Process.Start(new ProcessStartInfo(player) { WorkingDirectory = Path.GetDirectoryName(player)!, UseShellExecute = false }))
                {
                    p!.WaitForExit();
                    Console.WriteLine($"the game ended (exit code {p.ExitCode}); its log: {Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bards", "player.log")}");
                }
                break;
            case "studio":
                Console.WriteLine("opening the Studio editor (Ctrl P plays and stops, F4 switches Editor | Game)…");
                return Cli.Run(["--project", project, "--shell", "studio"]);
            case "share":
                Console.WriteLine("sharing Bards: opening the Studio editor in a session others can join…");
                return Cli.Run(["share", "--project", project, "--shell", "studio"]);
            case "join":
                Console.WriteLine("joining the session: opening the Studio editor in it…");
                return Cli.Run(["join", o.Link, "--project", project, "--shell", "studio"]);
            default:
                Console.WriteLine("built. Next time:");
                Console.WriteLine($"  play:   {player}");
                // as the wrapper script that started it takes it (try-bards.ps1's switches have one dash)
                string command = Environment.GetEnvironmentVariable("KETTLE_BARDS_COMMAND") is { Length: > 0 } c ? c : "kettle bards";
                bool ps = command.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase);
                Console.WriteLine($"  studio: {command} {(ps ? "-Studio -Reuse" : "--studio --reuse")}{(o.Out != null ? $" {(ps ? "-Out" : "--out")} \"{outDir}\"" : "")}");
                break;
        }
        return 0;
    }

    static int Fail(string message)
    {
        Log.Error(message);
        return 1;
    }

    /// <summary>Play, Studio or neither, asked on the console (neither when nobody can answer).</summary>
    static string Ask()
    {
        if (Console.IsInputRedirected) return "build-only";
        while (true)
        {
            Console.Write("Play Bards [p], open it in the Studio editor [s], or quit [q]? ");
            string line = Console.ReadLine();
            switch (line?.Trim().ToLowerInvariant())
            {
                case null or "q" or "quit": return "build-only";
                case "p" or "play" or "": return "play";
                case "s" or "studio": return "studio";
            }
        }
    }

    /// <summary>Bards' working tree as git sees it (null without git or a repository): checked unchanged after.</summary>
    static string GitStatus(string dir)
    {
        if (!Directory.Exists(Path.Combine(dir, ".git")) && !File.Exists(Path.Combine(dir, ".git"))) return null;
        try
        {
            var psi = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var a in new[] { "-C", dir, "status", "--porcelain" }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            string s = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return p.ExitCode == 0 ? s : null;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }   // no git
    }
}
