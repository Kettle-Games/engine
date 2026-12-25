using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Kettle.Mcp;

/// <summary>The few parts of HTTP/1.1 that MCP's Streamable HTTP transport needs, on a loopback socket: POST a
/// message, get JSON back (or 202 for a notification); GET (a server-sent stream) and the rest are 405. Our own,
/// written from the MCP specification; no web framework. Each connection has a thread; messages go to the server's
/// queue and are answered on its thread.</summary>
sealed class McpHttp(TcpListener listener, string token)
{
    public readonly BlockingCollection<(string line, TaskCompletionSource<string> done)> Queue = new();
    readonly byte[] want = Encoding.UTF8.GetBytes("Bearer " + token);
    readonly string session = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    const int MaxBody = 16 << 20;

    public void Accept()
    {
        while (true)
        {
            TcpClient c;
            try { c = listener.AcceptTcpClient(); }
            catch (SocketException) when (!Queue.IsAddingCompleted) { Thread.Sleep(10); continue; }   // that one caller gave up before it was taken
            catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException) { return; }
            new Thread(() => Connection(c)) { IsBackground = true, Name = "mcp http connection" }.Start();
        }
    }

    void Connection(TcpClient c)
    {
        using (c)
        {
            // all of it guarded: a caller who has already hung up fails the first line on a Mac, and what a thread throws
            // ends the whole editor
            try
            {
                c.NoDelay = true;
                var s = c.GetStream();
                while (One(s)) { }
            }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or InvalidOperationException) { }   // it left
            catch (Exception e) { Log.Error("mcp: a request failed, and its connection was closed: " + e); }
        }
    }

    /// <summary>One request and its response; false when the connection should close.</summary>
    bool One(NetworkStream s)
    {
        string start = Line(s);
        if (start == null) return false;
        var parts = start.Split(' ');
        if (parts.Length != 3 || !parts[2].StartsWith("HTTP/1.", StringComparison.Ordinal)) { Send(s, 400, "a request line: METHOD /path HTTP/1.1", close: true); return false; }
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (string h; (h = Line(s)) is { Length: > 0 };)
        {
            int colon = h.IndexOf(':');
            if (colon > 0) headers[h[..colon].Trim()] = h[(colon + 1)..].Trim();
            if (headers.Count > 100) { Send(s, 431, "too many headers", close: true); return false; }
        }
        bool close = headers.TryGetValue("Connection", out var conn) && conn.Equals("close", StringComparison.OrdinalIgnoreCase);
        byte[] body = [];
        if (headers.TryGetValue("Transfer-Encoding", out _)) { Send(s, 411, "send a Content-Length", close: true); return false; }
        if (headers.TryGetValue("Content-Length", out var cl))
        {
            if (!int.TryParse(cl, out int n) || n < 0 || n > MaxBody) { Send(s, 413, "a message of at most 16 MB", close: true); return false; }
            body = new byte[n];
            s.ReadExactly(body);
        }

        // only this machine's own programs: a loopback Host (no DNS rebinding), no web page's Origin, the run's token
        if (!headers.TryGetValue("Host", out var host) || !Loopback(host)) return Send(s, 403, "Host must be this machine (127.0.0.1, localhost or [::1])", close);
        if (headers.TryGetValue("Origin", out var origin) && !(Uri.TryCreate(origin, UriKind.Absolute, out var o) && Loopback(o.Authority)))
            return Send(s, 403, "requests from web pages aren't served", close);
        if (!headers.TryGetValue("Authorization", out var auth) || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(auth), want))
            return Send(s, 401, "needs Authorization: Bearer <token> (the token `kettle mcp --http` printed, also in .kettle/mcp-http.json)", close, ("WWW-Authenticate", "Bearer"));
        string path = parts[1].Split('?')[0];
        if (path is not ("/mcp" or "/")) return Send(s, 404, "the MCP endpoint is /mcp", close);
        if (parts[0] == "DELETE") return Send(s, 200, "", close);   // the client ends its session: nothing is held per session
        if (parts[0] != "POST") return Send(s, 405, "POST a JSON-RPC message (this server opens no event stream)", close, ("Allow", "POST, DELETE"));

        string line = Encoding.UTF8.GetString(body);
        var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        try { Queue.Add((line, done)); }
        catch (InvalidOperationException) { return Send(s, 503, "the server is stopping", true); }
        string reply = done.Task.GetAwaiter().GetResult();
        if (reply == null) return Send(s, 202, "", close, ("Mcp-Session-Id", session));
        return Send(s, 200, reply, close, ("Content-Type", "application/json"), ("Mcp-Session-Id", session));
    }

    static bool Loopback(string authority)
    {
        string h = authority;
        if (h.StartsWith('[')) { int end = h.IndexOf(']'); if (end < 0) return false; h = h[1..end]; }
        else if (h.LastIndexOf(':') is int i and > 0) h = h[..i];
        return h.Equals("localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(h, out var a) && IPAddress.IsLoopback(a));
    }

    static string Line(NetworkStream s)
    {
        var sb = new StringBuilder();
        while (true)
        {
            int b = s.ReadByte();
            if (b < 0) return sb.Length == 0 ? null : sb.ToString();
            if (b == '\n') return sb.ToString().TrimEnd('\r');
            if (sb.Length > 8192) throw new IOException("a header line that long");
            sb.Append((char)b);
        }
    }

    static bool Send(NetworkStream s, int code, string body, bool close, params (string name, string value)[] headers)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var h = new StringBuilder($"HTTP/1.1 {code} {Reason(code)}\r\nContent-Length: {bytes.Length}\r\n");
        if (!headers.Any(x => x.name == "Content-Type") && bytes.Length > 0) h.Append("Content-Type: text/plain; charset=utf-8\r\n");
        foreach (var (n, v) in headers) h.Append(n).Append(": ").Append(v).Append("\r\n");
        if (close) h.Append("Connection: close\r\n");
        h.Append("\r\n");
        s.Write(Encoding.ASCII.GetBytes(h.ToString()));
        s.Write(bytes);
        s.Flush();
        return !close;
    }

    static string Reason(int code) => code switch
    {
        200 => "OK", 202 => "Accepted", 400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found",
        405 => "Method Not Allowed", 411 => "Length Required", 413 => "Content Too Large", 431 => "Request Header Fields Too Large",
        503 => "Service Unavailable", _ => "Status",
    };
}
