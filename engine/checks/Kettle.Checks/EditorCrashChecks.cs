using System.Diagnostics;

namespace Kettle.Checks;

/// <summary>The last session's crash file, offered once: the editor finds it at launch (in the folder beside
/// editor.json), the first Studio shell shows a toast with Open report, and the file is marked shown.</summary>
static class EditorCrashChecks
{
    [Check("editor-crash-toast", Slow = true, Order = 40)]
    static void CrashToast()
    {
        string root = Paths.Scratch("editor-crash-toast");
        string home = Path.Combine(root, "home");
        Directory.CreateDirectory(home);
        string crash = Path.Combine(home, "crash-20261221-101500.txt");
        File.WriteAllText(crash, "kettle crashed at 2026-12-21 10:15:00Z\n\nSystem.InvalidOperationException: a crash on purpose\n");

        string project = Path.Combine(root, "Garden");
        var (nc, nt) = MeadowChecks.Kettle("new", project);
        Expect.Equal(0, nc, "kettle new\n" + nt);
        string script = Path.Combine(root, "crash.kcmd");
        File.WriteAllText(script, "shell studio\nframes 3\nshell level\nshell studio\nframes 3\n");

        string Run()
        {
            var psi = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { MeadowChecks.EditorPath(), "--project", project, "--headless", "--script", script, "--out", Path.Combine(root, "out") })
                psi.ArgumentList.Add(a);
            psi.Environment["KETTLE_EDITOR_SETTINGS"] = Path.Combine(home, "editor.json");
            using var p = Process.Start(psi)!;
            var err = p.StandardError.ReadToEndAsync();
            string o = p.StandardOutput.ReadToEnd() + err.Result;
            p.WaitForExit();
            Expect.Equal(0, p.ExitCode, "the editor ran the script\n" + o);
            return o;
        }

        string first = Run();
        string seen = crash[..^4] + ".seen.txt";
        Expect.That(first.Contains("the last session crashed; its report is " + seen), "the launch says where the report is\n" + first);
        int offered = first.Split('\n').Count(l => l.Contains("offered the last session's crash report: " + seen));
        Expect.Equal(1, offered, "Studio offers it once (switching shells again doesn't repeat it)\n" + first);
        Expect.That(File.Exists(seen) && !File.Exists(crash), "the file is marked shown");

        string second = Run();
        Expect.That(!second.Contains("crash report") && !second.Contains("last session crashed"), "the next launch has nothing to offer\n" + second);
    }
}
