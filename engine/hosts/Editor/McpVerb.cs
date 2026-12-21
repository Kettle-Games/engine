using System.Text;
using Kettle;
using Kettle.Kernel;
using Kettle.Mcp;
using Kettle.Platform;

/// <summary>
/// <c>kettle mcp [--project DIR] [--join HOST --token T [--name N] [--role agent|editor]] [--size WxH] [--shell none|level|studio] [--no-render]</c>:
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
        Console.Error.WriteLine($"kettle mcp: {host.Describe()}; serving on stdin/stdout");
        server.Serve(Console.OpenStandardInput(), protocol, host.Idle);
        // what wasn't saved stays in the project's command log (a reopen recovers it), as for a closed editor
        Console.Error.WriteLine($"kettle mcp: the agent left after {server.Calls} call(s)");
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
        public Session Session { get; private set; }
        ShellHost shells;
        string output;
        readonly Kettle.Shells.ShellInput idle = new() { Pointer = new(-1, -1) };

        public EditorAgentHost(string[] args, CaptureWriter capture)
        {
            this.args = args; this.capture = capture;
            Open(Cli.Arg(args, "--project") ?? ".");
        }

        public string Open(string folder)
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
            Session = s;
            output = Path.Combine(s.Project.Root, "build", "mcp");
            Directory.CreateDirectory(output);
            var (w, h) = Cli.Size(Cli.Arg(args, "--size") ?? "1280x720");
            if (!args.Contains("--no-render")) s.OpenRenderer(true, w, h);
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
            var j = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!;
            int pid = j["pid"]!.GetValue<int>();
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
            var ran = new Ran();
            void Changed(Entry e) => ran.Changes.Add(Describe(e));
            Session.Kernel.Feed.Changed += Changed;
            capture.Begin();
            try
            {
                var runner = new ScriptRunner(Session, shells, lines.Replace("\r", "").Split('\n'), output) { Who = Who.Agent };
                int frames;
                while ((frames = runner.Advance()) > 0)
                    for (int i = 0; i < frames; i++) Frame();
                Frame();   // the game follows the edits
                if (runner.Failure != null) { ran.Ok = false; ran.Refusal = runner.Failure; }
            }
            finally
            {
                ran.Text = Trim(capture.End());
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

        public string Help() => Session.Kernel.Run("help", Who.Agent).Text;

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
            if (Session.Client == null) return;
            Session.PumpSession();
            Session.FollowGame();
        }

        void Close()
        {
            shells?.Dispose(); shells = null;
            Session?.Dispose(); Session = null;
        }

        public void Dispose() => Close();
    }
}
