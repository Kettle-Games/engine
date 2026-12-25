using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Kettle;
using Kettle.Platform;
using Kettle.Render;

// kettle-player: runs a built game from the content folder beside it. No editor code is in this program.
// Opens a window and plays; or headless: --frames N runs N frames, --shot x.png renders and saves the last one,
// --dump state.json writes the live state, --wav sound.wav writes what it heard (rendered in step with the frames).
// --look "x,y,z>x,y,z" takes the shot from that eye toward that point. --record-input FILE keeps every frame's input (F8 marks a moment for shot lists); --replay-input FILE plays one back
// (with --deterministic, the same run). --xr plays in a headset through the system's OpenXR runtime, as a headset build
// (build.json's window "xr", the quest target) does unless --flat. The window opens as build.json beside it says (the target's resolution,
// windowed or fullscreen), or as the last run left it (F11 or Alt+Enter toggles borderless fullscreen); --windowed and --fullscreen override it. The log also goes to player.log in the per-user
// folder (Application.persistentDataPath), the last run's to player-prev.log; the install folder is never written.
#if KETTLE_IOS
return IosApp.Run(args);   // hosts/PlayerIos: UIKit owns the main thread, SDL starts the game from it
#elif !KETTLE_ANDROID      // hosts/PlayerAndroid: SDL's activity starts the game (Player.Run) on its own thread
return Player.Run(args);
#endif

static class Player
{
    /// <summary>The models of the scenes being loaded, read ahead for the renderer.</summary>
    static ModelPrefetch prefetch;

    public static int Run(string[] args)
    {
        var sw = Stopwatch.StartNew();
        if (args.Contains("--version")) { Console.WriteLine($"kettle-player {KettleInfo.Version} {PlatformInfo.Describe()}"); return 0; }
        string content = ArgValue(args, "--content") ?? Beside("content");
        try
        {
            var project = Project.Load(content);
            Application.productName = project.Name;
            LogToUserFolder();
            CrashReport.Install("kettle-player", Application.persistentDataPath);   // a crash file beside the log
            if (CrashReport.Unseen() is { } crashed) Log.Warn("the last run crashed; its report is " + crashed);
            Log.Info($"kettle-player {KettleInfo.Version}: {project.Name} on {PlatformInfo.Describe()}");
            if (args.Length > 0) Log.Info("arguments: " + string.Join(' ', args));
            if (args.Contains("--profile") || Environment.GetEnvironmentVariable("KETTLE_PROFILE") == "1")
                Log.Info(Profiler.Start(out var noTracy) ? "profiling: Tracy is listening (open Tracy's viewer and connect)" : "not yet: profiling here (" + noTracy + ")");
            int aliased = ShaderMap.Load(project.Root);   // the game's shader and property names, before any is used
            if (aliased > 0) Log.Info($"shader map: {aliased} name(s)");
            var runtime = new Runtime { Deterministic = args.Contains("--deterministic") };
            RenderModule.Register(runtime.Types);
            bool physics = Kettle.Physics.PhysicsModule.Available;
            using var physicsSystem = Kettle.Physics.PhysicsModule.Register(runtime, simulate: physics, projectRoot: project.Root);
            if (!physics) Log.Warn("not yet: physics on " + PlatformInfo.Target + " (no Jolt library for it); bodies stay where they are");
            var net = Kettle.Net.NetModule.Register(runtime);
            Kettle.Animation.AnimationModule.Register(runtime);
            Application.streamingAssetsPath = Path.Combine(project.Root, "StreamingAssets");
            Kettle.Terrain.TerrainModule.Register(runtime, project.Root);
            int inputAssets = Kettle.InputSystem.InputActionAsset.LoadAll(project.Root);   // Unity .inputactions the converter brought over
            if (inputAssets > 0) Log.Info($"input: {inputAssets} action asset(s)");
            var gameUi = Kettle.GameUI.GameUiModule.Register(runtime);
            var xrRig = Kettle.XR.XrModule.Register(runtime);
            string shot = ArgValue(args, "--shot");
            // --snap "file.png@frame": a picture during the run, at that frame (may be given more than once; a playthrough's
            // steps, each pictured)
            var snaps = FrameArgs(args, "--snap", 0);
            bool headless = args.Contains("--headless") || ArgValue(args, "--frames") != null || shot != null || snaps.Count > 0;
            using var audio = Kettle.Audio.AudioModule.Register(runtime, project.Root, offline: headless);
            // headless mixes in step with the frames; what it mixes is kept only for --wav (a long or hosted run kept
            // 23 MB a minute otherwise)
            audio.Capture = ArgValue(args, "--wav") != null;
            var recording = ArgValue(args, "--replay-input") is { } replay ? InputRecording.Load(replay) : null;
            if (recording != null) recording.Play();
            else if (ArgValue(args, "--record-input") != null) recording = InputRecording.Record();
            int types = runtime.Types.Register(typeof(Player).Assembly);
            runtime.WatchStatics(typeof(Player).Assembly);
            runtime.ReadFile = path => File.Exists(Path.Combine(project.Root, path)) ? File.ReadAllBytes(Path.Combine(project.Root, path)) : null;
            Resources.Loader = runtime.Resource;
            prefetch = new ModelPrefetch(project.Root);
            var scenesAhead = new ScenesAhead(project.Root, runtime);
            runtime.FindPrefab = scenesAhead.Prefab;   // parsed on a worker if a scene read ahead named it, else now
            runtime.FindScene = name =>
            {
                string path = project.Scenes.FirstOrDefault(p => p == name || Runtime.SceneName(p) == name);
                if (path == null) return null;
                var data = scenesAhead.Load(path);   // read on a worker while the first scene played
                prefetch.Start(data);   // its models read on workers while the scene is built
                return (path, data);
            };
            var (resolution, window, qualityName) = BuildSettings();
            qualityName = ArgValue(args, "--quality") ?? qualityName;
            var quality = RenderQuality.High;
            if (qualityName != null && !SceneRenderer.TryParseQuality(qualityName, out quality)) { Log.Warn($"quality \"{qualityName}\" isn't low, medium, high or ultra: high"); quality = RenderQuality.High; }
            QualitySettings.SetQualityLevel((int)quality);   // before the game starts, so it sees its level
            SteamRooms(args, net);   // before the game's scripts run: its own Host and Join buttons then go through Steam
            runtime.Boot(MakeGame(project.Game));
            int onLoad = runtime.InitializeOnLoad(typeof(Player).Assembly);
            if (onLoad > 0) Log.Info($"{onLoad} RuntimeInitializeOnLoadMethod method(s)");
            LiveScene scene = null;
            if (project.StartScene != null)
            {
                var data = SceneFormat.Load(Path.Combine(project.Root, project.StartScene));
                prefetch.Start(data);
                scene = runtime.Load(data, project.StartScene);
            }
            scenesAhead.Start(project.Scenes, project.StartScene);   // the rest, on workers, ready for the game's LoadScene
            Log.Info($"startup: {sw.Elapsed.TotalMilliseconds:F1} ms ({types} script types, {scene?.Count ?? 0} objects)");
            if (!StartNetwork(args, net, project)) return 1;

            var (w, h) = Size(ArgValue(args, "--size") ?? (headless ? "1280x720" : resolution ?? "1600x900"));
            // --fullscreen or --windowed, else how the last run left it (F11, Alt+Enter, the game's settings), else build.json
            bool fullscreen = args.Contains("--fullscreen") || (!args.Contains("--windowed")
                && (!headless && WindowRequests.Remembered() is { } kept ? kept : window == "fullscreen"));
            string shaders = Path.Combine(project.Root, "shaders");
            Exception lost = null;
            // --xr, or a headset build (build.json's window "xr", the quest target) unless --flat: in the headset
            bool xrAsked = args.Contains("--xr"), xrBuilt = window == "xr" && !args.Contains("--flat") && !headless;
            if (xrAsked || xrBuilt)
            {
                int? code = RunXr(project, runtime, xrRig, scene, shaders, int.Parse(ArgValue(args, "--frames") ?? "0"), quality);
                if (code != null || xrAsked)
                {
                    audio.Dispose();
                    net.Shutdown();
                    return code ?? 1;
                }
                Log.Warn("XR: no runtime answered; playing in a flat window");
            }
            if (headless)
            {
                int frames = int.Parse(ArgValue(args, "--frames") ?? "1");
                bool realtime = args.Contains("--realtime");
                double pacedFrom = -1; int pacedFrame = 0;
                GpuDevice device = null;
                SceneRenderer renderer = null;
                if (shot != null || snaps.Count > 0)
                {
                    device = new GpuDevice(headless: true, w, h, project.Name);
                    Log.Info($"GPU: {device.Driver} ({device.Adapter})");
                    renderer = new SceneRenderer(device, CookedShaders.From(shaders, device.Bytecode), w, h) { ContentRoot = project.Root, Quality = quality, ModelLoader = prefetch.Load };
                }
                using var uploads = renderer != null ? prefetch.UploadWith(runtime, renderer) : null;
                gameUi.Width = w; gameUi.Height = h; Screen.width = w; Screen.height = h;
                Kettle.GameUI.GameUiOverlay uiOverlay = null;
                var clock = Stopwatch.StartNew();
                double last = 0;
                // --click "Label"[@frame]: presses the game's button with that text at that frame (60 by default); may be
                // given more than once. --type "TEXT"[@frame]: types into the focused text field, as keys would.
                var clicks = FrameArgs(args, "--click", 60);
                var typings = FrameArgs(args, "--type", 60);
                // --selected "label@frame": logs what the game's UI has selected then (where a pad's A would press)
                var selections = FrameArgs(args, "--selected", 60);
                // --where "label@frame": logs where the local player is then (with --player offline)
                var wheres = FrameArgs(args, "--where", 60);
                // --hold "w@60-180": holds a key (a letter, a digit, space or shift) from one frame to another, as if pressed;
                // may be given more than once
                var holds = new List<(int key, int from, int to)>();
                for (int k = 0; k + 1 < args.Length; k++)
                    if (args[k] == "--hold" && HoldArg(args[k + 1]) is { key: > 0 } held) holds.Add(held);
                // --pad "south@60-62" or "ly=-1@60-200": a gamepad's button held, or a stick or trigger tilted, from one
                // frame to another (a scripted Steam Deck pad, read as a connected one); may be given more than once
                var pads = new List<(int control, float value, int from, int to)>();
                for (int k = 0; k + 1 < args.Length; k++)
                    if (args[k] == "--pad" && PadArg(args[k + 1]) is { control: >= 0 } padded) pads.Add(padded);
                var aims = new List<(System.Numerics.Vector2 d, int from, int to)>();
                for (int k = 0; k + 1 < args.Length; k++)
                    if (args[k] == "--aim" && args[k + 1].Split('@') is [var mv, var span] && mv.Split(',') is [var mx, var my]
                        && span.Split('-') is [var ma, var mb] && int.TryParse(ma, out int af) && int.TryParse(mb, out int at2))
                        aims.Add((new System.Numerics.Vector2(float.Parse(mx, System.Globalization.CultureInfo.InvariantCulture),
                            float.Parse(my, System.Globalization.CultureInfo.InvariantCulture)), af, at2));
                // --place "Name+dx,dy,dz@frame": puts the local player's body there, by that object (a test's way to reach
                // something; what happens there is the game's own: landing on a horse mounts it)
                var places = FrameArgs(args, "--place", 60);
                // --player PlayerController: offline (no network session), the local player is the object with a component
                // of that type, for --place and --stand
                string playerType = ArgValue(args, "--player");
                var watches = FrameArgs(args, "--watch", 0);
                // --stand "Name:axis:metres@frame": the local player stands that far from the object along one of its
                // whole object's axes (+x, -x, +z or -z of the scene object it is part of), on the ground, facing it
                var stands = FrameArgs(args, "--stand", 60);
                // --net-stats N: every N frames, the session's bytes sent and received so far
                int netStats = ArgValue(args, "--net-stats") is { } ns && int.TryParse(ns, out int nsn) ? nsn : 0;
                // --after-players N: --frames counts from when N others are in the room (a game that hosts from its own
                // menu), or from two minutes on if they don't come. --shot-only: frames are played but only the shot is
                // drawn (a software GPU can take most of a second over a big scene).
                int afterPlayers = ArgValue(args, "--after-players") is { } ap && int.TryParse(ap, out int apn) ? apn : 0;
                // --stats "riding@600-900": every zone, system and script type timed in the process from frame a to b, with
                // the bytes allocated, logged at b (may be given more than once; with --shot-only those frames are drawn)
                var statWindows = new List<(string label, int from, int to)>();
                for (int k = 0; k + 1 < args.Length; k++)
                    if (args[k] == "--stats" && args[k + 1].Split('@') is [var sl, var sspan] && sspan.Split('-') is [var sa, var sb]
                        && int.TryParse(sa, out int sf) && int.TryParse(sb, out int st) && st > sf)
                        statWindows.Add((sl, sf, st));
                if (statWindows.Count > 0) Profiler.StartStats();
                Zone uiZone = Profiler.Zone("game UI"), drawZone = Profiler.Zone("render");
                bool shotOnly = args.Contains("--shot-only");
                // --soak N: every N frames, the live heap (after a full collection) and the runtime's census; at the end,
                // how each changed from the first reading after the start scene to the last (a long run's leaks)
                var soak = ArgValue(args, "--soak") is { } sk && int.TryParse(sk, out int skn) && skn > 0 ? new Soak(skn) : null;
                int end = afterPlayers > 0 ? int.MaxValue : frames;
                for (int i = 0; i < end; i++)
                {
                    if (end == int.MaxValue && (net.Clients.Count >= afterPlayers || clock.Elapsed.TotalSeconds > 120))
                    {
                        end = i + frames;
                        Log.Info(net.Clients.Count >= afterPlayers ? $"net: {net.Clients.Count} other player(s) in at frame {i}; {frames} frames more"
                            : $"net: {net.Clients.Count} of {afterPlayers} other players came in two minutes; {frames} frames more");
                    }
                    foreach (var (holdKey, holdFrom, holdTo) in holds)
                        if (i == holdFrom || i == holdTo)
                        {
                            if (holdKey >= MouseKey) Kettle.Platform.Mouse.Hold((Kettle.Platform.Mouse.Button)(holdKey - MouseKey), i == holdFrom);
                            else Keyboard.Hold(holdKey, i == holdFrom); Log.Info($"{(i == holdFrom ? "holding" : "let go of")} key {holdKey} at frame {i}");
                        }
                    foreach (var (control, value, padFrom, padTo) in pads)
                        if (i == padFrom || i == padTo)
                        {
                            bool on = i == padFrom;
                            if (control >= PadAxis) Kettle.Platform.Gamepad.Tilt((Kettle.Platform.Gamepad.Axis)(control - PadAxis), on ? value : 0);
                            else Kettle.Platform.Gamepad.Hold((Kettle.Platform.Gamepad.Button)control, on);
                            Log.Info($"pad {(control >= PadAxis ? (Kettle.Platform.Gamepad.Axis)(control - PadAxis) + (on ? " " + value.ToString(System.Globalization.CultureInfo.InvariantCulture) : " 0") : (Kettle.Platform.Gamepad.Button)control + (on ? " down" : " up"))} at frame {i}");
                        }
                    // --aim "dx,dy@a-b": the mouse moves that many pixels a frame (y down) from frame a to b
                    if (aims.Count > 0)
                    {
                        var move = System.Numerics.Vector2.Zero;
                        foreach (var (d, from, to) in aims) if (i >= from && i < to) move += d;
                        Kettle.Platform.Mouse.Move(move);
                    }
                    foreach (var (place, at) in places)
                        if (i == at) Log.Info(PlaceLocalPlayer(net, runtime, place, playerType));
                    foreach (var (stand, at) in stands)
                        if (i == at) Log.Info(StandLocalPlayer(net, runtime, stand, playerType));
                    if (netStats > 0 && i % netStats == 0 && net.IsConnected) Log.Info($"net: frame {i}, {net.BytesSent} B sent, {net.BytesReceived} B received");
                    // --watch Name: with --net-stats, where every object of that name is, each time
                    if (netStats > 0 && i % netStats == 0 && runtime.ActiveScene != null)
                        foreach (var (watch, _) in watches) Log.Info($"watch {watch} at frame {i}: {Watched(runtime.ActiveScene, watch)}");
                    foreach (var (click, at) in clicks)
                        if (i == at) Log.Info(Kettle.GameUI.Selectable.ClickLabelled(click) ? $"clicked \"{click}\" at frame {i}" : $"no button reads \"{click}\" at frame {i}");
                    foreach (var (label, at) in wheres)
                        if (i == at) Log.Info(LocalPlayer(net, runtime, playerType) is { } me && (BodyOf(me)?.transform ?? me.transform) is var t
                            ? FormattableString.Invariant($"player {label} at frame {i}: ({t.position.X:F2}, {t.position.Y:F2}, {t.position.Z:F2})")
                            : $"player {label} at frame {i}: none");
                    foreach (var (label, at) in selections)
                        if (i == at) Log.Info($"selected {label} at frame {i}: {Kettle.GameUI.Selectable.DescribeSelected()}");
                    foreach (var (typed, at) in typings)
                        if (i == at) Log.Info(Kettle.GameUI.TMP_InputField.TypeInFocused(typed) ? $"typed \"{typed}\" at frame {i}" : $"no text field to type \"{typed}\" in at frame {i}");
                    if (holds.Count > 0 || aims.Count > 0 || pads.Count > 0) InputDevices.Read();   // the held keys, read as the keyboard
                    bool inStats = false;
                    foreach (var (_, sFrom, sTo) in statWindows)
                    {
                        if (i == sFrom) Profiler.ResetStats();
                        if (i >= sFrom && i < sTo) inStats = true;
                    }
                    double now = clock.Elapsed.TotalSeconds;
                    runtime.Tick(now - last);
                    last = now;
                    using (uiZone.Begin()) if (renderer != null) DrawGameUi(gameUi, renderer, ref uiOverlay);
                    using (drawZone.Begin())
                        if (renderer != null && runtime.ActiveScene != null && i < end - 1 && (!shotOnly || inStats || soak?.Reads(i) == true)) renderer.Render(runtime.ActiveScene);
                    Profiler.Frame();
                    foreach (var (snap, at) in snaps)
                        if (i == at && renderer != null && runtime.ActiveScene != null)
                        {
                            GpuDevice.WritePng(snap, renderer.RenderAndRead(runtime.ActiveScene), w, h);
                            Log.Info($"snap → {snap} (frame {i}, in {runtime.ActiveScene.name})");
                        }
                    foreach (var (label, _, sTo) in statWindows) if (i == sTo - 1) Log.Info(Profiler.StatsReport(label));
                    if (soak?.Reads(i) == true) Log.Info(soak.Reading(runtime, i + 1));
                    // --realtime: frames at the game's pace (a networked run, where others move meanwhile). A game that
                    // goes online later (Host Game or Join in its menu) is paced from then on: a deterministic one would
                    // otherwise run flat out while its players wait, and its offline audio capture grows without end.
                    if (realtime || net.Transport != null)   // hosting, or joining (connecting counts: the host runs meanwhile)
                    {
                        if (pacedFrom < 0) { pacedFrom = clock.Elapsed.TotalSeconds; pacedFrame = i; }
                        while (clock.Elapsed.TotalSeconds - pacedFrom < (i + 1 - pacedFrame) * runtime.FrameStep) Thread.Sleep(1);
                    }
                }
                if (runtime.ActiveScene != null) Log.Info("in scene " + runtime.ActiveScene.name);
                foreach (var other in runtime.Scenes)
                    if (other != runtime.ActiveScene) Log.Info($"also loaded: {other.name}: {string.Join(", ", other.roots.Select(e => e.name))}");
                // the shot is the last of --frames (a host's, before it waits alone: its players are still there)
                if (shot != null && renderer != null && runtime.ActiveScene != null)
                {
                    // --look "x,y,z>x,y,z": the shot from that eye toward that point (60° tall), not the game's camera
                    if (LookArg(ArgValue(args, "--look")) is var (eye, toward)) renderer.SetCamera(eye, toward, 60);
                    GpuDevice.WritePng(shot, renderer.RenderAndRead(runtime.ActiveScene), w, h);
                    Log.Info("shot → " + shot);
                }
                // --dump-shot state.json: the live state as the shot was taken (a host's, before it waits alone)
                if (ArgValue(args, "--dump-shot") is { } dumpShot && runtime.ActiveScene != null) { File.WriteAllText(dumpShot, SceneFormat.Write(runtime.ActiveScene.Dump())); Log.Info("state at the shot → " + dumpShot); }
                if (net.IsConnected || net.BytesSent > 0) Log.Info($"net: {net.BytesSent} B sent, {net.BytesReceived} B received in all");
                // --until-alone: a host keeps playing until every player has left (or a minute passes)
                if (net.IsServer && args.Contains("--until-alone"))
                    net.WaitAlone(60, () => { double now = clock.Elapsed.TotalSeconds; runtime.Tick(now - last); last = now; });
                // --wait-for FILE: first keeps playing until FILE exists (a test's sign that the others are done), or a minute
                if (ArgValue(args, "--wait-for") is { } waitFor)
                {
                    var waited = System.Diagnostics.Stopwatch.StartNew();
                    while (!File.Exists(waitFor) && waited.Elapsed.TotalSeconds < 60 && net.IsConnected)
                    {
                        double now = clock.Elapsed.TotalSeconds; runtime.Tick(now - last); last = now;
                        Thread.Sleep(Math.Max(1, (int)(runtime.FrameStep * 1000)));
                    }
                    Log.Info(File.Exists(waitFor) ? "net: the others are done" : "net: no word from the others");
                }
                // --until-still [seconds]: a player keeps playing until no networked object has moved for that long (1.5 s
                // by default), or a minute passes
                if (net.IsClient && !net.IsServer && args.Contains("--until-still"))
                    Log.Info(net.WaitStill(double.TryParse(ArgValue(args, "--until-still"), System.Globalization.CultureInfo.InvariantCulture, out double quiet) ? quiet : 1.5, 60, () => { double now = clock.Elapsed.TotalSeconds; runtime.Tick(now - last); last = now; })
                        ? "net: everyone has stopped" : "net: still moving after a minute");
                if (soak != null) Log.Info(soak.Summary());
                Log.Info($"{(afterPlayers > 0 ? end : frames)} frames in {clock.Elapsed.TotalMilliseconds:F1} ms; {runtime.Problems.Count} problem(s)");
                if (ArgValue(args, "--dump") is { } dump && runtime.ActiveScene != null) { File.WriteAllText(dump, SceneFormat.Write(runtime.ActiveScene.Dump())); Log.Info("state → " + dump); }
                if (ArgValue(args, "--wav") is { } wav) { audio.WriteWav(wav); Log.Info($"sound → {wav} ({audio.CapturedFrames} samples)"); }
                audio.Dispose();
                uiOverlay?.Dispose();
                renderer?.Dispose();
                device?.Dispose();
            }
            else
            {
                using var device = new GpuDevice(headless: false, w, h, project.Name, fullscreen);
                using var renderer = new SceneRenderer(device, CookedShaders.From(shaders, device.Bytecode), device.Width, device.Height) { ContentRoot = project.Root, Quality = quality, ModelLoader = prefetch.Load };
                using var uploads = prefetch.UploadWith(runtime, renderer);
                using var uiOverlay = new GameUiLayer();
                var windowRequests = new WindowRequests(device, renderer, fullscreen);
                var clock = Stopwatch.StartNew();
                double last = 0;
                // each part of a frame on its own (FrameGuard): one that throws is logged and the game goes on
                const int Controls = 0, Game = 1, Draw = 2;
                var guard = new FrameGuard("the controls", "the game", "drawing");
                while (!Application.QuitRequested && device.Pump())
                {
                    try
                    {
                        if (recording == null || !recording.Playing) InputDevices.Read();
                        gameUi.Width = device.Width; gameUi.Height = device.Height; Screen.width = device.Width; Screen.height = device.Height;
                        gameUi.ReadWindow();
                        if (Keyboard.Pressed(Keyboard.Key.F8) && recording is { Playing: false }) Log.Info($"mark {recording.Mark()} at frame {runtime.Frame}");
                        guard.Fine(Controls);
                    }
                    catch (Exception e) { guard.Caught(Controls, e); }
                    double now = clock.Elapsed.TotalSeconds;
                    try { runtime.Tick(now - last); guard.Fine(Game); }
                    catch (Exception e) { guard.Caught(Game, e); }
                    last = now;
                    try
                    {
                        windowRequests.Apply();
                        renderer.Resize(device.Width, device.Height);
                        DrawGameUi(gameUi, renderer, ref uiOverlay.Overlay);
                        if (runtime.ActiveScene != null) renderer.Render(runtime.ActiveScene);
                        guard.Fine(Draw);
                    }
                    catch (Exception e)
                    {
                        guard.Caught(Draw, e);
                        if (e is GpuDeviceLostException || guard.FailingFor(Draw) > 10 && guard.InARow(Draw) > 100) { lost = e; break; }   // nothing seen for ten seconds
                        Thread.Sleep(5);   // no display to wait for: not flat out
                    }
                    Profiler.Frame();
                    // Application.targetFrameRate: wait out the rest of the frame
                    if (Application.targetFrameRate > 0)
                        while (clock.Elapsed.TotalSeconds < now + 1.0 / Application.targetFrameRate) Thread.Sleep(1);
                }
                Application.NotifyQuitting();
                if (lost != null)
                {
                    string report = CrashReport.Write(lost.ToString());
                    PlayerPrefs.Save();
                    device.ShowError(project.Name, $"The game can't draw any more and has to close.\n\n{lost.Message}" + (report != null ? $"\n\nReport: {report}" : ""));
                }
                audio.Dispose();   // before the window closes SDL
            }
            net.Shutdown();
            PlayerPrefs.Save();   // as Unity does on a clean quit
            if (ArgValue(args, "--record-input") is { } rec && recording != null && !recording.Playing) { recording.Stop(); recording.Save(rec); Log.Info($"input → {rec} ({recording.Frames} frames)"); }
            // the leak report (L21): what's still alive once everything is let go
            physicsSystem.Dispose();
            if (Leaks.Report() is { } leaked) Log.Error("leak report: " + leaked);
            return lost == null ? 0 : 1;
        }
        catch (Exception e) when (e is IOException or FormatException or InvalidOperationException or UnauthorizedAccessException)
        {
            Log.Error(e.Message);
            Log.Info(e.ToString());   // where, for the log
            return 1;
        }
    }

    /// <summary>--xr: the game in a headset. SDL makes the GPU device for the system's OpenXR runtime; both eyes are
    /// drawn at the runtime's size each frame, paced by the headset, until the runtime ends the session. With
    /// <paramref name="frames"/>, the player asks to leave after that many frames in the headset (checks).</summary>
    /// <summary>Plays in the headset until the runtime ends the session; null when no OpenXR runtime answered.</summary>
    static int? RunXr(Project project, Runtime runtime, Kettle.XR.XrRig rig, LiveScene scene, string shaders, int frames, RenderQuality quality)
    {
        var request = new Kettle.Platform.Xr.XrDeviceRequest { AppName = project.Name, Log = Log.Info };
        GpuDevice made = null;
        try { made = new GpuDevice(headless: true, 64, 64, project.Name, xr: request); }
        catch (InvalidOperationException e) { Log.Error("XR: " + e.Message); }
        if (made == null || request.Instance == 0)
        {
            made?.Dispose();
            Log.Error("XR: no OpenXR runtime answered (is the headset's runtime installed and set as the active one?)");
            return null;
        }
        using var device = made;
        using var session = Kettle.Platform.Xr.XrSession.Create(device, request);
        using var renderer = new SceneRenderer(device, CookedShaders.From(shaders, device.Bytecode), session.EyeWidth, session.EyeHeight) { ContentRoot = project.Root, Quality = quality, ModelLoader = prefetch.Load };
        using var uploads = prefetch.UploadWith(runtime, renderer);
        rig.Session = session;
        var clock = Stopwatch.StartNew();
        double last = 0;
        while (!session.ExitRequested && device.Pump())
        {
            InputDevices.Read();
            rig.BeforeFrame();
            double now = clock.Elapsed.TotalSeconds;
            runtime.Tick(now - last);
            last = now;
            rig.RenderEyes(renderer, scene);
            if (frames > 0 && session.FramesSubmitted == frames) session.RequestExit();
        }
        rig.Session = null;
        Log.Info($"XR: {session.FramesSubmitted} frames in the headset");
        return 0;
    }

    /// <summary>The game UI's overlay, made the first frame a script declares UI (a game without UI never loads a font
    /// or its shader).</summary>
    static void DrawGameUi(Kettle.GameUI.GameUiSystem ui, SceneRenderer renderer, ref Kettle.GameUI.GameUiOverlay overlay)
    {
        if (overlay != null || ui.Canvas == null) return;
        overlay = new Kettle.GameUI.GameUiOverlay(renderer.Device, renderer.Shaders, ui.Text, ui.Canvas);
        ui.Drawer.Textures = overlay.Resolve;
        renderer.Overlay = overlay;
    }

    sealed class GameUiLayer : IDisposable
    {
        public Kettle.GameUI.GameUiOverlay Overlay;
        public void Dispose() => Overlay?.Dispose();
    }

    /// <summary>With --steam, or when Steam started the game, the game's own rooms (its Host and Join buttons, through
    /// <see cref="Kettle.Net.NetworkManager"/>) go through Steam: a room is a Steam lobby holding its six-character code,
    /// reached over Steam's relay, so nobody forwards a port or shares an address. Without Steam (no library beside the
    /// game, Steam not running, no app id) rooms stay LAN codes, and the log says why. A command-line session
    /// (--host, --join, --room) starts Steam itself.</summary>
    static void SteamRooms(string[] args, Kettle.Net.NetworkSession net)
    {
#if !KETTLE_MOBILE
        bool launchedBySteam = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SteamAppId"));
        if (!args.Contains("--steam") && !launchedBySteam) return;
        if (args.Contains("--host") || ArgValue(args, "--join") != null || ArgValue(args, "--room") != null) return;
        SteamAppId();
        var steam = Kettle.Net.Steam.SteamworksNetworking.TryStart(out string why);
        if (steam == null) { Log.Warn($"net: no Steam ({why}): rooms are LAN codes"); return; }
        Kettle.Net.Steam.SteamTransport one = null;   // one transport, started afresh for each room
        Func<Kettle.Net.IPeerTransport> viaSteam = () => one ??= new Kettle.Net.Steam.SteamTransport(steam);
        Kettle.Net.NetworkManager.DefaultTransport = viaSteam;
        net.Manager.Transport = viaSteam;
        Log.Info($"net: rooms go through Steam as {steam.MyName} (lobbies by code, Steam's relay)");
#endif
    }

    /// <summary>--host [PORT] opens a room (--players N waits for N others first); --join HOST:PORT or --room CODE joins
    /// one. With --steam the room goes through Steam (its relay; --join takes the room's code or the host's Steam id),
    /// which needs Steam running and the game's steam_api library beside it. Each machine gets the project's netPlayer
    /// prefab as its own player.</summary>
    static bool StartNetwork(string[] args, Kettle.Net.NetworkSession net, Project project)
    {
        if (ArgValue(args, "--room") is { } code)
        {
            if (!Kettle.Net.RoomCode.TryDecode(code, out string lanHost, out int lanPort)) { Log.Error($"net: \"{code}\" isn't a room code"); return false; }
            args = [.. args, "--join", lanHost + ":" + lanPort.ToString(System.Globalization.CultureInfo.InvariantCulture)];
        }
        bool host = args.Contains("--host"), join = ArgValue(args, "--join") != null;
        if (!host && !join) return true;
        var cache = new Dictionary<string, SceneData>();
        net.Prefabs = path => cache.TryGetValue(path, out var d) ? d
            : cache[path] = File.Exists(Path.Combine(project.Root, path)) ? SceneFormat.Load(Path.Combine(project.Root, path)) : null;
        net.PlayerPrefab = project.NetPlayer;
        Kettle.Net.IPeerTransport via = null;
        bool steamed = args.Contains("--steam");
        if (steamed)
        {
#if KETTLE_MOBILE
            Log.Error("net: no Steam on " + PlatformInfo.Target);   // Steam has no mobile build
            return false;
#else
            SteamAppId();
            var steam = Kettle.Net.Steam.SteamworksNetworking.TryStart(out string why);
            if (steam == null) { Log.Error("net: no Steam: " + why); return false; }
            via = new Kettle.Net.Steam.SteamTransport(steam);
#endif
        }
        // --net-sim RTT[,LOSS%[,JITTER]]: play over a bad network (this end delays and drops what it sends)
        if (ArgValue(args, "--net-sim") is { } simText)
        {
            var sim = Kettle.Net.NetSimulation.Parse(simText);
            sim.Seed = Environment.ProcessId;
            via = new Kettle.Net.SimulatedTransport(via ?? new Kettle.Net.UdpTransport(), sim);
            Log.Info("net: simulating " + sim);
        }
        net.HostLeft += why => Log.Info($"net: {why}; playing on alone");
        if (host)
        {
            string p = ArgValue(args, "--host");
            int port = p != null && int.TryParse(p, out int n) ? n : Kettle.Net.RoomCode.DefaultPort;
            if (!net.Host(port, via: via)) { Log.Error("net: " + net.Ended); return false; }
            if (steamed)
            {
                var until = DateTime.UtcNow.AddSeconds(10);
                while (net.RoomCode == null && DateTime.UtcNow < until) { net.Poll(); Thread.Sleep(10); }
                Log.Info(net.RoomCode != null ? $"net: hosting through Steam, room code {net.RoomCode}" : "net: hosting through Steam (no room code yet: Steam hasn't opened the lobby)");
            }
            else Log.Info($"net: hosting on port {net.Port}, room code {net.RoomCode}");
            if (ArgValue(args, "--players") is { } want && int.TryParse(want, out int players) && !net.WaitPlayers(players, 60))
            {
                Log.Error($"net: {net.Clients.Count} of {players} players joined in a minute");
                return false;
            }
            return true;
        }
        string at = ArgValue(args, "--join");
        if (steamed)
        {
            if (!net.Join(at, 0, via) || !net.WaitJoined(30)) { Log.Error($"net: couldn't join {at} through Steam{(net.Ended != null ? ": " + net.Ended : "")}"); return false; }
            return true;
        }
        int colon = at.LastIndexOf(':');
        string address = colon > 0 ? at[..colon] : at;
        int joinPort = colon > 0 && int.TryParse(at[(colon + 1)..], out int jp) ? jp : Kettle.Net.RoomCode.DefaultPort;
        if (!net.Join(address, joinPort, via) || !net.WaitJoined(30))
        {
            Log.Error($"net: couldn't join {address}:{joinPort}{(net.Ended != null ? ": " + net.Ended : "")}");
            return false;
        }
        return true;
    }

    /// <summary>player.log in the per-user folder; the last run's kept as player-prev.log. Without a writable home
    /// the game still plays, logging to the console only.</summary>
    static void LogToUserFolder()
    {
        try
        {
            string log = Path.Combine(Application.persistentDataPath, "player.log");
            if (File.Exists(log)) File.Move(log, Path.Combine(Application.persistentDataPath, "player-prev.log"), overwrite: true);
            Log.ToFile(log);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.Error.WriteLine("no log file: " + e.Message); }
    }

    /// <summary>Where the game's files are when they aren't beside the program (Android: copied out of the APK).</summary>
    public static string Home;

    /// <summary>A file or folder the build put beside the program: next to it, or in a Mac app's Contents/Resources.</summary>
    static string Beside(string name)
    {
        if (Home != null) return Path.Combine(Home, name);
        string here = Path.Combine(AppContext.BaseDirectory, name);
        if (File.Exists(here) || Directory.Exists(here)) return here;
        string resources = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Resources", name));
        return File.Exists(resources) || Directory.Exists(resources) ? resources : here;
    }

    /// <summary>The game's Steam app id from build.json, for Steam to start with when the game wasn't launched by Steam
    /// (Steam sets <c>SteamAppId</c> itself when it launches a game). It does what a steam_appid.txt beside the program does
    /// in development, without one being shipped.</summary>
    static void SteamAppId()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SteamAppId"))) return;
        string file = Beside("build.json");
        if (!File.Exists(file)) return;
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
        if (!doc.RootElement.TryGetProperty("steamAppId", out var id) || id.GetString() is not { Length: > 0 } app) return;
        Environment.SetEnvironmentVariable("SteamAppId", app);
        Environment.SetEnvironmentVariable("SteamGameId", app);
        Log.Info($"steam: app {app} (from build.json; not launched by Steam)");
    }

    /// <summary>The target's window settings from build.json beside the program (none when run unbuilt).</summary>
    static (string resolution, string window, string quality) BuildSettings()
    {
        string file = Beside("build.json");
        if (!File.Exists(file)) return (null, null, null);
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
        var root = doc.RootElement;
        string Get(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
        string res = Get("resolution");
        return (res != null && res.Contains('x') ? res : null, Get("window"), Get("quality"));
    }

    /// <summary>The project's Game class, compiled into this program with the game's scripts.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "the player's own assembly is rooted")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "the player's own assembly is rooted")]
    static Game MakeGame(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        var t = typeof(Player).Assembly.GetTypes().FirstOrDefault(x => x.Name == name && typeof(Game).IsAssignableFrom(x));
        if (t == null) { Log.Warn($"game class {name} isn't in this build"); return null; }
        return (Game)Activator.CreateInstance(t);
    }

    static (int, int) Size(string s)
    {
        var parts = s.Split('x');
        return (int.Parse(parts[0]), int.Parse(parts[1]));
    }

    const int MouseKey = 1000;   // HoldArg's mouse buttons: MouseKey + the button

    /// <summary>"w@60-180" → (W's scancode, 60, 180); a letter or "space"; (0, …) when absent or unreadable.</summary>
    static (int key, int from, int to) HoldArg(string arg)
    {
        if (arg == null || arg.Split('@') is not [var name, var span] || span.Split('-') is not [var a, var b]
            || !int.TryParse(a, out int from) || !int.TryParse(b, out int to)) return (0, 0, 0);
        name = name.Trim().ToLowerInvariant();
        int key = name switch
        {
            "space" => 44, "shift" => 225, "tab" => 43, "ctrl" => 224, "esc" or "escape" => 41, "enter" => 40,
            "f1" => 58, "right" => 79, "left" => 80, "down" => 81, "up" => 82,
            "mouse1" => MouseKey, "mouse2" => MouseKey + 2,   // the left and right mouse buttons
            _ when name.Length == 1 && name[0] is >= 'a' and <= 'z' => 4 + (name[0] - 'a'),
            _ when name.Length == 1 && name[0] is >= '1' and <= '9' => 30 + (name[0] - '1'),
            "0" => 39,
            _ => 0,
        };
        return (key, from, to);
    }

    const int PadAxis = 100;

    /// <summary>--pad: "south@a-b" (a button: south, east, west, north, select, start, lb, rb, up, down, left, right, ls,
    /// rs) or "ly=-1@a-b" (lx, ly, rx, ry with Y down positive, lt, rt). Axes come back as PadAxis + the axis.</summary>
    static (int control, float value, int from, int to) PadArg(string arg)
    {
        if (arg == null || arg.Split('@') is not [var name, var span] || span.Split('-') is not [var a, var b]
            || !int.TryParse(a, out int from) || !int.TryParse(b, out int to)) return (-1, 0, 0, 0);
        name = name.Trim().ToLowerInvariant();
        float value = 1;
        if (name.Split('=') is [var n, var v])
        {
            if (!float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value)) return (-1, 0, 0, 0);
            name = n;
        }
        int control = name switch
        {
            "south" or "a" => 0, "east" or "b" => 1, "west" or "x" => 2, "north" or "y" => 3, "select" or "back" => 4, "start" => 5,
            "lb" => 6, "rb" => 7, "up" => 8, "down" => 9, "left" => 10, "right" => 11, "ls" => 12, "rs" => 13,
            "lx" => PadAxis, "ly" => PadAxis + 1, "rx" => PadAxis + 2, "ry" => PadAxis + 3, "lt" => PadAxis + 4, "rt" => PadAxis + 5,
            _ => -1,
        };
        return (control, value, from, to);
    }

    /// <summary>--watch: every object of that name in the scene, where it is.</summary>
    static string Watched(LiveScene scene, string name)
    {
        var found = new List<string>();
        void Walk(List<Entity> list)
        {
            foreach (var e in list)
            {
                if (e.name == name) { var p = e.transform.position; found.Add(FormattableString.Invariant($"({p.X:F2}, {p.Y:F2}, {p.Z:F2}) yaw {e.transform.eulerAngles.Y:F1}")); }
                Walk(e.children);
            }
        }
        Walk(scene.roots);
        return found.Count == 0 ? "none" : string.Join(" ", found);
    }

    /// <summary>The networked local player, else (offline) the object with a component of <paramref name="type"/>.</summary>
    static Entity LocalPlayer(Kettle.Net.NetworkSession net, Runtime runtime, string type)
    {
        if (net.Objects.Values.FirstOrDefault(o => o.IsLocalPlayer) is { } networked) return networked.entity;
        if (type == null) return null;
        foreach (var scene in runtime.Scenes)
            foreach (var e in scene.Entities)
                foreach (var b in e.GetComponents<Behaviour>())
                    if (b.GetType().Name == type) return e;
        return null;
    }

    /// <summary>--stand: the local player's body beside an object, on the ground, facing it.</summary>
    static string StandLocalPlayer(Kettle.Net.NetworkSession net, Runtime runtime, string spec, string playerType)
    {
        var scene = runtime.ActiveScene;
        if (spec.Split(':') is not [var name, var axis, var metres] || !float.TryParse(metres, System.Globalization.CultureInfo.InvariantCulture, out float distance))
            return $"stand: \"{spec}\" isn't Name:axis:metres";
        var target = scene == null ? null : FindNamed(scene.roots, name);
        if (target == null) return $"stand: no \"{name}\" in the scene";
        var whole = target;
        while (whole.parent != null) whole = whole.parent;
        var local = axis switch { "+x" => System.Numerics.Vector3.UnitX, "-x" => -System.Numerics.Vector3.UnitX, "-z" => -System.Numerics.Vector3.UnitZ, _ => System.Numerics.Vector3.UnitZ };
        var from = System.Numerics.Vector3.Transform(local, whole.transform.rotation);
        from.Y = 0;
        from = System.Numerics.Vector3.Normalize(from);
        var at = target.transform.position;
        var stand = at + from * distance;
        var hits = new Kettle.Physics.RaycastHit[16];
        int n = Kettle.Physics.Physics.RaycastNonAlloc(new System.Numerics.Vector3(stand.X, at.Y + 5, stand.Z), -System.Numerics.Vector3.UnitY, hits, 20f);
        float ground = at.Y;
        bool found = false;
        for (int k = 0; k < n; k++)
            if (hits[k].collider != null && hits[k].collider.name.Contains("Terrain") && (!found || hits[k].point.Y > ground)) { ground = hits[k].point.Y; found = true; }
        stand.Y = ground + 0.3f;
        var turn = System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitY, MathF.Atan2(-from.X, -from.Z));
        var player = LocalPlayer(net, runtime, playerType);
        if (player == null) return "stand: no local player";
        var body = BodyOf(player);
        if (body == null) return "stand: the local player has no body";
        body.position = stand; body.rotation = turn; body.linearVelocity = System.Numerics.Vector3.Zero;
        body.transform.SetPositionAndRotation(stand, turn);
        return $"stood the local player {distance} m off {name} ({axis}) at {stand}";
    }

    /// <summary>The player's body: its first Rigidbody, or its whole object's (Bards keeps the body beside the
    /// controller, on "Player View").</summary>
    static Kettle.Physics.Rigidbody BodyOf(Entity player) =>
        player.GetComponentInChildren<Kettle.Physics.Rigidbody>() ?? player.transform.root.GetComponentInChildren<Kettle.Physics.Rigidbody>();

    static Entity FindNamed(List<Entity> list, string n)
    {
        foreach (var e in list)
        {
            if (e.name == n) return e;
            if (FindNamed(e.children, n) is { } f) return f;
        }
        return null;
    }

    /// <summary>--place: the local player's body (its first Rigidbody) to an object's position plus an offset.</summary>
    static string PlaceLocalPlayer(Kettle.Net.NetworkSession net, Runtime runtime, string spec, string playerType)
    {
        var scene = runtime.ActiveScene;
        string name = spec, off = null;
        if (spec.IndexOf('+') is int plus and > 0) { name = spec[..plus]; off = spec[(plus + 1)..]; }
        var offset = System.Numerics.Vector3.Zero;
        if (off != null && off.Split(',') is [var x, var y, var z])
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            offset = new(float.Parse(x, inv), float.Parse(y, inv), float.Parse(z, inv));
        }
        var target = scene == null ? null : FindNamed(scene.roots, name);
        if (target == null) return $"place: no \"{name}\" in the scene";
        var player = LocalPlayer(net, runtime, playerType);
        if (player == null) return "place: no local player";
        var body = BodyOf(player);
        var to = target.transform.position + offset;
        if (body != null) { body.position = to; body.linearVelocity = System.Numerics.Vector3.Zero; }
        else player.transform.position = to;
        return $"placed the local player by {name} at {to}";
    }

    /// <summary>Every "TEXT[@frame]" given after <paramref name="name"/>, with its frame (<paramref name="frame"/> when none).</summary>
    static List<(string text, int frame)> FrameArgs(string[] a, string name, int frame)
    {
        var found = new List<(string, int)>();
        for (int i = 0; i + 1 < a.Length; i++)
        {
            if (a[i] != name) continue;
            string v = a[i + 1];
            if (v.LastIndexOf('@') is int at and > 0 && int.TryParse(v[(at + 1)..], out int f)) found.Add((v[..at], f));
            else found.Add((v, frame));
        }
        return found;
    }

    static (System.Numerics.Vector3 eye, System.Numerics.Quaternion toward)? LookArg(string arg)
    {
        if (arg == null || arg.Split('>') is not [var e, var t] || !Point(e, out var eye) || !Point(t, out var target)) return null;
        var d = target - eye;
        if (d.LengthSquared() < 1e-8f) return null;
        // the rotation that turns +Z to d with +Y up (yaw, then pitch)
        float yaw = MathF.Atan2(d.X, d.Z), pitch = -MathF.Atan2(d.Y, MathF.Sqrt(d.X * d.X + d.Z * d.Z));
        return (eye, System.Numerics.Quaternion.CreateFromYawPitchRoll(yaw, pitch, 0));

        static bool Point(string text, out System.Numerics.Vector3 p)
        {
            p = default;
            var c = text.Split(',');
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            if (c.Length != 3 || !float.TryParse(c[0], inv, out p.X) || !float.TryParse(c[1], inv, out p.Y) || !float.TryParse(c[2], inv, out p.Z)) return false;
            return true;
        }
    }

    static string ArgValue(string[] a, string name)
    {
        int i = Array.IndexOf(a, name);
        return i >= 0 && i + 1 < a.Length ? a[i + 1] : null;
    }
}
