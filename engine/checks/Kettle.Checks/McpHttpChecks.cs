using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Kettle.Mcp;

namespace Kettle.Checks;

/// <summary>`kettle mcp --http`: MCP's Streamable HTTP transport on loopback. The protocol checks again through it,
/// then what keeps it this machine's own: the token, the Host and Origin checks, loopback-only binding.</summary>
static partial class McpChecks
{
    [Check("mcp-protocol-http", Order = 95)]
    static void ProtocolHttp()
    {
        var host = new FakeHost();
        var server = new McpServer(new AgentTools(host).All(), "kettle", "test", AgentTools.Instructions);
        const string Token = "0123456789abcdef";
        using var stop = new CancellationTokenSource();
        int port = 0;
        using var ready = new ManualResetEventSlim();
        Exception failed = null;
        var serving = new Thread(() =>
        {
            try { server.ServeHttp(IPAddress.Loopback, 0, Token, stop.Token, p => { port = p; ready.Set(); }); }
            catch (Exception e) { failed = e; ready.Set(); }
        }) { IsBackground = true, Name = "check mcp http" };
        serving.Start();
        Expect.That(ready.Wait(10_000) && failed == null, "the HTTP transport listens: " + failed?.Message);
        string url = $"http://127.0.0.1:{port}/mcp";
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        HttpResponseMessage Post(string body, string token = Token, Action<HttpRequestMessage> also = null)
        {
            var m = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            m.Headers.Accept.ParseAdd("application/json, text/event-stream");
            if (token != null) m.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            also?.Invoke(m);
            return http.Send(m);
        }
        string session = null;
        string Through(string line)
        {
            using var r = Post(line);
            if (r.Headers.TryGetValues("Mcp-Session-Id", out var ids)) session ??= ids.First();
            if (r.StatusCode == HttpStatusCode.Accepted) return null;
            Expect.Equal(HttpStatusCode.OK, r.StatusCode, "a message is answered: " + line);
            Expect.Equal("application/json", r.Content.Headers.ContentType?.MediaType, "as JSON");
            return r.Content.ReadAsStringAsync().Result;
        }

        try
        {
            int names = Protocol(Through, host);
            Expect.That(session is { Length: 32 }, "the server names a session (Mcp-Session-Id)");

            // only this machine's own programs, holding this run's token
            Expect.Equal(HttpStatusCode.Unauthorized, Post("""{"jsonrpc":"2.0","id":1,"method":"ping"}""", token: null).StatusCode, "no token: refused");
            Expect.Equal(HttpStatusCode.Unauthorized, Post("""{"jsonrpc":"2.0","id":1,"method":"ping"}""", token: "guess").StatusCode, "a wrong token: refused");
            Expect.Equal(HttpStatusCode.Forbidden, Post("""{"jsonrpc":"2.0","id":1,"method":"ping"}""", also: m => m.Headers.Add("Origin", "https://evil.example")).StatusCode, "a web page's Origin: refused");
            Expect.Equal(HttpStatusCode.OK, Post("""{"jsonrpc":"2.0","id":1,"method":"ping"}""", also: m => m.Headers.Add("Origin", $"http://localhost:{port}")).StatusCode, "a loopback Origin is fine");
            Expect.Equal(HttpStatusCode.Forbidden, Post("""{"jsonrpc":"2.0","id":1,"method":"ping"}""", also: m => m.Headers.Host = "rebound.example").StatusCode, "a Host that isn't this machine (DNS rebinding): refused");
            var get = new HttpRequestMessage(HttpMethod.Get, url); get.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
            Expect.Equal(HttpStatusCode.MethodNotAllowed, http.Send(get).StatusCode, "GET (an event stream) isn't offered");
            bool threw = false;
            try { server.ServeHttp(IPAddress.Any, 0, Token, CancellationToken.None); } catch (ArgumentException) { threw = true; }
            Expect.That(threw, "it won't listen beyond loopback");
            Note.Add($"{names} tools over Streamable HTTP on 127.0.0.1:{port}: the protocol checks pass; no token, a wrong one, a web Origin or a foreign Host are refused; GET is 405; only loopback");
        }
        finally
        {
            stop.Cancel();
            serving.Join(5000);
        }
    }

    /// <summary>The real `kettle mcp --http` on Meadow: it writes its URL and token to .kettle/mcp-http.json, a client
    /// that read them edits and saves through it, and it stops cleanly (and removes the file) when asked to.</summary>
    [Check("mcp-http", Slow = true, Order = 44)]
    static void HttpServer()
    {
        string dir = Paths.Scratch("mcp-http");
        KernelChecks.CopyMeadow(dir);

        // `kettle install-cli`: a launcher that runs this build, so configs say `kettle mcp …` (PATH left alone here)
        string bin = Paths.Scratch("mcp-http-bin");
        string Run(string file, params string[] args)
        {
            var r = new System.Diagnostics.ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) r.ArgumentList.Add(a);
            using var q = System.Diagnostics.Process.Start(r)!;
            string o = q.StandardOutput.ReadToEnd() + q.StandardError.ReadToEnd();
            q.WaitForExit();
            Expect.Equal(0, q.ExitCode, $"{file} {string.Join(" ", args)}: {o}");
            return o;
        }
        Run("dotnet", MeadowChecks.EditorPath(), "install-cli", "--dir", bin, "--no-path");
        string version = OperatingSystem.IsWindows() ? Run("cmd.exe", "/c", Path.Combine(bin, "kettle.cmd"), "--version") : Run(Path.Combine(bin, "kettle"), "--version");
        Expect.That(version.StartsWith("kettle "), "the launcher runs kettle: " + version);
        var psi = new System.Diagnostics.ProcessStartInfo("dotnet") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { MeadowChecks.EditorPath(), "mcp", "--project", dir, "--no-render", "--http", "127.0.0.1:0" }) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        var err = new StringBuilder();
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (err) err.Append(e.Data).Append('\n'); };
        p.BeginErrorReadLine();
        string file = Path.Combine(dir, ".kettle", "mcp-http.json");
        try
        {
            for (int i = 0; i < 600 && !File.Exists(file) && !p.HasExited; i++) Thread.Sleep(100);
            Expect.That(File.Exists(file), "the server wrote its address:\n" + err);
            System.Text.Json.Nodes.JsonNode info = null;
            for (int i = 0; i < 50 && info?["token"] == null; i++)   // written a moment ago: read it once it's whole
            {
                try { info = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file)); }
                catch (Exception e) when (e is System.Text.Json.JsonException or IOException) { Thread.Sleep(100); }
            }
            Expect.That(info?["token"] != null, "the address file is readable: " + File.ReadAllText(file));
            string url = info["url"]!.GetValue<string>(), token = info["token"]!.GetValue<string>();
            Expect.That(url.StartsWith("http://127.0.0.1:") && url.EndsWith("/mcp") && token.Length >= 32, $"a loopback URL and a long token: {url}");
            // the address file can land before the printed line is read back here (a slow runner): wait for it
            string register = "claude mcp add --transport http kettle " + url;
            bool Printed() { lock (err) return err.ToString().Contains(register); }
            for (int i = 0; i < 300 && !Printed() && !p.HasExited; i++) Thread.Sleep(100);
            lock (err) Expect.That(err.ToString().Contains(register), "it prints the line that registers it:\n" + err);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
            int id = 0;
            System.Text.Json.Nodes.JsonObject Send(string method, System.Text.Json.Nodes.JsonObject args = null)
            {
                var m = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(new System.Text.Json.Nodes.JsonObject { ["jsonrpc"] = "2.0", ["id"] = ++id, ["method"] = method, ["params"] = args ?? new() }.ToJsonString(), Encoding.UTF8, "application/json"),
                };
                m.Headers.Accept.ParseAdd("application/json, text/event-stream");
                m.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var r = http.Send(m);
                Expect.Equal(HttpStatusCode.OK, r.StatusCode, method);
                var reply = System.Text.Json.Nodes.JsonNode.Parse(r.Content.ReadAsStringAsync().Result)!.AsObject();
                if (reply["error"] is { } e) throw new CheckFailed($"{method}: {e.ToJsonString()}");
                return reply["result"]!.AsObject();
            }
            var init = Send("initialize", new() { ["protocolVersion"] = "2025-06-18", ["capabilities"] = new System.Text.Json.Nodes.JsonObject(), ["clientInfo"] = new System.Text.Json.Nodes.JsonObject { ["name"] = "check", ["version"] = "1" } });
            Expect.Equal("kettle", init["serverInfo"]!["name"]!.GetValue<string>(), "the server's name");
            var call = new System.Text.Json.Nodes.JsonObject { ["name"] = "run", ["arguments"] = new System.Text.Json.Nodes.JsonObject { ["lines"] = "begin \"a pine\"\nplace prefabs/pine.prefab.json at (4, 0, 1) as \"Http Pine\"\nend\nsave" } };
            var ran = Send("tools/call", call);
            Expect.That(!ran["isError"]!.GetValue<bool>(), "placed and saved over HTTP: " + TextOf(ran));
            Expect.That(File.ReadAllText(Path.Combine(dir, "scenes/meadow.scene.json")).Contains("Http Pine"), "the pine is in the project's file");
            Expect.That(TextOf(Send("tools/call", new() { ["name"] = "feed" })).Contains("a pine"), "and in the feed, as one step");
        }
        finally
        {
            if (!p.HasExited)
            {
                if (OperatingSystem.IsWindows()) p.Kill();
                else System.Diagnostics.Process.Start("kill", ["-TERM", p.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)])!.WaitForExit();
            }
            if (!p.WaitForExit(30_000)) { p.Kill(); throw new CheckFailed("the server didn't stop on SIGTERM"); }
        }
        if (!OperatingSystem.IsWindows())
        {
            Expect.Equal(0, p.ExitCode, "it stops cleanly on SIGTERM");
            Expect.That(!File.Exists(file), "and takes its address file away");
        }
        Note.Add("install-cli's launcher runs this build; kettle mcp --http on Meadow: URL and token in .kettle/mcp-http.json, a grouped place and save over HTTP reached the file and the feed; SIGTERM stops it");
    }
}
