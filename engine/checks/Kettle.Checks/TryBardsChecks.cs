namespace Kettle.Checks;

/// <summary>`kettle bards` and engine/try-bards.ps1 (docs/TryBards.md): the one command that converts Bards, builds
/// it and plays it or opens the Studio editor. Here, everything that must fail kindly before any work starts: a
/// missing or wrong Bards folder, options that clash, an output folder in Bards, in the repository or holding someone
/// else's files. The whole way through (convert, build, play) is bards-convert, the built-player checks and a run by
/// hand (docs/TryBards.md).</summary>
static class TryBardsChecks
{
    [Check("try-bards", Order = 46)]
    static void Command()
    {
        string scratch = Paths.Scratch("try-bards");
        string missing = Path.Combine(scratch, "no-such-folder");
        string notUnity = Directory.CreateDirectory(Path.Combine(scratch, "not-unity")).FullName;
        // a stand-in Unity project: what the command checks before it reads anything
        string fake = Path.Combine(scratch, "fake-bards");
        Directory.CreateDirectory(Path.Combine(fake, "Assets"));
        Directory.CreateDirectory(Path.Combine(fake, "ProjectSettings"));
        string foreign = Directory.CreateDirectory(Path.Combine(scratch, "someone-elses")).FullName;
        File.WriteAllText(Path.Combine(foreign, "notes.txt"), "mine");
        string repoOut = Paths.Of("build/try-bards-check");

        string kettle = MeadowChecks.EditorPath();
        void Refused(string why, string expected, params string[] args)
        {
            var (code, output) = MeadowChecks.Run("dotnet", new[] { kettle, "bards" }.Concat(args).ToArray());
            Expect.That(code == 1 && output.Contains(expected), $"{why}: exit 1 saying \"{expected}\" (exit {code})\n{output}");
            Expect.That(!output.Contains("converting Bards"), $"{why}: refused before converting anything\n{output}");
        }
        Refused("a Bards folder that isn't there", "no folder at", missing);
        Refused("a folder that isn't a Unity project", "isn't a Unity project", notUnity);
        Refused("two Bards folders", "one Bards folder", fake, notUnity);
        Refused("--play with --studio", "choose one of --play, --studio, --build-only, --share and --join", fake, "--play", "--studio");
        Refused("--join without an invite link", "--join needs the invite link", fake, "--join");
        Refused("--join with something that isn't a link", "--join needs the invite link", fake, "--join", "192.168.1.20:7777");
        Refused("an unknown option", "unknown option --fast", fake, "--fast");
        Refused("--out without a folder", "--out needs a folder", fake, "--out");
        Refused("an output folder inside Bards", "overlaps Bards", fake, "--out", Path.Combine(fake, "Converted"), "--build-only");
        Refused("an output folder inside the engine's repository", "overlaps the engine's repository", fake, "--out", repoOut, "--build-only");
        Refused("an output folder holding someone else's files", "didn't put there", fake, "--out", foreign, "--build-only");
        Expect.That(!Directory.Exists(Path.Combine(fake, "Converted")) && !Directory.Exists(repoOut) && Directory.GetFileSystemEntries(fake).Length == 2,
            "nothing was written into Bards or the repository");
        Expect.Equal("mine", File.ReadAllText(Path.Combine(foreign, "notes.txt")), "the other folder's file is left as it was");
        if (UnityChecks.BardsRoot() == null && !Directory.Exists(@"C:\Projects\bards") && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KETTLE_BARDS")))
        {
            Refused("no Bards anywhere", "couldn't find Bards");
            Note.Add("no Bards here: the command says where it looked");
        }
        Note.Add("missing, wrong and doubled Bards folders, clashing and unknown options, and output in Bards, in the repository or over another's files: all refused before any work");

        // the PowerShell script: its own checks run before anything is compiled (Windows CI has pwsh, and so may Linux)
        string pwsh = FindOnPath(OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh") ?? (OperatingSystem.IsWindows() ? FindOnPath("powershell.exe") : null);
        if (pwsh == null) { Note.Add("no PowerShell here: try-bards.ps1 not run"); return; }
        string script = Paths.Of("try-bards.ps1");
        (int, string) Ps(params string[] args) => MeadowChecks.Run(pwsh, new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script }.Concat(args).ToArray());
        var (c1, o1) = Ps(missing);
        Expect.That(c1 == 1 && o1.Contains("no folder at"), $"try-bards.ps1 with a missing Bards folder: exit 1, saying so (exit {c1})\n{o1}");
        var (c2, o2) = Ps(notUnity);
        Expect.That(c2 == 1 && o2.Contains("isn't a Unity project"), $"try-bards.ps1 with a folder that isn't Unity's (exit {c2})\n{o2}");
        var (c3, o3) = Ps(fake, "-Play", "-Studio");
        Expect.That(c3 == 1 && o3.Contains("choose one of"), $"try-bards.ps1 -Play -Studio (exit {c3})\n{o3}");
        var (c6, o6) = Ps(fake, "-Share", "-Play");
        Expect.That(c6 == 1 && o6.Contains("choose one of"), $"try-bards.ps1 -Share -Play (exit {c6})\n{o6}");
        var (c7, o7) = Ps(fake, "-Join", "192.168.1.20:7777");
        Expect.That(c7 == 1 && o7.Contains("-Join takes the link"), $"try-bards.ps1 -Join with an address, not a link (exit {c7})\n{o7}");
        var (c8, o8) = Ps(fake, "-Join", "kettle://join/192.168.1.20:7777/abc.def", "-CheckOnly");
        Expect.That(c8 == 0 && o8.Contains("ready: .NET SDK"), $"try-bards.ps1 -Join <link> -CheckOnly: ready, the C++ tools not needed to join (exit {c8})\n{o8}");
        var (c4, o4) = Ps(fake, "-CheckOnly");
        Expect.That(c4 == 0 && o4.Contains("ready: .NET SDK") && o4.Contains(Path.GetFileName(fake)), $"try-bards.ps1 -CheckOnly with the SDK (and on Windows the C++ tools) here and a Unity folder: ready (exit {c4})\n{o4}");
        Expect.That(!o1.Contains("compiling the Kettle editor") && !o4.Contains("compiling the Kettle editor"), "the script stops before compiling anything");
        if (UnityChecks.BardsRoot() == null && !Directory.Exists(@"C:\Projects\bards") && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KETTLE_BARDS")))
        {
            var (c5, o5) = Ps();
            Expect.That(c5 == 1 && o5.Contains("couldn't find Bards"), $"try-bards.ps1 with no Bards anywhere (exit {c5})\n{o5}");
        }
        Note.Add($"try-bards.ps1 ({Path.GetFileNameWithoutExtension(pwsh)}): missing and wrong folders, clashing switches and a -Join without a link refused, -CheckOnly ready");
    }

    static string FindOnPath(string exe)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string p = Path.Combine(dir, exe);
            if (File.Exists(p)) return p;
        }
        return null;
    }
}
