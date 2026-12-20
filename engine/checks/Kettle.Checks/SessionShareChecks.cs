using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Kettle.Checks;

/// <summary><c>kettle share</c>, the way someone edits with another machine: it mirrors the project into the server's
/// copy, serves that on every address over TLS, joins its own editor as the owner and prints an invite link; another
/// copy joins by that link (at this machine's LAN address, not loopback). Run twice: the second time only what
/// changed is copied, and both start from where the first left off. On Windows CI this is serve + join over TLS.</summary>
static class SessionShareChecks
{
    const string Scene = "scenes/meadow.scene.json";

    [Check("live-sessions-share", Slow = true, Order = 19)]
    static void Share()
    {
        string dll = MeadowChecks.EditorPath();
        string ada = KernelChecks.Meadow("share-ada"), bo = KernelChecks.Meadow("share-bo");
        var notes = new List<string>();

        string Round(int n, string adaLines, string boLines, int edits)
        {
            File.WriteAllText(Path.Combine(ada, "checks", $"share{n}.kcmd"), adaLines + $"sync\nawait {edits} 90\nsave\n");
            File.WriteAllText(Path.Combine(bo, "checks", $"share{n}.kcmd"), boLines + $"sync\nawait {edits} 90\nsave\n");
            var share = SessionProcessChecks.Start(dll, "share", "--project", ada, "--port", "0", "--name", "ada",
                "--headless", "--no-render", "--script", $"checks/share{n}.kcmd");
            Process join = null;
            try
            {
                // what share prints before the editor joins: the copy, then the address and the link
                var said = new List<string>();
                string link = null, copied = null;
                var clock = Stopwatch.StartNew();
                while (link == null)
                {
                    var read = share.StandardOutput.ReadLineAsync();
                    if (!read.Wait(TimeSpan.FromSeconds(Math.Max(1, 120 - clock.Elapsed.TotalSeconds))) || read.Result == null)
                        throw new CheckFailed("kettle share printed no invite link:\n" + string.Join("\n", said) + share.StandardError.ReadToEnd());
                    said.Add(read.Result);
                    if (Regex.Match(read.Result, @"\((\d+) files? copied, (\d+) removed") is { Success: true } c) copied = c.Groups[1].Value + " copied, " + c.Groups[2].Value + " removed";
                    if (Regex.Match(read.Result, @"^\s+(kettle://join/\S+)$") is { Success: true } l) link = l.Groups[1].Value;
                }
                Expect.That(copied != null, "share says what it copied:\n" + string.Join("\n", said));
                string host = Regex.Match(link, @"kettle://join/([^/]+):\d+/").Groups[1].Value;
                Expect.That(host != "127.0.0.1" && host != "localhost", "the link is this machine's address on its network, not loopback: " + link);
                join = SessionProcessChecks.Start(dll, "join", link, "--project", bo, "--name", "bo", "--headless", "--no-render", "--script", $"checks/share{n}.kcmd");
                SessionProcessChecks.Finish(join, "bo's editor, joined by the link");
                string rest = SessionProcessChecks.Finish(share, "kettle share");
                Expect.That(rest.Contains($"session over: {edits} edits in order", StringComparison.Ordinal) && rest.Contains(", 0 refused", StringComparison.Ordinal),
                    $"the session took {edits} edits in one order, none refused:\n{string.Join("\n", said)}\n{rest}");
                string truth = File.ReadAllText(Path.Combine(ShareCopy(ada), Scene));
                Expect.Equal(truth, File.ReadAllText(Path.Combine(ada, Scene)), $"round {n}: ada's scene is the session's");
                Expect.Equal(truth, File.ReadAllText(Path.Combine(bo, Scene)), $"round {n}: bo's scene is the session's");
                notes.Add($"round {n}: {copied}, {edits} edits");
                return truth;
            }
            finally
            {
                foreach (var p in new[] { join, share })
                    if (p != null && !p.HasExited) { try { p.Kill(true); } catch (InvalidOperationException) { } }
            }
        }

        string first = Round(1,
            "set World/Oak.Shape.color #FF0000\n",
            "set Sun.Light.intensity 2\nset Sun.Light.color #FFCC00\nsync\nundo\n", 4);
        Expect.That(first.Contains("#FF0000", StringComparison.Ordinal) && first.Contains("\"intensity\": 2", StringComparison.Ordinal) && !first.Contains("#FFCC00", StringComparison.Ordinal),
            "round 1: ada's colour, bo's intensity, bo's undo");
        // the second time: the copy is brought up to date (the scene, the scripts), and both start where they left off
        string second = Round(2, "set World/Oak.Transform.localScale (2, 2, 2)\n", "set Sun.Light.intensity 3\n", 2);
        Expect.That(second.Contains("#FF0000", StringComparison.Ordinal) && second.Contains("\"intensity\": 3", StringComparison.Ordinal),
            "round 2 kept round 1's edits and added its own");
        Note.Add("kettle share: the project mirrored into the server's copy, served over TLS on every address, the owner's editor in it, another copy joined by the printed link; " + string.Join("; ", notes) + "; every copy the session's");
    }

    static string ShareCopy(string project) => Path.Combine(project, ".kettle", "share");
}
