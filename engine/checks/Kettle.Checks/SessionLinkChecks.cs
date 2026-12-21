using System.Net;
using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>
/// A shared session across real machines' troubles, over TLS with invites: a dropped connection with edits in flight,
/// a laptop that sleeps (stops running) while the others edit and the server lets it go, and the host stopping and
/// starting the session again on the same port. Each time the joiner reconnects by itself and catches up, no edit is
/// lost or made twice, every copy ends as the server's, and the person is told plainly (the Studio shows these).
/// </summary>
static class SessionLinkChecks
{
    /// <summary>The host's side: a session on one project folder that can be stopped and started again (its
    /// certificate and invites are kept in the folder, so tokens stay good across a restart).</summary>
    internal sealed class Host : IDisposable
    {
        public readonly string Dir;
        public SessionServer Server;
        public SessionListener Listener;
        public int Port;
        public readonly Dictionary<string, SessionClient> People = new();
        public readonly Dictionary<string, List<string>> Said = new();
        /// <summary>People whose machine is asleep: not run at all.</summary>
        public readonly HashSet<string> Asleep = new();
        readonly string name;

        public Host(string name)
        {
            this.name = name;
            Dir = KernelChecks.Meadow(name + "-server");
            Start(0);
        }

        public void Start(int port)
        {
            var cert = SessionCertificate.LoadOrMake(Dir);
            Server = new SessionServer(Kernel.Kernel.Open(Dir)) { Invites = new SessionInvites(Dir, SessionCertificate.Pin(cert)) };
            Listener = new SessionListener(new IPEndPoint(IPAddress.Loopback, port), cert);
            Port = Listener.Port;
        }

        /// <summary>The host stops the session as `kettle serve` does on Ctrl+C: saves, says goodbye, closes.</summary>
        public void Stop()
        {
            Server.Kernel.Save();
            Server.Dispose();
            Listener.Dispose();
            Server.Kernel.Dispose();
            Server = null;
        }

        public SessionClient Join(string person, string address = null)
        {
            string token = Server.Invites.Make(Role.Editor, person);
            address ??= "127.0.0.1:" + Port;
            var c = new SessionClient(Kernel.Kernel.Open(KernelChecks.Meadow($"{name}-{person}")), SessionDial.Connect(address, token), person, Role.Editor, null, token)
            {
                Redial = () => SessionDial.Connect(address, token),
            };
            People[person] = c;
            Said[person] = new List<string>();
            Until(() => c.Welcomed, person + "'s welcome");
            return c;
        }

        public void Until(Func<bool> done, string what, int ms = 30000)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                if (Server != null)
                {
                    IWire w;
                    while ((w = Listener.Accept()) != null) Server.Connect(w);
                    Server.Pump();
                }
                foreach (var (p, c) in People)
                {
                    if (Asleep.Contains(p)) continue;
                    c.Pump();
                    Said[p].AddRange(c.Messages);
                    c.Messages.Clear();
                }
                if (done()) return;
                if (clock.ElapsedMilliseconds > ms)
                    throw new CheckFailed($"waited {ms / 1000} s for {what}: {Server?.Describe() ?? "(no server)"}; " + string.Join("; ", People.Values.Select(c => c.Describe() + (c.DialError != null ? " (" + c.DialError + ")" : ""))));
                Thread.Sleep(1);
            }
        }

        public void Settle(string what)
        {
            foreach (var c in People.Values) c.Ping();
            Until(() => People.Values.All(c => c.Settled && c.Seq == Server.Seq), what);
        }

        public void Ok(string person, string line)
        {
            var a = People[person].Run(line, Who.Check);
            Expect.That(a.Ok, $"{person}: `{line}` was refused: {a.Text}");
        }

        public void Same(string when)
        {
            string truth = SceneFormat.Write(Server.Kernel.Scene, Server.Kernel.Workspace.Files.PathOf);
            foreach (var (p, c) in People)
            {
                string mine = SceneFormat.Write(c.Kernel.Scene, c.Kernel.Workspace.Files.PathOf);
                if (mine != truth) throw new CheckFailed($"{when}: {p}'s scene differs from the server's\n--- server\n{truth}\n--- {p}\n{mine}");
            }
        }

        /// <summary>How many objects in the server's scene have this name (an edit made twice would show as two).</summary>
        public int Count(string objectName) => Server.Kernel.Scene.Objects.Count(o => o.Name == objectName);

        public string Told(string person, string start) => Said[person].LastOrDefault(m => m.StartsWith(start, StringComparison.Ordinal));

        public void Dispose()
        {
            foreach (var c in People.Values) { c.Leave(); c.Kernel.Dispose(); c.Dispose(); }
            if (Server != null) Stop();
        }
    }

    /// <summary>A dropped connection, five times over, each time just after bo sent an edit (so the server may have
    /// taken it, or not; bo can't know). Bo comes back by itself, sends again what the server didn't have, and the
    /// server skips what it did: one of each.</summary>
    [Check("live-sessions-drop", Order = 18)]
    static void Drop()
    {
        using var host = new Host("link-drop");
        using var relay = new SessionSecureChecks.Relay(host.Port);
        var ada = host.Join("ada");
        var bo = host.Join("bo", relay.Address);
        int edits = 0;
        for (int i = 1; i <= 5; i++)
        {
            host.Ok("bo", $"create \"Stone {i}\" in World with Shape mesh=sphere");
            if (i % 2 == 0) host.Until(() => host.Server.Seq == edits + 1, "the server to take bo's edit (its answer is cut off)");
            relay.Hold = true;
            relay.Cut();
            host.Until(() => bo.Offline, "bo to see the link go");
            host.Ok("ada", $"set World/Oak.Transform.localPosition ({i}, 0, 0)");
            host.Ok("bo", $"set Sun.Light.intensity {i}");     // made offline: waits
            relay.Hold = false;
            host.Until(() => bo.Reconnects == i && bo.Welcomed, $"bo to reconnect ({i})");
            host.Settle($"after drop {i}");
            edits += 3;
            Expect.Equal(1, host.Count($"Stone {i}"), $"drop {i}: bo's stone is in once");
        }
        Expect.Equal((long)edits, host.Server.Seq, "every edit in the order once: none lost, none twice");
        host.Same("after five drops");
        Expect.That(host.Told("bo", SessionClient.LostLink) != null, "bo was told the link was lost");
        string back = host.Told("bo", SessionClient.BackIn);
        Expect.That(back != null && back.Contains("caught up with 1 edit") && back.Contains("of yours sent"), "and that it was back, what it caught up with and what of its own went out: " + back);
        Expect.That(SessionClient.AboutTheLink(back), "the Studio shows it (a link message)");
        Note.Add($"five drops with an edit in flight: {host.Server.Seq} edits once each, every copy the server's; bo told \"{SessionClient.LostLink.Split(':')[0]}\" and \"{back}\"");
    }

    /// <summary>A laptop that sleeps: bo's machine stops running altogether while ada edits; the server lets bo go
    /// after its silence. Waking, bo finds its link dead, says so, edits at once (that waits), reconnects and catches up.</summary>
    [Check("live-sessions-sleep", Order = 18)]
    static void Sleep()
    {
        using var host = new Host("link-sleep");
        host.Server.SilenceMs = 800;
        var ada = host.Join("ada");
        var bo = host.Join("bo");
        bo.SilenceMs = 1500; bo.BeatMs = 100;
        host.Ok("bo", "set World/Oak.Shape.color #FF0000");
        host.Settle("before sleeping");

        host.Asleep.Add("bo");
        host.Until(() => host.Server.People.Single(p => p.Name == "bo").Online == false, "the server to let sleeping bo go");
        host.Ok("ada", "rename Camera Eye");
        host.Ok("ada", "set World/Ground.Shape.color #224422");
        host.Ok("ada", "create Bench in World with Shape mesh=cube");
        host.Until(() => host.Server.Seq == 4, "ada's edits in", 5000);
        Thread.Sleep(1600);   // asleep longer than bo's own patience: on waking it knows the link is stale
        host.Asleep.Remove("bo");

        host.Ok("bo", "set Sun.Light.intensity 3");   // the first thing after waking: waits for the link
        host.Until(() => bo.Reconnects == 1 && bo.Welcomed, "bo to reconnect after waking");
        host.Settle("after waking");
        host.Same("after the sleep");
        Expect.Equal(5L, host.Server.Seq, "five edits once each");
        Expect.Equal("3", host.People["ada"].Kernel.Run("get Sun.Light.intensity", Who.Check).Text, "ada has the edit bo made on waking");
        Expect.That(bo.Kernel.Run("get Eye", Who.Check).Text.Contains("Eye"), "bo has ada's rename from while it slept");
        string lost = host.Told("bo", SessionClient.WentQuiet) ?? host.Told("bo", SessionClient.LostLink);
        string back = host.Told("bo", SessionClient.BackIn);
        Expect.That(lost != null, "bo was told the link went when it woke");
        Expect.That(back != null && back.Contains("caught up with 3 edits") && back.Contains("1 of yours sent"), "and that it was back with ada's three: " + back);
        Note.Add($"bo asleep while ada made 3 edits and the server let it go: on waking \"{lost}\", then \"{back}\"; every copy the server's");
    }

    /// <summary>The host stops the session (as Ctrl+C on kettle serve or share) and starts it again on the same
    /// port. The joiners keep trying, edit meanwhile, and come back into the new run: theirs go out once, the
    /// restarted session numbers its edits afresh and everyone follows. An edit the host took just before stopping,
    /// whose answer bo never heard, isn't made twice.</summary>
    [Check("live-sessions-host-restart", Order = 18)]
    static void HostRestart()
    {
        using var host = new Host("link-restart");
        var ada = host.Join("ada");
        var bo = host.Join("bo");
        host.Ok("ada", "set World/Oak.Shape.color #FF0000");
        host.Ok("bo", "create Lamp in World with Shape mesh=cylinder");
        host.Settle("before the restart");

        // bo's last edit reaches the host, but bo is busy and doesn't hear back before the host stops
        host.Asleep.Add("bo");
        host.Ok("bo", "create Well in World with Shape mesh=cylinder");
        host.Until(() => host.Server.Seq == 3, "the host to take bo's well");
        host.Asleep.Remove("bo");
        int port = host.Port;
        host.Stop();
        host.Until(() => ada.Offline && bo.Offline, "both to see the host go");
        host.Ok("bo", "set Sun.Light.intensity 4");        // while the host is away: waits
        host.Ok("ada", "set World/Oak.Transform.localScale (2, 2, 2)");
        Thread.Sleep(500);
        host.Until(() => ada.DialError != null, "a redial to find nobody there");

        host.Start(port);
        host.Until(() => ada.Restarts == 1 && bo.Restarts == 1 && ada.Welcomed && bo.Welcomed, "both back in the restarted session");
        host.Settle("after the restart");
        host.Same("after the restart");
        Expect.Equal(2L, host.Server.Seq, "the restarted run has the two edits made while it was away, once each");
        Expect.Equal(1, host.Count("Well"), "bo's well, taken just before the stop, is there once (not sent again)");
        Expect.Equal(1, host.Count("Lamp"), "and the lamp once");
        Expect.Equal(0, bo.PendingCount, "nothing of bo's left waiting");

        // the session goes on: edits flow both ways in the new run
        host.Ok("ada", "rename Camera Eye");
        host.Ok("bo", "set World/Ground.Shape.color #335533");
        host.Settle("going on");
        host.Same("going on after the restart");
        Expect.Equal(4L, host.Server.Seq, "four edits in the new run");
        string stopped = host.Told("bo", SessionClient.HostStopped);
        string restarted = host.Told("bo", SessionClient.HostRestarted);
        Expect.That(stopped != null, "bo was told the host stopped the session");
        Expect.That(restarted != null && restarted.Contains("1 of yours sent"), "and that it restarted, with what of bo's went out: " + restarted);
        Expect.That(host.Told("ada", SessionClient.HostRestarted) != null, "ada was told too");
        Note.Add($"host stopped and started on the same port: both kept trying, came back into the new run; bo's edit taken before the stop once, the ones made meanwhile once each; \"{restarted}\"");
    }

    /// <summary>The host is killed outright (as by a crash or kill -9: no save, no goodbye) just after taking an edit of
    /// bo's that bo never heard back about, then started again on the same port. The restarted host gets its edits
    /// back from the kernel's command log and knows from people.log which of bo's it took, so bo's well is there
    /// once; edits made while it was down go in once each; every copy and the saved files end the same.</summary>
    const string Terrain = "terrains/field.terrain.json";

    [Check("live-sessions-host-killed", Slow = true, Order = 19)]
    static void HostKilled()
    {
        string dll = MeadowChecks.EditorPath();
        string dir = KernelChecks.Meadow("link-killed-server");
        var cert = SessionCertificate.LoadOrMake(dir);
        var invites = new SessionInvites(dir, SessionCertificate.Pin(cert));
        cert.Dispose();
        // every invite made before the server starts: one written while it writes its own owner's invite could be lost
        invites.Make(Role.Owner, "host");
        var tokens = new[] { "ada", "bo" }.ToDictionary(n => n, n => invites.Make(Role.Editor, n));
        System.Diagnostics.Process serve = null;
        int port = 0;
        string Recovered = null;
        var serveSaid = new System.Text.StringBuilder();
        void Serve()
        {
            serve = SessionProcessChecks.Start(dll, "serve", "--project", dir, "--secure", "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture));
            System.Text.RegularExpressions.Match m;
            var first = new List<string>();
            do
            {
                var line = serve.StandardOutput.ReadLineAsync();
                if (!line.Wait(TimeSpan.FromSeconds(60)) || line.Result == null) throw new CheckFailed("kettle serve didn't start: " + string.Join("\n", first) + serve.StandardError.ReadToEnd());
                first.Add(line.Result);
                m = System.Text.RegularExpressions.Regex.Match(line.Result, @"on port (\d+)");
            } while (!m.Success);
            Recovered = first.FirstOrDefault(l => l.StartsWith("recovered", StringComparison.Ordinal)) ?? Recovered;
            port = int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            var told = serveSaid;
            lock (told) told.AppendLine(string.Join("\n", first));
            foreach (var pipe in new[] { serve.StandardOutput, serve.StandardError })   // keep its pipes empty, and what it said, for a failure
                _ = Task.Run(async () => { string l; while ((l = await pipe.ReadLineAsync()) != null) lock (told) told.AppendLine(l); });
        }
        var people = new Dictionary<string, SessionClient>();
        var said = new Dictionary<string, List<string>>();
        var asleep = new HashSet<string>();
        void Until(Func<bool> done, string what, int ms = 30000)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!done())
            {
                foreach (var (p, c) in people)
                {
                    if (asleep.Contains(p)) continue;
                    c.Pump(); said[p].AddRange(c.Messages); c.Messages.Clear();
                }
                if (clock.ElapsedMilliseconds > ms) throw new CheckFailed($"waited {ms / 1000} s for {what}: " + string.Join("; ", people.Values.Select(c => c.Describe() + (c.DialError != null ? " (" + c.DialError + ")" : ""))) + "\nwhat they were told: " + string.Join("; ", said.Select(kv => kv.Key + ": " + string.Join(" | ", kv.Value))) + "\nkettle serve said:\n" + serveSaid);
                Thread.Sleep(1);
            }
        }
        SessionSecureChecks.Relay relay = null;   // bo's link: what the host says back can be held, and dies with the host
        SessionClient Join(string name)
        {
            string token = tokens[name], address = name == "bo" ? (relay = new SessionSecureChecks.Relay(port)).Address : "127.0.0.1:" + port;
            var c = new SessionClient(Kernel.Kernel.Open(KernelChecks.Meadow("link-killed-" + name)), SessionDial.Connect(address, token), name, Role.Editor, null, token)
            {
                Redial = () => SessionDial.Connect(address, token),
            };
            people[name] = c; said[name] = new List<string>();
            Until(() => c.Welcomed, name + "'s welcome");
            return c;
        }
        void Ok(string who, string line) { var a = people[who].Run(line, Who.Check); Expect.That(a.Ok, $"{who}: `{line}` refused: {a.Text}"); }
        void Settle(string what) { foreach (var c in people.Values) c.Ping(); Until(() => people.Values.All(c => c.Settled) && people.Values.Select(c => c.Seq).Distinct().Count() == 1, what); }
        string Scene(SessionClient c) => SceneFormat.Write(c.Kernel.Scene, c.Kernel.Workspace.Files.PathOf);
        try
        {
            Serve();
            var ada = Join("ada");
            var bo = Join("bo");
            Ok("ada", "set World/Oak.Shape.color #FF0000");
            Ok("bo", "create Lamp in World with Shape mesh=cylinder");
            Ok("ada", $"file create {Terrain} \"{{\\\"kettle\\\": \\\"terrain\\\", \\\"version\\\": 1, \\\"size\\\": [64, 16, 64], \\\"resolution\\\": 65}}\"");
            Settle("before the crash");

            // bo raises the ground and places a well; both reach the host, which takes them and tells everyone, but the
            // answers to bo are still on their way when the host dies, so bo never hears back. A raise made twice would
            // be twice as high: this one mustn't be
            relay.FreezeBack = true;
            asleep.Add("bo");
            Ok("bo", $"terrain raise {Terrain} at (10, 10) radius 4");
            Ok("bo", "create Well in World with Shape mesh=cylinder");
            Until(() => ada.Seq == 5, "the host to take bo's raise and well (ada hears of them)");
            serve.Kill(true);                       // no save, no goodbye
            serve.WaitForExit();
            relay.Cut(); relay.FreezeBack = false;  // the answers held for bo are lost with the link
            asleep.Remove("bo");
            Until(() => ada.Offline && bo.Offline, "both to see the host gone");
            Expect.That(!said["ada"].Any(m => m.StartsWith(SessionClient.HostStopped, StringComparison.Ordinal)), "a killed host says no goodbye");
            Ok("bo", "set Sun.Light.intensity 4");          // while it's down: waits
            Ok("ada", "set World/Oak.Transform.localScale (2, 2, 2)");

            Serve();                                 // the same port: the links in the clients' hands find it again
            Until(() => ada.Restarts == 1 && bo.Restarts == 1 && ada.Welcomed && bo.Welcomed, "both back in the restarted session");
            Settle("after the crash");
            // everything since the last save comes back from the history: the scene edits nobody saved (the oak's colour,
            // the lamp, the well) applied again, the file edits (the terrain, its raise) were on disk already and come back
            // as history entries only (still undoable)
            Expect.That(Recovered != null && Recovered.Contains("recovered 5 unsaved change"), "the restarted host got its unsaved edits back from its history: " + Recovered);
            Expect.Equal(2L, ada.Seq, "the restarted run has the two edits made while it was down");
            Expect.Equal(0, bo.PendingCount, "nothing of bo's left waiting");
            Expect.Equal(Scene(ada), Scene(bo), "ada and bo have the same scene");
            Ok("ada", "save");                       // the shared project saved: the host's files
            Settle("saving");
            string saved = File.ReadAllText(Path.Combine(dir, "scenes", "meadow.scene.json"));
            int Count(string text, string what) => System.Text.RegularExpressions.Regex.Matches(text, "\"name\": \"" + what + "\"").Count;
            Expect.Equal(1, Count(saved, "Well"), "the host's saved scene has bo's well once (taken before the crash, not sent again)");
            Expect.Equal(1, Count(saved, "Lamp"), "and the lamp once");
            Expect.That(saved.Contains("#FF0000") && saved.Contains("\"intensity\": 4"), "and the edits from before the crash and while it was down");
            Expect.Equal(1, Count(Scene(bo), "Well"), "bo has one well");
            string Strokes(SessionClient c) => c.Run($"terrain strokes {Terrain}", Who.Check).Text;
            Expect.That(Strokes(ada).Contains("1 raise") && Strokes(bo).Contains("1 raise"), $"bo's raise is in once, for both (ada: {Strokes(ada)}; bo: {Strokes(bo)})");
            string hostTerrain = File.ReadAllText(Path.Combine(dir, Terrain));
            Expect.Equal(hostTerrain, File.ReadAllText(Path.Combine(people["ada"].Kernel.Workspace.Root, Terrain)), "ada's terrain file is the host's");
            Expect.Equal(hostTerrain, File.ReadAllText(Path.Combine(bo.Kernel.Workspace.Root, Terrain)), "bo's terrain file is the host's");
            string restarted = said["bo"].LastOrDefault(m => m.StartsWith(SessionClient.HostRestarted, StringComparison.Ordinal));
            Expect.That(restarted != null, "bo was told the host restarted the session");
            Note.Add($"host killed (no save, no goodbye) just after taking an edit bo hadn't heard back about, then started on the same port: its edits back from its history, bo's raise and well once each, the edits made while down once each; \"{restarted}\"");
        }
        finally
        {
            foreach (var c in people.Values) { c.Leave(); c.Kernel.Dispose(); c.Dispose(); }
            if (serve != null && !serve.HasExited) { try { serve.Kill(true); } catch (InvalidOperationException) { } }
            relay?.Dispose();
        }
    }
}
