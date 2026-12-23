using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kettle.Mcp;

/// <summary>A tool's answer: text, an optional PNG, and whether it was refused (MCP's <c>isError</c>: the agent sees
/// why and what would work, and carries on).</summary>
public sealed class ToolResult
{
    public string Text = "";
    public byte[] Png;
    public bool Refused;

    public static ToolResult Ok(string text) => new() { Text = text };
    public static ToolResult No(string text) => new() { Text = text, Refused = true };
}

/// <summary>One tool: its name, what it's for, its arguments as a JSON schema, and what it does.</summary>
public sealed record Tool(string Name, string Description, JsonObject Schema, Func<JsonObject, ToolResult> Call);

/// <summary>
/// The Model Context Protocol over a pair of streams (stdio): newline-delimited JSON-RPC 2.0, with <c>initialize</c>,
/// <c>ping</c>, <c>tools/list</c> and <c>tools/call</c>. Requests are read on a thread of their own and handled on the
/// caller's thread (the engine's), one at a time; between them <paramref name="idle"/> runs (a joined session keeps
/// taking in the others' edits).
/// </summary>
public sealed class McpServer
{
    public const string Protocol = "2025-06-18";
    static readonly string[] Known = { "2025-06-18", "2025-03-26", "2024-11-05" };

    readonly Dictionary<string, Tool> tools;
    readonly string name, version, instructions;
    public int Calls { get; private set; }

    public McpServer(IEnumerable<Tool> tools, string name, string version, string instructions)
    {
        this.tools = tools.ToDictionary(t => t.Name);
        this.name = name; this.version = version; this.instructions = instructions;
    }

    /// <summary>Serves until the input ends or the output is closed (the agent went away). <paramref name="idle"/> runs every few milliseconds
    /// while no request is waiting.</summary>
    public void Serve(Stream input, Stream output, Action idle = null, int idleMs = 15)
    {
        var queue = new BlockingCollection<string>();
        var reader = new Thread(() =>
        {
            using var r = new StreamReader(input, new UTF8Encoding(false));
            try { while (r.ReadLine() is { } line) queue.Add(line); }
            catch (IOException) { }
            finally { queue.CompleteAdding(); }
        }) { IsBackground = true, Name = "mcp stdin" };
        reader.Start();
        var w = new StreamWriter(output, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        while (!queue.IsCompleted)
        {
            if (!queue.TryTake(out var line, idleMs)) { idle?.Invoke(); continue; }
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (Handle(line) is not { } reply) continue;
            try { w.WriteLine(reply); }
            catch (IOException) { return; }   // the agent went away while it was being answered: the same as its input ending
        }
    }

    /// <summary>Serves MCP's Streamable HTTP transport on a loopback address until <paramref name="stop"/>: each POST
    /// carries one JSON-RPC message and gets its reply as JSON (a notification: 202). Every request needs
    /// <c>Authorization: Bearer &lt;token&gt;</c>, a loopback Host, and no Origin but a loopback one (no web page can
    /// reach it). Requests are handled on the caller's thread one at a time, as on stdio; <paramref name="idle"/> runs
    /// between them. <paramref name="listening"/> gets the port once it's open (0 asks for any free one).</summary>
    public void ServeHttp(System.Net.IPAddress address, int port, string token, CancellationToken stop, Action<int> listening = null, Action idle = null, int idleMs = 15)
    {
        if (!System.Net.IPAddress.IsLoopback(address)) throw new ArgumentException($"{address} isn't a loopback address: kettle mcp --http serves this machine only (127.0.0.1 or ::1)");
        if (string.IsNullOrEmpty(token)) throw new ArgumentException("the HTTP transport needs a token");
        var listener = new System.Net.Sockets.TcpListener(address, port);
        listener.Start();
        var http = new McpHttp(listener, token);
        listening?.Invoke(((System.Net.IPEndPoint)listener.LocalEndpoint).Port);
        using var reg = stop.Register(() => { http.Queue.CompleteAdding(); listener.Stop(); });
        var accept = new Thread(http.Accept) { IsBackground = true, Name = "mcp http" };
        accept.Start();
        try
        {
            while (!http.Queue.IsCompleted)
            {
                if (!http.Queue.TryTake(out var job, idleMs)) { idle?.Invoke(); continue; }
                job.done.TrySetResult(Handle(job.line));
            }
        }
        finally { listener.Stop(); }
    }

    /// <summary>One message in, its reply out (null for a notification). Public for checks.</summary>
    public string Handle(string line)
    {
        JsonNode id = null;
        try
        {
            var msg = JsonNode.Parse(line) as JsonObject ?? throw new JsonException("not an object");
            id = msg["id"]?.DeepClone();
            string method = msg["method"]?.GetValue<string>();
            var p = msg["params"] as JsonObject ?? new JsonObject();
            if (method == null) return null;                        // a response to us: we send no requests
            bool notification = !msg.ContainsKey("id");
            JsonNode result;
            switch (method)
            {
                case "initialize": result = Initialize(p); break;
                case "ping": result = new JsonObject(); break;
                case "tools/list": result = new JsonObject { ["tools"] = new JsonArray(tools.Values.Select(Describe).ToArray()) }; break;
                case "tools/call": result = CallTool(p); break;
                default:
                    if (notification) return null;                  // notifications/initialized, cancelled …
                    return Error(id, -32601, $"no method {method}: this server has initialize, ping, tools/list and tools/call");
            }
            return notification ? null : new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result }.ToJsonString();
        }
        catch (JsonException e) { return Error(id, -32700, "not JSON-RPC: " + e.Message); }
        catch (ArgumentException e) { return Error(id, -32700, "not JSON-RPC: " + e.Message); }   // a key given twice: JsonNode says so only when it's read
        catch (InvalidOperationException e) { return Error(id, -32602, e.Message); }
    }

    JsonObject Initialize(JsonObject p)
    {
        string asked = p["protocolVersion"]?.GetValue<string>();
        return new JsonObject
        {
            ["protocolVersion"] = Known.Contains(asked) ? asked : Protocol,
            ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
            ["serverInfo"] = new JsonObject { ["name"] = name, ["version"] = version },
            ["instructions"] = instructions,
        };
    }

    static JsonObject Describe(Tool t) => new()
    {
        ["name"] = t.Name, ["description"] = t.Description, ["inputSchema"] = t.Schema.DeepClone(),
    };

    JsonObject CallTool(JsonObject p)
    {
        string toolName = p["name"]?.GetValue<string>() ?? throw new InvalidOperationException("tools/call needs a name");
        if (!tools.TryGetValue(toolName, out var tool))
            return Content(ToolResult.No($"no tool {toolName}: the tools are {string.Join(", ", tools.Keys)}"));
        var args = p["arguments"] as JsonObject ?? new JsonObject();
        Calls++;
        ToolResult r;
        try { r = tool.Call(args); }
        catch (Exception e) when (e is FormatException or InvalidOperationException or ArgumentException or IOException or KeyNotFoundException)
        {
            r = ToolResult.No($"{toolName}: {e.Message}");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // a bug, not the agent's mistake: said as one, and the server stays up for the next call
            Console.Error.WriteLine($"kettle mcp: {toolName} failed: {e}");
            r = ToolResult.No($"{toolName} failed inside Kettle ({e.GetType().Name}: {e.Message}). That's Kettle's bug, not your call: the server is still up; try another way, and the log tool has the details");
        }
        return Content(r);
    }

    static JsonObject Content(ToolResult r)
    {
        var content = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = r.Text } };
        if (r.Png != null) content.Add(new JsonObject { ["type"] = "image", ["data"] = Convert.ToBase64String(r.Png), ["mimeType"] = "image/png" });
        return new JsonObject { ["content"] = content, ["isError"] = r.Refused };
    }

    static string Error(JsonNode id, int code, string message)
        => new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } }.ToJsonString();

    // ---- argument helpers for tools ----

    public static string Text(JsonObject a, string key, string fallback = null)
        => a[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : fallback ?? throw new ArgumentException($"\"{key}\" is required (a string)");

    public static int Int(JsonObject a, string key, int fallback)
        => a[key] is JsonValue v ? (v.TryGetValue<int>(out var i) ? i : v.TryGetValue<double>(out var d) ? (int)d
            : v.TryGetValue<string>(out var s) && int.TryParse(s, out var p) ? p : throw new ArgumentException($"\"{key}\" is a whole number")) : fallback;

    public static JsonObject Schema(params (string name, string type, string description, bool required)[] props)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var (n, t, d, req) in props)
        {
            properties[n] = new JsonObject { ["type"] = t, ["description"] = d };
            if (req) required.Add(n);
        }
        var s = new JsonObject { ["type"] = "object", ["properties"] = properties };
        if (required.Count > 0) s["required"] = required;
        return s;
    }
}
