using Kettle;
using Kettle.Pipeline;
using Kettle.Platform;

// kettle: the editor program. Opens a project and runs its game live (a window, or headless with a script), or:
// build, targets, do, new, merge-driver (git runs this one).
return Cli.Run(args);

static class Cli
{
    public static int Run(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help") { Help(); return 0; }
        if (args[0] == "--version") { Console.WriteLine($"kettle {KettleInfo.Version} {PlatformInfo.Describe()}"); return 0; }
        Kettle.Kernel.Changes.DriverCommand = DriverCommand();
        try
        {
            switch (args[0])
            {
                case "merge-driver": return MergeDriver(args);
                case "new": return New(args);
                case "build": return Build(args);
                case "targets": return ListTargets(args);
                case "do": return Do(args);
                case var a when a.StartsWith("--", StringComparison.Ordinal): return Open(args);
                default: Console.Error.WriteLine("unknown command: " + args[0]); Help(); return 2;
            }
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException or ArgumentException or FileNotFoundException)
        {
            Log.Error(e.Message);
            return 1;
        }
    }

    static void Help() => Console.WriteLine("""
        kettle [--project <folder>] [--headless] [--script <file.kcmd>] [--shell level|none] [--out <folder>] [--size WxH] [--no-render]
                                                 open the project and run it live; with --headless the script
                                                 drives it (frames at a fixed step) and the program exits at its end
        kettle build [--project <folder>] (--target <name> | --all) [--out <folder>]
        kettle targets [--project <folder>]      list targets with the project's overrides applied
        kettle do [--project <folder>] [--no-save] ["<line>" …]
                                                 run command-language lines (or stdin) on the project; `kettle do help`
        kettle new <folder> [--name <name>]      a new project: a scene, its file index, .gitattributes (LFS for big assets)
        kettle merge-driver %O %A %B %P          git's merge driver for scenes, prefabs and data (`kettle do "changes setup"`)
        kettle --version
        """);

    /// <summary>How git should start this program as its merge driver: the apphost, or dotnet and the dll.</summary>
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
    static int New(string[] args)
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
        if (args.Contains("--all")) names.AddRange(Targets.Defaults.Where(t => t.Ready && t.BuildOn.Contains(Targets.HostOs)).Select(t => t.Name));
        else names.Add(Arg(args, "--target") ?? throw new ArgumentException("build needs --target <name> or --all"));
        foreach (var name in names)
        {
            var r = Builder.Build(project, name, Path.Combine(outRoot, name));
            Log.Info($"built {project.Name} for {name}: {r.Files} files ({r.CacheHits} cached), player {(r.Aot ? "ahead of time" : "JIT")} in {r.Time.TotalSeconds:F1} s → {r.Output}");
        }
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
            if (args[i] == "--project") { i++; continue; }
            if (args[i] == "--no-save") continue;
            lines.Add(args[i]);
        }
        if (lines.Count == 0) { string l; while ((l = Console.ReadLine()) != null) lines.Add(l); }
        using var k = Kettle.Kernel.Kernel.Open(Arg(args, "--project") ?? ".");
        int refused = 0;
        foreach (var line in lines)
        {
            var a = k.Run(line, Kettle.Kernel.Who.Bar);
            if (a.Text.Length > 0) Console.WriteLine(a.ToString());
            if (!a.Ok) refused++;
        }
        if (!args.Contains("--no-save")) { int n = k.Save(); if (n > 0) Console.WriteLine($"saved {n} file{(n == 1 ? "" : "s")}"); }
        return refused == 0 ? 0 : 1;
    }

    /// <summary>Opens a project and runs it live. Headless: runs the script to its end at a fixed step, saves, exits
    /// (1 if a line was refused). In a window: the script plays out frame by frame while the game runs.</summary>
    static int Open(string[] args)
    {
        bool headless = args.Contains("--headless");
        string script = Arg(args, "--script");
        if (headless && script == null) throw new ArgumentException("--headless needs --script <file.kcmd> (it decides when to stop)");
        using var session = Session.Open(Arg(args, "--project") ?? ".", deterministic: headless);
        string scriptPath = script == null ? null : Path.GetFullPath(Path.Combine(session.Project.Root, script));
        if (scriptPath != null && !File.Exists(scriptPath)) scriptPath = Path.GetFullPath(script);
        string output = Arg(args, "--out") ?? Path.Combine(session.Project.Root, "build", "script", script == null ? "window" : Path.GetFileNameWithoutExtension(script));
        var (w, h) = Size(Arg(args, "--size") ?? (headless ? "1280x720" : "1600x900"));
        if (!args.Contains("--no-render")) session.OpenRenderer(headless, w, h);
        using var shells = new ShellHost(session);
        shells.Switch(Arg(args, "--shell") ?? (headless ? "none" : "level"));
        var runner = scriptPath == null ? null : new ScriptRunner(session, shells, File.ReadAllLines(scriptPath), output);
        var idle = new Kettle.Shells.ShellInput { Pointer = new(-1, -1) };
        var clock = System.Diagnostics.Stopwatch.StartNew();

        if (headless)
        {
            int frames;
            while ((frames = runner.Advance()) > 0)
                for (int i = 0; i < frames; i++) { session.Runtime.Tick(0); shells.Frame(idle); }
        }
        else
        {
            var device = session.Device;
            int waiting = 0;
            // scripts saved from the IDE reload under the running game (a moment after the last change)
            long changedAt = 0;
            using var watcher = session.Project.Scripts == null ? null : new FileSystemWatcher(session.Project.PathOf(session.Project.Scripts), "*.cs")
            {
                IncludeSubdirectories = true, EnableRaisingEvents = true,
            };
            if (watcher != null)
            {
                FileSystemEventHandler changed = (_, _) => Interlocked.Exchange(ref changedAt, Environment.TickCount64);
                watcher.Changed += changed; watcher.Created += changed; watcher.Deleted += changed;
                watcher.Renamed += (_, _) => Interlocked.Exchange(ref changedAt, Environment.TickCount64);
            }
            double last = 0;
            var pointer = Kettle.Platform.Mouse.Position;
            while (device.Pump())
            {
                var p = Kettle.Platform.Mouse.Position;
                var input = new Kettle.Shells.ShellInput
                {
                    Pointer = p,
                    Pressed = Kettle.Platform.Mouse.Pressed(Kettle.Platform.Mouse.Button.Left),
                    Released = Kettle.Platform.Mouse.Released(Kettle.Platform.Mouse.Button.Left),
                    Held = Kettle.Platform.Mouse.Held(Kettle.Platform.Mouse.Button.Left),
                    PanHeld = Kettle.Platform.Mouse.Held(Kettle.Platform.Mouse.Button.Right) || Kettle.Platform.Mouse.Held(Kettle.Platform.Mouse.Button.Middle),
                    PanDelta = p - pointer,
                    Wheel = Kettle.Platform.Mouse.Wheel,
                };
                pointer = p;
                long at = Interlocked.Read(ref changedAt);
                if (at != 0 && Environment.TickCount64 - at > 250 && Interlocked.CompareExchange(ref changedAt, 0, at) == at)
                    session.ReloadScripts();
                if (runner != null && waiting == 0 && !runner.Done) waiting = runner.Advance();
                if (runner == null || runner.Done) InputDevices.Read();   // the script's input until it ends, then yours
                double now = clock.Elapsed.TotalSeconds;
                session.Runtime.Tick(now - last);
                last = now;
                if (waiting > 0) waiting--;
                session.Renderer.Resize(device.Width, device.Height);
                shells.Frame(input);
                if (session.Live.Active != null) session.Renderer.Render(session.Live.Active);
            }
        }

        var sent = shells.Sent.ToList();
        if (runner != null && sent.Count > 0)
        {
            Directory.CreateDirectory(output);
            File.WriteAllLines(Path.Combine(output, "shell-commands.kcmd"), sent);
        }
        int saved = session.Kernel.Save();
        foreach (var p in session.Runtime.Problems) Log.Warn("problem: " + p);
        if (runner?.Failure != null) { Log.Error(runner.Failure); return 1; }
        if (runner != null)
            Log.Info($"script {Path.GetFileName(scriptPath)}: {runner.Commands} commands, {runner.Frames} frames, {runner.Written.Count} files written, " +
                     $"{saved} saved, in {clock.Elapsed.TotalSeconds:F1} s");
        return 0;
    }

    static (int, int) Size(string s)
    {
        var parts = s.Split('x');
        return (int.Parse(parts[0]), int.Parse(parts[1]));
    }

    static string Arg(string[] a, string name)
    {
        int i = Array.IndexOf(a, name);
        return i >= 0 && i + 1 < a.Length ? a[i + 1] : null;
    }
}
