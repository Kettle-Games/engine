namespace Kettle.Checks;

/// <summary>Bards' own wrapper, ports/bards/try-bards.ps1 (ports/bards/TryBards.md): it finds Bards and hands it to
/// `kettle try` with Bards' name and port. Its own checks run before anything is compiled (Windows CI has pwsh, and
/// so may Linux).</summary>
static partial class TryChecks
{
    [Check("try-bards-script", Order = 47)]
    static void BardsScript()
    {
        string scratch = Paths.Scratch("try-bards-script");
        string missing = Path.Combine(scratch, "no-such-folder");
        string notUnity = Directory.CreateDirectory(Path.Combine(scratch, "not-unity")).FullName;
        string fake = Path.Combine(scratch, "fake-bards");
        Directory.CreateDirectory(Path.Combine(fake, "Assets"));
        Directory.CreateDirectory(Path.Combine(fake, "ProjectSettings"));
        // the PowerShell script: its own checks run before anything is compiled (Windows CI has pwsh, and so may Linux)
        string pwsh = FindOnPath(OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh") ?? (OperatingSystem.IsWindows() ? FindOnPath("powershell.exe") : null);
        if (pwsh == null) throw new SkipCheck("no PowerShell here");
        string script = Paths.Of("ports/bards/try-bards.ps1");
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
}
