using System.Net;
using System.Net.Sockets;
using System.Text;
using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>Live sessions beyond one machine: TLS, sign-in by invite (the role comes from the token), and clients
/// that reconnect by themselves and catch up. Real sockets on loopback, through a relay that records the bytes on the
/// wire and can cut or freeze the link like a bad network.</summary>
static class SessionSecureChecks
{
    /// <summary>A TCP relay between clients and the server: records every byte, and can cut its links, refuse new
    /// ones (<see cref="Hold"/>) or stop forwarding without closing (<see cref="Freeze"/>, a silent drop).</summary>
    internal sealed class Relay : IDisposable
    {
        readonly TcpListener listener = new(IPAddress.Loopback, 0);
        readonly int target;
        readonly List<TcpClient> links = new();
        // each direction of each link on its own, so a search never spans two unrelated chunks
        readonly List<MemoryStream> seen = new();
        public volatile bool Hold, Freeze, Stopped;
        /// <summary>Holds only what the server sends back (what the client sends still goes through).</summary>
        public volatile bool FreezeBack;
        public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
        public string Address => "127.0.0.1:" + Port;

        public Relay(int target)
        {
            this.target = target;
            listener.Start();
            new Thread(() =>
            {
                while (!Stopped)
                {
                    TcpClient a;
                    try { a = listener.AcceptTcpClient(); } catch (SocketException) { return; } catch (ObjectDisposedException) { return; }
                    if (Hold) { a.Dispose(); continue; }
                    var b = new TcpClient();
                    try { b.Connect(IPAddress.Loopback, target); }
                    catch (SocketException) { a.Dispose(); b.Dispose(); continue; }   // nothing there (a server down): the caller sees the link close
                    lock (links) { links.Add(a); links.Add(b); }
                    Pipe(a, b, back: false); Pipe(b, a, back: true);
                }
            }) { IsBackground = true }.Start();
        }

        void Pipe(TcpClient from, TcpClient to, bool back) => new Thread(() =>
        {
            var buf = new byte[8192];
            var record = new MemoryStream();
            lock (seen) seen.Add(record);
            try
            {
                var i = from.GetStream(); var o = to.GetStream();
                int n;
                while ((n = i.Read(buf)) > 0)
                {
                    while ((Freeze || back && FreezeBack) && !Stopped) Thread.Sleep(5);
                    lock (seen) record.Write(buf, 0, n);
                    o.Write(buf, 0, n);
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException or InvalidOperationException) { }
            from.Dispose(); to.Dispose();
        }) { IsBackground = true }.Start();

        /// <summary>Closes every link it carries (both sides see the connection go).</summary>
        public void Cut()
        {
            lock (links) { foreach (var l in links) l.Dispose(); links.Clear(); }
        }

        public bool Saw(string text)
        {
            var want = Encoding.UTF8.GetBytes(text);
            lock (seen) return seen.Any(m => m.GetBuffer().AsSpan(0, (int)m.Length).IndexOf(want) >= 0);
        }

        public long Bytes { get { lock (seen) return seen.Sum(m => m.Length); } }

        public void Dispose() { Stopped = true; Freeze = false; listener.Stop(); Cut(); }
    }

    sealed class Room : IDisposable
    {
        public readonly SessionServer Server;
        public readonly SessionListener Listener;
        public readonly SessionInvites Invites;
        public readonly Dictionary<string, SessionClient> People = new();
        readonly string name;

        public Room(string name)
        {
            this.name = name;
            string dir = KernelChecks.Meadow(name + "-server");
            var cert = SessionCertificate.LoadOrMake(dir);
            Server = new SessionServer(Kernel.Kernel.Open(dir)) { Invites = new SessionInvites(dir, SessionCertificate.Pin(cert)) };
            Invites = Server.Invites;
            Listener = new SessionListener(new IPEndPoint(IPAddress.Loopback, 0), cert);
        }

        public string Direct => "127.0.0.1:" + Listener.Port;

        public SessionClient Join(string person, string address, string token, Role claims = Role.Editor)
        {
            var c = new SessionClient(Kernel.Kernel.Open(KernelChecks.Meadow($"{name}-{person}")), SessionDial.Connect(address, token), person, claims, null, token)
            {
                Redial = () => SessionDial.Connect(address, token),
            };
            People[person] = c;
            Until(() => c.Welcomed || c.Ended != null, person + "'s welcome");
            return c;
        }

        /// <summary>Runs the server and every client until <paramref name="done"/> (real sockets: it takes a moment).</summary>
        public void Until(Func<bool> done, string what, int ms = 20000)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                IWire w;
                while ((w = Listener.Accept()) != null) Server.Connect(w);
                Server.Pump();
                foreach (var c in People.Values) c.Pump();
                if (done()) return;
                if (clock.ElapsedMilliseconds > ms)
                    throw new CheckFailed($"waited {ms / 1000} s for {what}: {Server.Describe()}; " + string.Join("; ", People.Values.Select(c => c.Describe() + (c.DialError != null ? " (" + c.DialError + ")" : ""))));
                Thread.Sleep(1);
            }
        }

        /// <summary>Everyone has had every answer and nothing is waiting.</summary>
        public void Settle(string what)
        {
            foreach (var c in People.Values) if (c.Ended == null) c.Ping();
            Until(() => People.Values.Where(c => c.Ended == null).All(c => c.Settled && c.Seq == Server.Seq), what);
        }

        public string Ok(string person, string line)
        {
            var a = People[person].Run(line, Who.Check);
            Expect.That(a.Ok, $"{person}: `{line}` was refused: {a.Text}");
            return a.Text;
        }

        public string Get(string person, string address) => People[person].Kernel.Run("get " + address, Who.Check).Text;

        public void Same(string when)
        {
            string truth = SceneFormat.Write(Server.Kernel.Scene, Server.Kernel.Workspace.Files.PathOf);
            foreach (var (p, c) in People)
            {
                if (c.Ended != null) continue;
                string mine = SceneFormat.Write(c.Kernel.Scene, c.Kernel.Workspace.Files.PathOf);
                if (mine != truth) throw new CheckFailed($"{when}: {p}'s scene differs from the server's\n--- server\n{truth}\n--- {p}\n{mine}");
            }
        }

        public void Dispose()
        {
            // the sessions first: leaving writes to their kernels' logs, which a disposed kernel would open again
            foreach (var c in People.Values) { c.Leave(); c.Dispose(); c.Kernel.Dispose(); }
            Listener.Dispose();
            Server.Dispose();
            Server.Kernel.Dispose();
        }
    }

    /// <summary>Invites made at the same time by two writers (a running server and `kettle invite`) are all kept.</summary>
    [Check("live-sessions-invites-together", Order = 18)]
    static void InvitesTogether()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kettle-checks", "invites-together");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        var tokens = new System.Collections.Concurrent.ConcurrentBag<string>();
        var writers = Enumerable.Range(0, 4).Select(w => new Thread(() =>
        {
            var mine = new SessionInvites(dir, "pin");   // each its own, as two processes would be
            for (int i = 0; i < 25; i++) tokens.Add(mine.Make(Role.Editor, $"p{w}x{i}"));
        })).ToList();
        foreach (var t in writers) t.Start();
        foreach (var t in writers) t.Join();
        var check = new SessionInvites(dir, "pin");
        int found = tokens.Count(t => check.Find(t) != null);
        Expect.Equal(100, found, "every invite made by four writers at once is valid");
        Expect.Equal(100, check.Load().Count, "and kept once");
        Note.Add("4 writers × 25 invites at once: 100 kept, 100 valid");
    }

    /// <summary>What the editor's shell shows of the others: who is here (agents and their folders), each one's
    /// selection, camera, pointer, the field they edit and an agent's area (a newcomer gets them too), who made each
    /// shared history entry, and an owner asking for an invite.</summary>
    [Check("live-sessions-presence", Order = 18)]
    static void Presence()
    {
        using var room = new Room("presence");
        var ada = room.Join("ada", room.Direct, room.Invites.Make(Role.Owner, "ada"));
        var bo = room.Join("bo", room.Direct, room.Invites.Make(Role.Editor, "bo"));
        var scout = room.Join("scout", room.Direct, room.Invites.Make(Role.Agent, "scout", ["scenes/meadow"]));
        room.Until(() => ada.People.Count == 3, "ada to hear of everyone");
        Expect.That(ada.People["scout"].role == Role.Agent && ada.Folders["scout"].SequenceEqual(["scenes/meadow/"]) && ada.Folders["bo"].Length == 0,
            $"people: roles, and an agent's folders ({ada.People["scout"].role}; {string.Join(",", ada.Folders["scout"])}; bo {ada.Folders["bo"].Length})");

        // bo selects the oak, looks at it, points at it and edits its position; the agent marks its area
        var oak = bo.Kernel.Scene.FindPath("World/Oak").Id;
        bo.Kernel.Selection.Selected.Add(oak);
        // (a burst: only the latest goes out once the rate allows, and it's what everyone ends with)
        bo.PresenceEveryMs = 100;
        for (int i = 0; i < 5; i++) bo.Present(camera: Value.Vector(0, 2, -6), pointer: Value.Vector(i, 0, 2), doing: "moving");
        bo.Present(camera: Value.Vector(0, 2, -6), pointer: Value.Vector(5, 0, 2), editing: SessionClient.Editing(oak, "Transform", "localPosition"),
            scene: "scenes/meadow.scene.json", mode: "play", doing: "moving", progress: 0.5);
        scout.Present(area: Value.Object(("min", Value.Vector(-10, 0, -10)), ("max", Value.Vector(10, 5, 10))));
        room.Until(() => ada.Presence.ContainsKey("bo") && ada.Presence["bo"].Get("progress").Kind == ValueKind.Number && ada.Presence.ContainsKey("scout"), "ada to see bo's (latest) and scout's presence");
        var seen = ada.Presence["bo"];
        Expect.That(seen.Get("selection").Items.Single().AsString == oak.ToString(), "bo's selection");
        Expect.That(seen.Get("pointer").ToJson() == Value.Vector(5, 0, 2).ToJson() && seen.Get("camera").ToJson() == Value.Vector(0, 2, -6).ToJson(), "bo's pointer and camera");
        Expect.That(seen.Get("editing").Get("field").AsString == "localPosition" && seen.Get("editing").Get("object").AsString == oak.ToString(), "the field bo edits");
        Expect.That(ada.Presence["scout"].Get("area").Get("max").ToJson() == Value.Vector(10, 5, 10).ToJson(), "the agent's area");
        room.Until(() => ada.Presence["bo"].Get("progress").Kind == ValueKind.Number, "bo's last presence");
        seen = ada.Presence["bo"];
        Expect.That(seen.Get("scene").AsString == "scenes/meadow.scene.json" && seen.Get("mode").AsString == "play" && seen.Get("doing").AsString == "moving"
            && seen.Get("progress").AsNumber == 0.5 && seen.Get("pointer").ToJson() == Value.Vector(5, 0, 2).ToJson(), "scene, mode, doing, progress: the latest of a burst");
        // someone joining later sees where everyone is at once
        var cy = room.Join("cy", room.Direct, room.Invites.Make(Role.Viewer, "cy"));
        room.Until(() => cy.Presence.ContainsKey("bo") && cy.Presence.ContainsKey("scout"), "cy to get everyone's presence on joining");

        // who made a shared history entry: known already while the feed announces it, and after
        string atOnce = null;
        void Named(Entry e) { if (e.Who == Who.Peer) atOnce ??= ada.MadeBy(e) ?? "(nobody)"; }
        ada.Kernel.Feed.Changed += Named;
        room.Ok("bo", "set World/Oak.Transform.localPosition (5, 0, 2)");
        room.Settle("bo's edit");
        ada.Kernel.Feed.Changed -= Named;
        Expect.Equal("bo", atOnce, "a feed listener can name bo as the edit arrives");
        var entry = ada.Kernel.History.Timeline.Last(e => e.Who == Who.Peer);
        Expect.Equal("bo", ada.MadeBy(entry), "ada's history knows bo made it");
        var mine = bo.Kernel.History.Timeline.Last(e => e.Kind == EntryKind.Do);
        Expect.That(ada.SessionSeqOf(entry) > 0 && ada.SessionSeqOf(entry) == bo.SessionSeqOf(mine) && ada.SessionSeqOf(entry) == room.Server.Seq,
            $"the session's number for the edit, on both sides ({ada.SessionSeqOf(entry)}, {bo.SessionSeqOf(mine)}, server {room.Server.Seq})");
        room.Ok("bo", "checkpoint \"tuned\"");
        room.Until(() => ada.Kernel.History.Timeline.Any(e => e.Kind == EntryKind.Checkpoint && e.Label == "checkpoint \"tuned\""), "the checkpoint on ada's timeline");
        Expect.That(!cy.Run("restore \"tuned\"", Who.Check).Ok, "a viewer's restore is refused at home");

        // an owner asks for an invite; it works; an editor can't ask
        ada.Address = room.Direct;
        ada.RequestInvite(Role.Viewer, "dee");
        room.Until(() => ada.Invites.Count == 1, "ada's invite");
        string[] line = ada.Invites[0].Split(' ');
        Expect.That(line.Length == 4 && line[0] == "kettle" && line[1] == "join" && line[2] == room.Direct, "an invite line to show: " + ada.Invites[0]);
        Expect.That(SessionInvites.ParseLink(ada.InviteLinks[0]) == (room.Direct, line[3]), "and a link: " + ada.InviteLinks[0]);
        // an owner who joined by loopback (kettle share's editor) still hands out the address others reach the server at
        room.Server.JoinAddress = "192.0.2.7:" + room.Listener.Port;
        ada.RequestInvite(Role.Editor, "eve");
        room.Until(() => ada.InviteLinks.Count == 2, "ada's second invite");
        Expect.That(SessionInvites.ParseLink(ada.InviteLinks[1])?.address == room.Server.JoinAddress && ada.Invites[1].Split(' ')[2] == room.Server.JoinAddress,
            "an invite made in the session names the server's own address, not the loopback ada joined by: " + ada.InviteLinks[1]);
        room.Server.JoinAddress = null;
        var dee = room.Join("someone", room.Direct, line[3]);
        Expect.That(dee.Name == "dee" && dee.Role == Role.Viewer, $"the invite lets dee in as a viewer ({dee.Name}, {dee.Role})");
        bo.RequestInvite(Role.Owner);
        room.Until(() => bo.Messages.Any(m => m.StartsWith("no invite:")), "bo's refusal");
        Expect.That(bo.Messages.Last(m => m.StartsWith("no invite:")).Contains("only an owner"), "only an owner invites");

        // playing together: Pause is everyone's; one person drives the player
        var heard = new List<string>();
        ada.PlayChanged += (action, by, previous) => heard.Add($"{action} {by} {previous}".Trim());
        bo.Pause();
        room.Until(() => ada.Paused && cy.Paused, "everyone paused");
        Expect.Equal("bo", ada.PausedBy, "the toast can say bo paused");
        bo.Resume();
        room.Until(() => !ada.Paused && !cy.Paused, "everyone resumed");
        Expect.That(heard.Take(2).SequenceEqual(["pause bo", "resume bo"]), $"everyone hears pause and resume: {string.Join(", ", heard)}");
        ada.TakeInput();
        room.Until(() => bo.InputOwner == "ada" && ada.HasInput, "ada drives the player");
        bo.TakeInput();
        room.Until(() => ada.InputOwner == "bo", "bo takes over");
        Expect.That(heard.Contains("take bo ada"), "a take-over names who had it: " + string.Join(", ", heard));
        cy.TakeInput();
        room.Until(() => cy.Messages.Any(m => m.Contains("viewers watch")), "cy's refusal");
        Expect.Equal("bo", ada.InputOwner, "a viewer watches: bo still drives");
        bo.Leave();
        room.People.Remove("bo");
        bo.Dispose(); bo.Kernel.Dispose();
        room.Until(() => ada.InputOwner == null, "bo left: nobody drives");

        // an owner stops the agent: it's sent away and its invite no longer works
        ada.Stop("scout");
        room.Until(() => scout.Ended != null, "scout to be stopped");
        Expect.That(scout.Ended.Contains("ada stopped you"), "scout hears who stopped it: " + scout.Ended);
        Expect.That(room.Invites.Load().Single(i => i.Name == "scout").Revoked, "and its invite is revoked");
        dee.Stop("cy");
        room.Until(() => dee.Messages.Any(m => m.Contains("only an owner stops")), "dee's refusal");
        Note.Add("people with roles and an agent's folders; selection, camera, pointer, the field being edited and an agent's area, also for a newcomer; who made each shared entry and its session number; checkpoints on every timeline; an owner's invite (line and link) that works; Pause for everyone; one driver and take-over; an owner stopping an agent");
    }

        [Check("live-sessions-tls", Order = 18)]
    static void Secure()
    {
        using var room = new Room("tls");
        using var relay = new Relay(room.Listener.Port);
        string owner = room.Invites.Make(Role.Owner, "ada");
        string editor = room.Invites.Make(Role.Editor);
        string viewer = room.Invites.Make(Role.Viewer);
        Expect.That(!File.ReadAllText(Path.Combine(SessionCertificate.Folder(room.Server.Kernel.Workspace.Root), "invites.json")).Contains(editor.Split('.')[0]),
            "the server keeps only a hash of each invite's secret");

        // sign-in: the role (and the name, when the invite has one) come from the token, not from what the client says
        var ada = room.Join("someone", room.Direct, owner);
        Expect.Equal("ada", ada.Name, "an invite with a name decides who you are");
        Expect.Equal(Role.Owner, ada.Role, "the owner's invite makes an owner");
        var bo = room.Join("bo", relay.Address, editor, claims: Role.Viewer);
        Expect.Equal(Role.Editor, bo.Role, "an editor's invite makes an editor, whatever the client asks for");
        var cy = room.Join("cy", relay.Address, viewer, claims: Role.Owner);
        Expect.Equal(Role.Viewer, cy.Role, "a viewer's invite can't claim to own the session");
        room.People["ada"] = room.People.Remove("someone", out var a) ? a : ada;

        // a wrong token is refused; a token for another server is refused by the client (the certificate doesn't match)
        string wrongSecret = SessionCertificate.Base64Url(new byte[16]) + "." + room.Invites.Pin;
        var mallory = new SessionClient(Kernel.Kernel.Open(KernelChecks.Meadow("tls-mallory")), SessionDial.Connect(room.Direct, wrongSecret), "mallory", Role.Owner, null, wrongSecret);
        room.Until(() => mallory.Pump() >= 0 && mallory.Ended != null, "mallory to be turned away");
        Expect.That(mallory.Ended.Contains("isn't valid"), "a wrong invite is turned away: " + mallory.Ended);
        Expect.Equal(1, room.Server.TurnedAway, "one join turned away");
        Expect.That(room.Server.People.All(p => p.Name != "mallory"), "mallory never joined");
        mallory.Kernel.Dispose(); mallory.Dispose();
        try
        {
            using var w = SessionDial.Connect(room.Direct, editor.Split('.')[0] + "." + SessionCertificate.Base64Url(new byte[16]));
            throw new CheckFailed("a token pinned to another certificate connected");
        }
        catch (IOException e) { Expect.That(e.Message.Contains("isn't the server this invite is for"), "the pin is checked: " + e.Message); }
        // plain TCP to the TLS port never gets in
        int failedBefore = room.Listener.Failed;
        using (var plain = TcpWire.Connect(room.Direct))
        {
            plain.Send(Value.Object(("t", Value.Of("hello")), ("name", Value.Of("eve"))));
            room.Until(() => room.Listener.Failed > failedBefore, "the plain connection to fail its handshake");
        }
        // wires closed as soon as they're made: their reading threads see a closed stream and end quietly (one once
        // threw on its thread and ended the whole process)
        for (int i = 0; i < 200; i++) TcpWire.Connect(room.Direct).Dispose();

        // edits through TLS, and nothing of them readable on the wire
        room.Ok("ada", "set World/Oak.Shape.color #FF0000");
        room.Ok("bo", "set World/Oak.Transform.localPosition (5, 0, 2)");
        room.Settle("two edits");
        room.Same("after two edits over TLS");
        Expect.Equal("\"#FF0000\"", room.Get("cy", "World/Oak.Shape.color"), "the viewer sees ada's edit");
        Expect.That(relay.Bytes > 1000, "the relay carried the traffic");
        // 7 bytes or more each: TLS's tens of kilobytes of ciphertext hold any given 3 bytes about one run in 700 (a
        // CI failure once, "Oak"); 7 or more, never in practice. Each is in the plain messages (an op's label reads
        // "set World/Oak.Shape.color #FF0000").
        foreach (var plainText in new[] { "World/Oak", "#FF0000", "\"hello\"", "localPosition", editor.Split('.')[0] })
            Expect.That(!relay.Saw(plainText), $"\"{plainText}\" isn't readable on the wire");

        // a viewer's edit: refused in their copy, and by the server when sent anyway
        Expect.That(!cy.Run("set Sun.Light.intensity 3", Who.Check).Ok, "a viewer's edit is refused at home");
        using (var raw = SessionDial.Connect(room.Direct, viewer))
        {
            raw.Send(Value.Object(("t", Value.Of("hello")), ("name", Value.Of("eve")), ("role", Value.Of("editor")), ("token", Value.Of(viewer))));
            Value got = null;
            room.Until(() => raw.TryReceive(out got) && got.Get("t").AsString == "welcome", "eve's welcome");
            Expect.Equal("viewer", got.Get("role").AsString, "eve's token is a viewer's");
            raw.Send(Value.Object(("t", Value.Of("op")), ("id", Value.Of(1)), ("label", Value.Of("set")),
                ("cmd", ada.Kernel.History.Timeline.Last(e => e.Kind == EntryKind.Do).Forward.ToValue())));
            room.Until(() => raw.TryReceive(out got) && got.Get("t").AsString == "refused", "the server's refusal");
            Expect.That(got.Get("why").AsString.Contains("viewers don't edit"), "the server refuses a viewer's edit: " + got.ToJson());
            raw.Send(Value.Object(("t", Value.Of("bye"))));
        }
        Expect.Equal(2L, room.Server.Seq, "the viewer's edit isn't in the order");

        // a dropped link: bo and cy are cut off; ada edits meanwhile and bo edits offline; both come back by
        // themselves and catch up
        relay.Hold = true;
        relay.Cut();
        room.Until(() => bo.Offline && cy.Offline, "bo and cy to notice the drop");
        // a session command offline waits too, in its place (here a redo with nothing to redo: refused once back)
        var waits = bo.Run("redo", Who.Check);
        Expect.That(waits.Ok && waits.Text.Contains("waits"), "redo waits for the link: " + waits.Text);
        room.Ok("ada", "rename Camera Eye");
        room.Ok("bo", "set Sun.Light.intensity 2");
        room.Ok("bo", "create Rock in World with Shape mesh=sphere color=#808080");
        Expect.Equal(3, bo.PendingCount, "bo's redo and offline edits wait");
        room.Until(() => room.Server.People.Single(p => p.Name == "bo").Online == false, "the server to see bo go");
        Thread.Sleep(300);
        room.Until(() => bo.DialError != null, "a redial to fail while the network is down");
        relay.Hold = false;
        room.Until(() => bo.Reconnects == 1 && cy.Reconnects == 1 && bo.Welcomed && cy.Welcomed, "bo and cy to reconnect");
        room.Settle("catching up");
        room.Same("after the drop");
        Expect.That(room.Get("bo", "Eye").Contains("Eye"), "bo caught up with ada's rename");
        Expect.That(room.Get("ada", "World/Rock").Contains("Rock"), "ada has bo's offline rock");
        Expect.Equal("2", room.Get("cy", "Sun.Light.intensity"), "cy has bo's offline edit");
        Expect.Equal(5L, room.Server.Seq, "five edits in the order, none twice");

        // a silent drop (nothing closes, nothing arrives): bo's client notices from the missing beats, reconnects,
        // and its new link replaces the one the server still thinks is open
        bo.SilenceMs = 1000; bo.BeatMs = 100;
        relay.Freeze = true;
        room.Until(() => bo.Offline || bo.Reconnects > 1, "bo to notice the silence", 10000);
        relay.Freeze = false;
        relay.Cut();
        room.Until(() => bo.Reconnects >= 2 && bo.Welcomed, "bo to reconnect after the silence");
        room.Ok("bo", "set Sun.Light.intensity 2.5");
        room.Settle("after the silent drop");
        room.Same("after the silent drop");
        Expect.Equal(1, room.Server.People.Count(p => p.Name == "bo"), "still one bo");

        // a revoked invite can't join again; saving gives identical files everywhere
        Expect.That(room.Invites.Revoke(room.Invites.Load().Single(i => i.Role == Role.Viewer).Id), "revoke the viewer's invite");
        var again = new SessionClient(Kernel.Kernel.Open(KernelChecks.Meadow("tls-cy2")), SessionDial.Connect(room.Direct, viewer), "cy2", Role.Viewer, null, viewer);
        room.Until(() => again.Pump() >= 0 && again.Ended != null, "the revoked invite to be turned away");
        again.Kernel.Dispose(); again.Dispose();
        room.Ok("ada", "save");
        room.Settle("saving");
        room.Same("at the end");
        Note.Add($"TLS + invites: owner, editor, viewer; a wrong token and a wrong pin refused; a viewer's edit refused by the server; {relay.Bytes} bytes on the wire with no plain text; a cut link and a silent one reconnect and catch up ({room.Server.Seq} edits, identical scenes)");
    }
}
