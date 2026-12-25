using System.Reflection;
using System.Runtime.Loader;
using Kettle;
using Kettle.Kernel;
using Kettle.Pipeline;
using Kettle.Pipeline.Shaders;
using Kettle.Platform;
using Kettle.Render;

/// <summary>One open project in the editor: the kernel (saved data), the game's scripts compiled and loaded, the
/// live runtime following the kernel, and (when asked) a GPU device and renderer.</summary>
sealed class Session : IDisposable, Kettle.Kernel.IViews
{
    public readonly Project Project;
    public readonly Kernel Kernel;
    public readonly Runtime Runtime;
    public readonly LiveBridge Live;
    public Assembly Scripts => ScriptHost?.Assembly;
    public readonly ScriptHost ScriptHost;
    public GpuDevice Device { get; private set; }
    public SceneRenderer Renderer { get; private set; }
    public Func<string, ShaderStage, byte[]> Shaders { get; private set; }
    /// <summary>The shared session this editor joined (`--join`), or null.</summary>
    public SessionClient Client { get; private set; }

    public void Join(string address, string name, Role role, string[] folders, string token = null)
    {
        Client = new SessionClient(Kernel, SessionDial.Connect(address, token), name, role, folders, token) { Redial = () => SessionDial.Connect(address, token) };
        if (!Wait(() => Client.Welcomed || Client.Ended != null, 10)) throw new InvalidOperationException($"no answer from {address}");
        if (Client.Ended != null) throw new InvalidOperationException($"{address}: {Client.Ended}");
        if (Client.Project != null && Project.Name != Client.Project) Log.Warn($"this copy is {Project.Name}, the session holds {Client.Project}");
        Log.Info($"joined {address} as {Client.Name} ({Client.Role.ToString().ToLowerInvariant()}) at edit {Client.Seq}");
        GoToSessionScene();
    }

    /// <summary>A joiner ends with just the scene the game is in for the others: the welcome opens every scene the
    /// session holds (Bards: the Menu beside the Overworld), so once someone already there says where they are (the
    /// one playing first), their scene opens alone, as picking a scene does. Nobody there yet: as it was.</summary>
    void GoToSessionScene(double seconds = 1.5)
    {
        string scene = null;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            PumpSession();
            scene = SessionScene();
            if (scene != null) break;
            Thread.Sleep(5);
        }
        if (scene == null) return;
        if (scene != Kernel.ActiveScene && !Run("open " + Kettle.Shells.Lines.Quote(scene), Who.Shell).Ok) return;
        foreach (var other in Kernel.Workspace.OpenScenes.ToArray())
            if (other != scene) Run("close " + Kettle.Shells.Lines.Quote(other), Who.Shell);
        Log.Info($"joined where the others are: {scene}");
    }

    /// <summary>The scene of someone already in the session (whoever is playing first), if it's one of the project's.</summary>
    string SessionScene()
    {
        string any = null;
        foreach (var (name, p) in Client.Presence)
        {
            if (name == Client.Name || p.Get("scene") is not { Kind: ValueKind.String } sv) continue;
            string scene = sv.AsString;
            if (Kernel.Workspace.Files.Get(scene) == null && !Kernel.Workspace.Scenes.ContainsKey(scene)) continue;
            bool playing = p.Get("mode") is { Kind: ValueKind.String } mode ? mode.AsString == "play" : p.Get("playing") is { Kind: ValueKind.Bool } pl && pl.AsBool;
            if (playing) return scene;
            any ??= scene;
        }
        return any;
    }

    /// <summary>A command line: through the shared session when joined, else straight to the kernel.</summary>
    public Answer Run(string line, Who who) => Client != null ? Client.Run(line, who) : Kernel.Run(line, who);

    /// <summary>Each message from the shared session as it comes (the shown shell says the ones meant for you).</summary>
    public Action<string> Heard;

    /// <summary>Takes in the session's messages (call once a frame).</summary>
    public void PumpSession()
    {
        if (Client == null) return;
        Client.Pump();
        foreach (var m in Client.Messages) { Log.Info("session: " + m); Heard?.Invoke(m); }
        Client.Messages.Clear();
    }

    /// <summary>Waits (pumping the session) until the server has handled everything sent so far.</summary>
    public void Sync(double seconds = 30)
    {
        if (Client == null) return;
        Client.Ping();
        if (!Wait(() => Client.Settled, seconds)) throw new InvalidOperationException($"the session didn't answer in {seconds} s ({Client.Describe()})");
    }

    /// <summary>Waits until the shared order has reached edit <paramref name="seq"/>.</summary>
    public void Await(long seq, double seconds = 60)
    {
        if (Client == null) throw new InvalidOperationException("not in a shared session (--join)");
        if (!Wait(() => Client.Seq >= seq, seconds)) throw new InvalidOperationException($"the session didn't reach edit {seq} in {seconds} s ({Client.Describe()})");
    }

    bool Wait(Func<bool> done, double seconds)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done())
        {
            if (clock.Elapsed.TotalSeconds > seconds) return false;
            Thread.Sleep(2);
            PumpSession();
        }
        return true;
    }

    /// <summary>Live capture of the view, while one runs (`capture start`, F9 in the window).</summary>
    public Kettle.Capture.LiveCapture Capture;

    /// <summary>Renders the active scene (or nothing) this frame, feeding the live capture if one runs.</summary>
    public void RenderFrame()
    {
        if (Live.Active == null) return;
        Renderer.Render(Live.Active, Capture?.Readback);
        Capture?.Frame();
    }

    public string StartCapture(string path)
    {
        if (Renderer == null) throw new InvalidOperationException("no renderer (run without --no-render)");
        if (Capture != null) throw new InvalidOperationException("a capture is already running: " + Capture.Path);
        Capture = new Kettle.Capture.LiveCapture(Renderer, path, (int)Math.Round(1 / Runtime.FrameStep));
        Capture.Lossless = Device.Headless;   // a scripted run keeps every frame
        return path;
    }

    // the kernel's `shot` and `capture` commands (shells, kettle mcp): the view as the script runner's lines take it
    string Kettle.Kernel.IViews.Shot(string path)
    {
        var scene = Live.Active ?? throw new Kettle.Kernel.CommandError("no scene is running");
        if (Renderer == null) throw new Kettle.Kernel.CommandError("no renderer (run without --no-render)");
        if (InShellFrame)
        {
            // a shell's button sent it while the shell draws: its UI is half drawn, so it's taken once the frame is
            heldShot = path;
            return $"shot → {path} (after this frame)";
        }
        GpuDevice.WritePng(path, Renderer.RenderAndRead(scene), Device.Width, Device.Height);
        return $"shot → {path} (frame {Runtime.Frame})";
    }

    /// <summary>True while a shell draws its frame (the shell host sets it).</summary>
    public bool InShellFrame;
    string heldShot;

    /// <summary>The shot a shell asked for during its frame, taken now that the frame is drawn.</summary>
    public void TakeHeldShot()
    {
        while (heldPictures.Count > 0) { var (v, f) = heldPictures[0]; heldPictures.RemoveAt(0); DrawChange(v, f); }
        if (heldShot == null) return;
        string path = heldShot;
        heldShot = null;
        if (Live.Active is not { } scene || Renderer == null) return;
        try
        {
            GpuDevice.WritePng(path, Renderer.RenderAndRead(scene), Device.Width, Device.Height);
            Log.Info($"shot → {path} (frame {Runtime.Frame})");
        }
        catch (IOException e) { Log.Warn($"shot not written: {e.Message}"); }
    }

    readonly List<(Kettle.Kernel.ChangeView, string)> heldPictures = new();

    /// <summary>A change's before and after for the Changes panel (goal 9), as `kettle pictures` draws them; null with
    /// no renderer. During a shell's frame they're drawn once it's done.</summary>
    string Kettle.Kernel.IViews.ChangePictures(Kettle.Kernel.ChangeView view, string folder)
    {
        if (Renderer == null) return null;
        if (InShellFrame) { heldPictures.Add((view, folder)); return Path.Combine(folder, "compare.png") + " (after this frame)"; }
        return DrawChange(view, folder);
    }

    string DrawChange(Kettle.Kernel.ChangeView view, string folder)
    {
        var loaded = new List<LiveScene>();
        try
        {
            var report = Kettle.Capture.ScenePictures.Make(Renderer, data => { var s = Runtime.Load(data, view.Scene); loaded.Add(s); return s; },
                view.Before, view.After, view.Focus, folder, 640, 360, view.BeforeName, view.AfterName);
            foreach (var p in report.Problems) Log.Warn($"{view.Scene}: {p}");
            return report.Compare;
        }
        finally { foreach (var s in loaded) Runtime.Unload(s); }
    }

    string Kettle.Kernel.IViews.StartCapture(string path)
    {
        try { return StartCapture(path); }
        catch (InvalidOperationException e) { throw new Kettle.Kernel.CommandError(e.Message); }
    }

    string Kettle.Kernel.IViews.StopCapture()
    {
        try { return StopCapture(); }
        catch (InvalidOperationException e) { throw new Kettle.Kernel.CommandError(e.Message); }
    }

    string Kettle.Kernel.IViews.Mark(string label)
    {
        var c = Capture ?? throw new Kettle.Kernel.CommandError("no capture is running (capture start first)");
        c.Mark(label);
        return $"marked \"{label}\" at frame {c.Rendered}";
    }

    public string StopCapture()
    {
        var c = Capture ?? throw new InvalidOperationException("no capture is running");
        Capture = null;
        c.Dispose();
        return $"{c.Path}: {c.Written} frames written, {c.Dropped} dropped";
    }

    Session(Project project, Kernel kernel, Runtime runtime, LiveBridge live, ScriptHost scripts)
    {
        Project = project; Kernel = kernel; Runtime = runtime; Live = live; ScriptHost = scripts;
        kernel.Views = this;
    }

    /// <summary>The always-on replay buffer behind <c>capture clip</c> (Kettle.Capture): the run's input and frame steps
    /// since Play, in memory fixed at start. Kept from the session's first frame (KeepReplay).</summary>
    public Kettle.Capture.ReplayBuffer Replay { get; private set; }

    /// <summary>Starts the replay buffer (the editor's window and kettle mcp; an offline render plays its own input).</summary>
    public void KeepReplay()
    {
        if (Replay != null) return;
        Replay = new Kettle.Capture.ReplayBuffer().Attach(Runtime);
        standby = ClipStandby.Attach(this, Replay);   // a clip after a long session runs on from a standby (goal 4)
    }

    ClipStandby standby;

    // `capture clip` and `capture social`: the buffer's run written beside the clip, then rendered offline by another
    // kettle (the editor keeps running): clip.input, clip.steps, render.log, then the masters and manifest.json
    string Kettle.Kernel.IViews.Clip(string folder, Kettle.Kernel.ClipOptions o)
    {
        var buffer = Replay ?? throw new Kettle.Kernel.CommandError("this session keeps no replay buffer");
        if (buffer.Frames == 0) throw new Kettle.Kernel.CommandError("nothing has played since Play: the replay buffer is empty");
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        string input = Path.Combine(folder, "clip.input"), steps = Path.Combine(folder, "clip.steps");
        File.WriteAllText(input, buffer.InputText());
        buffer.Steps().Save(steps);
        var args = new List<string> { "render", "--project", Project.Root, "--replay", input, "--steps", steps, "--frames", buffer.Frames.ToString(inv), "--out", folder };
        if (Kernel.ActiveScene != null) { args.Add("--scene"); args.Add(Kernel.ActiveScene); }
        if (double.IsFinite(o.Seconds)) { args.Add("--seconds"); args.Add(o.Seconds.ToString("R", inv)); }
        if (o.Social != null) { args.Add("--social"); args.Add(o.Social); }
        else if (Device != null) { args.Add("--size"); args.Add($"{Device.Width & ~1}x{Device.Height & ~1}"); }
        if (!o.Ui) { args.Add("--layers"); args.Add("no-ui"); }
        if (o.Mp4) args.Add("--mp4");
        string what = o.Social != null ? $"{o.Social} " : "";
        string length = double.IsFinite(o.Seconds) ? $"the last {o.Seconds.ToString("0.#", inv)} s" : "the preset's longest";
        double seconds = o.Social != null ? Kettle.Capture.SocialPreset.Find(o.Social).Length(double.IsFinite(o.Seconds) ? o.Seconds : double.MaxValue, out _) : o.Seconds;
        if (double.IsFinite(seconds) && standby != null && standby.TryClip(args.Skip(1).ToList(), buffer.FrameSecondsAgo(seconds), folder, code =>
            {
                Log.Info($"clip {(code == 0 ? "ready" : "failed (see render.log)")}: {folder}");
            }))
            return $"{what}clip of {length} of {buffer.Seconds.ToString("0.#", inv)} s played → {folder} (rendering in the background from the standby re-run; manifest.json when done)";
        RenderInBackground(args, folder);
        return $"{what}clip of {length} of {buffer.Seconds.ToString("0.#", inv)} s played → {folder} (rendering in the background; manifest.json when done)";
    }

    /// <summary>Renders a clip from the start in another kettle (the editor keeps running); its output in render.log.</summary>
    void RenderInBackground(List<string> args, string folder)
    {
        string exe = Environment.ProcessPath ?? "kettle";
        var psi = new System.Diagnostics.ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) psi.ArgumentList.Add(typeof(Session).Assembly.Location);
        foreach (var a in args) psi.ArgumentList.Add(a);
        var log = new StreamWriter(Path.Combine(folder, "render.log")) { AutoFlush = true };
        var p = new System.Diagnostics.Process { StartInfo = psi, EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (log) log.WriteLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (log) log.WriteLine(e.Data); };
        p.Exited += (_, _) => { lock (log) { log.WriteLine($"exit {p.ExitCode}"); log.Dispose(); } Log.Info($"clip {(p.ExitCode == 0 ? "ready" : "failed (see render.log)")}: {folder}"); };
        p.Start();
        p.StandardInput.Close();
        p.BeginOutputReadLine(); p.BeginErrorReadLine();
    }

    /// <summary>Opens the project, compiles its scripts and starts its first scene. Deterministic sessions run every
    /// frame at the same fixed step whatever the wall clock does (scripts and checks use this).</summary>
    /// <param name="captureAudio">Keep every sample the game mixes (offline only): for a script's <c>wav</c> or an
    /// offline render's sound. Off otherwise, since the kept sound grows for as long as the game runs.</param>
    public static Session Open(string folder, bool deterministic, bool captureAudio = false) => Open(Prepare(folder), deterministic, captureAudio);

    /// <summary>A project read and its scripts compiled, nothing running yet: the slow part of opening one the first
    /// time (its files indexed, every script compiled), which touches no window, device or runtime.</summary>
    public sealed record Prepared(Project Project, Kernel Kernel, ScriptHost Scripts) : IDisposable
    {
        /// <summary>For one that is never opened (<see cref="Open(Prepared, bool, bool)"/> takes it over).</summary>
        public void Dispose() { Kernel.Dispose(); Scripts?.Dispose(); }
    }

    /// <summary>Reads a project and compiles its scripts, on any thread (the start window does it on a worker, so it
    /// stays up meanwhile); then <see cref="Open(Prepared, bool, bool)"/> on the main thread. With
    /// <paramref name="brokenScripts"/> (the editor's window) scripts that don't compile don't keep it from opening: the
    /// errors are logged, and the first reload that compiles brings the scripts in.</summary>
    public static Prepared Prepare(string folder, bool brokenScripts = false)
    {
        var project = Project.Load(folder);
        var kernel = Kettle.Kernel.Kernel.Open(project.Root);
        try
        {
            var host = project.Scripts == null ? null : new ScriptHost(project.PathOf(project.Scripts), project.Name + ".Scripts",
                new[] { typeof(Behaviour).Assembly, typeof(Shape).Assembly, typeof(Kettle.Physics.Collider).Assembly, typeof(Kettle.Audio.AudioSource).Assembly, typeof(InputRecording).Assembly, typeof(PlatformInfo).Assembly, typeof(Kettle.Net.NetworkObject).Assembly, typeof(Kettle.Animation.Animator).Assembly, typeof(Kettle.Terrain.Terrain).Assembly, typeof(Kettle.GameUI.Ui).Assembly, typeof(Kettle.GameUI.GameUiModule).Assembly, typeof(Kettle.XR.XrOrigin).Assembly }.Select(a => a.Location),
                plugins: project.Plugins == null ? null : project.PathOf(project.Plugins), cache: Path.Combine(project.Root, ".kettle", "cache", "scripts"));
            host?.Load(orNone: brokenScripts);
            if (host?.Assembly != null) Log.Info($"{(host.FromCache ? "loaded" : "compiled")} {host.Files} script file{(host.Files == 1 ? "" : "s")}{(host.FromCache ? " (compiled before, from the cache)" : "")}");
            return new Prepared(project, kernel, host);
        }
        catch
        {
            kernel.Dispose();
            throw;
        }
    }

    public static Session Open(Prepared prepared, bool deterministic, bool captureAudio = false)
    {
        var (project, kernel, host) = prepared;
        // the game's shader and property names (shader-map.json, a port's), before any scene, material or script uses them
        int aliased = Kettle.Render.ShaderMap.Load(project.Root);
        if (aliased > 0) Log.Info($"shader map: {aliased} name(s)");
        try
        {
            var scripts = host?.Assembly;
            var runtime = new Runtime { Deterministic = deterministic, Editing = true };   // the editor: OnValidate as things load and change
            if (host != null) runtime.FreshStatics = () => host.Fresh(runtime);   // Play starts the scripts' statics over
            RenderModule.Register(runtime.Types);
            Kettle.Physics.PhysicsModule.Register(runtime, projectRoot: project.Root);
            Kettle.Net.NetModule.Register(runtime);
            Kettle.Animation.AnimationModule.Register(runtime);
            // as the player does: StreamingAssets beside the project (Bards' SoundFonts) and its Unity .inputactions
            Application.streamingAssetsPath = Path.Combine(project.Root, "StreamingAssets");
            Kettle.Terrain.TerrainModule.Register(runtime, project.Root);
            int inputAssets = Kettle.InputSystem.InputActionAsset.LoadAll(project.Root);
            if (inputAssets > 0) Log.Info($"input: {inputAssets} action asset(s)");
            Kettle.GameUI.GameUiModule.Register(runtime);
            Kettle.XR.XrModule.Register(runtime);
            Kettle.Audio.AudioModule.Register(runtime, project.Root, offline: deterministic).Capture = captureAudio;
            // SceneManager.LoadScene by name or path reads the project's scenes, as the player does
            runtime.FindScene = name =>
            {
                string path = project.Scenes.FirstOrDefault(p => p == name || Runtime.SceneName(p) == name);
                return path == null ? null : (path, kernel.Workspace.Open(path).Data);
            };
            runtime.FindPrefab = path => File.Exists(project.PathOf(path)) ? SceneFormat.Load(project.PathOf(path)) : null;
            // converted assets (meshes, materials, Resources.Load) read from the project, as the player does
            runtime.ReadFile = path => File.Exists(project.PathOf(path)) ? File.ReadAllBytes(project.PathOf(path)) : null;
            Resources.Loader = runtime.Resource;
            int types = scripts != null ? runtime.Types.Register(scripts) : 0;
            if (scripts != null) runtime.WatchStatics(scripts);
            runtime.Boot(MakeGame(scripts, project.Game));
            var live = new LiveBridge(kernel, runtime);
            if (kernel.ActiveScene != null) live.Start();
            Log.Info($"{project.Name}: {types} script types, scene {kernel.ActiveScene ?? "(none)"} with {live.Active?.Count ?? 0} objects");
            return new Session(project, kernel, runtime, live, host);
        }
        catch
        {
            prepared.Dispose();
            throw;
        }
    }

    static Game MakeGame(Assembly scripts, string name)
    {
        if (scripts == null || string.IsNullOrEmpty(name)) return null;
        var t = scripts.GetTypes().FirstOrDefault(x => x.Name == name && typeof(Game).IsAssignableFrom(x));
        if (t == null) { Log.Warn($"game class {name} isn't in the scripts"); return null; }
        // its constructor is the game's code: what it throws is reported, and the project opens without it
        try { return (Game)Activator.CreateInstance(t); }
        catch (Exception e) { Log.Error($"game class {name} couldn't be made: {(e as TargetInvocationException)?.InnerException ?? e}"); return null; }
    }

    string followedOpen, followedGame;

    /// <summary>Keeps the editor and the game on the same scene (call once a frame, before the game's tick). Opening a
    /// scene in the editor loads it live in place of every scene the game has (its DontDestroyOnLoad objects too); the game loading another of the project's
    /// scenes (SceneManager.LoadScene: the menu starting the level) opens that one in the editor, so the hierarchy,
    /// inspector and view follow the game.</summary>
    public void FollowGame()
    {
        string open = Kernel.ActiveScene;
        if (open != followedOpen)
        {
            followedOpen = open;
            if (open != null && Runtime.Scene(open) == null)
            {
                // the editor opening a scene starts its game afresh, as Unity's Play does: nothing kept from the scene
                // before (the menu's DontDestroyOnLoad Network Manager would stop the Overworld's offline spawner)
                foreach (var s in Runtime.Scenes.ToList()) Runtime.Unload(s);
                Runtime.ActiveScene = Live.Start(open);
            }
        }
        else
        {
            string game = Runtime.ActiveScene?.path;
            if (game != null && game != open && game != followedGame && Project.Scenes.Contains(game))
            {
                var a = Kernel.Run("open " + Kettle.Shells.Lines.Quote(game), Who.Shell);
                if (a.Ok)
                {
                    // the game went there alone: the editor's other open scenes close, as picking a scene does (Menu → Overworld)
                    foreach (var other in Kernel.Workspace.OpenScenes.ToArray())
                        if (other != game) Kernel.Run("close " + Kettle.Shells.Lines.Quote(other), Who.Shell);
                    followedOpen = Kernel.ActiveScene;
                    Log.Info($"the game went to {game}: the editor follows");
                }
                else Log.Warn($"the game went to {game}, which the editor can't open: {a.Text}");
            }
        }
        followedGame = Runtime.ActiveScene?.path;
    }

    /// <summary>Hot reload: the scripts compiled again and swapped in under the running game. Null (old code kept)
    /// if they don't compile.</summary>
    public SwapReport ReloadScripts()
    {
        bool first = ScriptHost?.Assembly == null;
        var report = ScriptHost?.Reload(Runtime);
        if (first && report != null)   // the project opened with scripts that didn't compile: what opening would have done
            Runtime.Boot(MakeGame(ScriptHost.Assembly, Project.Game));
        return report;
    }

    /// <summary>Makes the GPU device and renderer: a window, or an offscreen target when headless.</summary>
    public void OpenRenderer(bool headless, int width, int height)
    {
        if (Renderer != null) return;
        Device = new GpuDevice(headless, width, height, Project.Name);
        Log.Info($"GPU: {Device.Driver} ({Device.Adapter})");
        var cache = new ContentCache(Path.Combine(Project.Root, ".kettle", "cache"));
        Shaders = ShaderCompiler.Library(Builder.EngineRoot(), Device.Bytecode, cache, projectRoot: Project.Root);
        Renderer = new SceneRenderer(Device, Shaders, Device.Width, Device.Height)
        {
            ContentRoot = Project.Root, ModelLoader = Kettle.Render.Import.RenderCookers.EditorLoader(Project.Root),
        };
    }

    public void Dispose()
    {
        if (Capture != null) Log.Info("capture: " + StopCapture());
        Replay?.Detach();
        standby?.Dispose();
        if (Client != null) { Client.Leave(); Client.Dispose(); }
        Runtime.System<Kettle.Audio.AudioSystem>()?.Dispose();   // before the device, which shuts SDL down
        Renderer?.Dispose();
        Device?.Dispose();
        Kernel.Dispose();
        Runtime.System<Kettle.Physics.PhysicsSystem>()?.Dispose();
        ScriptHost?.Dispose();
    }
}
