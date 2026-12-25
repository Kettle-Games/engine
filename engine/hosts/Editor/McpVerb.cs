using System.Text;
using Kettle;
using Kettle.Kernel;
using Kettle.Mcp;
using Kettle.Platform;

/// <summary>
/// <c>kettle mcp [--project DIR] [--join HOST --token T [--name N] [--role agent|editor]] [--size WxH] [--shell NAME|none] [--no-render] [--http 127.0.0.1:PORT [--http-token T]]</c>:
/// an MCP server on stdin/stdout (the net lane's Kettle.Mcp) over a headless session of the project, so any agent
/// attaches with no glue. Stdout carries only the protocol: everything else the engine prints goes to stderr, and
/// what a tool call prints comes back in its answer.
/// </summary>
static class McpVerb
{
    public static int Run(string[] args)
    {
        var protocol = Console.OpenStandardOutput();
        var capture = new CaptureWriter(Console.Error);
        Console.SetOut(capture);
        AgentTools.Listen();   // the log tool has the project's opening lines too
        using var host = new EditorAgentHost(args, capture);
        var tools = new AgentTools(host);
        var server = new McpServer(tools.All(), "kettle", KettleInfo.Version, AgentTools.Instructions);
        if (Cli.Arg(args, "--http") is { } at) return ServeHttp(server, host, at, Cli.Arg(args, "--http-token"), Path.GetFullPath(Cli.Arg(args, "--project") ?? "."));
        Console.Error.WriteLine($"kettle mcp: {host.Describe()}; serving on stdin/stdout");
        server.Serve(Console.OpenStandardInput(), protocol, host.Idle);
        // what wasn't saved stays in the project's command log (a reopen recovers it), as for a closed editor
        Console.Error.WriteLine($"kettle mcp: the agent left after {server.Calls} call(s)");
        return 0;
    }

    /// <summary><c>--http 127.0.0.1:PORT</c>: MCP's Streamable HTTP transport, for tools that take only a URL. Loopback
    /// only, with a token for this run (or <c>--http-token</c>), written with the URL to the project's
    /// <c>.kettle/mcp-http.json</c>. Serves until Ctrl+C or the process is stopped.</summary>
    static int ServeHttp(McpServer server, EditorAgentHost host, string at, string token, string project)
    {
        int colon = at.LastIndexOf(':');
        if (colon < 0 || !int.TryParse(at[(colon + 1)..], out int port) || port is < 0 or > 65535)
            throw new ArgumentException($"--http {at}: give an address and port, e.g. --http 127.0.0.1:7340 (port 0: any free one)");
        string hostPart = at[..colon].Trim('[', ']');
        var ip = hostPart == "localhost" ? System.Net.IPAddress.Loopback : System.Net.IPAddress.Parse(hostPart);
        token ??= Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        using var term = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, c => { c.Cancel = true; stop.Cancel(); });
        string file = Path.Combine(project, ".kettle", "mcp-http.json");
        try { server.ServeHttp(ip, port, token, stop.Token, p =>
        {
            string url = $"http://{(ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? $"[{ip}]" : ip.ToString())}:{p}/mcp";
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, new System.Text.Json.Nodes.JsonObject { ["url"] = url, ["token"] = token, ["pid"] = Environment.ProcessId }.ToJsonString());
            Console.Error.WriteLine($"kettle mcp: {host.Describe()}; serving MCP over HTTP at {url} (this machine only)");
            Console.Error.WriteLine($"kettle mcp: token {token} (also in {file}); e.g. claude mcp add --transport http kettle {url} --header \"Authorization: Bearer {token}\"");
        }, host.Idle); }
        catch (System.Net.Sockets.SocketException e) { throw new InvalidOperationException($"--http {at}: the port can't be opened ({e.Message}); another program has it, perhaps another kettle mcp. Port 0 takes any free one"); }
        try { File.Delete(file); } catch (IOException) { }
        Console.Error.WriteLine($"kettle mcp: stopped after {server.Calls} call(s)");
        return 0;
    }

    /// <summary>Console output: to stderr always, and kept while a tool call runs (its answer).</summary>
    sealed class CaptureWriter(TextWriter through) : TextWriter
    {
        StringBuilder kept;
        public override Encoding Encoding => Encoding.UTF8;
        public void Begin() => kept = new StringBuilder();
        public string End() { string s = kept?.ToString() ?? ""; kept = null; return s; }
        public override void Write(char value) { through.Write(value); kept?.Append(value); }
        public override void Write(string value) { through.Write(value); kept?.Append(value); }
        public override void WriteLine(string value) { through.WriteLine(value); kept?.Append(value).Append('\n'); }
    }

    sealed class EditorAgentHost : IAgentHost, IDisposable
    {
        readonly string[] args;
        readonly CaptureWriter capture;
        Session session;
        /// <summary>The open project. None is open only after an `open` that failed and couldn't go back either: the tools
        /// say so, and `open` is still there.</summary>
        public Session Session => session ?? throw new InvalidOperationException("no project is open: open one (the open tool, with its folder)");
        ShellHost shells;
        string output;
        readonly Kettle.Shells.ShellInput idle = new() { Pointer = new(-1, -1) };

        public EditorAgentHost(string[] args, CaptureWriter capture)
        {
            this.args = args; this.capture = capture;
            Open(Cli.Arg(args, "--project") ?? ".");
        }

        /// <summary>Opens another project in place of this one. One that can't be opened is refused and this one stays
        /// open (before, the server was left with nothing open, and the next call ended it).</summary>
        public string Open(string folder)
        {
            string was = session?.Project.Root;
            if (was != null)
            {
                try { Project.Load(folder); }
                catch (Exception e) when (e is IOException or FormatException or ArgumentException or InvalidOperationException or UnauthorizedAccessException or System.Text.Json.JsonException)
                {
                    throw new InvalidOperationException($"no Kettle project opens at {folder} ({e.Message}): give a folder with a kettle.project.json; {Path.GetFileName(was)} is still open");
                }
            }
            try { return OpenNow(folder); }
            catch when (was != null)
            {
                OpenNow(was);   // back to the one that was open
                throw;
            }
        }

        string OpenNow(string folder)
        {
            Close();
            string join = Cli.Arg(args, "--join"), token = Cli.Arg(args, "--token");
            if (args.Contains("--attach"))
            {
                // the editor the user is in, through the session `kettle share` serves: its address and an agent's
                // invite are in the project's .kettle; this server edits a copy of its own (two kernels can't share
                // one folder), mirrored as the share's server copy is
                (join, token) = Attachment(folder);
                string copy = Path.Combine(Path.GetFullPath(folder), ".kettle", "agent");
                var (copied, _) = ShareVerb.Mirror(Path.GetFullPath(folder), copy);
                Console.Error.WriteLine($"kettle mcp: attaching to the editor sharing {folder} at {join} (this server's copy: {copy}, {copied} file(s) copied)");
                folder = copy;
            }
            var s = Session.Open(folder, deterministic: true);
            session = s;
            s.Heard += KeepBetween;
            output = Path.Combine(s.Project.Root, "build", "mcp");
            Directory.CreateDirectory(output);
            var (w, h) = Cli.Size(Cli.Arg(args, "--size") ?? "1280x720");
            if (!args.Contains("--no-render")) { s.OpenRenderer(true, w, h); s.KeepReplay(); }   // KeepReplay: `capture clip`
            if (join != null)
                s.Join(join, Cli.Arg(args, "--name") ?? "agent", Enum.Parse<Role>(Cli.Arg(args, "--role") ?? "agent", true),
                    Cli.Arg(args, "--folders")?.Split(',', StringSplitOptions.RemoveEmptyEntries), token);
            Kettle.Shells.SceneCamera.Surface = TerrainGround.Hit;
            shells = new ShellHost(s, 1) { Settings = new Kettle.Shells.EditorSettings(), Panels = Kettle.Shells.PanelMode.All };
            shells.UseTheme("frost");
            shells.Switch(Cli.Arg(args, "--shell") ?? "none");
            Frame();
            return Describe();
        }

        /// <summary>The running share's address and agent invite, or why there's none.</summary>
        static (string at, string token) Attachment(string folder)
        {
            string file = ShareVerb.AttachFile(Path.GetFullPath(folder));
            string none = $"no editor is sharing {Path.GetFullPath(folder)}: open it with `kettle share --project {folder}` (the editor, " +
                          "with a session tools on this machine can attach to), or give --join HOST:PORT --token T";
            if (!File.Exists(file)) throw new InvalidOperationException(none);
            System.Text.Json.Nodes.JsonNode j;
            try { j = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file)); }
            catch (System.Text.Json.JsonException) { j = null; }
            if (j is not System.Text.Json.Nodes.JsonObject || j["pid"] == null || j["at"] == null || j["token"] == null)
                throw new InvalidOperationException($"{file} is only half written: is the share still starting? Try again, or start `kettle share` again");
            int pid = j["pid"].GetValue<int>();
            bool alive;
            try { using var p = System.Diagnostics.Process.GetProcessById(pid); alive = !p.HasExited; }
            catch (ArgumentException) { alive = false; }
            if (!alive) throw new InvalidOperationException(none + $" ({file} is left from a share that ended)");
            return (j["at"]!.GetValue<string>(), j["token"]!.GetValue<string>());
        }

        public string Describe()
        {
            var s = Session;
            string where = s.Client == null ? "local" : $"joined as {s.Client.Name} ({s.Client.Role.ToString().ToLowerInvariant()}) at edit {s.Client.Seq}";
            return $"{s.Project.Name} at {s.Project.Root}, {where}; scene {s.Kernel.ActiveScene ?? "(none)"} with {s.Live.Active?.Count ?? 0} objects, " +
                   $"{(s.Renderer == null ? "no renderer" : $"{s.Device.Width}x{s.Device.Height}")}, shell {shells?.Current?.Name ?? "none"}";
        }

        public Ran Run(string lines)
        {
            shells.WatchTheme();   // a theme file an agent edited shows from its next call (a file's time, once a call)
            var ran = new Ran();
            void Changed(Entry e) => ran.Changes.Add(Describe(e));
            Session.Kernel.Feed.Changed += Changed;
            capture.Begin();
            try
            {
                var runner = new ScriptRunner(Session, shells, lines.Replace("\r", "").Split('\n'), output, keepInput: true) { Who = Who.Agent };
                int frames;
                while ((frames = runner.Advance()) > 0)
                    for (int i = 0; i < frames; i++) Frame();
                Frame();   // the game follows the edits
                if (runner.Failure != null) { ran.Ok = false; ran.Refusal = runner.Failure; }
            }
            finally
            {
                ran.Text = Trim(capture.End());
                if (heardBetween.Count > 0)
                {
                    ran.Text = string.Join("\n", heardBetween) + (ran.Text.Length > 0 ? "\n" + ran.Text : "");
                    heardBetween.Clear();
                }
                Session.Kernel.Feed.Changed -= Changed;
            }
            return ran;
        }

        /// <summary>The script runner's echo, without its line numbers and indents (the agent knows what it sent).</summary>
        static string Trim(string printed)
        {
            var sb = new StringBuilder();
            foreach (var raw in printed.Split('\n'))
            {
                string l = raw.TrimEnd();
                if (l.Length == 0) continue;
                // "   3  set …" (the line echoed with its number) goes; its answer on the next line stays
                if (Echo.IsMatch(l)) continue;
                sb.Append(l.TrimStart()).Append('\n');
            }
            return sb.ToString().TrimEnd();
        }

        static readonly System.Text.RegularExpressions.Regex Echo = new(@"^ {0,3}\d+  \S");

        static string Describe(Entry e)
        {
            string s = $"#{e.Seq} {e.Who.ToString().ToLowerInvariant()}: {e.Label}";
            if (e.Kind is EntryKind.Undo or EntryKind.Redo) s = $"#{e.Seq} {e.Kind.ToString().ToLowerInvariant()} by {e.Who.ToString().ToLowerInvariant()}: {e.Label}";
            if (e.Deltas is { Count: > 0 } d)
                s += " (" + string.Join(", ", d.GroupBy(x => x.Kind).Select(g => $"{g.Count()} {Words(g.Key)}")) + ")";
            return s;
        }

        static string Words(DeltaKind k) => k switch
        {
            DeltaKind.ObjectCreated => "object created", DeltaKind.ObjectDeleted => "object deleted", DeltaKind.ObjectRenamed => "renamed",
            DeltaKind.ObjectMoved => "moved in the hierarchy", DeltaKind.ObjectActive => "shown/hidden", DeltaKind.ComponentAdded => "component added",
            DeltaKind.ComponentRemoved => "component removed", DeltaKind.FieldSet => "field set", DeltaKind.FileCreated => "file created",
            DeltaKind.FileDeleted => "file deleted", DeltaKind.FileMoved => "file moved", _ => k.ToString(),
        };

        public byte[] Screenshot(bool ui, out string about)
        {
            shells.WatchTheme();
            var s = Session;
            var scene = s.Live.Active ?? throw new InvalidOperationException("no scene is running: open one (run `open \"scenes/….scene.json\"`)");
            if (s.Renderer == null) throw new InvalidOperationException("this server runs without a renderer (--no-render): start it without that to take screenshots");
            shells.Frame(new Kettle.Shells.ShellInput { Pointer = shells.Resting });
            string path = Path.Combine(output, "screenshot.png");
            var overlay = s.Renderer.Overlay;
            if (!ui) s.Renderer.Overlay = null;   // the scene alone: no panels, handles or grid
            try { GpuDevice.WritePng(path, s.Renderer.RenderAndRead(scene), s.Device.Width, s.Device.Height); }
            finally { s.Renderer.Overlay = overlay; }
            about = $"{s.Kernel.ActiveScene} at frame {s.Runtime.Frame}, {s.Device.Width}x{s.Device.Height}{(ui ? " with the editor's panels" : "")}" +
                    (shells.Current?.Camera is { } cam ? $", the view on ({cam.Pivot.X:0.##}, {cam.Pivot.Y:0.##}, {cam.Pivot.Z:0.##}) {cam.Distance:0.#} m away" : ", the game's camera");
            return File.ReadAllBytes(path);
        }

        long groupFrom = -1;
        string groupLabel;

        public Ran Group(bool begin, string label)
        {
            var c = Session.Client;
            if (c == null) return Run(begin ? $"begin \"{label.Replace("\"", "'")}\"" : "end");   // the kernel's own group: one entry
            if (begin)
            {
                if (groupFrom >= 0) return new Ran { Ok = false, Refusal = $"\"{groupLabel}\" is still open: end it first (group end)" };
                groupFrom = c.NextEdit; groupLabel = label;
                return new Ran { Text = $"grouping your edits from #{groupFrom} as \"{label}\": end it with group end" };
            }
            if (groupFrom < 0) return new Ran { Ok = false, Refusal = "no group is open: begin one first (group begin with a label)" };
            long from = groupFrom; string name = groupLabel;
            groupFrom = -1;
            var a = c.Group(from, name);
            if (!a.Ok) return new Ran { Ok = false, Refusal = a.Text };
            if (from > c.NextEdit - 1) return new Ran { Text = a.Text };
            // the server answers "grouped" (to everyone) or refuses; wait for it, briefly
            string said = null;
            void Heard(string m) { if ((m.StartsWith(c.Name + ": ", StringComparison.Ordinal) && m.Contains("\"" + name + "\"")) || m.StartsWith("refused: ", StringComparison.Ordinal)) said ??= m; }
            Session.Heard += Heard;
            try
            {
                for (var t = System.Diagnostics.Stopwatch.StartNew(); said == null && t.ElapsedMilliseconds < 5000;)
                {
                    Session.PumpSession();
                    if (said == null) Kettle.Kernel.StreamWire.Arrived.WaitOne(5);
                }
            }
            finally { Session.Heard -= Heard; }
            if (said == null) return new Ran { Ok = false, Refusal = "the session didn't answer the grouping in 5 s: try group end again later, or undo the edits one by one" };
            if (said.StartsWith("refused: ", StringComparison.Ordinal)) return new Ran { Ok = false, Refusal = said["refused: ".Length..] };
            var r = new Ran { Text = said };
            r.Changes.Add($"edits #{from}–#{c.NextEdit - 1} of yours are one step in the undo, \"{name}\"");
            return r;
        }

        public string Help() => Session.Kernel.Run("help", Who.Agent).Text;

        public string Context(string person)
        {
            var s = Session;
            var sb = new StringBuilder();
            string Names(IEnumerable<string> ids)
            {
                var scene = s.Kernel.ActiveScene == null ? null : s.Kernel.Scene;
                var list = ids.Select(t => ObjectId.TryParse(t, out var id) && scene != null && scene.Contains(id) ? $"{scene.PathOf(id)} (#{id})" : "#" + t).ToList();
                return list.Count == 0 ? "nothing" : string.Join(", ", list);
            }
            if (s.Client == null)
            {
                sb.Append("not in a session (start with --attach or --join to see people): this server's own context\n");
                sb.Append("selected: ").Append(Names(s.Kernel.Selection.Selected.Select(id => id.ToString()))).Append('\n');
                if (shells.Current?.Camera is { } c) sb.Append($"camera on ({c.Pivot.X:0.##}, {c.Pivot.Y:0.##}, {c.Pivot.Z:0.##}), {c.Distance:0.#} m away, yaw {c.Yaw:0} pitch {c.Pitch:0}\n");
                return sb.ToString().TrimEnd();
            }
            int n = 0;
            foreach (var (name, (role, online, edits)) in s.Client.People.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (name == s.Client.Name || !online || (person.Length > 0 && name != person)) continue;
                n++;
                sb.Append($"{name} ({role.ToString().ToLowerInvariant()}, {edits} edit{(edits == 1 ? "" : "s")})");
                if (!s.Client.Presence.TryGetValue(name, out var p)) { sb.Append(": nothing shared yet\n"); continue; }
                sb.Append(":\n");
                if (p.Get("scene") is { Kind: ValueKind.String } sc) sb.Append($"  in {sc.AsString}, {(p.Get("mode") is { Kind: ValueKind.String } m ? (m.AsString == "play" ? "playing" : "editing") : "editing")}\n");
                sb.Append("  selected: ").Append(Names(p.Get("selection")?.Items.Select(v => v.AsString) ?? [])).Append('\n');
                if (p.Get("pointer") is { } pt && pt.TryVector3(out var at)) sb.Append($"  pointing at ({at.X:0.##}, {at.Y:0.##}, {at.Z:0.##})\n");
                if (Camera(p) is var (pivot, dist, yaw, pitch)) sb.Append($"  camera on ({pivot.X:0.##}, {pivot.Y:0.##}, {pivot.Z:0.##}), {dist:0.#} m away, yaw {yaw:0} pitch {pitch:0} (screenshot view_of: {name})\n");
                if (p.Get("editing") is { Kind: ValueKind.Object } ed)
                    sb.Append($"  editing {Names([ed.Get("object").AsString])}.{ed.Get("component").AsString}.{ed.Get("field").AsString}\n");
                if (p.Get("doing") is { Kind: ValueKind.String } d) sb.Append($"  doing: {d.AsString}\n");
                if (p.Get("follow") is { Kind: ValueKind.String } f) sb.Append($"  following {f.AsString}\n");
            }
            if (n == 0) return person.Length > 0 ? $"{person} isn't in the session now (context lists who is)" : "nobody else is in the session now";
            return sb.ToString().TrimEnd();
        }

        static (System.Numerics.Vector3 pivot, float distance, float yaw, float pitch)? Camera(Value p)
        {
            if (p.Get("camera") is not { Kind: ValueKind.Object } c || c.Get("pivot") is not { } pv || !pv.TryVector3(out var pivot)) return null;
            return (pivot, (float)c.Get("distance").AsNumber, (float)c.Get("yaw").AsNumber, (float)c.Get("pitch").AsNumber);
        }

        public string ViewOf(string person)
        {
            var c = Session.Client ?? throw new InvalidOperationException("not in a session: view_of needs --attach or --join");
            if (!c.Presence.TryGetValue(person, out var p) || Camera(p) is not var (pivot, dist, yaw, pitch))
                throw new InvalidOperationException($"{person} hasn't shared a camera (they need an editor view open; context lists who has)");
            if (shells.Current?.Camera == null) shells.Switch("level");   // a view to aim, as theirs
            return FormattableString.Invariant($"{pivot.X} {pivot.Y} {pivot.Z} {dist} {yaw} {pitch}");
        }

        void Frame()
        {
            Session.PumpSession();
            Session.FollowGame();
            Session.Runtime.Tick(0);
            shells.Frame(idle);
        }

        /// <summary>Between calls: a joined copy keeps taking in the session (the game moves on only when asked).</summary>
        public void Idle()
        {
            if (session?.Client == null) return;
            between = true;
            try { Session.PumpSession(); }
            finally { between = false; }
            Session.FollowGame();
        }

        // What the session said while no call was running ("claude saved the shared project", "bo joined"): kept for the
        // next call's answer. Pumped during a call it's in that call's output already; pumped between calls it would
        // otherwise reach only the log, never the agent.
        readonly List<string> heardBetween = new();
        bool between;
        void KeepBetween(string m) { if (between) heardBetween.Add("session: " + m); }

        void Close()
        {
            shells?.Dispose(); shells = null;
            session?.Dispose(); session = null;
        }

        public void Dispose() => Close();
    }
}
