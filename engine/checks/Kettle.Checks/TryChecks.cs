namespace Kettle.Checks;

/// <summary>`kettle try`: the one command that converts a Unity project, builds it and plays it or opens the Studio
/// editor. Here, everything that must fail kindly before any work starts: a missing or wrong Unity folder, options that
/// clash, a port that isn't there, an output folder in the Unity project, in the repository or holding someone else's
/// files. The whole way through (convert, build, play) is the converted-project and built-player checks.</summary>
static partial class TryChecks
{
    [Check("try-unity", Order = 46)]
    static void Command()
    {
        string scratch = Paths.Scratch("try-unity");
        string missing = Path.Combine(scratch, "no-such-folder");
        string notUnity = Directory.CreateDirectory(Path.Combine(scratch, "not-unity")).FullName;
        // a stand-in Unity project: what the command checks before it reads anything
        string fake = Path.Combine(scratch, "fake-game");
        Directory.CreateDirectory(Path.Combine(fake, "Assets"));
        Directory.CreateDirectory(Path.Combine(fake, "ProjectSettings"));
        string foreign = Directory.CreateDirectory(Path.Combine(scratch, "someone-elses")).FullName;
        File.WriteAllText(Path.Combine(foreign, "notes.txt"), "mine");
        string repoOut = Paths.Of("build/try-unity-check");

        string kettle = MeadowChecks.EditorPath();
        void Refused(string why, string expected, params string[] args)
        {
            var (code, output) = MeadowChecks.Run("dotnet", new[] { kettle, "try" }.Concat(args).ToArray());
            Expect.That(code == 1 && output.Contains(expected), $"{why}: exit 1 saying \"{expected}\" (exit {code})\n{output}");
            Expect.That(!output.Contains("converting "), $"{why}: refused before converting anything\n{output}");
        }
        Refused("no Unity folder", "give the Unity project's folder");
        Refused("a Unity folder that isn't there", "no folder at", missing);
        Refused("a folder that isn't a Unity project", "isn't a Unity project", notUnity);
        Refused("two Unity folders", "one Unity project", fake, notUnity);
        Refused("--name without a name", "--name needs", fake, "--name");
        Refused("a port that isn't there", "no port folder at", fake, "--port", missing, "--build-only");
        // a port alone: its port.json says where the project usually is; none of those there, it says so
        string port = Directory.CreateDirectory(Path.Combine(scratch, "port")).FullName;
        File.WriteAllText(Path.Combine(port, "port.json"), "{ \"name\": \"Fake\", \"source\": [\"$KETTLE_TRY_CHECK_NONE\", \"" + missing.Replace('\\', '/') + "\"] }");
        Refused("a port whose project isn't found", "couldn't find the Unity project for the port", "--port", port, "--build-only");
        Refused("--play with --studio", "choose one of --play, --studio, --build-only, --convert-only, --share and --join", fake, "--play", "--studio");
        Refused("--join without an invite link", "--join needs the invite link", fake, "--join");
        Refused("--join with something that isn't a link", "--join needs the invite link", fake, "--join", "192.168.1.20:7777");
        Refused("an unknown option", "unknown option --fast", fake, "--fast");
        Refused("--out without a folder", "--out needs a folder", fake, "--out");
        Refused("an output folder inside the Unity project", "overlaps the Unity project", fake, "--out", Path.Combine(fake, "Converted"), "--build-only");
        Refused("an output folder inside the engine's repository", "overlaps the engine's repository", fake, "--out", repoOut, "--build-only");
        Refused("an output folder holding someone else's files", "didn't put there", fake, "--out", foreign, "--build-only");
        Expect.That(!Directory.Exists(Path.Combine(fake, "Converted")) && !Directory.Exists(repoOut) && Directory.GetFileSystemEntries(fake).Length == 2,
            "nothing was written into the Unity project or the repository");
        Expect.Equal("mine", File.ReadAllText(Path.Combine(foreign, "notes.txt")), "the other folder's file is left as it was");
        Note.Add("missing, wrong and doubled Unity folders, a missing port, clashing and unknown options, and output in the project, in the repository or over another's files: all refused before any work");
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
