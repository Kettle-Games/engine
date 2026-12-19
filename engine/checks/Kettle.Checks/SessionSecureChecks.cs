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
    sealed class Relay : IDisposable
    {
        readonly TcpListener listener = new(IPAddress.Loopback, 0);
        readonly int target;
        readonly List<TcpClient> links = new();
        readonly MemoryStream seen = new();
        public volatile bool Hold, Freeze, Stopped;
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
                    b.Connect(IPAddress.Loopback, target);
                    lock (links) { links.Add(a); links.Add(b); }
                    Pipe(a, b); Pipe(b, a);
                }
            }) { IsBackground = true }.Start();
        }

        void Pipe(TcpClient from, TcpClient to) => new Thread(() =>
        {
            var buf = new byte[8192];
            try
            {
                var i = from.GetStream(); var o = to.GetStream();
                int n;
                while ((n = i.Read(buf)) > 0)
                {
                    while (Freeze && !Stopped) Thread.Sleep(5);
                    lock (seen) seen.Write(buf, 0, n);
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
            byte[] all;
            lock (seen) all = seen.ToArray();
            return all.AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) >= 0;
        }

        public long Bytes { get { lock (seen) return seen.Length; } }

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
            foreach (var c in People.Values) { c.Leave(); c.Kernel.Dispose(); c.Dispose(); }
            Listener.Dispose();
            Server.Kernel.Dispose();
            Server.Dispose();
        }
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

        // edits through TLS, and nothing of them readable on the wire
        room.Ok("ada", "set World/Oak.Shape.color #FF0000");
        room.Ok("bo", "set World/Oak.Transform.localPosition (5, 0, 2)");
        room.Settle("two edits");
        room.Same("after two edits over TLS");
        Expect.Equal("\"#FF0000\"", room.Get("cy", "World/Oak.Shape.color"), "the viewer sees ada's edit");
        Expect.That(relay.Bytes > 1000, "the relay carried the traffic");
        foreach (var plainText in new[] { "Oak", "FF0000", "hello", "localPosition", editor.Split('.')[0] })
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
        Expect.That(!bo.Run("undo", Who.Check).Ok, "undo waits for the link");
        room.Ok("ada", "rename Camera Eye");
        room.Ok("bo", "set Sun.Light.intensity 2");
        room.Ok("bo", "create Rock in World with Shape mesh=sphere color=#808080");
        Expect.Equal(2, bo.PendingCount, "bo's offline edits wait");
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
