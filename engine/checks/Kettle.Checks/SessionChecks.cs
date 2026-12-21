using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>Milestone 8c: live sessions. Several people (and an agent) edit one project at once, each with their own
/// copy and kernel; everyone ends with the same saved files, and each person's undo takes back only their edits.</summary>
static class SessionChecks
{
    const string MeadowScene = "scenes/meadow.scene.json";

    internal sealed class Room : IDisposable
    {
        public readonly SessionServer Server;
        public readonly Dictionary<string, SessionClient> People = new();
        public readonly Dictionary<string, string> Folders = new();
        public readonly string ServerFolder;
        readonly string name;

        public Room(string name)
        {
            this.name = name;
            ServerFolder = KernelChecks.Meadow(name + "-server");
            Server = new SessionServer(Kernel.Kernel.Open(ServerFolder));
        }

        public SessionClient Join(string person, Role role, params string[] folders) => Join(person, role, null, folders);

        /// <summary>Joins with <paramref name="ready"/> run on the person's kernel first (a running game for it, say).</summary>
        public SessionClient Join(string person, Role role, Action<Kernel.Kernel> ready, params string[] folders)
        {
            string dir = KernelChecks.Meadow($"{name}-{person}");
            var (a, b) = MemoryWire.Pair();
            Server.Connect(b);
            var kernel = Kernel.Kernel.Open(dir);
            ready?.Invoke(kernel);
            var c = new SessionClient(kernel, a, person, role, folders);
            People[person] = c; Folders[person] = dir;
            Settle();
            return c;
        }

        /// <summary>Delivers everything until nobody has anything more to say.</summary>
        public void Settle()
        {
            for (int round = 0; round < 1000; round++)
            {
                int n = Server.Pump();
                foreach (var c in People.Values) n += c.Pump();
                if (n == 0) return;
            }
            throw new CheckFailed("the session never settled");
        }

        public string Ok(string person, string line)
        {
            var a = People[person].Run(line, Who.Check);
            Expect.That(a.Ok, $"{person}: `{line}` was refused: {a.Text}");
            return a.Text;
        }

        public string Get(string person, string address) => People[person].Kernel.Run("get " + address, Who.Check).Text;

        /// <summary>Every kernel's scene is the server's, byte for byte.</summary>
        public void Same(string when)
        {
            string truth = SceneFormat.Write(Server.Kernel.Scene, Server.Kernel.Workspace.Files.PathOf);
            foreach (var (p, c) in People)
            {
                Expect.Equal(0, c.PendingCount, $"{when}: {p} has nothing pending");
                string mine = SceneFormat.Write(c.Kernel.Scene, c.Kernel.Workspace.Files.PathOf);
                if (mine != truth) throw new CheckFailed($"{when}: {p}'s scene differs from the server's\n--- server\n{truth}\n--- {p}\n{mine}");
            }
        }

        public void Dispose()
        {
            // the sessions first: leaving writes to their kernels' logs, which a disposed kernel would open again
            foreach (var c in People.Values) { c.Dispose(); c.Kernel.Dispose(); }
            Server.Dispose();
            Server.Kernel.Dispose();
        }
    }

    [Check("live-sessions", Order = 18)]
    static void Shared()
    {
        using var room = new Room("session");
        room.Join("ada", Role.Editor);
        room.Join("bo", Role.Editor);
        room.Join("bot", Role.Agent, "scenes");
        room.Join("vi", Role.Viewer);
        Expect.Equal(Role.Owner, room.People["ada"].Role, "the first to join owns the session");
        Expect.Equal(4, room.People["bo"].People.Count(p => p.Value.online), "everyone sees everyone");

        // at once (nobody has seen the others' edits): different objects, different properties of one, the same
        // property twice (the later in the shared order wins), a new object, a rename
        string oakColour = room.Get("ada", "World/Oak.Shape.color");
        room.Ok("ada", "set World/Oak.Shape.color #FF0000");
        room.Ok("bo", "set World/Oak.Transform.localPosition (5, 0, 2)");
        room.Ok("bot", "create Rock in World with Shape mesh=sphere color=#808080");
        room.Ok("bo", "set World/Oak.Shape.color #0000FF");
        room.Ok("ada", "rename Camera Eye");
        Expect.Equal("\"#FF0000\"", room.Get("ada", "World/Oak.Shape.color"), "ada sees her own edit at once");
        room.Settle();
        room.Same("after five edits at once");
        Expect.Equal("\"#0000FF\"", room.Get("ada", "World/Oak.Shape.color"), "the last write wins, for everyone");
        Expect.Equal(5L, room.Server.Seq, "five edits in one order");

        // a viewer can't edit; an agent only in its folders
        var no = room.People["vi"].Run("set Sun.Light.intensity 3", Who.Check);
        Expect.That(!no.Ok, "a viewer's edit is refused");
        room.Join("bot2", Role.Agent, "prefabs");
        room.Ok("bot2", "set Sun.Light.intensity 3");
        room.Settle();
        Expect.That(room.People["bot2"].Messages.Any(m => m.Contains("may only edit in prefabs/")), "an agent outside its folders is refused: " + string.Join("; ", room.People["bot2"].Messages));
        room.Same("after refusals");
        Expect.Equal("1.2", room.Get("bot2", "Sun.Light.intensity"), "the refused edit is gone from the agent's copy too");

        // undo is per person
        room.Ok("ada", "undo");
        room.Settle();
        Expect.That(room.Get("bo", "Camera").Contains("\"Camera\""), "ada's undo takes back her rename");
        Expect.That(room.Get("bo", "World/Rock").Contains("Rock"), "and leaves the agent's rock");
        // two people changed the same field: ada's undo of her colour (bo set his after it) is put back over his all the
        // same, as the kernel's undo mine does, and she alone is told who had changed it since
        int boHeard = room.People["bo"].Messages.Count;
        room.Ok("ada", "undo");
        room.Settle();
        Expect.That(room.People["ada"].Messages.Any(m => m.Contains("undo set Oak.Shape.color") && m.Contains("bo had changed it since")),
            "ada undoes a colour bo changed after her, and is told so: " + string.Join("; ", room.People["ada"].Messages));
        Expect.Equal(oakColour, room.Get("vi", "World/Oak.Shape.color"), "the oak has its colour from before ada's, for everyone");
        Expect.That(!room.People["bo"].Messages.Skip(boHeard).Any(m => m.Contains("had changed it since")), "bo isn't told: it was ada's undo");
        room.Same("after an undo over another's edit");
        room.Ok("bot", "undo");
        room.Settle();
        Expect.That(!room.People["ada"].Kernel.Run("get World/Rock", Who.Check).Ok, "the agent's undo takes back its rock");
        room.Ok("bo", "undo");
        room.Settle();
        Expect.Equal("\"#FF0000\"", room.Get("bot", "World/Oak.Shape.color"), "bo's undo puts back the colour before his (ada's)");
        Expect.Equal("[5, 0, 2]", room.Get("bot", "World/Oak.Transform.localPosition"), "and only his latest edit");
        room.Ok("bo", "redo");
        room.Settle();
        Expect.Equal("\"#0000FF\"", room.Get("ada", "World/Oak.Shape.color"), "redo");
        room.Same("after undos");

        // soft locks: while ada drags the sun, others' edits to it are refused
        var sun = ObjectId.Parse(room.Ok("ada", "find Sun"));
        room.People["ada"].Lock(sun);
        room.Settle();
        Expect.Equal("ada", room.People["bo"].Locks.GetValueOrDefault(sun), "bo sees ada's lock");
        room.Ok("bo", "set Sun.Light.intensity 2");
        room.Ok("ada", "set Sun.Light.intensity 1.5");
        room.Settle();
        Expect.That(room.People["bo"].Messages.Any(m => m.Contains("Sun is being edited by ada")), "bo's edit to a locked object is refused");
        Expect.Equal("1.5", room.Get("bo", "Sun.Light.intensity"), "ada's stands, on bo's copy too");
        room.People["ada"].Unlock(sun);
        room.Settle();
        Expect.Equal(0, room.People["bo"].Locks.Count, "unlocked");

        // a group is one edit (one undo); presence
        room.Ok("bo", "begin \"move the oak\"");
        room.Ok("bo", "set World/Oak.Transform.localPosition (6, 0, 2)");
        room.Ok("bo", "set World/Oak.Transform.localScale (2, 2, 2)");
        room.Ok("bo", "end");
        room.Ok("ada", "select World/Oak");
        room.Settle();
        var oak = room.People["bo"].Kernel.Scene.FindPath("World/Oak").Id;
        Expect.That(room.People["bo"].Presence.TryGetValue("ada", out var pres) && pres.Get("selection")[0].AsString == oak.ToString(), "bo sees what ada selected");

        // offline and back: the agent keeps editing while away and catches up from the shared order on return
        var bot = room.People["bot"];
        bot.Leave();
        room.Settle();
        Expect.That(!room.People["ada"].People["bot"].online, "the agent left");
        room.Ok("ada", "set World/Oak.Shape.color #00FF00");
        room.Ok("bot", "set Sun.Light.color #FFFFFF");
        room.Settle();
        var (a, b) = MemoryWire.Pair();
        room.Server.Connect(b);
        bot.Connect(a);
        room.Settle();
        room.Same("after the agent caught up");
        Expect.Equal("\"#00FF00\"", room.Get("bot", "World/Oak.Shape.color"), "the agent got the edit it missed");
        Expect.Equal("\"#FFFFFF\"", room.Get("ada", "Sun.Light.color"), "and its offline edit reached everyone");

        // everyone saves: byte-identical files
        foreach (var p in room.People.Keys) room.Ok(p, "save");
        room.Settle();
        string truth = File.ReadAllText(Path.Combine(room.ServerFolder, MeadowScene));
        foreach (var (p, dir) in room.Folders)
            Expect.Equal(truth, File.ReadAllText(Path.Combine(dir, MeadowScene)), $"{p}'s saved scene is the server's");
        Note.Add($"{room.Server.Seq} edits by 3 people and 2 agents in one order; {room.Server.Refused} refused; per-person undo; files identical");
    }
}

/// <summary>Live sessions with the real programs: <c>kettle serve</c>, two headless editors joining over TCP with
/// scripts, and an agent through <c>kettle do --join</c>, all at once.</summary>
static class SessionProcessChecks
{
    const string MeadowScene = "scenes/meadow.scene.json";

    internal static System.Diagnostics.Process Start(string dll, params string[] args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add(dll);
        foreach (var a in args) psi.ArgumentList.Add(a);
        return System.Diagnostics.Process.Start(psi)!;
    }

    internal static string Finish(System.Diagnostics.Process p, string what, int seconds = 120)
    {
        var err = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(seconds * 1000)) { p.Kill(true); throw new CheckFailed($"{what} didn't finish in {seconds} s\n{output.Result}{err.Result}"); }
        string text = output.Result + err.Result;
        Expect.Equal(0, p.ExitCode, $"{what}\n{text}");
        return text;
    }

    [Check("live-sessions-tcp", Slow = true, Order = 19)]
    static void OverTcp()
    {
        string dll = MeadowChecks.EditorPath();
        string serverDir = KernelChecks.Meadow("tcp-server"), ada = KernelChecks.Meadow("tcp-ada"), bo = KernelChecks.Meadow("tcp-bo"), bot = KernelChecks.Meadow("tcp-bot");
        var server = Start(dll, "serve", "--project", serverDir, "--port", "0", "--until-empty");
        try
        {
            string first = server.StandardOutput.ReadLine() ?? "";
            var m = System.Text.RegularExpressions.Regex.Match(first, @"on port (\d+)");
            Expect.That(m.Success, "the server says its port: " + first);
            string address = "127.0.0.1:" + m.Groups[1].Value;
            File.WriteAllText(Path.Combine(ada, "checks", "ada.kcmd"),
                "set World/Ground.Shape.color #111111\nset World/Oak.Shape.color #FF0000\nset World/Oak.Transform.localScale (2, 2, 2)\nsync\nundo\nsync\nawait 11\nsave\n");
            File.WriteAllText(Path.Combine(bo, "checks", "bo.kcmd"),
                "set World/Ground.Shape.color #222222\nset Sun.Light.intensity 2\nset Sun.Light.color #FFCC00\nsync\nundo\nsync\nawait 11\nsave\n");
            var pa = Start(dll, "--headless", "--no-render", "--project", ada, "--script", "checks/ada.kcmd", "--join", address, "--name", "ada");
            var pb = Start(dll, "--headless", "--no-render", "--project", bo, "--script", "checks/bo.kcmd", "--join", address, "--name", "bo");
            var pc = Start(dll, "do", "--project", bot, "--join", address, "--name", "bot", "--role", "agent", "--folders", "scenes",
                "create Rock in World with Shape mesh=sphere", "set World/Rock.Shape.color #808080", "sync", "undo", "sync", "await 11");
            Finish(pa, "ada's editor"); Finish(pb, "bo's editor"); Finish(pc, "the agent");
            string said = Finish(server, "kettle serve");
            Expect.That(said.Contains("11 edits in order"), "eleven edits in one order\n" + said);

            string truth = File.ReadAllText(Path.Combine(serverDir, MeadowScene));
            foreach (var (who, dir) in new[] { ("ada", ada), ("bo", bo), ("bot", bot) })
                Expect.Equal(truth, File.ReadAllText(Path.Combine(dir, MeadowScene)), $"{who}'s saved scene is byte-identical to the server's");
            var s = SceneFormat.Read(truth, "saved");
            string F(string path, string type, string field) => s.FindPath(path)?.GetComponent(type)?.Get(field)?.ToJson() ?? "(default)";
            Expect.That(F("World/Ground", "Shape", "color") is "\"#111111\"" or "\"#222222\"", "the ground's colour, set by both at once, is whichever came last for everyone");
            Expect.Equal("\"#FF0000\"", F("World/Oak", "Shape", "color"), "ada's first edit stays");
            Expect.Equal("(default)", F("World/Oak", "Transform", "localScale"), "ada's undo took back only her last");
            Expect.Equal("2", F("Sun", "Light", "intensity"), "bo's first edit stays");
            Expect.Equal("\"#FFF4E0\"", F("Sun", "Light", "color"), "bo's undo took back only his last");
            Expect.That(s.FindPath("World/Rock") != null && F("World/Rock", "Shape", "color") == "(default)", "the agent's rock stays, its colour undone");
            Note.Add("kettle serve + 2 headless editors + an agent over TCP: 11 edits (two at once on one property), 3 per-person undos, 4 identical files");
        }
        finally
        {
            // a failure part-way leaves nobody to leave: don't leave the server running (it would hold its port)
            if (!server.HasExited) { try { server.Kill(true); } catch (InvalidOperationException) { } }
        }
    }

    /// <summary>A joiner ends with just the scene the others are in: the welcome opens every scene the session holds,
    /// so the editor then goes to the scene of whoever is playing (the hierarchy shows that one alone).</summary>
    [Check("live-sessions-join-scene", Slow = true, Order = 19)]
    static void JoinGoesToTheirScene()
    {
        string dll = MeadowChecks.EditorPath();
        const string Second = "scenes/second.scene.json";
        string serverDir = KernelChecks.Meadow("join-server"), ada = KernelChecks.Meadow("join-ada"), bo = KernelChecks.Meadow("join-bo");
        foreach (var dir in new[] { serverDir, ada, bo })
        {
            // a second scene beside the start one, as Bards has the Overworld beside its Menu
            File.WriteAllText(Path.Combine(dir, Second), SceneFormat.Write(new SceneData()));
            string projectFile = Path.Combine(dir, "kettle.project.json");
            File.WriteAllText(projectFile, File.ReadAllText(projectFile).Replace("\"scenes\": [\"scenes/meadow.scene.json\"]",
                "\"scenes\": [\"scenes/meadow.scene.json\", \"" + Second + "\"]"));
        }
        var server = Start(dll, "serve", "--project", serverDir, "--port", "0", "--until-empty");
        try
        {
            string first = "";
            var m = System.Text.RegularExpressions.Match.Empty;
            for (int i = 0; i < 20 && !m.Success; i++) m = System.Text.RegularExpressions.Regex.Match(first = server.StandardOutput.ReadLine() ?? "", @"on port (\d+)");
            Expect.That(m.Success, "the server says its port: " + first);
            string address = "127.0.0.1:" + m.Groups[1].Value;
            // Ada goes to the second scene and makes an edit there (so the session holds both scenes), then waits for Bo
            File.WriteAllText(Path.Combine(ada, "checks", "ada.kcmd"), $"shell studio\npanels focus\nopen {Second}\nframes 5\ncreate Stone\nsync\nframes 30\nawait 2 120\n");
            var pa = Start(dll, "--headless", "--no-render", "--project", ada, "--script", "checks/ada.kcmd", "--join", address, "--name", "ada");
            // Bo joins once Ada's edit is in
            Thread.Sleep(4000);
            File.WriteAllText(Path.Combine(bo, "checks", "bo.kcmd"), "scenes\ncreate Pebble\nsync\n");
            var pb = Start(dll, "--headless", "--no-render", "--project", bo, "--script", "checks/bo.kcmd", "--join", address, "--name", "bo");
            string boSaid = Finish(pb, "bo's editor");
            string adaSaid = Finish(pa, "ada's editor");
            Finish(server, "kettle serve");
            Expect.That(boSaid.Contains("joined where the others are: " + Second), "Bo, joining, goes to Ada's scene\n" + boSaid + "\n---ada\n" + adaSaid);
            Expect.That(boSaid.Contains(Second + " (active)") && !boSaid.Contains("scenes/meadow.scene.json\n") && !boSaid.Contains("scenes/meadow.scene.json (active)"),
                "and has it open alone, not the start scene beside it\n" + boSaid);
            Note.Add("a joiner ends with just the scene the others are in (the start scene closed)");
        }
        finally
        {
            if (!server.HasExited) { try { server.Kill(true); } catch (InvalidOperationException) { } }
        }
    }
}
