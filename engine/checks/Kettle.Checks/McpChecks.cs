using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Kettle.Mcp;
using StbImageSharp;

namespace Kettle.Checks;

/// <summary>`kettle mcp`: the protocol on its own, then Meadow driven through the real server as an agent would.</summary>
static partial class McpChecks
{
    sealed class FakeHost : IAgentHost
    {
        public readonly List<string> Lines = new();
        public string Describe() => "fake";
        public Ran Run(string lines)
        {
            Lines.Add(lines);
            var r = new Ran { Text = "did " + lines };
            if (lines.StartsWith("bad", StringComparison.Ordinal)) { r.Ok = false; r.Text = "no: bad isn't a command"; r.Refusal = "line 1: `bad` was refused: bad isn't a command"; }
            else r.Changes.Add("#1 agent: " + lines);
            return r;
        }
        public byte[] Screenshot(bool ui, out string about) { about = "a picture"; return new byte[] { 0x89, 0x50, 0x4E, 0x47 }; }
        public string Open(string folder) => "opened " + folder;
        public string Help() => "help text";
        public string Context(string person) => "context of " + (person.Length == 0 ? "everyone" : person);
        public string ViewOf(string person) => "1 2 3 4 5 6";
        public Ran Group(bool begin, string label) => Run(begin ? $"begin \"{label}\"" : "end");
    }

    static JsonObject Reply(Func<string, string> s, string json) => (JsonObject)JsonNode.Parse(s(json) ?? throw new CheckFailed("no reply to " + json))!;

    static JsonObject Call(Func<string, string> s, int id, string tool, JsonObject args)
        => Reply(s, new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } }.ToJsonString())["result"]!.AsObject();

    internal static string TextOf(JsonObject result) => string.Join("\n", result["content"]!.AsArray().Where(c => c!["type"]!.GetValue<string>() == "text").Select(c => c!["text"]!.GetValue<string>()));
    internal static bool Refused(JsonObject result) => result["isError"]!.GetValue<bool>();

    [Check("mcp-protocol", Order = 95)]
    static void Protocol()
    {
        var host = new FakeHost();
        var server = new McpServer(new AgentTools(host).All(), "kettle", "test", AgentTools.Instructions);
        int names = Protocol(server.Handle, host);
        Note.Add($"{names} tools; initialize, ping, tools/list and tools/call; refusals say why and what would work");
    }

    /// <summary>The protocol's checks through any transport (<paramref name="s"/>: one message in, its reply out).</summary>
    static int Protocol(Func<string, string> s, FakeHost host)
    {

        var init = Reply(s, """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"c","version":"1"}}}""")["result"]!;
        Expect.Equal("2024-11-05", init["protocolVersion"]!.GetValue<string>(), "a known older protocol is answered in kind");
        Expect.That(init["capabilities"]!["tools"] != null && init["instructions"]!.GetValue<string>().Contains("undo"), "tools offered, with instructions");
        Expect.Equal("2025-06-18", Reply(s, """{"jsonrpc":"2.0","id":2,"method":"initialize","params":{"protocolVersion":"1999-01-01"}}""")["result"]!["protocolVersion"]!.GetValue<string>(), "an unknown one gets ours");
        Expect.That(s("""{"jsonrpc":"2.0","method":"notifications/initialized"}""") == null, "notifications get no reply");
        Expect.Equal(-32601, Reply(s, """{"jsonrpc":"2.0","id":3,"method":"resources/list"}""")["error"]!["code"]!.GetValue<int>(), "an unknown method");
        Expect.Equal(-32700, Reply(s, "{not json")["error"]!["code"]!.GetValue<int>(), "not JSON");
        Expect.That(Reply(s, """{"jsonrpc":"2.0","id":"p","method":"ping"}""")["id"]!.GetValue<string>() == "p", "ping, a string id echoed");

        var tools = Reply(s, """{"jsonrpc":"2.0","id":4,"method":"tools/list"}""")["result"]!["tools"]!.AsArray();
        var names = tools.Select(t => t!["name"]!.GetValue<string>()).ToHashSet();
        foreach (var n in new[] { "run", "query", "objects", "select", "undo", "screenshot", "context", "group", "feed", "log", "game", "open", "help" })
            Expect.That(names.Contains(n), "the tool " + n);
        Expect.That(tools.All(t => t!["inputSchema"]!["type"]!.GetValue<string>() == "object" && t["description"]!.GetValue<string>().Length > 20), "every tool has a schema and a description");

        var ran = Call(s, 5, "run", new JsonObject { ["lines"] = "create A" });
        Expect.That(!Refused(ran) && TextOf(ran).Contains("changed:\n  #1 agent: create A"), "run says what changed: " + TextOf(ran));
        var bad = Call(s, 6, "run", new JsonObject { ["lines"] = "bad" });
        Expect.That(Refused(bad) && TextOf(bad).Contains("refused: line 1") && !TextOf(bad).Contains("no: bad"), "a refusal says why, once: " + TextOf(bad));
        var write = Call(s, 7, "query", new JsonObject { ["query"] = "delete World/Oak" });
        Expect.That(Refused(write) && TextOf(write).Contains("use run"), "query won't change things, and says what would: " + TextOf(write));
        Expect.Equal(2, host.Lines.Count, "the refused query never reached the host");
        Expect.That(!Refused(Call(s, 8, "query", new JsonObject { ["query"] = "get World/Oak" })) && !TextOf(Call(s, 9, "query", new JsonObject { ["query"] = "count objects" })).Contains("changed"), "queries pass, without a changes list");
        Call(s, 10, "select", new JsonObject { ["objects"] = "World/Oak, Old Rock" });
        Expect.Equal("select World/Oak \"Old Rock\"", host.Lines[^1], "select quotes paths with spaces");
        Call(s, 11, "undo", new JsonObject { ["steps"] = 2 });
        Expect.Equal("undo\nundo", host.Lines[^1], "undo two steps");
        Call(s, 12, "game", new JsonObject { ["action"] = "step", ["frames"] = 3 });
        Expect.Equal("step 3", host.Lines[^1], "step three frames");
        Expect.That(Refused(Call(s, 13, "game", new JsonObject { ["action"] = "fly" })), "an unknown game action is refused");
        Call(s, 16, "group", new JsonObject { ["action"] = "begin", ["label"] = "rounder" });
        Expect.Equal("begin \"rounder\"", host.Lines[^1], "group begins with its label");
        Call(s, 17, "group", new JsonObject { ["action"] = "end" });
        Expect.Equal("end", host.Lines[^1], "group ends");
        Expect.That(Refused(Call(s, 18, "group", new JsonObject { ["action"] = "later" })), "a group action other than begin or end is refused");
        var shot = Call(s, 14, "screenshot", new JsonObject());
        var image = shot["content"]!.AsArray().Single(c => c!["type"]!.GetValue<string>() == "image")!;
        Expect.That(image["mimeType"]!.GetValue<string>() == "image/png" && Convert.FromBase64String(image["data"]!.GetValue<string>())[1] == 0x50, "a screenshot comes back as a PNG image");
        var missing = Call(s, 15, "run", new JsonObject());
        Expect.That(Refused(missing) && TextOf(missing).Contains("\"lines\" is required"), "a missing argument is named: " + TextOf(missing));
        Expect.That(Refused(Call(s, 16, "fly", new JsonObject())), "an unknown tool is refused, listing the tools");
        Expect.That(init["instructions"]!.GetValue<string>().Contains("`context` first") && init["instructions"]!.GetValue<string>().Contains("`group`"),
            "the instructions tell a voice agent to read context first and group each request");
        return names.Count;
    }

    /// <summary>The MCP server as a separate program on stdin/stdout, the way Claude Code starts it.</summary>
    internal sealed class Server : IDisposable
    {
        readonly Process p;
        readonly StringBuilder err = new();
        int id;
        public string Errors { get { lock (err) return err.ToString(); } }

        public Server(string dll, params string[] args) : this(null, dll, args) { }

        /// <summary>With extra environment variables for the server (GIT_CEILING_DIRECTORIES, say).</summary>
        public Server(IDictionary<string, string> env, string dll, params string[] args)
        {
            var psi = new ProcessStartInfo("dotnet") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            if (env != null) foreach (var (k, v) in env) psi.Environment[k] = v;
            psi.ArgumentList.Add(dll); psi.ArgumentList.Add("mcp");
            foreach (var a in args) psi.ArgumentList.Add(a);
            p = Process.Start(psi)!;
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (err) err.Append(e.Data).Append('\n'); };
            p.BeginErrorReadLine();
        }

        public JsonObject Send(string method, JsonObject args = null, int seconds = 120)
        {
            int n = ++id;
            p.StandardInput.WriteLine(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = n, ["method"] = method, ["params"] = args ?? new JsonObject() }.ToJsonString());
            p.StandardInput.Flush();
            var line = p.StandardOutput.ReadLineAsync();
            if (!line.Wait(TimeSpan.FromSeconds(seconds)) || line.Result == null)
                throw new CheckFailed($"no answer to {method} in {seconds} s{(p.HasExited ? " (the server ended)" : "")}:\n{string.Join("\n", Errors.Split('\n').TakeLast(15))}");
            JsonObject reply;
            try { reply = JsonNode.Parse(line.Result)!.AsObject(); }
            catch (System.Text.Json.JsonException) { throw new CheckFailed($"{method}: the server wrote something that isn't the protocol to stdout: {line.Result}"); }
            Expect.Equal(n, reply["id"]!.GetValue<int>(), "the reply's id");
            if (reply["error"] is { } e) throw new CheckFailed($"{method}: {e.ToJsonString()}");
            return reply["result"]!.AsObject();
        }

        public JsonObject Tool(string name, JsonObject args = null) => Send("tools/call", new JsonObject { ["name"] = name, ["arguments"] = args ?? new JsonObject() });

        public int Close()
        {
            p.StandardInput.Close();   // the agent leaves
            if (!p.WaitForExit(30_000)) { p.Kill(); throw new CheckFailed("the server didn't end when its input did"); }
            p.WaitForExit();   // and its last words are in
            return p.ExitCode;
        }

        public void Dispose() { if (!p.HasExited) p.Kill(); p.Dispose(); }
    }

    static byte[] Image(JsonObject result)
        => Convert.FromBase64String(result["content"]!.AsArray().Single(c => c!["type"]!.GetValue<string>() == "image")!["data"]!.GetValue<string>());

    /// <summary>How many pixels differ (by more than a little) between two PNGs of the same size.</summary>
    static int Differ(byte[] a, byte[] b)
    {
        var x = ImageResult.FromMemory(a, ColorComponents.RedGreenBlueAlpha);
        var y = ImageResult.FromMemory(b, ColorComponents.RedGreenBlueAlpha);
        Expect.That(x.Width == y.Width && x.Height == y.Height, "screenshots of one size");
        int n = 0;
        for (int i = 0; i < x.Data.Length; i += 4)
            if (Math.Abs(x.Data[i] - y.Data[i]) + Math.Abs(x.Data[i + 1] - y.Data[i + 1]) + Math.Abs(x.Data[i + 2] - y.Data[i + 2]) > 24) n++;
        return n;
    }

    /// <summary>The Mover's live z, from a dump (objects nest under "children").</summary>
    static float? MoverZ(JsonNode n)
    {
        switch (n)
        {
            case JsonObject o:
                if (o["name"]?.GetValue<string>() == "Mover" && o["components"] is JsonArray cs)
                    foreach (var c in cs)
                        if (c?["$type"]?.GetValue<string>() == "Transform" && c["localPosition"] is JsonArray lp) return lp[2]!.GetValue<float>();
                foreach (var (_, v) in o) if (v != null && MoverZ(v) is float z) return z;
                return null;
            case JsonArray a:
                foreach (var v in a) if (v != null && MoverZ(v) is float z) return z;
                return null;
            default: return null;
        }
    }

    [Check("mcp-meadow", Slow = true, Order = 41)]
    static void Meadow()
    {
        string dir = Paths.Scratch("mcp-meadow");
        KernelChecks.CopyMeadow(dir);
        const string Scene = "scenes/meadow.scene.json";
        string dll = MeadowChecks.EditorPath();
        var clock = Stopwatch.StartNew();
        using var server = new Server(dll, "--project", dir, "--size", "480x270");
        var init = server.Send("initialize", new JsonObject { ["protocolVersion"] = "2025-06-18", ["capabilities"] = new JsonObject(), ["clientInfo"] = new JsonObject { ["name"] = "check", ["version"] = "1" } });
        Expect.Equal("kettle", init["serverInfo"]!["name"]!.GetValue<string>(), "the server's name");
        double opened = clock.Elapsed.TotalSeconds;
        Expect.That(server.Send("tools/list")["tools"]!.AsArray().Count >= 10, "the tools");

        // look first: what's there, and a picture
        string top = TextOf(server.Tool("objects"));
        Expect.That(top.Contains("World") && top.Contains("Player"), "the scene's top level: " + top);
        Expect.That(TextOf(server.Tool("objects", new JsonObject { ["under"] = "World" })).Contains("Oak"), "the Oak under World");
        const string Aim = "4 0 1 9 30 35";
        // paused, so the walker stands still between pictures (only the agent's edits change them)
        Expect.That(TextOf(server.Tool("game", new JsonObject { ["action"] = "pause" })).Contains("paused"), "paused");
        var game = server.Tool("screenshot");
        Expect.That(!Refused(game) && TextOf(game).Contains("game's camera") && Image(game).Length > 1000, "a screenshot with no shell is the game's view: " + TextOf(game));
        var aimless = server.Tool("screenshot", new JsonObject { ["look_at"] = Aim });
        Expect.That(Refused(aimless) && TextOf(aimless).Contains("run `shell level`"), "aiming the game's camera is refused, saying what would work: " + TextOf(aimless));
        server.Tool("run", new JsonObject { ["lines"] = "shell level" });
        var before = server.Tool("screenshot", new JsonObject { ["look_at"] = Aim });
        Expect.That(TextOf(before).Contains("the view on (4, 0, 1)"), "aimed with the level shell's view: " + TextOf(before));

        // a mistake: refused, says why, nothing changes
        var wrong = server.Tool("run", new JsonObject { ["lines"] = "place prefabs/pine.prefab.json at (4, 0, 1)\nset World/Nope.Transform.localPosition (0, 0, 0)\nsave" });
        Expect.That(Refused(wrong) && TextOf(wrong).Contains("World/Nope") && TextOf(wrong).Contains("line 2"), "the second line refused, with why: " + TextOf(wrong));
        Expect.That(TextOf(wrong).Contains("object created"), "the first line's change is listed: " + TextOf(wrong));
        Expect.That(!File.ReadAllText(Path.Combine(dir, Scene)).Contains("Pine"), "nothing after the refused line ran (no save)");

        // the pine is there: in the world and in the picture
        Expect.That(!TextOf(server.Tool("query", new JsonObject { ["query"] = "find Pine" })).Contains("refused"), "the pine is in the scene");
        var after = server.Tool("screenshot", new JsonObject { ["look_at"] = Aim });
        File.WriteAllBytes(Path.Combine(dir, "mcp-before.png"), Image(before));
        File.WriteAllBytes(Path.Combine(dir, "mcp-pine.png"), Image(after));
        int changed = Differ(Image(before), Image(after));
        Expect.That(changed > 300, $"the pine shows in the screenshot ({changed} pixels changed)");

        // undo takes it away; the picture is as before
        var undo = server.Tool("undo");
        Expect.That(!Refused(undo) && TextOf(undo).Contains("undo by agent"), "undo, as the agent: " + TextOf(undo));
        Expect.That(Refused(server.Tool("query", new JsonObject { ["query"] = "find Pine" })), "the pine is gone");
        var undone = Image(server.Tool("screenshot", new JsonObject { ["look_at"] = Aim }));
        File.WriteAllBytes(Path.Combine(dir, "mcp-undone.png"), undone);
        int back = Differ(Image(before), undone);
        Expect.That(back < changed / 10, $"the picture is back as it was ({back} pixels differ, {changed} with the pine)");

        // place it for good, move the oak, save: the files have it
        var made = server.Tool("run", new JsonObject { ["lines"] = "place prefabs/pine.prefab.json at (4, 0, 1) as \"Agent Pine\"\nset World/Oak.Transform.localPosition (5, 0, -2)\nsave" });
        Expect.That(!Refused(made) && TextOf(made).Contains("field set"), "placed, moved and saved: " + TextOf(made));
        string saved = File.ReadAllText(Path.Combine(dir, Scene));
        Expect.That(saved.Contains("Agent Pine") && saved.Contains("[5, 0, -2]"), "the saved scene has the pine and the oak's new place");
        Expect.That(!File.Exists(Path.Combine(dir, ".kettle", "session.log")), "nothing left unsaved");

        // a burst ("rounder… a bit more… no, back") grouped: one feed line, one undo
        string scale = TextOf(server.Tool("query", new JsonObject { ["query"] = "get World/Oak.Transform.localScale" }));
        Expect.That(!Refused(server.Tool("group", new JsonObject { ["action"] = "begin", ["label"] = "rounder oak" })), "a group begins");
        foreach (var v in new[] { "1.2", "1.4", "1.3" })
            Expect.That(!Refused(server.Tool("run", new JsonObject { ["lines"] = $"set World/Oak.Transform.localScale ({v}, {v}, {v})" })), "an edit in the group");
        Expect.That(Refused(server.Tool("group", new JsonObject { ["action"] = "begin", ["label"] = "another" })), "a second group while one is open is refused");
        var ended = server.Tool("group", new JsonObject { ["action"] = "end" });
        Expect.That(!Refused(ended) && TextOf(ended).Contains("rounder oak"), "the group ends as one change: " + TextOf(ended));
        string grouped = TextOf(server.Tool("feed", new JsonObject { ["count"] = 3 }));
        Expect.That(grouped.Contains("rounder oak") && !grouped.Contains("1.4"), "the feed has the burst as one line: " + grouped);
        var once = server.Tool("undo");
        Expect.That(!Refused(once) && TextOf(server.Tool("query", new JsonObject { ["query"] = "get World/Oak.Transform.localScale" })) == scale,
            "one undo takes the whole burst back: " + TextOf(once));

        // the game: run on, pause, step, the feed and the log
        Expect.That(TextOf(server.Tool("game", new JsonObject { ["action"] = "resume" })).Contains("running"), "running again");
        Expect.That(TextOf(server.Tool("game", new JsonObject { ["action"] = "advance", ["frames"] = 30 })).Contains("ran 30 frames"), "30 frames on");
        Expect.That(TextOf(server.Tool("game", new JsonObject { ["action"] = "pause" })).Contains("paused"), "paused again");
        var stepped = TextOf(server.Tool("game", new JsonObject { ["action"] = "step", ["frames"] = 5 }));
        Expect.That(stepped.StartsWith("frame ", StringComparison.Ordinal), "stepped: " + stepped);

        // input held in one call lasts through the next (an agent's calls are one script, in parts)
        Expect.That(!Refused(server.Tool("run", new JsonObject { ["lines"] = "create Mover in World with Hero" })), "a hero to steer");
        float Z(string name)
        {
            string f = Path.Combine(dir, name);
            var d = server.Tool("run", new JsonObject { ["lines"] = $"dump {f}" });
            Expect.That(!Refused(d) && File.Exists(f), "the live state dumped: " + TextOf(d));
            return MoverZ(JsonNode.Parse(File.ReadAllText(f))) ?? throw new CheckFailed("no Mover in the live state");
        }
        float z0 = Z("live-0.json");
        server.Tool("game", new JsonObject { ["action"] = "step", ["frames"] = 10 });
        float z1 = Z("live-1.json");
        Expect.That(Math.Abs(z1 - z0) < 0.01f, $"nothing held: the hero stands ({z0} → {z1})");
        server.Tool("run", new JsonObject { ["lines"] = "hold Vertical 1" });
        server.Tool("game", new JsonObject { ["action"] = "step", ["frames"] = 20 });
        float z2 = Z("live-2.json");
        Expect.That(z2 - z1 > 0.3f, $"held in one call, the hero walks on in the next ({z1} → {z2})");
        server.Tool("run", new JsonObject { ["lines"] = "release all" });
        server.Tool("game", new JsonObject { ["action"] = "step", ["frames"] = 10 });
        Expect.That(Math.Abs(Z("live-3.json") - z2) < 0.01f, "released: it stops");
        server.Tool("undo");
        string feed = TextOf(server.Tool("feed", new JsonObject { ["count"] = 30 }));
        Expect.That(feed.Contains("agent") && feed.Contains("Agent Pine"), "the feed shows the agent's changes: " + feed);
        string log = TextOf(server.Tool("log", new JsonObject { ["count"] = 200 }));
        Expect.That(log.Contains("Meadow"), "the log has the project's opening lines");
        Expect.Equal(0, server.Close(), "the server ends when the agent goes");

        // the same server joined to a shared session (`kettle serve`): its edits reach the host's files
        string hostDir = Paths.Scratch("mcp-meadow-host"), mine = Paths.Scratch("mcp-meadow-agent");
        KernelChecks.CopyMeadow(hostDir); KernelChecks.CopyMeadow(mine);
        int port;
        { var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); l.Start(); port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port; l.Stop(); }
        var serve = new System.Diagnostics.ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { dll, "serve", "--project", hostDir, "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture), "--until-empty" }) serve.ArgumentList.Add(a);
        using var host = Process.Start(serve)!;
        var hostOut = new StringBuilder();
        host.OutputDataReceived += (_, e) => { if (e.Data != null) lock (hostOut) hostOut.Append(e.Data).Append('\n'); };
        host.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (hostOut) hostOut.Append(e.Data).Append('\n'); };
        host.BeginOutputReadLine(); host.BeginErrorReadLine();
        for (int i = 0; i < 300 && !hostOut.ToString().Contains("serving "); i++) Thread.Sleep(100);
        Expect.That(hostOut.ToString().Contains("serving "), "the host is serving:\n" + hostOut);
        using (var joined = new Server(dll, "--project", mine, "--join", "127.0.0.1:" + port, "--name", "claude", "--role", "agent", "--no-render"))
        {
            var r = joined.Tool("run", new JsonObject { ["lines"] = "place prefabs/pine.prefab.json at (4, 0, 1) as \"Joined Pine\"\nsync\nsave" });
            Expect.That(!Refused(r) && TextOf(r).Contains("in sync at edit 1") && TextOf(r).Contains("the shared project too"), "placed through the session and saved there: " + TextOf(r));
            // the save is sent, not waited for: the host's "saved" comes back on a later pump. Waiting here makes it come
            // between calls (as it mostly did on Windows): the server keeps what the session said then for the next answer
            Thread.Sleep(1500);
            string jf = "";
            for (int i = 0; i < 50 && !(jf = TextOf(joined.Tool("feed"))).Contains("claude saved the shared project"); i++) Thread.Sleep(100);
            Expect.That(jf.Contains("claude saved the shared project"), "the feed shows the session's save: " + jf);
            Expect.Equal(0, joined.Close(), "the joined server ends when the agent goes");
        }
        Expect.That(host.WaitForExit(30_000), "the host ends when the last one leaves");
        Expect.That(File.ReadAllText(Path.Combine(hostDir, Scene)).Contains("Joined Pine"), "the host's saved scene has the joined agent's pine");
        Note.Add($"opened in {opened:0.0} s; placed a pine (seen in a screenshot: {changed} pixels), a refusal said why, undo took it away ({back} pixels left), " +
                 $"saved to the file; joined to a serve, its pine reached the host's file; {clock.Elapsed.TotalSeconds:0.0} s in all");
    }

    /// <summary>The editor the user is in: `kettle share` (here headless, a script standing in for the person, waiting
    /// for the agent's edit) and `kettle mcp --attach` on the same project, as a voice or AI tool on that machine would.</summary>
    [Check("mcp-attach", Slow = true, Order = 42)]
    static void Attach()
    {
        string dir = Paths.Scratch("mcp-attach");
        KernelChecks.CopyMeadow(dir);
        const string Scene = "scenes/meadow.scene.json";
        // the person: the studio, looking at the meadow, the Oak selected; then waiting for the tool's pine
        File.WriteAllText(Path.Combine(dir, "person.kcmd"), "shell studio\npanels focus\nlook at 3 0 2 12 30 35\nselect World/Oak\nframes 30\nawait 1 120\nget \"Agent Pine\"\nframes 5\n");
        string dll = MeadowChecks.EditorPath();
        var psi = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { dll, "share", "--project", dir, "--port", "0", "--name", "you", "--headless", "--script", "person.kcmd" }) psi.ArgumentList.Add(a);
        using var share = Process.Start(psi)!;
        var said = new StringBuilder();
        share.OutputDataReceived += (_, e) => { if (e.Data != null) lock (said) said.Append(e.Data).Append('\n'); };
        share.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (said) said.Append(e.Data).Append('\n'); };
        share.BeginOutputReadLine(); share.BeginErrorReadLine();
        string attach = Path.Combine(dir, ".kettle", "attach.json");
        try
        {
            string lonely = Paths.Scratch("mcp-attach-none");
            KernelChecks.CopyMeadow(lonely);
            using (var none = new Server(dll, "--project", lonely, "--attach", "--no-render"))
            {
                // nothing shares that folder: the server says so and how to start one, and ends
                Expect.That(none.Close() != 0 && none.Errors.Contains("no editor is sharing") && none.Errors.Contains("kettle share"),
                    "attaching where nothing is shared says what would work:\n" + none.Errors);
            }
            for (int i = 0; i < 600 && !File.Exists(attach); i++) Thread.Sleep(100);
            Expect.That(File.Exists(attach), "the share says where tools attach, once your editor is in:\n" + said);
            using var tool = new Server(dll, "--project", dir, "--attach", "--name", "voice", "--size", "480x270");
            // "this": what the person has selected, and what they see
            string context = "";
            for (int i = 0; i < 100 && !context.Contains("World/Oak"); i++) { context = TextOf(tool.Tool("context")); Thread.Sleep(100); }
            Expect.That(context.Contains("you (owner") && context.Contains("selected: World/Oak (#") && context.Contains("camera on (3, 0, 2), 12 m away"),
                "the tool reads the person's selection and camera:\n" + context);
            var theirs = tool.Tool("screenshot", new JsonObject { ["view_of"] = "you" });
            Expect.That(!Refused(theirs) && TextOf(theirs).Contains("the view on (3, 0, 2) 12 m away") && Image(theirs).Length > 1000, "a picture from the person's camera: " + TextOf(theirs));
            File.WriteAllBytes(Path.Combine(dir, "mcp-their-view.png"), Image(theirs));
            Expect.That(Refused(tool.Tool("context", new JsonObject { ["person"] = "nobody" })) == false && TextOf(tool.Tool("context", new JsonObject { ["person"] = "nobody" })).Contains("isn't in the session"),
                "asking after someone who isn't there says so");
            var r = tool.Tool("run", new JsonObject { ["lines"] = "place prefabs/pine.prefab.json at (4, 0, 1) as \"Agent Pine\"\nsync" });
            Expect.That(!Refused(r) && TextOf(r).Contains("in sync at edit 1"), "the tool's edit went into the session: " + TextOf(r));
            Expect.That(TextOf(tool.Tool("query", new JsonObject { ["query"] = "history" })).Contains("Agent Pine"), "in its history as its own");
            // a burst in the person's session, made one step there
            string scale = TextOf(tool.Tool("query", new JsonObject { ["query"] = "get World/Oak.Transform.localScale" }));
            Expect.That(!Refused(tool.Tool("group", new JsonObject { ["action"] = "begin", ["label"] = "rounder oak" })), "a group begins in the session");
            foreach (var v in new[] { "1.2", "1.4", "1.3" })
                tool.Tool("run", new JsonObject { ["lines"] = $"set World/Oak.Transform.localScale ({v}, {v}, {v})" });
            var ended = tool.Tool("group", new JsonObject { ["action"] = "end" });
            Expect.That(!Refused(ended) && TextOf(ended).Contains("3 edits are one step, \"rounder oak\""), "the session made the burst one step: " + TextOf(ended));
            var once = tool.Tool("run", new JsonObject { ["lines"] = "undo\nsync" });
            Expect.That(!Refused(once) && TextOf(tool.Tool("query", new JsonObject { ["query"] = "get World/Oak.Transform.localScale" }))== scale,
                "one undo took the burst back: " + TextOf(once));
            Expect.Equal(0, tool.Close(), "the tool leaves");
            Expect.That(share.WaitForExit(120_000), "the person's editor saw the pine (its script waited for it) and the session ended:\n" + said);
            Expect.Equal(0, share.ExitCode, "kettle share's exit code:\n" + said);
        }
        finally { if (!share.HasExited) share.Kill(true); }
        string text; lock (said) text = said.ToString();
        Expect.That(text.Contains("get \"Agent Pine\""), "the person's editor got the agent's pine:\n" + text);
        Expect.That(File.ReadAllText(Path.Combine(dir, Scene)).Contains("Agent Pine"), "and the person's project saved it");
        Expect.That(!File.Exists(attach), "the attach file goes with the share");
        Expect.That(Directory.Exists(Path.Combine(dir, ".kettle", "agent")), "the tool edited a copy of its own (.kettle/agent)");
        Note.Add("a tool attached to the editor sharing the project (kettle share): read the person's selection and camera, saw their view, placed a pine; the person's editor had it and saved it");
    }
}
