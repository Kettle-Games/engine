using System.Numerics;
using Kettle;
using Kettle.Pipeline;
using Kettle.Platform;

// kettle: the editor program. Opens a project and runs its game live (a window, or headless with a script), or:
// build, targets, do, new, render, serve, merge-driver (git runs this one).
if (HotPatchLaunch.Needed(args)) return HotPatchLaunch.Run(args);   // with method patches allowed
// modules' cookers (.glb into .kmodel, images into KTX2) join the pipeline's
foreach (var c in Kettle.Render.Import.RenderCookers.ForTargets()) Kettle.Pipeline.Cookers.Register(c.Extension, c.Settings, c.Cook);
if (Environment.GetEnvironmentVariable("KETTLE_PROFILE") == "1")
    Console.Error.WriteLine(Kettle.Platform.Profiler.Start(out var noTracy) ? "profiling: Tracy is listening" : "profiling: " + noTracy);
return Cli.Run(args);

static class Cli
{
    public static int Run(string[] args)
    {
        if (args.Length > 0 && args[0] is "-h" or "--help" or "help") { Help(); return 0; }
        if (args.Length == 0) args = ["--start"];   // no project: the start window
        if (args[0] == "--version") { Console.WriteLine($"kettle {KettleInfo.Version} {PlatformInfo.Describe()}"); return 0; }
        Kettle.Kernel.Changes.DriverCommand = DriverCommand();
        // a crash file in the user's Kettle folder (beside editor.json); the next launch says where it is
        CrashReport.Install("kettle", Path.GetDirectoryName(Kettle.Shells.EditorSettings.DefaultPath()));
        if (CrashReport.Unseen() is { } crashed)
        {
            // kettle mcp's stdout is the protocol only: the note goes to stderr there
            if (args[0] == "mcp") Console.Error.WriteLine("warn: the last session crashed; its report is " + crashed);
            else Log.Warn("the last session crashed; its report is " + crashed);
            ShellHost.LastCrash = crashed;   // Studio offers it in a toast
        }
        try
        {
            switch (args[0])
            {
                case "merge-driver": return MergeDriver(args);
                case "new": return New(args);
                case "render": return Render(args);
                case "follow": return FollowVerb.Run(args);
                case "pictures": return PicturesVerb.Run(args, Arg);
                case "serve": return Serve(args);
                case "share": return ShareVerb.Run(args, Arg);
                case "invite": return Invite(args);
                case "join": return JoinVerb(args);
                case "build": return Build(args);
                case "targets": return ListTargets(args);
                case "shaders": return ShadersVerb();
                case "do": return Do(args);
                case "mcp": return McpVerb.Run(args);
                case "install-cli": return InstallCliVerb.Run(args);
                case "convert-unity": return ConvertUnity(args);
                case "try": return TryUnity.Run(args);
                case var a when a.StartsWith("--", StringComparison.Ordinal): return Open(args);
                default: Console.Error.WriteLine("unknown command: " + args[0]); Help(); return 2;
            }
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException or ArgumentException or IOException
            or UnauthorizedAccessException or System.Text.Json.JsonException or System.ComponentModel.Win32Exception)   // (a socket's error is a Win32 one)
        {
            Log.Error(e.Message);
            // once a project is open and drawing, this is the engine's fault, not a wrong argument: a crash file with the stack
            if (drawing && CrashReport.Write(e.ToString()) is { } file) Log.Error("crashed; the report is " + file);
            return 1;
        }
    }

    /// <summary>The editor has drawn a frame: an exception from here on is a crash (<see cref="Run"/>).</summary>
    static bool drawing;

    static void Help() => Console.WriteLine("""
        kettle                                           the start window: recent projects, Open folder, New project
                                                 (a Unity project's folder is converted with kettle try);
                                                 the project chosen opens in Studio. A window without --project
                                                 opens it too; --headless --start draws it for a script.
        kettle [--project <folder>] [--headless [--write]] [--script <file.kcmd>] [--shell NAME|none] [--out <folder>] [--size WxH] [--no-render]
               [--ui-scale auto|1.5|150%] [--theme frost|dark|<file.theme.json>] [--panels focus|all]
                                                 open the project and run it live; with --headless the script
                                                 drives it (frames at a fixed step) and the program exits at its end;
                                                 on a project inside the engine's checkout it works on a copy (--write: in place).
                                                 The UI follows the display's scale unless --ui-scale or "uiScale"
                                                 in the user's editor.json (see EditorSettings) says otherwise; the
                                                 theme is Frost unless --theme or "theme" in editor.json names another;
                                                 the window shows only what's needed (--panels focus: a top pill, the
                                                 inspector on selection, toasts) and a script every panel (all)
        kettle build [--project <folder>] (--target <name> | --all) [--out <folder>] [--pack] [--simulator] [--steam]
                                                 a folder that runs on a clean machine (symbols beside it, in
                                                 <folder>.symbols); --pack also makes Name-target.zip / .tar.gz / .ipa / .apk;
                                                 --simulator builds ios for the iOS simulator on this Mac;
                                                 --steam also lays the build out for Steam's content builder in
                                                 <out>/steam (content, scripts, output; nothing uploaded; docs/Steam.md),
                                                 with --all only the Windows and Linux targets
        kettle try (<unity folder> | --port <folder>) [--name <name>] [--out <folder>] [--play | --studio | --build-only | --share | --join <link>] [--reuse]
                                                 a Unity game on Kettle in one command: only reads the Unity project,
                                                 converts it into --out (default: local app data, Kettle/<name>) with
                                                 the port's plan (its port.json may name the game and where its
                                                 project is found, so --port alone will do), builds the player for
                                                 this machine, then plays it or opens it in the Studio editor (asked,
                                                 unless an option says)
        kettle targets [--project <folder>]      list targets with the project's overrides applied
        kettle do [--project <folder>] [--no-save] ["<line>" …]
                                                 run command-language lines (or stdin) on the project; `kettle do help`
        kettle mcp [--project <folder>] [--join <host> --token <t> [--name N] [--role agent]] [--size WxH] [--shell NAME|none]
                                                 an MCP server on stdin/stdout for agents (Claude Code and others): run
                                                 commands, query, select, undo, screenshots, the feed and log, play/pause/
                                                 step, open (docs/Agents.md). --attach joins the editor `kettle share` opened
        kettle mcp ... --http 127.0.0.1:<port> [--http-token T]
                                                 the same over MCP's Streamable HTTP at http://127.0.0.1:<port>/mcp, for
                                                 tools that take a URL: this machine only, with a token (printed, and in
                                                 .kettle/mcp-http.json); until Ctrl+C
        kettle install-cli [--dir <folder>]          put a `kettle` command on PATH that runs this build (Windows: a
                                                 kettle.cmd in %LOCALAPPDATA%\Kettle\bin, added to your PATH; elsewhere
                                                 ~/.local/bin/kettle), so agent configs say `kettle mcp …`
        kettle serve [--project <folder>] [--listen <addr[:port]>|--any] [--port N] [--secure] [--owner <name>] [--until-empty] [--stats]
                                                 hold the project for a shared session (edits in one order, per-person
                                                 undo, presence, locks); saves when it ends (Ctrl+C, or the last one leaves).
                                                 Loopback by default. Any other address (or --secure) means TLS and sign-in
                                                 by invite; the first run prints an owner's invite
        kettle share [--project <folder>] [--port N] [--name <you>] [--role-for-others editor|viewer] [editor options]
                                                 edit together with other machines in one go: serves a copy of the project on
                                                 every address (TLS), opens your editor in the session as its owner and prints
                                                 the invite link others join with (kettle join <link> --project <their copy>)
        kettle invite [--project <folder>] [--role owner|editor|viewer|agent] [--name <name>] [--folders a,b] [--at <host:port>]
        kettle invite --list | --revoke <id>     invites to a secure session: the token gives the role (and name)
        kettle join <host[:port]> <token> [--project <folder>] [editor options]
                                                 open your copy of the project joined to a secure session (TLS, the
                                                 server's certificate checked against the token); reconnects by itself
        kettle … --join <host:port> [--token <token>] --name <name> [--role editor|viewer|agent] [--folders a,b]
                                                 (with the editor or `do`) join a shared session with your own copy
        kettle new <folder> [--name <name>]      a new project: a scene, its file index, .gitattributes (LFS for big assets)
        kettle pictures [--project <folder>] [--from <rev>] [--to <rev>] [--out <folder>] [--size WxH] [--markdown <file>]
                        [--image-url <base>]
                                                 before-and-after pictures of each scene changed between two revisions
                                                 (default HEAD and the files on disk), and the changes in plain words
        kettle render [--project <folder>] [--replay <file.input>] [--shots <file.shots>] [--frames N] [--size WxH]
                      [--supersample N] [--camera <file.camera>] [--layers all|no-ui] [--pictures] [--mp4] [--out <folder>]
                      [--quality low|medium|high|ultra] [--steps <file.steps>] [--start FRAME|MARK] [--seconds S]
                      [--social vertical|square|wide] [--framed-aspect W:H] [--lufs L] [--scene <scene>]
                                                 render a recorded run offline (fixed step, sound in lockstep): Y4M + WAV
                                                 masters, a manifest, and checks for dropped/black frames, loudness, sync.
                                                 --steps: a live run's own frame steps (a clip); --start/--seconds draw
                                                 from there, or the last S seconds; --social: that shape, cameras
                                                 reframed from --framed-aspect (16:9), sound at -14 LUFS, its length limit
        kettle shaders                           rewrite the SPIR-V kept beside each engine shader (a Mac reads it: DXC
                                                 doesn't run there); run on Linux or Windows after changing a shader
        kettle convert-unity --from <unity project> --out <folder> [--scene <Assets/….unity> …] [--name <name>] [--port <dir>] [--packages <dir>[;<dir>]]
                                                 bring a Unity project's scenes over as a Kettle project (the build's
                                                 scenes unless named): objects, transforms, meshes and materials, lights,
                                                 cameras, colliders, fog; game scripts kept as data. Writes
                                                 convert-report.md and scripts-report.md (Unity APIs the scripts
                                                 use, and which Kettle has) beside it. The Unity project is only read.
                                                 --port <dir> applies the port plan in <dir>/port.json (scripts left
                                                 out, hand-written replacements), e.g. ../my-game-port
        kettle merge-driver %O %A %B %P          git's merge driver for scenes, prefabs and data (`kettle do "changes setup"`)
        kettle --version
        """);

    /// <summary>How git should start this program as its merge driver: the apphost, or dotnet and the dll.</summary>
    /// <summary>Runs this program again with <paramref name="args"/> (its output captured).</summary>
    public static (int code, string output) Self(params string[] args)
    {
        string exe = Environment.ProcessPath ?? "kettle";
        bool host = Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase);
        var psi = new System.Diagnostics.ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true };
        if (host) psi.ArgumentList.Add(typeof(Cli).Assembly.Location);
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        string o = p.StandardOutput.ReadToEnd() + err.Result;
        p.WaitForExit();
        return (p.ExitCode, o);
    }

    /// <summary>Renders a recorded run (or the game with no input) offline into a folder of masters and a manifest.</summary>
    static int Render(string[] args)
    {
        string root = Path.GetFullPath(Arg(args, "--project") ?? ".");
        string Find(string f) => f == null ? null : File.Exists(f) ? Path.GetFullPath(f) : Path.GetFullPath(Path.Combine(root, f));
        string replay = Find(Arg(args, "--replay")), shotsFile = Find(Arg(args, "--shots")), cameraFile = Find(Arg(args, "--camera"));
        var recording = replay == null ? null : InputRecording.Load(replay);
        var (w, h) = Size(Arg(args, "--size") ?? "1280x720");
        var steps = Find(Arg(args, "--steps")) is { } stepsFile ? Kettle.Capture.FrameSteps.Load(stepsFile) : null;
        var social = Arg(args, "--social") is { } preset ? Kettle.Capture.SocialPreset.Find(preset) : null;
        if (social != null && Arg(args, "--size") == null) (w, h) = (social.Width, social.Height);
        var settings = new Kettle.Capture.RenderSettings
        {
            Width = w, Height = h,
            Supersample = int.Parse(Arg(args, "--supersample") ?? "1", System.Globalization.CultureInfo.InvariantCulture),
            Frames = int.Parse(Arg(args, "--frames") ?? (recording != null ? (recording.LastFrame + 61).ToString(System.Globalization.CultureInfo.InvariantCulture) : "300"), System.Globalization.CultureInfo.InvariantCulture),
            Layers = Arg(args, "--layers") ?? "all",
            Pictures = args.Contains("--pictures"),
            Encode = args.Contains("--mp4") ? "mp4" : null,
            Camera = cameraFile == null ? null : Kettle.Capture.CameraPath.Load(cameraFile),
        };
        if (settings.Supersample is < 1 or > 8) throw new ArgumentException("--supersample 1 to 8");
        ClipSettings(args, settings, steps, social, recording);
        var shots = shotsFile == null ? null : Kettle.Capture.ShotList.Load(shotsFile, recording?.Marks);
        using var session = Session.Open(root, deterministic: true, captureAudio: true);   // the render's soundtrack
        if (Arg(args, "--scene") is { } sceneName && session.Kernel.ActiveScene != sceneName)
            throw new ArgumentException($"the run was recorded in {sceneName}; this project starts in {session.Kernel.ActiveScene}");
        string outDir = Path.GetFullPath(Arg(args, "--out") ?? Path.Combine(session.Project.Root, "build", "renders",
            Path.GetFileNameWithoutExtension(shotsFile ?? replay ?? session.Kernel.ActiveScene ?? "render")));
        session.OpenRenderer(headless: true, w * settings.Supersample, h * settings.Supersample);
        if (Arg(args, "--quality") is { } q)
            session.Renderer.Quality = Kettle.Render.SceneRenderer.TryParseQuality(q, out var tier) ? tier : throw new ArgumentException("--quality low, medium, high or ultra");
        var source = new Kettle.Capture.RenderSource
        {
            Project = session.Project.Name,
            Commit = Commit(session.Project.Root),
            Scene = session.Kernel.ActiveScene,
            Recording = replay == null ? null : Path.GetRelativePath(session.Project.Root, replay).Replace('\\', '/'),
            RecordingHash = replay == null ? null : Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(replay))),
            RecordingFrames = recording?.LastFrame + 1 ?? 0,
            Marks = recording?.Marks,
            Seed = session.Live.Active?.random.State ?? 0,
        };
        recording?.Play();
        var render = new Kettle.Capture.OfflineRender(session.Runtime, () => session.Live.Active, session.Renderer,
            session.Runtime.System<Kettle.Audio.AudioSystem>(), settings, outDir);
        var reports = render.Run(source, shots);
        recording?.Stop();
        int bad = 0;
        foreach (var r in reports)
        {
            string sound = r.Sound == null ? "" : $", {(double.IsFinite(r.LoudnessLufs) ? r.LoudnessLufs.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " LUFS" : "silent")}, {(r.InSync ? "in sync" : "OUT OF SYNC")}";
            Console.WriteLine($"{r.Name}: {r.Frames}/{r.Expected} frames {w}x{h}, {r.Black} black{sound} → {Path.Combine(outDir, r.Encoded ?? r.Video ?? r.PicturesFolder ?? "")}");
            foreach (var p in r.Problems) Console.WriteLine("  problem: " + p);
            foreach (var n in r.Notes) Console.WriteLine("  note: " + n);
            if (!r.Ok) bad++;
        }
        Console.WriteLine($"manifest → {Path.Combine(outDir, "manifest.json")}");
        return bad == 0 ? 0 : 1;
    }

    /// <summary>A clip's and a social preset's part of a render's settings (capture lane: Kettle.Capture): the run's
    /// own frame steps, where drawing starts, the reframing and the loudness.</summary>
    internal static void ClipSettings(string[] args, Kettle.Capture.RenderSettings settings, Kettle.Capture.FrameSteps steps, Kettle.Capture.SocialPreset social, InputRecording recording)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        settings.Steps = steps;
        if (steps != null && Arg(args, "--frames") == null) settings.Frames = steps.Frames;
        if (Arg(args, "--framed-aspect") is { } fa)
        {
            var p = fa.Split(':', 'x', '/');
            settings.FramedAspect = p.Length == 2 ? float.Parse(p[0], inv) / float.Parse(p[1], inv) : float.Parse(fa, inv);
        }
        if (Arg(args, "--lufs") is { } lufs) settings.TargetLufs = double.Parse(lufs, inv);
        double? seconds = Arg(args, "--seconds") is { } sec ? double.Parse(sec, inv) : null;
        if (social != null)
        {
            float framed = settings.FramedAspect > 0 ? settings.FramedAspect : 16 / 9f, shape = (float)settings.Width / settings.Height;
            settings.FramedAspect = MathF.Abs(framed - shape) < 1e-3f ? 0 : framed;
            if (Arg(args, "--lufs") == null) settings.TargetLufs = Kettle.Capture.SocialPreset.TargetLufs;
            seconds = social.Length(seconds ?? social.MaxSeconds, out var cut);
            if (cut != null) Console.WriteLine("note: " + cut);
        }
        if (Arg(args, "--start") is { } start)
            settings.StartFrame = int.TryParse(start, System.Globalization.NumberStyles.Integer, inv, out int f) ? f
                : recording?.Marks.TryGetValue(start, out int m) == true ? m : throw new ArgumentException($"--start {start}: a frame or a mark of the recording");
        double fps = 60;   // the fixed step's rate (Session runs at 1/60 s)
        if (seconds is { } s)
        {
            if (Arg(args, "--start") != null)
            {
                // from the start, at most S seconds of game time
                int end = settings.StartFrame + (int)Math.Round(s * fps);
                if (steps != null) { end = settings.StartFrame; for (double t = 0; end < steps.Frames && t < s - 1e-6; end++) t += steps.Seconds[end] * steps.Speed[end]; }
                settings.Frames = Math.Min(settings.Frames, end);
            }
            else settings.StartFrame = steps != null ? steps.FrameSecondsAgo(s, settings.Frames) : Math.Max(0, settings.Frames - (int)Math.Round(s * fps));
        }
    }

    /// <summary>The project's git commit, marked when there are changes since it; null outside git.</summary>
    internal static string Commit(string root)
    {
        var head = Kettle.Kernel.SourceControl.Run(root, "rev-parse", "HEAD");
        if (head.Code != 0) return null;
        var status = Kettle.Kernel.SourceControl.Run(root, "status", "--porcelain", "--", ".");
        return head.Out.Trim() + (status.Code == 0 && status.Out.Trim().Length > 0 ? " + changes" : "");
    }

    static string DriverCommand()
    {
        static string Q(string p) => "\"" + p.Replace('\\', '/') + "\"";
        string exe = Environment.ProcessPath ?? "kettle";
        string dll = typeof(Cli).Assembly.Location;
        bool host = Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase);
        return host ? $"{Q(exe)} {Q(dll)} merge-driver" : $"{Q(exe)} merge-driver";
    }

    /// <summary>git's merge driver: <c>merge-driver BASE OURS THEIRS PATH</c>. Writes the merge over OURS; exit 0 when
    /// clean, 1 when properties conflict (they are recorded for <c>changes conflicts</c>; the file keeps ours).</summary>
    static int MergeDriver(string[] args)
    {
        if (args.Length < 5) { Console.Error.WriteLine("merge-driver BASE OURS THEIRS PATH"); return 2; }
        static string Read(string f) => File.Exists(f) && new FileInfo(f).Length > 0 ? File.ReadAllText(f) : null;
        string path = args[4];
        var r = Kettle.Kernel.Merge.File(path, Read(args[1]), Read(args[2]), Read(args[3]));
        File.WriteAllText(args[2], r.Text ?? "");
        var gitDir = Kettle.Kernel.SourceControl.Run(Directory.GetCurrentDirectory(), "rev-parse", "--absolute-git-dir");
        if (gitDir.Code == 0) Kettle.Kernel.SourceControl.RecordConflicts(gitDir.Out.Trim(), path, r.Conflicts);
        foreach (var c in r.Conflicts) Console.Error.WriteLine($"kettle: conflict in {path}: {c}");
        return r.Conflicts.Count == 0 ? 0 : 1;
    }

    /// <summary>A new project folder with an empty scene, ready for source control.</summary>
    internal static int New(string[] args)
    {
        if (args.Length < 2 || args[1].StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException("kettle new <folder> [--name <name>]");
        string dir = Path.GetFullPath(args[1]);
        if (File.Exists(Path.Combine(dir, "kettle.project.json"))) throw new InvalidOperationException($"{dir} already has a project");
        string name = Arg(args, "--name") ?? Path.GetFileName(dir.TrimEnd('/', '\\'));
        Directory.CreateDirectory(Path.Combine(dir, "scenes"));
        Directory.CreateDirectory(Path.Combine(dir, "scripts"));
        var scene = new SceneData { Name = name };
        var cam = new ObjectData { Id = ObjectId.New(), Name = "Camera" };
        cam.Components.Add(new ComponentData { Type = "Transform", Id = ObjectId.New() });
        cam.Components[0].Set("localPosition", Value.Vector(0, 2, -6));
        cam.Components.Add(new ComponentData { Type = "Camera", Id = ObjectId.New() });
        scene.Insert(cam, -1);
        var sun = new ObjectData { Id = ObjectId.New(), Name = "Sun" };
        sun.Components.Add(new ComponentData { Type = "Transform", Id = ObjectId.New() });
        sun.Components[0].Set("localRotation", Value.Vector(50, -30, 0));
        sun.Components.Add(new ComponentData { Type = "Light", Id = ObjectId.New() });
        sun.Components[1].Set("kind", Value.Of("directional"));
        scene.Insert(sun, -1);
        SceneFormat.Save(scene, Path.Combine(dir, "scenes", "main.scene.json"));
        var project = Kettle.Kernel.Merge.Pretty(Value.Object(("kettle", Value.Of("project")), ("version", Value.Of(2)), ("name", Value.Of(name)),
            ("start", Value.Of("scenes/main.scene.json")), ("scenes", Value.Array(Value.Of("scenes/main.scene.json"))), ("scripts", Value.Of("scripts"))));
        File.WriteAllText(Path.Combine(dir, "kettle.project.json"), project);
        File.WriteAllText(Path.Combine(dir, ".gitattributes"), Kettle.Kernel.SourceControl.Attributes);
        File.WriteAllText(Path.Combine(dir, ".gitignore"), Kettle.Kernel.SourceControl.Ignore);
        using (var k = Kettle.Kernel.Kernel.Open(dir)) k.Save();
        Console.WriteLine($"new project {name} in {dir}");
        return 0;
    }

    static int Build(string[] args)
    {
        var project = Project.Load(Arg(args, "--project") ?? ".");
        string outRoot = Arg(args, "--out") ?? Path.Combine(project.Root, "build");
        var names = new List<string>();
        bool simulator = args.Contains("--simulator"), steam = args.Contains("--steam");
        bool signing = Environment.GetEnvironmentVariable("KETTLE_IOS_CODESIGN_KEY") is { Length: > 0 };
        string android = null;   // why Android apps can't be built here ("" when they can), asked once
        if (args.Contains("--all"))
            foreach (var t in Targets.Defaults.Where(t => t.Ready && t.BuildOn.Contains(Targets.HostOs)))
            {
                if (steam && !Kettle.Pipeline.Steam.Ships(Targets.Resolve(t.Name, project))) continue;   // Steam ships Windows and Linux folders
                // a device build needs a signing identity; without one --all leaves ios out
                if (t.Packaging == "ipa" && !simulator && !signing) { Log.Info($"skipped {t.Name}: no signing identity (KETTLE_IOS_CODESIGN_KEY), and no --simulator"); continue; }
                if (t.Packaging == "apk" && (android ??= Builder.AndroidMissing() ?? "") is { Length: > 0 } why) { Log.Info($"skipped {t.Name}: {why}"); continue; }
                names.Add(t.Name);
            }
        else names.Add(Arg(args, "--target") ?? throw new ArgumentException("build needs --target <name> or --all"));
        foreach (var name in names)
        {
            var r = Builder.Build(project, name, Path.Combine(outRoot, name), pack: args.Contains("--pack"), simulator: simulator && Targets.Default(name).Packaging == "ipa", steam: steam);
            Log.Info($"built {project.Name} for {name}: {r.Files} files ({r.CacheHits} cached), {Path.GetFileName(r.Player)} {(r.Aot ? "ahead of time" : "JIT")} in {r.Time.TotalSeconds:F1} s → {r.Output}");
            Log.Info($"  needs from the system: {string.Join(", ", r.SystemLibraries)}{(r.Glibc != null ? $" (glibc {r.Glibc})" : "")}; symbols → {r.Symbols}");
            if (r.Archive != null) Log.Info($"  packed → {r.Archive} ({new FileInfo(r.Archive).Length / 1024} KB)");
            if (r.SteamContent != null) Log.Info($"  for Steam → {r.SteamContent} (upload steps: docs/Steam.md)");
        }
        return 0;
    }

    static int ShadersVerb()
    {
        if (!Kettle.Pipeline.Shaders.ShaderCompiler.DxcRuns) { Console.Error.WriteLine("DXC doesn't run here: run `kettle shaders` on Linux or Windows"); return 1; }
        var written = Kettle.Pipeline.Shaders.ShaderCompiler.WriteKept(Kettle.Pipeline.Builder.EngineRoot());
        foreach (var f in written) Console.WriteLine("wrote " + f);
        Console.WriteLine(written.Count == 0 ? "every kept SPIR-V file is current" : $"{written.Count} file(s) rewritten: commit them");
        return 0;
    }

    static int ListTargets(string[] args)
    {
        string p = Arg(args, "--project");
        var project = p != null ? Project.Load(p) : null;
        foreach (var d in Targets.Defaults)
        {
            var t = project != null ? Targets.Resolve(d.Name, project) : d;
            Console.WriteLine($"{t.Name,-10} {t.Graphics,-7} {t.Shaders,-6} {t.Textures,-6} {t.Quality,-7} {t.Resolution,-10} {(t.Ready ? "ready" : "later")}  builds on {string.Join("/", t.BuildOn)}");
        }
        return 0;
    }

    /// <summary>Runs command lines through the kernel, prints each answer, saves at the end (unless --no-save).
    /// Exit 1 if any line was refused.</summary>
    static int Do(string[] args)
    {
        var lines = new List<string>();
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] is "--project" or "--join" or "--name" or "--role" or "--folders" or "--token") { i++; continue; }
            if (args[i] == "--no-save") continue;
            lines.Add(args[i]);
        }
        if (lines.Count == 0) { string l; while ((l = Console.ReadLine()) != null) lines.Add(l); }
        using var k = Kettle.Kernel.Kernel.Open(Arg(args, "--project") ?? ".");
        var who = Kettle.Kernel.Who.Bar;
        Kettle.Kernel.SessionClient client = null;
        if (Arg(args, "--join") is { } address)
        {
            string token = Arg(args, "--token");
            client = new Kettle.Kernel.SessionClient(k, Kettle.Kernel.SessionDial.Connect(address, token), Arg(args, "--name") ?? Environment.UserName,
                Enum.Parse<Kettle.Kernel.Role>(Arg(args, "--role") ?? "editor", true), Arg(args, "--folders")?.Split(',', StringSplitOptions.RemoveEmptyEntries), token)
            { Redial = () => Kettle.Kernel.SessionDial.Connect(address, token) };
            if (client.Role == Kettle.Kernel.Role.Agent) who = Kettle.Kernel.Who.Agent;
            Settle(client, () => client.Welcomed || client.Ended != null, "the welcome");
            if (client.Ended != null) throw new InvalidOperationException($"{address}: {client.Ended}");
        }
        int refused = 0;
        foreach (var line in lines)
        {
            if (client != null && line.Trim() == "sync") { client.Ping(); Settle(client, () => client.Settled, "sync"); Console.WriteLine($"in sync at edit {client.Seq}"); continue; }
            if (client != null && line.Trim().StartsWith("await ", StringComparison.Ordinal))
            {
                var w = line.Trim()[6..].Split(' ', StringSplitOptions.RemoveEmptyEntries);   // await N [SECONDS]
                long n = long.Parse(w[0], System.Globalization.CultureInfo.InvariantCulture);
                Settle(client, () => client.Seq >= n, "edit " + n, w.Length > 1 ? double.Parse(w[1], System.Globalization.CultureInfo.InvariantCulture) : 60);
                Console.WriteLine($"at edit {client.Seq}");
                continue;
            }
            var a = client != null ? client.Run(line, who) : k.Run(line, who);
            if (a.Text.Length > 0) Console.WriteLine(a.ToString());
            if (!a.Ok) refused++;
            client?.Pump();
        }
        if (client != null)
        {
            client.Ping();
            Settle(client, () => client.Settled, "the last edits");
            foreach (var m in client.Messages) Console.WriteLine("session: " + m);
            if (client.Messages.Any(m => m.StartsWith("refused", StringComparison.Ordinal))) refused++;
        }
        if (!args.Contains("--no-save")) { int n = k.Save(); if (n > 0) Console.WriteLine($"saved {n} file{(n == 1 ? "" : "s")}"); }
        client?.Leave();
        return refused == 0 ? 0 : 1;
    }

    static void Settle(Kettle.Kernel.SessionClient c, Func<bool> done, string what, double seconds = 60)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done())
        {
            if (clock.Elapsed.TotalSeconds > seconds) throw new InvalidOperationException($"waited {seconds} s for {what} ({c.Describe()})");
            Thread.Sleep(2);
            c.Pump();
        }
    }

    /// <summary>Holds the project for a shared session: everyone's edits in one order (`kettle serve`). On loopback
    /// it is plain TCP and names are trusted; on any other address (or with --secure) it is TLS and joining needs an
    /// invite (`kettle invite`).</summary>
    static int Serve(string[] args)
    {
        using var k = Kettle.Kernel.Kernel.Open(Arg(args, "--project") ?? ".");
        // the project's scenes opened now, before anyone's here: the first edit to one would otherwise load it (and note
        // its start) in the middle of the session, a stall of half a second for everyone on Bards' Overworld
        if (k.Project?.Scenes is { Count: > 0 and <= 8 } listed)
            foreach (var scene in listed)
                if (!k.Workspace.Scenes.ContainsKey(scene) && k.Workspace.Files.Get(scene) != null) k.Workspace.Open(scene);
        var server = new Kettle.Kernel.SessionServer(k, Arg(args, "--owner"));
        server.Said += line => Log.Info(line);
        int port = int.Parse(Arg(args, "--port") ?? Kettle.Kernel.SessionServer.DefaultPort.ToString(System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture);
        var at = Kettle.Kernel.SessionListener.ParseListen(Arg(args, "--listen") ?? (args.Contains("--any") ? "any" : "localhost"), port);
        bool secure = args.Contains("--secure") || !System.Net.IPAddress.IsLoopback(at.Address);
        System.Security.Cryptography.X509Certificates.X509Certificate2 cert = null;
        if (secure)
        {
            cert = Kettle.Kernel.SessionCertificate.LoadOrMake(k.Workspace.Root);
            server.Invites = new Kettle.Kernel.SessionInvites(k.Workspace.Root, Kettle.Kernel.SessionCertificate.Pin(cert));
        }
        using var host = new Kettle.Kernel.SessionListener(at, cert);
        bool stop = false, untilEmpty = args.Contains("--until-empty");
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop = true; };
        string shown = JoinAddress(host.Address, host.Port);
        if (secure) server.JoinAddress = shown;
        Console.WriteLine($"serving {k.Project?.Name ?? "the project"} on port {host.Port} ({(secure ? "TLS" : "plain TCP")}, {FormatEndPoint(host.Address, host.Port)})");
        if (secure)
        {
            var invites = server.Invites.Load();
            if (!invites.Any(i => !i.Revoked && i.Role == Kettle.Kernel.Role.Owner))
            {
                string token = server.Invites.Make(Kettle.Kernel.Role.Owner, Arg(args, "--owner"));
                Console.WriteLine($"owner's invite (shown once; keep it private): kettle join {shown} {token}");
            }
            Console.WriteLine($"invite others with: kettle invite --project {k.Workspace.Root} --role editor|viewer --at {shown}");
        }
        else Console.WriteLine("plain TCP on loopback: names are trusted. Use --listen <address> for TLS and invites");
        Console.Out.Flush();
        // --stats: what each pump (the server's frame) costs, quiet and with messages, and each person's bytes
        bool stats = args.Contains("--stats");
        long idlePumps = 0, idleTicks = 0, idleBytes = 0, busyPumps = 0, busyTicks = 0, busyMax = 0, busyBytes = 0, messages = 0;
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        while (!stop)
        {
            Kettle.Kernel.IWire w;
            while ((w = host.Accept()) != null) server.Connect(w);
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp(), b0 = GC.GetAllocatedBytesForCurrentThread();
            int n = server.Pump();
            long dt = System.Diagnostics.Stopwatch.GetTimestamp() - t0, db = GC.GetAllocatedBytesForCurrentThread() - b0;
            if (n == 0) { idlePumps++; idleTicks += dt; idleBytes += db; }
            else { busyPumps++; busyTicks += dt; busyBytes += db; messages += n; if (dt > busyMax) busyMax = dt; }
            if (untilEmpty && server.People.Count > 0 && server.People.All(p => !p.Online)) break;
            if (n == 0) Kettle.Kernel.StreamWire.Arrived.WaitOne(5);   // woken by a line the moment it lands (new dialers within 5 ms)
        }
        if (stats)
        {
            double us = 1e6 / System.Diagnostics.Stopwatch.Frequency, seconds = (System.Diagnostics.Stopwatch.GetTimestamp() - began) / (double)System.Diagnostics.Stopwatch.Frequency;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            Console.WriteLine(string.Create(inv, $"stats: {seconds:0.0} s, {k.Workspace.Scenes.Values.Sum(d => d.Data.Count)} objects in {k.Workspace.Scenes.Count} open scene{(k.Workspace.Scenes.Count == 1 ? "" : "s")}; quiet pumps {idlePumps}: {(idlePumps == 0 ? 0 : idleTicks * us / idlePumps):0.0} µs each, {idleBytes} B allocated in all"));
            Console.WriteLine(string.Create(inv, $"stats: pumps with messages {busyPumps} ({messages} messages): {(busyPumps == 0 ? 0 : busyTicks * us / busyPumps):0} µs each, at most {busyMax * us / 1000:0.0} ms; the slowest message {server.SlowestTicks * us / 1000:0.0} ms ({server.SlowestKind}{(server.SlowestLabel != null ? " \"" + server.SlowestLabel + "\"" : "")}); {(busyPumps == 0 ? 0 : busyBytes / busyPumps)} B allocated each; {server.FullWelcomes} sent everything (their copy differed from the start)"));
            foreach (var p in server.People)
                Console.WriteLine(string.Create(inv, $"stats: {p.Name} ({p.Role.ToString().ToLowerInvariant()}): sent {p.BytesSent} B, heard {p.BytesHeard} B, {p.Edits} edits"));
            Console.Out.Flush();
        }
        int saved = k.Save();
        Log.Info($"session over: {server.Describe()}; saved {saved} file{(saved == 1 ? "" : "s")}");
        server.Dispose();
        return 0;
    }

    static string FormatEndPoint(System.Net.IPAddress a, int port) => new System.Net.IPEndPoint(a, port).ToString();

    /// <summary>The address others type to join: this machine's LAN address when listening on every address (its name
    /// when it has none: a name doesn't always resolve on a home network).</summary>
    static string JoinAddress(System.Net.IPAddress a, int port)
        => a.Equals(System.Net.IPAddress.Any) || a.Equals(System.Net.IPAddress.IPv6Any) ? $"{Kettle.Net.RoomCode.LocalLanAddress()?.ToString() ?? System.Net.Dns.GetHostName()}:{port}" : FormatEndPoint(a, port);

    /// <summary>`kettle invite`: makes, lists or revokes invites to this project's secure session.</summary>
    static int Invite(string[] args)
    {
        string root = Path.GetFullPath(Arg(args, "--project") ?? ".");
        if (!File.Exists(Path.Combine(root, "kettle.project.json"))) throw new ArgumentException($"{root} isn't a Kettle project (no kettle.project.json)");
        using var cert = Kettle.Kernel.SessionCertificate.LoadOrMake(root);
        var invites = new Kettle.Kernel.SessionInvites(root, Kettle.Kernel.SessionCertificate.Pin(cert));
        if (args.Contains("--list"))
        {
            foreach (var i in invites.Load())
                Console.WriteLine($"{i.Id}  {i.Role.ToString().ToLowerInvariant(),-7} {i.Name ?? "(any name)",-12} {i.Made}{(i.Folders.Length > 0 ? "  folders " + string.Join(",", i.Folders) : "")}{(i.Revoked ? "  revoked" : "")}");
            return 0;
        }
        if (Arg(args, "--revoke") is { } id)
        {
            if (!invites.Revoke(id)) throw new ArgumentException($"no single live invite starts with {id} (see kettle invite --list)");
            Console.WriteLine($"revoked {id}: it can't join again (anyone using it now stays until they leave)");
            return 0;
        }
        var role = Enum.Parse<Kettle.Kernel.Role>(Arg(args, "--role") ?? "editor", true);
        string token = invites.Make(role, Arg(args, "--name"), Arg(args, "--folders")?.Split(',', StringSplitOptions.RemoveEmptyEntries));
        Console.WriteLine($"kettle join {Arg(args, "--at") ?? "<host:port>"} {token}");
        return 0;
    }

    /// <summary>`kettle join host token [...]`: the editor (or a headless script) joined to a secure session.</summary>
    static int JoinVerb(string[] args)
    {
        // kettle join kettle://join/HOST:PORT/TOKEN [...]: an invite link stands for the address and the token
        if (args.Length >= 2 && Kettle.Kernel.SessionInvites.ParseLink(args[1]) is var (at, token))
            args = [args[0], at, token, .. args[2..]];
        if (args.Length < 3 || args[1].StartsWith("--", StringComparison.Ordinal) || args[2].StartsWith("--", StringComparison.Ordinal))
            throw new ArgumentException("kettle join <host[:port]> <token> | kettle join kettle://join/<host:port>/<token> [--project <folder>] [editor options]");
        var rest = new List<string>(args[3..]) { "--join", args[1], "--token", args[2] };
        return Open(rest.ToArray());
    }

    /// <summary>Opens a project and runs it live. Headless: runs the script to its end at a fixed step, saves, exits
    /// (1 if a line was refused). In a window: the script plays out frame by frame while the game runs.</summary>
    static int Open(string[] args)
    {
        bool headless = args.Contains("--headless");
        string script = Arg(args, "--script");
        if (headless && script == null) throw new ArgumentException("--headless needs --script <file.kcmd> (it decides when to stop)");
        // a window without a project: the start window first, then the project it chose, in Studio
        if (Arg(args, "--project") == null && Arg(args, "--join") == null && (!headless || args.Contains("--start")))
        {
            var start = new List<string>(args.Where(a => a != "--start")) { "--project", StartWindow.Project() };
            if (Arg(args, "--shell") == null) { start.Add("--shell"); start.Add("start"); }
            if (Arg(args, "--size") == null) { start.Add("--size"); start.Add("1120x720"); }
            StartWindow.Chosen = null;
            int code = Open(start.ToArray());
            if (code != 0 || StartWindow.Chosen == null || headless) return code;
            var then = new List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] is "--start") continue;
                if (args[i] is "--size" or "--shell") { i++; continue; }
                then.Add(args[i]);
            }
            then.AddRange(["--project", StartWindow.Chosen, "--shell", "studio"]);
            return Open(then.ToArray());
        }
        string project = Path.GetFullPath(Arg(args, "--project") ?? ".");
        // a headless run on a project inside the engine's own checkout (a fixture) works on a copy, so a script or a check
        // can't change the engine's tracked files by accident; --write edits it in place
        string copy = headless && !args.Contains("--write") && Arg(args, "--join") == null && InEngineCheckout(project) ? ScratchCopy(project) : null;
        if (copy != null) Log.Info($"headless: working on a copy of {project} (--write to edit it in place)");
        try { return Open(args, headless, script, project, copy); }
        finally { if (copy != null) try { Directory.Delete(copy, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    /// <summary>A project inside the engine's own git checkout (a check's fixture): a headless run there mustn't dirty the
    /// engine's repo. A game's own repo is edited in place, as an agent's script means to.</summary>
    static bool InEngineCheckout(string project)
    {
        string engine;
        try { engine = Path.GetFullPath(Builder.EngineRoot()); }
        catch (InvalidOperationException) { return false; }   // an installed editor, no engine folder beside it
        string full = Path.GetFullPath(project);
        return full.StartsWith(engine.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal) && InGitCheckout(engine);
    }

    /// <summary>Inside a git working tree: a .git folder (or file, in a worktree) here or above.</summary>
    static bool InGitCheckout(string folder)
    {
        for (var d = new DirectoryInfo(folder); d != null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, ".git")) || File.Exists(Path.Combine(d.FullName, ".git"))) return true;
        return false;
    }

    /// <summary>A copy of the project for a headless run, without what's rebuilt or kept per machine
    /// (.kettle, build, bin, obj).</summary>
    static string ScratchCopy(string project)
    {
        string to = Path.Combine(Path.GetTempPath(), "kettle-headless", $"{Path.GetFileName(project)}-{Environment.ProcessId}");
        if (Directory.Exists(to)) Directory.Delete(to, recursive: true);
        void Copy(string from, string into)
        {
            Directory.CreateDirectory(into);
            foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(into, Path.GetFileName(f)));
            foreach (var d in Directory.GetDirectories(from))
                if (Path.GetFileName(d) is not (".kettle" or ".git" or "build" or "bin" or "obj")) Copy(d, Path.Combine(into, Path.GetFileName(d)));
        }
        Copy(project, to);
        return to;
    }

    static readonly DateTime Started = StartTime();
    static DateTime StartTime()
    {
        if (long.TryParse(Environment.GetEnvironmentVariable(HotPatchLaunch.StartedVariable), System.Globalization.CultureInfo.InvariantCulture, out long ticks))
        {
            Environment.SetEnvironmentVariable(HotPatchLaunch.StartedVariable, null);   // not for programs this one starts
            return new DateTime(ticks, DateTimeKind.Utc).ToLocalTime();   // started again by HotPatchLaunch: from the first start
        }
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        return self.StartTime;
    }
    /// <summary>Milliseconds since the process started (the runtime's own start included).</summary>
    static double SinceStart() => (DateTime.Now - Started).TotalMilliseconds;

    static int Open(string[] args, bool headless, string script, string project, string copy)
    {
        if (!headless) HotPatchLaunch.KeepLog();
        var steps = new System.Text.StringBuilder();
        double stepAt = SinceStart();
        steps.Append(FormattableString.Invariant($"runtime start {stepAt:0}"));
        void Step(string what) { double now = SinceStart(); steps.Append(FormattableString.Invariant($", {what} {now - stepAt:0}")); stepAt = now; }
        using var session = StartWindow.Take(project) is { } ready ? Session.Open(ready, deterministic: headless)   // the start window read it already
            : Session.Open(Session.Prepare(copy ?? project, brokenScripts: !headless), deterministic: headless);
        Step("project and scripts");
        bool startWindow = StartWindow.IsStart(project);
        if (!headless && !startWindow) HotPatchLaunch.Opened(session.Project.Root);
        if (!headless && !startWindow) RecentProjectsFile.Touch(session.Project.Root, session.Project.Name);   // the start window's list
        string scriptPath = script == null ? null : Path.GetFullPath(Path.Combine(project, script));
        if (scriptPath != null && !File.Exists(scriptPath)) scriptPath = Path.GetFullPath(script);
        // the game's sound is kept only for a script that writes it out (kept, it grows for as long as the game runs)
        if (headless && scriptPath != null && File.Exists(scriptPath) && File.ReadLines(scriptPath).Any(l => l.TrimStart().StartsWith("wav ", StringComparison.Ordinal))
            && session.Runtime.System<Kettle.Audio.AudioSystem>() is { } capture)
            capture.Capture = true;
        string output = Arg(args, "--out") ?? Path.Combine(project, "build", "script", script == null ? "window" : Path.GetFileNameWithoutExtension(script));
        var (w, h) = Size(Arg(args, "--size") ?? (headless ? "1280x720" : "1600x900"));
        if (!args.Contains("--no-render")) { session.OpenRenderer(headless, w, h); session.KeepReplay(); }   // KeepReplay: `capture clip`
        Step("renderer");
        // the editor in a window without a script opens stopped (Play, Ctrl P, runs the scene from its base); a script
        // or a headless run keeps the game running from the start, as scripts written before the fifth round expect
        if (script == null && !headless) session.Live.HoldAtStart();
        if (Arg(args, "--join") is { } address)
            session.Join(address, Arg(args, "--name") ?? Environment.UserName, Enum.Parse<Kettle.Kernel.Role>(Arg(args, "--role") ?? "editor", true),
                Arg(args, "--folders")?.Split(',', StringSplitOptions.RemoveEmptyEntries), Arg(args, "--token"));
        // the UI scale: --ui-scale, else the user's setting, else the display's (followed while the window is open).
        // Headless runs read no user setting, so a check comes out the same on every machine.
        var settings = headless ? new Kettle.Shells.EditorSettings() : Kettle.Shells.EditorSettings.Load();
        float? uiScale = Arg(args, "--ui-scale") is { } scaleArg ? Kettle.Shells.EditorSettings.ParseScale(scaleArg) : settings.UiScale;
        Kettle.Shells.SceneCamera.Surface = TerrainGround.Hit;   // the ground under the pointer is the terrain's
        using var shells = new ShellHost(session, uiScale ?? session.Device?.DisplayScale ?? 1);
        session.Heard = m => (shells.Current as Kettle.Shells.Studio.StudioShell)?.Heard(m);
        // the theme: --theme, else the user's setting, else Frost
        shells.UseTheme(Arg(args, "--theme") ?? settings.Theme ?? "frost", orFrost: Arg(args, "--theme") == null);   // a remembered theme gone: Frost
        Kettle.Shells.Theme.SolidPanels = settings.SolidPanels ?? false;   // Kettle menu > Theme > Panels
        if (settings.Highlight != null)   // Kettle menu > Theme > Highlight
            try { Kettle.Shells.Theme.HighlightChosen = Kettle.Shells.ThemeData.ParseColor(settings.Highlight, "highlight"); }
            catch (FormatException e) { Log.Warn($"editor settings: {e.Message}"); }
        shells.Settings = settings;
        // --fullscreen, else as F11 last left it: borderless fullscreen on the window's display
        if (!headless && (args.Contains("--fullscreen") || settings.Fullscreen == true))
            session.Device?.SetWindowMode(Kettle.Platform.GpuDevice.WindowMode.BorderlessFullscreen);
        // the panels: only what's needed in the window; every panel when a script drives it (scripts written before
        // focus mode click panel widgets), unless --panels or "panels" in editor.json says otherwise
        shells.Panels = Arg(args, "--panels") is { } panelsArg ? Kettle.Shells.EditorSettings.ParsePanels(panelsArg)
            : settings.Panels ?? (script == null && !headless ? Kettle.Shells.PanelMode.Focus : Kettle.Shells.PanelMode.All);
        shells.Switch(Arg(args, "--shell") ?? (headless ? "none" : "level"));
        if (!headless && shells.Current is Kettle.Shells.Start.StartShell startShell) startShell.Open = StartWindow.Prepare;
        var runner = scriptPath == null ? null : new ScriptRunner(session, shells, File.ReadAllLines(scriptPath), output);
        Step("shells");
        var idle = new Kettle.Shells.ShellInput { Pointer = new(-1, -1) };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        bool opened = false;
        Exception lost = null;
        // goal 1's "editor open": from the process starting to the first frame drawn (the check editor-loop reads it)
        void Opened()
        {
            if (opened) return;
            opened = drawing = true;
            Step("first frame");
            Log.Info(FormattableString.Invariant($"editor: first frame {SinceStart():0} ms after the process started ({steps} ms)"));
        }

        if (headless)
        {
            int frames, themeFrames = 0;
            while ((frames = runner.Advance()) > 0)
                for (int i = 0; i < frames; i++)
                {
                    session.PumpSession();
                    if (Kettle.Platform.Keyboard.FullscreenPressed()) shells.ToggleFullscreen();   // a script's `gamekey 68 down` (F11)
                    session.FollowGame();
                    session.Runtime.Tick(0);
                    shells.Frame(idle);
                    if (session.Capture != null) session.RenderFrame();
                    else if (!opened && session.Renderer != null) session.RenderFrame();   // the first frame is drawn, as in a window
                    Opened();
                    if (++themeFrames % 30 == 0) shells.WatchTheme();   // a theme file edited live (a script's `write`, an agent)
                }
        }
        else
        {
            var device = session.Device;
            int waiting = 0;
            // scripts saved from the IDE reload under the running game (a moment after the last change)
            long changedAt = 0;
            session.Kernel.Workspace.Versions?.Watch();   // project files saved by other programs (KernelOutside.cs)
            using var watcher = session.Project.Scripts == null || !Directory.Exists(session.Project.PathOf(session.Project.Scripts)) ? null
                : new FileSystemWatcher(session.Project.PathOf(session.Project.Scripts), "*.cs") { IncludeSubdirectories = true };
            if (watcher != null)
            {
                // too many changes at once (a branch switched): which ones is lost, that there were some isn't
                watcher.Error += (_, _) => Interlocked.Exchange(ref changedAt, Environment.TickCount64);
                FileSystemEventHandler changed = (_, _) => Interlocked.Exchange(ref changedAt, Environment.TickCount64);
                watcher.Changed += changed; watcher.Created += changed; watcher.Deleted += changed;
                watcher.Renamed += (_, _) => Interlocked.Exchange(ref changedAt, Environment.TickCount64);
                try { watcher.EnableRaisingEvents = true; }
                catch (Exception e) when (e is IOException or ArgumentException) { Log.Warn("scripts aren't watched for changes: " + e.Message); }
            }
            double last = 0;
            // the pointer in points: the mouse comes in window coordinates (pixels on Windows, points on macOS)
            Vector2 Pointer() => Kettle.Platform.Mouse.Position * device.PixelDensity / shells.Scale;
            var pointer = Pointer();
            var viewKeys = Kettle.Shells.ViewKeys.None;
            int themeTick = 0;
            device.StartTextInput();
            int windowFrames = 0;
            // each part of a frame on its own (FrameGuard): one that throws is logged and the window goes on
            const int Controls = 0, Reloading = 1, Keeping = 2, Game = 3, Ui = 4, Draw = 5;
            var guard = new FrameGuard("the controls", "loading the scripts", "keeping your work", "the game", "the editor", "drawing") { New = _ => shells.SayError() };
            while (device.Pump() && !shells.QuitAsked)
            {
                // the start window chose a project: this window closes, the project's opens
                if (shells.Current is Kettle.Shells.Start.StartShell { Chosen: { } chosen }) { StartWindow.Chosen = chosen; break; }
                var input = idle;
                try
                {
                    // ctrl and +, - or 0: a bigger, smaller or the display's UI scale, kept in the user's editor.json
                    if (Kettle.Platform.Keyboard.FullscreenPressed()) shells.ToggleFullscreen();   // F11, Alt+Enter
                    int zoom = ScaleKeys();
                    if (zoom != 0)
                    {
                        uiScale = zoom == 2 ? null : Math.Clamp(MathF.Round(shells.Scale * 4 + zoom) / 4, 0.5f, 4);
                        settings.UiScale = uiScale;
                        try { EditorSettingsFile.Save(settings); } catch (IOException e) { Log.Warn($"editor settings not saved: {e.Message}"); }
                    }
                    shells.SetScale(uiScale ?? device.DisplayScale);   // a no-op unless it changed
                    if (++themeTick % 30 == 0) shells.WatchTheme();      // a theme file edited live
                    var p = Pointer();
                    var viewKeysWas = viewKeys;
                    viewKeys = ViewKeysDown();
                    input = new Kettle.Shells.ShellInput
                    {
                        Pointer = p,
                        Pressed = Kettle.Platform.Mouse.Pressed(Kettle.Platform.Mouse.Button.Left),
                        Released = Kettle.Platform.Mouse.Released(Kettle.Platform.Mouse.Button.Left),
                        Held = Kettle.Platform.Mouse.Held(Kettle.Platform.Mouse.Button.Left),
                        RightHeld = Kettle.Platform.Mouse.Held(Kettle.Platform.Mouse.Button.Right),
                        MiddleHeld = Kettle.Platform.Mouse.Held(Kettle.Platform.Mouse.Button.Middle),
                        Delta = p - pointer,
                        Dt = (float)Math.Clamp(clock.Elapsed.TotalSeconds - last, 0, 0.1),
                        Down = viewKeys,
                        Hit = viewKeys & ~viewKeysWas,
                        Wheel = Kettle.Platform.Mouse.Wheel,
                        Typed = Kettle.Platform.TextInput.Typed.Length > 0 ? new string(Kettle.Platform.TextInput.Typed) : null,
                        Keys = (Kettle.Shells.ShellKeys)(int)Kettle.Platform.TextInput.Pressed,
                        // fingers on a touch screen: the first moves the mouse (SDL); a second pinches and pans with it
                        Fingers = Kettle.Platform.Touch.Count,
                        Finger2 = Kettle.Platform.Touch.Count > 1 ? Kettle.Platform.Touch.Position(1) * device.PixelDensity / shells.Scale : default,
                    };
                    pointer = p;
                    guard.Fine(Controls);
                }
                catch (Exception e) { guard.Caught(Controls, e); }
                long at = Interlocked.Read(ref changedAt);
                if (at != 0 && Environment.TickCount64 - at > 250 && Interlocked.CompareExchange(ref changedAt, 0, at) == at)
                    try { session.ReloadScripts(); guard.Fine(Reloading); }
                    catch (Exception e) { guard.Caught(Reloading, e); }
                try
                {
                    session.PumpSession();
                    if (session.Kernel.Session == null)
                    {
                        session.Kernel.Changes.Idle(DateTime.UtcNow);   // a checkpoint by itself once idle (goal 6)
                        session.Kernel.CheckOutside();   // a texture saved in another program: a step on the history (goal 6)
                    }
                    guard.Fine(Keeping);
                }
                catch (Exception e) { guard.Caught(Keeping, e); }
                if (runner != null && waiting == 0 && !runner.Done) waiting = runner.Advance();
                if (runner == null || runner.Done)
                    try { InputDevices.Read(); } catch (Exception e) { guard.Caught(Controls, e); }   // the script's input until it ends, then yours
                double now = clock.Elapsed.TotalSeconds;
                try
                {
                    session.FollowGame();
                    session.Runtime.Tick(now - last);
                    guard.Fine(Game);
                }
                catch (Exception e) { guard.Caught(Game, e); }
                last = now;
                if (waiting > 0) waiting--;
                try
                {
                    session.Renderer.Resize(device.Width, device.Height);
                    shells.Frame(input);
                    guard.Fine(Ui);
                }
                catch (Exception e)
                {
                    guard.Caught(Ui, e);
                    if (guard.InARow(Ui) == 3)   // not a passing state: the shell starts over
                        try { shells.Remake(); }
                        catch (Exception again) { guard.Caught(Ui, again); }
                }
                try
                {
                    // F9 starts and stops a capture of the view; F8 marks a moment in it
                    if (Keyboard.Pressed(Keyboard.Key.F9))
                    {
                        if (session.Capture == null) Log.Info("capture → " + session.StartCapture(Path.Combine(session.Project.Root, "build", "captures", DateTime.Now.ToString("yyyy-MM-dd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + ".y4m")));
                        else Log.Info("capture: " + session.StopCapture());
                    }
                    if (Keyboard.Pressed(Keyboard.Key.F8) && session.Capture != null) { session.Capture.Mark("mark"); Log.Info($"mark at frame {session.Capture.Rendered}"); }
                    session.RenderFrame();
                    guard.Fine(Draw);
                }
                catch (Exception e) { guard.Caught(Draw, e); }
                // the GPU's device gone, or nothing seen for ten seconds: the window is no use to anyone. What was done is
                // kept, and it opens again or says so
                if (guard.Last is GpuDeviceLostException && guard.InARow(Ui) + guard.InARow(Draw) > 0
                    || guard.FailingFor(Ui) > 10 && guard.InARow(Ui) > 100 || guard.FailingFor(Draw) > 10 && guard.InARow(Draw) > 100)
                {
                    lost = guard.Last;
                    break;
                }
                if (guard.InARow(Ui) + guard.InARow(Draw) > 0) Thread.Sleep(5);   // no display to wait for: not flat out
                Opened();
                // the start window's picture of this project, once it has settled
                if (++windowFrames == 180 && !startWindow)
                    try { StartWindow.TakePicture(session); } catch (Exception e) { Log.Warn("no picture for the start window: " + e.Message); }
            }
        }
        if (headless && shells.Current is Kettle.Shells.Start.StartShell { Chosen: { } picked }) StartWindow.Chosen = picked;
        if (startWindow && lost == null) return runner?.Failure != null ? 1 : 0;   // nothing of its own to keep

        var sent = shells.Sent.ToList();
        if (runner != null && sent.Count > 0)
        {
            Directory.CreateDirectory(output);
            File.WriteAllLines(Path.Combine(output, "shell-commands.kcmd"), sent);
        }
        int saved = 0;
        bool unwritten = false;
        try { saved = session.Kernel.Save(); }
        catch (Exception e) when (!headless) { unwritten = true; Log.Error($"not everything was written on closing ({e.Message}); the project's log has it, and the next start reads it"); }
        if (!headless && session.Kernel.Session == null)
            try { if (session.Kernel.Changes.Auto("closing") is { } c) Log.Info("checkpoint " + c + " (closing)"); }
            catch (Exception e) { Log.Warn("checkpoint on closing: " + e.Message); }
        if (lost != null)
        {
            string report = CrashReport.Write(lost.ToString());
            if (lost is GpuDeviceLostException && HotPatchLaunch.OpensAgain) return HotPatchLaunch.Again;
            session.Device?.ShowError("Kettle", $"Kettle can't draw any more and has to close.{(unwritten ? "" : " Your work is kept.")}\n\n{lost.Message}" + (report != null ? $"\n\nReport: {report}" : ""));
            return 1;
        }
        foreach (var p in session.Runtime.Problems) Log.Warn("problem: " + p);
        if (runner?.Failure != null) { Log.Error(runner.Failure); return 1; }
        if (runner != null)
            Log.Info($"script {Path.GetFileName(scriptPath)}: {runner.Commands} commands, {runner.Frames} frames, {runner.Written.Count} files written, " +
                     $"{saved} saved, in {clock.Elapsed.TotalSeconds:F1} s");
        return 0;
    }

    /// <summary>The scene view's keys held now (by USB HID usage, as SDL's scancodes).</summary>
    static Kettle.Shells.ViewKeys ViewKeysDown()
    {
        var k = Kettle.Shells.ViewKeys.None;
        if (Keyboard.DownScancode(26)) k |= Kettle.Shells.ViewKeys.W;
        if (Keyboard.DownScancode(4)) k |= Kettle.Shells.ViewKeys.A;
        if (Keyboard.DownScancode(22)) k |= Kettle.Shells.ViewKeys.S;
        if (Keyboard.DownScancode(7)) k |= Kettle.Shells.ViewKeys.D;
        if (Keyboard.DownScancode(20)) k |= Kettle.Shells.ViewKeys.Q;
        if (Keyboard.DownScancode(8)) k |= Kettle.Shells.ViewKeys.E;
        if (Keyboard.DownScancode(9)) k |= Kettle.Shells.ViewKeys.F;
        if (Keyboard.DownScancode(21)) k |= Kettle.Shells.ViewKeys.R;
        if (Keyboard.DownScancode(11)) k |= Kettle.Shells.ViewKeys.H;
        if (Keyboard.DownScancode(12)) k |= Kettle.Shells.ViewKeys.I;
        if (Keyboard.DownScancode(19)) k |= Kettle.Shells.ViewKeys.P;
        if (Keyboard.DownScancode(14)) k |= Kettle.Shells.ViewKeys.K;
        if (Keyboard.DownScancode(17)) k |= Kettle.Shells.ViewKeys.N;
        if (Keyboard.DownScancode(27)) k |= Kettle.Shells.ViewKeys.X;
        if (Keyboard.DownScancode(23)) k |= Kettle.Shells.ViewKeys.T;
        if (Keyboard.DownScancode(6)) k |= Kettle.Shells.ViewKeys.C;
        if (Keyboard.DownScancode(15)) k |= Kettle.Shells.ViewKeys.L;
        if (Keyboard.DownScancode(47)) k |= Kettle.Shells.ViewKeys.BracketLeft;
        if (Keyboard.DownScancode(48)) k |= Kettle.Shells.ViewKeys.BracketRight;
        if (Keyboard.DownScancode(59)) k |= Kettle.Shells.ViewKeys.F2;
        if (Keyboard.DownScancode(60)) k |= Kettle.Shells.ViewKeys.F3;
        if (Keyboard.DownScancode(61)) k |= Kettle.Shells.ViewKeys.F4;
        if (Keyboard.DownScancode(43)) k |= Kettle.Shells.ViewKeys.Tab;
        if (Keyboard.DownScancode(225) || Keyboard.DownScancode(229)) k |= Kettle.Shells.ViewKeys.Shift;
        if (Keyboard.DownScancode(226) || Keyboard.DownScancode(230)) k |= Kettle.Shells.ViewKeys.Alt;
        if (Keyboard.DownScancode(224) || Keyboard.DownScancode(228)) k |= Kettle.Shells.ViewKeys.Ctrl;
        return k;
    }

    static bool scaleKeyWas;

    /// <summary>Ctrl with = (or keypad +), - (or keypad -) or 0, on the frame it goes down: 1, -1 or 2; else 0.</summary>
    static int ScaleKeys()
    {
        // USB HID usages (SDL scancodes): - 45, = 46, 0 39, keypad - 86, keypad + 87, ctrl 224 and 228
        bool ctrl = Keyboard.DownScancode(224) || Keyboard.DownScancode(228);
        int which = !ctrl ? 0 : Keyboard.DownScancode(46) || Keyboard.DownScancode(87) ? 1
            : Keyboard.DownScancode(45) || Keyboard.DownScancode(86) ? -1 : Keyboard.DownScancode(39) ? 2 : 0;
        bool was = scaleKeyWas;
        scaleKeyWas = which != 0;
        return was ? 0 : which;
    }

    internal static (int, int) Size(string s)
    {
        var parts = s.Split('x');
        return (int.Parse(parts[0]), int.Parse(parts[1]));
    }

    static int ConvertUnity(string[] args)
    {
        string from = Arg(args, "--from") ?? throw new ArgumentException("convert-unity: --from <unity project> is needed");
        string outDir = Arg(args, "--out") ?? throw new ArgumentException("convert-unity: --out <folder> is needed");
        // --packages <dir>[;<dir>]: folders holding git-sourced packages by name (before KETTLE_UNITY_PACKAGES)
        var project = new Kettle.Unity.Import.UnityProject(from, PackageRoots(Arg(args, "--packages")));
        var scenes = new List<string>();
        for (int i = 1; i < args.Length - 1; i++) if (args[i] == "--scene") scenes.Add(args[i + 1]);
        if (scenes.Count == 0) scenes = project.BuildScenes();
        if (scenes.Count == 0) throw new ArgumentException("convert-unity: no scenes named and none in the build settings");
        // --port <dir>: the game's port plan (<port>/port.json, in the port's own repository: shader map, scripts dropped, hand-written replacements)
        var plan = Arg(args, "--port") is { } portDir ? Kettle.Unity.Import.PortPlan.Load(Path.GetFullPath(portDir)) : null;
        var conv = new Kettle.Unity.Import.UnityConverter(project, outDir) { Port = plan };
        var written = new List<string>();
        foreach (var scene in scenes)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var data = conv.ConvertScene(scene, out var path);
            written.Add(path);
            Console.WriteLine($"{scene} → {path}: {data.Count} objects ({sw.ElapsedMilliseconds} ms)");
        }
        string name = Arg(args, "--name") ?? new DirectoryInfo(project.Root).Name;
        conv.WriteProject(name, written, scripts: true);
        Console.WriteLine($"{conv.Report.SkippedCount} things left behind; see {Path.Combine(conv.Out, "convert-report.md")}");
        var scripts = Kettle.Unity.Import.ScriptInventory.Read(project.Root);
        var kettleApi = Kettle.Unity.Import.ScriptInventory.GameAssemblies();
        string apiReport = scripts.ToMarkdown($"{name}: Unity APIs its scripts use", kettleApi);
        var (names, have, uses, haveUses) = scripts.Coverage(kettleApi);
        Console.WriteLine($"scripts: {scripts.Files} read; Kettle has {have} of {names} Unity names they use ({100.0 * haveUses / Math.Max(1, uses):F0}% of uses)");
        var rewriter = new Kettle.Unity.Import.ScriptRewriter();
        string rewriteReport = rewriter.RewriteProject(project.Root, conv.Out, out var left, out int scriptFiles, plan);
        if (plan != null) Console.WriteLine(plan);
        File.WriteAllText(Path.Combine(conv.Out, "scripts-report.md"), apiReport + "\n" + rewriteReport);
        Console.WriteLine($"scripts rewritten into {Path.Combine(conv.Out, "scripts")}: {rewriter.Applied.Values.Sum()} rewrites; {left.Count} compiler errors left by hand; see scripts-report.md");
        return 0;
    }

    /// <summary>The folders of <c>--packages</c>: separated by ';' (or the system's path separator).</summary>
    internal static string[] PackageRoots(string value) => value == null ? null
        : value.Split(new[] { ';', Path.PathSeparator }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    internal static string Arg(string[] a, string name)
    {
        int i = Array.IndexOf(a, name);
        return i >= 0 && i + 1 < a.Length ? a[i + 1] : null;
    }
}
