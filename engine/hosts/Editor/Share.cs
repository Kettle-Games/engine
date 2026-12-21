using System.Diagnostics;
using System.Globalization;
using Kettle;

/// <summary>
/// <c>kettle share</c>: edit a project together with other machines in one command. The session's server needs a copy
/// of its own (it writes everyone's edits there in the session's order), so the project is mirrored into
/// <c>.kettle/share</c> (only what changed is copied again), <c>kettle serve</c> runs on that copy on every address
/// (TLS, invites), and this machine's editor joins it as the owner with the project itself. It prints the invite link
/// for the others. When the owner's editor closes, the session goes on until the last person leaves (Ctrl+C ends it).
/// </summary>
static class ShareVerb
{
    public const string Usage = "kettle share [--project <folder>] [--port <n>] [--name <you>] [--role-for-others editor|viewer] [editor options]";

    /// <summary>Where a running share says how tools on this machine attach (its loopback address and an agent's
    /// invite), for as long as it runs. Inside .kettle, which the file index and git skip.</summary>
    public static string AttachFile(string project) => Path.Combine(project, ".kettle", "attach.json");

    /// <summary>The server's copy of the project, inside the project's own .kettle (which the file index skips).</summary>
    public static string ServerCopy(string project) => Path.Combine(project, ".kettle", "share");

    public static int Run(string[] args, Func<string[], string, string> arg)
    {
        string project = Path.GetFullPath(arg(args, "--project") ?? ".");
        if (!File.Exists(Path.Combine(project, "kettle.project.json"))) throw new ArgumentException($"{project} isn't a Kettle project (no kettle.project.json)");
        int port = int.Parse(arg(args, "--port") ?? Kettle.Kernel.SessionServer.DefaultPort.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        string name = arg(args, "--name") ?? OneWord(Environment.UserName);
        var othersRole = Enum.Parse<Kettle.Kernel.Role>(arg(args, "--role-for-others") ?? "editor", true);
        if (othersRole is Kettle.Kernel.Role.Owner) throw new ArgumentException("--role-for-others is editor, viewer or agent");

        string server = ServerCopy(project);
        var sw = Stopwatch.StartNew();
        var (copied, removed) = Mirror(project, server);
        Console.WriteLine($"the session's copy: {server} ({copied} file{(copied == 1 ? "" : "s")} copied, {removed} removed, {sw.Elapsed.TotalSeconds:F1} s)");

        // invites: one for this machine's editor (the owner) and one link for everyone else, both made fresh each time
        // (only their hashes are kept, so an earlier link can't be shown again; it stays valid until revoked)
        string ownerToken, othersToken, agentToken;
        using (var cert = Kettle.Kernel.SessionCertificate.LoadOrMake(server))
        {
            var invites = new Kettle.Kernel.SessionInvites(server, Kettle.Kernel.SessionCertificate.Pin(cert));
            ownerToken = invites.Make(Kettle.Kernel.Role.Owner, name);
            othersToken = invites.Make(othersRole);
            agentToken = invites.Make(Kettle.Kernel.Role.Agent);   // for tools on this machine: `kettle mcp --attach`
        }

        string log = Path.Combine(project, ".kettle", "share.log");
        using var serve = StartSelf(["serve", "--project", server, "--any", "--port", port.ToString(CultureInfo.InvariantCulture), "--until-empty", "--owner", name]);
        var serverOut = new StreamWriter(log, append: false) { AutoFlush = true };
        int actualPort = -1;
        string first = null;
        // tools on this machine (voice, AI) attach to this session as agents (`kettle mcp --attach` reads where it is),
        // once the owner's editor is in: before that, a tool that came and went would end the session (--until-empty)
        string attach = AttachFile(project);
        bool attachable = false;
        var ready = new ManualResetEventSlim();
        void Line(string line)
        {
            if (line == null) return;
            lock (serverOut) serverOut.WriteLine(line);
            if (actualPort < 0 && System.Text.RegularExpressions.Regex.Match(line, @"on port (\d+)") is { Success: true } m)
            {
                actualPort = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                ready.Set();
            }
            first ??= line;
            if (!attachable && actualPort > 0 && line.StartsWith(name + " joined", StringComparison.Ordinal))
            {
                attachable = true;
                File.WriteAllText(attach, new System.Text.Json.Nodes.JsonObject
                {
                    ["at"] = "127.0.0.1:" + actualPort.ToString(CultureInfo.InvariantCulture), ["token"] = agentToken, ["pid"] = Environment.ProcessId,
                }.ToJsonString());
            }
        }
        serve.OutputDataReceived += (_, e) => Line(e.Data);
        serve.ErrorDataReceived += (_, e) => Line(e.Data);
        serve.BeginOutputReadLine();
        serve.BeginErrorReadLine();
        while (!ready.Wait(100))
            if (serve.HasExited)
            {
                serve.WaitForExit();
                Console.Error.WriteLine($"error: the session's server stopped before it listened (exit code {serve.ExitCode}). " +
                    (File.ReadAllText(log) is { Length: > 0 } said ? "It said:\n" + said : "") +
                    $"Is port {port} in use? Give another with --port.");
                return 1;
            }

        var lan = Kettle.Net.RoomCode.LocalLanAddress();
        string address = (lan?.ToString() ?? System.Net.Dns.GetHostName()) + ":" + actualPort.ToString(CultureInfo.InvariantCulture);
        string link = Kettle.Kernel.SessionInvites.Link(address, othersToken);
        Console.WriteLine($"sharing {ProjectName(project)} on {address} (TLS; port {actualPort} TCP). Others join with:");
        Console.WriteLine($"  {link}");
        string command = Environment.GetEnvironmentVariable("KETTLE_BARDS_COMMAND") is { Length: > 0 } c ? c : null;
        if (command != null)
            Console.WriteLine($"  on their machine: {command} {(command.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) ? "-Join" : "--join")} {link}");
        else Console.WriteLine($"  on their machine: kettle join {link} --project <their copy of the project>");
        Console.WriteLine($"  from outside this network: forward TCP port {actualPort} to this machine and give them the link with your public address instead of {lan?.ToString() ?? "this machine's name"}");
        Console.WriteLine($"the server's log: {log}");
        Console.Out.Flush();

        // this machine's editor, as the owner, on the project itself (its own copy, the same as the server's)
        var editor = new List<string> { "join", "127.0.0.1:" + actualPort.ToString(CultureInfo.InvariantCulture), ownerToken, "--project", project, "--name", name };
        editor.AddRange(EditorOptions(args));
        int code;
        try { code = Cli.Run(editor.ToArray()); }
        finally
        {
            try { File.Delete(attach); } catch (IOException) { }   // no editor to attach to now
            if (!serve.HasExited)
            {
                Console.WriteLine("your editor closed; the session goes on until the last person leaves (Ctrl+C ends it now)");
                ConsoleCancelEventHandler stop = (_, e) => { e.Cancel = true; };   // the server gets Ctrl+C too, and saves
                Console.CancelKeyPress += stop;
                serve.WaitForExit();
                Console.CancelKeyPress -= stop;
            }
            serve.WaitForExit();
            lock (serverOut) serverOut.Dispose();
        }
        Console.WriteLine($"the session ended: {LastSaid(log)}");
        return code;
    }

    /// <summary>The arguments that go on to the editor: everything but share's own.</summary>
    static IEnumerable<string> EditorOptions(string[] args)
    {
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] is "--project" or "--port" or "--name" or "--role-for-others") { i++; continue; }
            yield return args[i];
        }
    }

    static string ProjectName(string project)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(project, "kettle.project.json")));
            if (doc.RootElement.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } name) return name;
        }
        catch (System.Text.Json.JsonException) { }
        return Path.GetFileName(project);
    }

    static string OneWord(string s)
    {
        var w = new string((s ?? "").Where(ch => !char.IsWhiteSpace(ch)).ToArray());
        return w.Length == 0 ? "owner" : w;
    }

    static string LastSaid(string log)
    {
        try { return File.ReadLines(log).LastOrDefault(l => l.Contains("session over", StringComparison.Ordinal)) ?? "see " + log; }
        catch (IOException) { return "see " + log; }
    }

    /// <summary>This program again, with other arguments (through <c>dotnet</c> when it runs as kettle.dll).</summary>
    public static Process StartSelf(IEnumerable<string> args)
    {
        string exe = Environment.ProcessPath!;
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        string name = Path.GetFileNameWithoutExtension(exe);
        if (name.Equals("dotnet", StringComparison.OrdinalIgnoreCase)) psi.ArgumentList.Add(typeof(ShareVerb).Assembly.Location);
        foreach (var a in args) psi.ArgumentList.Add(a);
        return Process.Start(psi)!;
    }

    /// <summary>Makes <paramref name="to"/> hold the project's files as <paramref name="from"/> has them: copies what's
    /// new or changed (by size and time), removes what's gone. Skips build, .kettle, .git and the like (the folders the
    /// project's file index skips); keeps the copy's own .kettle/serve (its certificate and invites, so links stay valid)
    /// and clears the rest of its .kettle (an old session's log mustn't replay into a fresh start).</summary>
    public static (int copied, int removed) Mirror(string from, string to)
    {
        int copied = 0, removed = 0;
        Directory.CreateDirectory(to);
        var keep = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(from, file).Replace('\\', '/');
            string top = rel.Split('/')[0];
            if (Skipped(top)) continue;
            keep.Add(rel);
            string dest = Path.Combine(to, rel);
            var a = new FileInfo(file);
            var b = new FileInfo(dest);
            if (b.Exists && b.Length == a.Length && b.LastWriteTimeUtc == a.LastWriteTimeUtc) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest, overwrite: true);
            File.SetLastWriteTimeUtc(dest, a.LastWriteTimeUtc);
            copied++;
        }
        foreach (var file in Directory.EnumerateFiles(to, "*", SearchOption.AllDirectories).ToList())
        {
            string rel = Path.GetRelativePath(to, file).Replace('\\', '/');
            if (rel.StartsWith(".kettle/serve/", StringComparison.Ordinal) || keep.Contains(rel)) continue;
            File.Delete(file);
            removed++;
        }
        foreach (var dir in Directory.EnumerateDirectories(to, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
            if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        return (copied, removed);
    }

    static bool Skipped(string top) => top is "build" or ".kettle" or ".git" or ".svn" or ".hg" or "bin" or "obj";
}
