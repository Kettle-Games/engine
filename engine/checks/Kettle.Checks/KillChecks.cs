using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>Goal 6: kill the editor at random points in a long scripted session and lose nothing. A real editor
/// (<c>kettle --headless</c>) runs a long script of edits (creating, moving, renaming, reparenting, deleting, groups,
/// undo and redo, terrain strokes and paint layers, the odd save) and is killed at a random line, several times; each
/// time the project is reopened and must hold every edit the editor had answered, with the same undo history, and the
/// next editor carries on from there. The same reference kernel runs the script in step, so "the same" is exact.</summary>
static class KillChecks
{
    const string Terrain = "terrains/field.terrain.json";
    const string TerrainJson = "{\\\"kettle\\\": \\\"terrain\\\", \\\"version\\\": 1, \\\"size\\\": [64, 16, 64], \\\"resolution\\\": 65}";

    static int Seed => int.TryParse(Environment.GetEnvironmentVariable("KETTLE_KILL_SEED"), out int s) ? s : 6;

    [Check("kill-editor", Slow = true, Order = 20)]
    static void KillEditor()
    {
        string dll = MeadowChecks.EditorPath();
        var rng = new Random(Seed);
        var script = Script(rng, 240);
        string dir = KernelChecks.Meadow("kill-editor");
        // the reference: the same script, in one kernel that never dies
        using var reference = Kernel.Kernel.Open(KernelChecks.Meadow("kill-reference"));
        int at = 0, kills = 0;
        var said = new StringBuilder();
        var points = new List<string>();
        while (true)
        {
            bool last = kills == 6 || at >= script.Count;
            int remaining = script.Count - at;
            // the child's script: each edit, then a frame, so the kill can land anywhere in the run
            var lines = new List<string>();
            for (int i = at; i < script.Count; i++) { lines.Add(script[i]); lines.Add("frames 1"); }
            string file = Path.Combine(dir, "checks", $"kill-{kills}.kcmd");
            File.WriteAllText(file, string.Join("\n", lines) + "\n");
            int killAt = last ? int.MaxValue : 1 + rng.Next(Math.Max(1, Math.Min(remaining, 60)));
            int acked = Run(dll, dir, file, killAt, said);   // the child's last answered line (its script's numbering)
            int answered = acked < 0 ? remaining : (acked + 1) / 2;   // edits answered, from at
            string hist = Path.Combine(dir, ".kettle", "history.jsonl");
            string histTail = File.Exists(hist) ? Tail(File.ReadAllText(hist), 600) : "(none)";
            using (var k = Kernel.Kernel.Open(dir))
            {
                string got = State(k), history = Undo(k);
                // the reference catches up to what was answered (a group counts once its end is answered), then may go
                // a few lines further: the editor can run on a little after its last answer reached us
                int safe = Math.Min(script.Count, at + answered), begun = -1;
                for (int i = at; i < safe; i++)
                    if (script[i].StartsWith("begin ", StringComparison.Ordinal)) begun = i; else if (script[i] == "end") begun = -1;
                // answered lines inside a group the kill cut short don't count: the group is lost as a whole (it never
                // happened, like a drag let go of when the editor died)
                if (begun >= 0) safe = begun;
                for (int i = at; i < safe; i++) Ok(reference, script[i]);
                int j = safe;
                string wantState = State(reference), wantUndo = null;
                int matched = -1;
                for (int extra = 0; extra <= 40; extra++)
                {
                    // an edit that changes nothing (a move to the parent it has) leaves the project as it was but is in the
                    // undo history: both say which line the editor got to
                    if (!reference.InGroup && State(reference) == got)
                    {
                        string undo = Undo(reference);
                        if (undo == history) { matched = j; break; }
                        wantUndo ??= undo;
                    }
                    if (j >= script.Count) break;
                    Ok(reference, script[j++]);
                }
                if (matched < 0 && wantUndo == null)
                    throw new CheckFailed($"kill {kills + 1} (seed {Seed}): the reopened project doesn't hold the {answered} edit(s) answered since line {at}" +
                        $" (nor up to 40 more)\n{Diff(wantState, got)}\n--- history file's end before reopening\n{histTail}\n--- the editor said\n{Tail(said.ToString(), 1500)}");
                if (matched < 0)
                    throw new CheckFailed($"kill {kills + 1} (seed {Seed}): the reopened undo history isn't the one before the kill\n{Diff(wantUndo, history)}\n--- history file's end before reopening\n{histTail}" +
                        $"\n--- the editor said\n{Tail(said.ToString(), 2000)}");
                points.Add($"{matched - at}/{remaining}");
                at = matched;
            }
            if (last) break;
            kills++;
        }
        Expect.Equal(script.Count, at, "the whole script ran");
        Note.Add($"seed {Seed}: {script.Count} edits, killed {kills}× at random lines ({string.Join(", ", points)}), reopened each time with every answered edit and the same undo history");
    }

    /// <summary>The same in a live session: <c>kettle serve</c> and an editor that joined it, sending a long run of
    /// edits, each followed by <c>sync</c> (the server has it). The editor is killed at random and joins again; then the
    /// server is killed at random, reopened, and must hold every edit it had confirmed; the editor joins the new one and
    /// goes on. At the end the server's saved files are the whole script's.</summary>
    [Check("kill-session", Slow = true, Order = 20)]
    static void KillSession()
    {
        string dll = MeadowChecks.EditorPath();
        var rng = new Random(Seed + 100);
        var script = Script(rng, 90, session: true);
        string serverDir = KernelChecks.Meadow("kill-session-server"), ada = KernelChecks.Meadow("kill-session-ada");
        using var reference = Kernel.Kernel.Open(KernelChecks.Meadow("kill-session-reference"));
        int at = 0, round = 0;
        var said = new StringBuilder();
        var points = new List<string>();
        // rounds: kill the editor, kill the server, kill the editor, kill the server, then run to the end
        string[] kill = { "editor", "server", "editor", "server", null };
        Process server = null;
        string address = null;
        void StartServer(bool untilEmpty)
        {
            var args = new List<string> { "serve", "--project", serverDir, "--port", "0" };
            if (untilEmpty) args.Add("--until-empty");
            server = SessionProcessChecks.Start(dll, args.ToArray());
            var m = System.Text.RegularExpressions.Match.Empty;
            for (int i = 0; i < 40 && !m.Success; i++)
            {
                string l = server.StandardOutput.ReadLine() ?? "";
                lock (said) said.AppendLine("server: " + l);
                m = Regex.Match(l, @"on port (\d+)");
            }
            Expect.That(m.Success, "the server says its port\n" + Tail(said.ToString(), 1500));
            address = "127.0.0.1:" + m.Groups[1].Value;
            var srv = server;
            _ = Task.Run(() => { while (srv.StandardOutput.ReadLine() is { } l) lock (said) said.AppendLine("server: " + l); });
            _ = Task.Run(() => { while (srv.StandardError.ReadLine() is { } l) lock (said) said.AppendLine("server! " + l); });
        }
        try
        {
            StartServer(untilEmpty: false);
            for (; round < kill.Length; round++)
            {
                string who = kill[round];
                if (who == null && !server.HasExited)
                {
                    // the last round: a server that ends (and saves) when the editor leaves
                    server.Kill(true); server.WaitForExit();
                    StartServer(untilEmpty: true);
                }
                var lines = new List<string>();
                for (int i = at; i < script.Count; i++) { lines.Add(script[i]); lines.Add("sync"); }
                string file = Path.Combine(ada, "checks", $"kill-{round}.kcmd");
                File.WriteAllText(file, string.Join("\n", lines) + "\n");
                int remaining = script.Count - at;
                int killAt = who == null ? int.MaxValue : 1 + rng.Next(Math.Max(1, Math.Min(remaining, 25)));
                var psi = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var a in new[] { dll, "--headless", "--no-render", "--write", "--project", ada, "--script", file, "--join", address, "--name", "ada" }) psi.ArgumentList.Add(a);
                using var p = Process.Start(psi)!;
                var err = p.StandardError.ReadToEndAsync();
                int lastLine = 0, confirmed = 0;
                bool killed = false;
                var numbered = new Regex(@"^\s*(\d+)  ");
                while (p.StandardOutput.ReadLine() is { } l)
                {
                    lock (said) said.AppendLine("ada: " + l);
                    var m = numbered.Match(l);
                    if (m.Success) lastLine = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                    else if (l.Contains("in sync at edit", StringComparison.Ordinal)) confirmed = (lastLine + 1) / 2;
                    if (!killed && confirmed >= killAt)
                    {
                        killed = true;
                        if (who == "server") { server.Kill(true); server.WaitForExit(); }
                        try { p.Kill(true); } catch (InvalidOperationException) { }
                    }
                }
                if (!p.WaitForExit(180_000)) { p.Kill(true); throw new CheckFailed("the editor didn't finish in 180 s\n" + Tail(said.ToString(), 3000)); }
                lock (said) said.Append(err.Result);
                if (who != null && !killed)
                    throw new CheckFailed($"round {round + 1}: the editor ended before the {who} was killed (after {confirmed} confirmed edits)\n{Tail(said.ToString(), 3000)}");
                if (who == null)
                {
                    Expect.Equal(0, p.ExitCode, "the editor ran the rest of the script\n" + Tail(said.ToString(), 3000));
                    // its output is already being read (into said): wait for it to end, not read it again
                    if (!server.WaitForExit(120_000)) { server.Kill(true); throw new CheckFailed("kettle serve didn't end after the editor left\n" + Tail(said.ToString(), 3000)); }
                    server.WaitForExit();
                    Expect.Equal(0, server.ExitCode, "kettle serve ended cleanly\n" + Tail(said.ToString(), 3000));
                    confirmed = remaining;
                }
                // what the server holds: a copy of its folder reopened (killed, ended, or still running: its unsaved edits
                // are in its history, as for any kill)
                if (who == "editor") Thread.Sleep(300);   // the server takes in what the editor sent before it died
                string snapshot = Paths.Scratch($"kill-session-look{round}");
                CopyTree(serverDir, snapshot);
                string got;
                using (var k = Kernel.Kernel.Open(snapshot)) got = State(k);
                int safe = Math.Min(script.Count, at + confirmed);
                for (int i = at; i < safe; i++) Ok(reference, script[i]);
                int j = safe, matched = -1;
                string want = State(reference);
                for (int extra = 0; extra <= 10; extra++)
                {
                    if (State(reference) == got) { matched = j; break; }
                    if (j >= script.Count) break;
                    Ok(reference, script[j++]);
                }
                if (matched < 0)
                    throw new CheckFailed($"round {round + 1} ({who ?? "to the end"} killed, seed {Seed + 100}): the server doesn't hold the {confirmed} edit(s) it confirmed since line {at}\n{Diff(want, got)}\n--- said\n{Tail(said.ToString(), 2500)}");
                points.Add($"{who ?? "end"} {matched - at}/{remaining}");
                at = matched;
                if (who == "server") StartServer(untilEmpty: false);
            }
        }
        finally
        {
            if (server is { HasExited: false }) { try { server.Kill(true); } catch (InvalidOperationException) { } }
            lock (said) File.WriteAllText(Path.Combine(Path.GetTempPath(), "kettle-checks", "kill-session.out"), said.ToString());
        }
        Expect.Equal(script.Count, at, "the whole script reached the server");
        Note.Add($"seed {Seed + 100}: {script.Count} edits from an editor in a session; editor and server killed at random ({string.Join(", ", points)}); every confirmed edit kept");
    }

    /// <summary>Runs kettle on the script; kills it once its <paramref name="killAt"/>th line has answered. Returns the
    /// last line answered before the kill (-1: it ran to the end and exited).</summary>
    static int Run(string dll, string dir, string script, int killAt, StringBuilder said)
    {
        var psi = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { dll, "--headless", "--no-render", "--write", "--project", dir, "--script", script }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        int acked = 0;
        bool killed = false;
        var err = p.StandardError.ReadToEndAsync();
        var line = new Regex(@"^\s*(\d+)  ");
        while (p.StandardOutput.ReadLine() is { } l)
        {
            lock (said) said.AppendLine(l);
            var m = line.Match(l);
            if (!m.Success) continue;
            acked = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            if (acked >= killAt && !killed) { try { p.Kill(true); } catch (InvalidOperationException) { } killed = true; }
        }
        if (!p.WaitForExit(120_000)) { p.Kill(true); throw new CheckFailed("kettle didn't finish in 120 s\n" + Tail(said.ToString(), 3000)); }
        said.Append(err.Result);
        if (killed) { said.AppendLine($"---- killed after line {acked}"); return acked; }
        Expect.Equal(0, p.ExitCode, "kettle ran the rest of the script\n" + Tail(said.ToString(), 3000));
        return -1;
    }

    /// <summary>A long script of edits, every line accepted (each is tried on a scratch kernel first).</summary>
    static List<string> Script(Random rng, int count, bool session = false)
    {
        using var k = Kernel.Kernel.Open(KernelChecks.Meadow("kill-script"));
        var lines = new List<string> { $"file create {Terrain} \"{TerrainJson}\"" };
        Ok(k, lines[0]);
        int made = 0, tries = 0;
        string F(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
        string Pick(bool any = false)
        {
            var scene = k.Scene;
            var all = scene.DepthFirst().Where(o => any || o.Name.StartsWith("Rock", StringComparison.Ordinal) || o.Name.StartsWith("Stone", StringComparison.Ordinal)).ToList();
            return all.Count == 0 ? null : scene.PathOf(all[rng.Next(all.Count)].Id);
        }
        string One()
        {
            int r = rng.Next(100);
            string a = Pick(), b = Pick();
            return r switch
            {
                < 16 => $"create Rock{++made} in World with Shape mesh={(rng.Next(2) == 0 ? "sphere" : "cube")}",
                < 34 when a != null => $"set {a}.Transform.localPosition ({F(rng.NextDouble() * 40 - 20)}, 0, {F(rng.NextDouble() * 40 - 20)})",
                < 42 when a != null => $"rename {a} Stone{++made}",
                < 48 when a != null && b != null && a != b && !b.StartsWith(a + "/", StringComparison.Ordinal) => $"reparent {a} to {b}",
                < 52 when a != null => $"reparent {a} to World",
                < 56 when a != null => $"delete {a}",
                < 70 => $"terrain {(new[] { "raise", "lower", "smooth", "flatten" })[rng.Next(4)]} {Terrain} at ({F(rng.Next(4, 60))}, {F(rng.Next(4, 60))}) radius {rng.Next(2, 8)}",
                < 72 => $"terrain paint-layer {Terrain} \"Layer{++made}\" color #{rng.Next(0x1000000):X6}",
                < 82 => "undo",
                < 88 => "redo",
                < 90 => "save",
                _ => $"set Sun.Light.intensity {F(rng.NextDouble() * 3)}",
            };
        }
        while (lines.Count < count && tries++ < count * 20)
        {
            if (!session && rng.Next(12) == 0)
            {
                // a group: one step of several edits
                var group = new List<string> { $"begin \"plant {lines.Count}\"" };
                Ok(k, group[0]);
                for (int n = 2 + rng.Next(3); n > 0; n--)
                {
                    string g = One();
                    if (g is "undo" or "redo" or "save") continue;
                    if (k.Run(g, Who.Check).Ok) group.Add(g);
                    if (!k.InGroup) break;   // a refusal inside a group cancels it
                }
                if (!k.InGroup) continue;
                Ok(k, "end");
                group.Add("end");
                lines.AddRange(group);
                continue;
            }
            string line = One();
            if (session && line is "undo" or "redo" or "save") continue;   // in a session: one person's edits, sent as they come
            if (k.Run(line, Who.Check).Ok) lines.Add(line);
        }
        return lines;
    }

    static string State(Kernel.Kernel k)
    {
        string terrain = k.Workspace.Abs(Terrain) is { } t && File.Exists(t) ? File.ReadAllText(t) : "(no terrain)";
        return Ids(KernelChecks.Text(k)) + "\n" + terrain;
    }

    static string Undo(Kernel.Kernel k) => string.Join("\n", k.History.UndoStack.Select(e => e.Label));

    static string Ids(string text)
    {
        var map = new Dictionary<string, int>();
        return Regex.Replace(text, "\"[0-9a-f]{16}\"", m => map.TryGetValue(m.Value, out int i) ? $"\"id{i}\"" : $"\"id{map[m.Value] = map.Count}\"");
    }

    static void Ok(Kernel.Kernel k, string line)
    {
        var a = k.Run(line, Who.Script);
        if (!a.Ok) throw new CheckFailed($"`{line}`: {a.Text}");
    }

    /// <summary>Where two texts part: the lines around the first that differs.</summary>
    static string Diff(string want, string got)
    {
        var a = want.Split('\n'); var b = got.Split('\n');
        int i = 0;
        while (i < a.Length && i < b.Length && a[i] == b[i]) i++;
        string Around(string[] x) => string.Join("\n", x.Skip(Math.Max(0, i - 3)).Take(8));
        return $"first difference at line {i + 1} of {a.Length} (expected) / {b.Length} (reopened)\n--- expected\n{Around(a)}\n--- reopened\n{Around(b)}";
    }

    static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from))
        {
            // a running server may be writing it: read it shared, as Windows needs said
            using var src = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var dst = File.Create(Path.Combine(to, Path.GetFileName(f)));
            src.CopyTo(dst);
        }
        foreach (var d in Directory.GetDirectories(from)) CopyTree(d, Path.Combine(to, Path.GetFileName(d)));
    }

    static string Tail(string s, int n) => s.Length <= n ? s : "…" + s[^n..];
}
