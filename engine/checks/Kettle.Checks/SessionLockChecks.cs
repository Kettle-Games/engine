using System.Net;
using System.Text;
using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>Hard locks on binary files in a session, through the real <c>git lfs</c> against a small LFS locking server
/// (Git LFS's locking API: create, list, unlock; each person is told apart by a header their git sends). A lock holds
/// on the LFS server and in the session: others' file commands on it are refused until it's given back.</summary>
static class SessionLockChecks
{
    /// <summary>Just enough of the Git LFS locking API, in memory.</summary>
    sealed class LfsLocks : IDisposable
    {
        readonly HttpListener http = new();
        readonly Dictionary<string, (string id, string owner)> locks = new();
        int next;
        public readonly string Url;
        public int Requests;

        public LfsLocks()
        {
            int port;
            using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0)) { probe.Start(); port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop(); }
            Url = $"http://localhost:{port}/repo.git/info/lfs";
            http.Prefixes.Add($"http://localhost:{port}/");   // localhost: Windows lets a non-admin listen there
            http.Start();
            _ = Serve();
        }

        public string Owner(string path) { lock (locks) return locks.TryGetValue(path, out var l) ? l.owner : null; }

        async Task Serve()
        {
            while (http.IsListening)
            {
                HttpListenerContext c;
                try { c = await http.GetContextAsync(); } catch (Exception) { return; }
                try { Handle(c); } catch (Exception e) { Reply(c, 500, $"{{\"message\":\"{e.Message}\"}}"); }
            }
        }

        void Handle(HttpListenerContext c)
        {
            Interlocked.Increment(ref Requests);
            string who = c.Request.Headers["X-Who"] ?? "nobody";
            string body = new StreamReader(c.Request.InputStream).ReadToEnd();
            string path = c.Request.Url!.AbsolutePath;
            string Lock(string p, string id, string owner) => $"{{\"id\":\"{id}\",\"path\":\"{p}\",\"locked_at\":\"2026-12-19T00:00:00Z\",\"owner\":{{\"name\":\"{owner}\"}}}}";
            lock (locks)
            {
                if (c.Request.HttpMethod == "POST" && path.EndsWith("/locks/verify"))
                {
                    Reply(c, 200, "{\"ours\":[],\"theirs\":[]}");
                    return;
                }
                if (c.Request.HttpMethod == "POST" && path.EndsWith("/locks"))
                {
                    string p = Value.ParseJson(body).Get("path").AsString;
                    if (locks.TryGetValue(p, out var held)) { Reply(c, 409, $"{{\"lock\":{Lock(p, held.id, held.owner)},\"message\":\"already created lock\"}}"); return; }
                    string id = (++next).ToString();
                    locks[p] = (id, who);
                    Reply(c, 201, $"{{\"lock\":{Lock(p, id, who)}}}");
                    return;
                }
                if (c.Request.HttpMethod == "GET" && path.EndsWith("/locks"))
                {
                    string want = c.Request.QueryString["path"], id = c.Request.QueryString["id"];
                    var hits = locks.Where(l => (want == null || l.Key == want) && (id == null || l.Value.id == id)).Select(l => Lock(l.Key, l.Value.id, l.Value.owner));
                    Reply(c, 200, $"{{\"locks\":[{string.Join(",", hits)}]}}");
                    return;
                }
                if (c.Request.HttpMethod == "POST" && path.EndsWith("/unlock"))
                {
                    string id = path.Split('/')[^2];
                    var hit = locks.FirstOrDefault(l => l.Value.id == id);
                    if (hit.Key == null) { Reply(c, 404, "{\"message\":\"no such lock\"}"); return; }
                    bool force = body.Contains("\"force\":true");
                    if (hit.Value.owner != who && !force) { Reply(c, 403, $"{{\"message\":\"lock {id} is owned by {hit.Value.owner}\"}}"); return; }
                    locks.Remove(hit.Key);
                    Reply(c, 200, $"{{\"lock\":{Lock(hit.Key, id, hit.Value.owner)}}}");
                    return;
                }
            }
            Reply(c, 404, "{\"message\":\"not here\"}");
        }

        static void Reply(HttpListenerContext c, int code, string json)
        {
            c.Response.StatusCode = code;
            c.Response.ContentType = "application/vnd.git-lfs+json";
            var bytes = Encoding.UTF8.GetBytes(json);
            c.Response.OutputStream.Write(bytes);
            c.Response.Close();
        }

        public void Dispose() { http.Stop(); http.Close(); }
    }

    static void Git(string dir, params string[] args)
    {
        var r = SourceControl.Run(dir, args);
        Expect.That(r.Code == 0, $"git {string.Join(' ', args)} in {dir}: {r.Message}");
    }

    [Check("live-sessions-lfs-locks", Order = 18)]
    static void Locks()
    {
        if (SourceControl.Run(Path.GetTempPath(), "lfs", "version").Code != 0) throw new SkipCheck("not yet here: git-lfs isn't installed, so files can't hard-lock");
        using var lfs = new LfsLocks();
        using var room = new SessionChecks.Room("session-lfs");
        room.Join("ada", Role.Editor);
        room.Join("bo", Role.Editor);
        room.Join("vi", Role.Viewer);
        room.Ok("ada", "file create textures/bark.png \"not really a picture\"");
        room.Settle();
        // each person's copy is its own repository, with LFS for pictures and the locking server as its LFS. Git is slow
        // on Windows (a few seconds a person): the session goes on meanwhile (each person heard between), and silences
        // longer than a real editor's run of git are allowed (the server lets a silent person go after 20 s)
        room.Server.SilenceMs = 120_000;
        foreach (var c in room.People.Values) c.SilenceMs = 120_000;
        foreach (var (who, dir) in room.Folders)
        {
            room.Settle();
            Git(dir, "init", "-q", "-b", "main");
            File.WriteAllText(Path.Combine(dir, ".gitattributes"), SourceControl.Attributes);
            Git(dir, "config", "user.name", who);
            Git(dir, "config", "user.email", who + "@example.invalid");
            Git(dir, "config", "lfs.url", lfs.Url);
            Git(dir, "config", "http.extraHeader", "X-Who: " + who);
            Git(dir, "config", "lfs.locksverify", "false");
            Git(dir, "add", ".gitattributes");
            Git(dir, "commit", "-q", "-m", "start");
        }

        Expect.That(room.People.Values.All(c => c.Connected), "everyone is still in the session after setting up git: " + string.Join("; ", room.People.Values.SelectMany(c => c.Messages)));

        // ada locks the picture: on the LFS server, as her, and in the session
        room.Ok("ada", "file lock textures/bark.png");
        room.Settle();
        Expect.Equal("ada", lfs.Owner("textures/bark.png"), "the LFS server holds ada's lock");
        Expect.Equal("ada", room.People["bo"].FileLocks.GetValueOrDefault("textures/bark.png"), "bo sees it");
        Expect.Equal("ada", room.Server.FileLocks["textures/bark.png"].Name, "and the server");

        // nobody else can change it: bo's move is refused by the session, his own lock by the session and by LFS
        room.Ok("bo", "file move textures/bark.png textures/oak.png");
        room.Settle();
        Expect.That(room.People["bo"].Messages.Any(m => m.Contains("textures/bark.png is locked by ada (Git LFS)")), "bo's move is refused: " + string.Join("; ", room.People["bo"].Messages));
        Expect.That(File.Exists(Path.Combine(room.Folders["bo"], "textures/bark.png")), "and his file stays");
        var no = room.People["bo"].Run("file lock textures/bark.png", Who.Check);
        Expect.That(!no.Ok && no.Text.Contains("locked by ada"), "bo can't lock it too: " + no.Text);
        string lfsSays = SessionLocks.Lock(room.Folders["bo"], "textures/bark.png");
        Expect.That(lfsSays != null, "and LFS itself refuses bo (outside the session too)");
        Expect.That(!room.People["vi"].Run("file lock textures/bark.png", Who.Check).Ok, "a viewer doesn't lock");

        // the holder may change it; text files don't lock (they merge)
        room.Ok("ada", "file label textures/bark.png wood");
        room.Settle();
        Expect.Equal("wood", string.Join(",", room.Server.Kernel.Workspace.Files.Get("textures/bark.png").Labels), "ada labels her locked file");
        var text = room.People["ada"].Run("file lock scenes/meadow.scene.json", Who.Check);
        Expect.That(!text.Ok && text.Text.Contains("isn't in Git LFS"), "a scene doesn't lock: " + text.Text);
        Expect.That(!room.People["bo"].Run("file unlock textures/bark.png", Who.Check).Ok, "bo can't give back ada's lock");

        // given back: gone from LFS and the session, and bo's move goes through
        room.Ok("ada", "file unlock textures/bark.png");
        room.Settle();
        Expect.Equal(null, lfs.Owner("textures/bark.png"), "the LFS server let it go");
        Expect.Equal(0, room.People["bo"].FileLocks.Count, "bo sees it free");
        room.Ok("bo", "file move textures/bark.png textures/oak.png");
        room.Settle();
        Expect.That(File.Exists(Path.Combine(room.Folders["ada"], "textures/oak.png")), "bo's move reached ada");
        room.Same("after locks");
        Note.Add($"git lfs lock through a session: ada's lock on the LFS server and shared; bo's move and lock refused (by the session and by LFS); text files don't lock; unlocked, bo's move goes; {lfs.Requests} LFS requests");
    }
}
