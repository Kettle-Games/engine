using System.Collections.Concurrent;
using System.Globalization;
using Kettle;
using Kettle.Capture;

/// <summary>
/// <c>kettle follow --project DIR [--scene NAME] [--size WxH]</c>: the standby re-run behind <c>capture clip</c> after a
/// long session (goal 4; the editor starts it, <see cref="ClipStandby"/>). It opens the project as a render does and
/// reads from stdin what the editor's replay buffer gained (<see cref="ReplayBuffer.WriteSince"/>) and <c>to FRAME</c>,
/// running the game that far behind the live one, undrawn. On <c>clip</c> and a render's arguments (tab-separated) it
/// checks the clip's run is the one it played and renders the clip from where it is into the clip's folder, with its
/// render.log, then exits. When it can't (the clip starts before it, or isn't the run it followed) it renders the clip
/// from the start instead, as the editor would have. It exits when stdin closes.
/// </summary>
static class FollowVerb
{
    public static int Run(string[] args)
    {
        var inv = CultureInfo.InvariantCulture;
        string root = Path.GetFullPath(Cli.Arg(args, "--project") ?? ".");
        var (w, h) = Cli.Size(Cli.Arg(args, "--size") ?? "1280x720");
        using var session = Session.Open(root, deterministic: true, captureAudio: true);
        if (Cli.Arg(args, "--scene") is { } sceneName && session.Kernel.ActiveScene != sceneName)
        {
            Console.WriteLine($"refused: the run was recorded in {sceneName}; this project starts in {session.Kernel.ActiveScene}");
            return 3;
        }
        session.OpenRenderer(headless: true, w, h);   // as the render opens it, so the game sees the same screen
        var audio = session.Runtime.System<Kettle.Audio.AudioSystem>();
        var follower = new ClipFollower().Play();
        var lines = new BlockingCollection<string>();
        var reader = new Thread(() =>
        {
            try { while (Console.In.ReadLine() is { } l) lines.Add(l); }
            catch (IOException) { }
            lines.CompleteAdding();
        }) { IsBackground = true, Name = "follow stdin" };
        reader.Start();
        Console.WriteLine($"following {session.Project.Name} ({session.Kernel.ActiveScene})");
        int target = 0;
        while (true)
        {
            bool behind = follower.Ran < Math.Min(target, follower.Known);
            if (lines.TryTake(out var line, behind ? 0 : 250))
            {
                if (line.StartsWith("to ", StringComparison.Ordinal))
                {
                    // there before reading on: a clip right after finds it where it was told to be
                    target = int.Parse(line.AsSpan(3), inv);
                    while (follower.Advance(session.Runtime, target, most: 600) > 0) audio?.ClearCapture();   // only a clip's sound is kept
                }
                else if (line.StartsWith("clip\t", StringComparison.Ordinal)) return Clip(session, follower, audio, line.Split('\t')[1..], root);
                else follower.Take(line);
                continue;
            }
            if (lines.IsCompleted) return 0;
            if (behind)
            {
                follower.Advance(session.Runtime, target, most: 600);
                audio?.ClearCapture();
            }
        }
    }

    static int Clip(Session session, ClipFollower follower, Kettle.Audio.AudioSystem audio, string[] args, string root)
    {
        var inv = CultureInfo.InvariantCulture;
        string outDir = Path.GetFullPath(Cli.Arg(args, "--out") ?? Path.Combine(root, "build", "clips", "clip"));
        Directory.CreateDirectory(outDir);
        // its own render.log: the editor that started it may be gone by now
        var log = new StreamWriter(Path.Combine(outDir, "render.log"), append: true) { AutoFlush = true };
        Console.SetOut(log);
        try
        {
            string Find(string f) => f == null ? null : Path.GetFullPath(Path.IsPathRooted(f) ? f : Path.Combine(root, f));
            string replay = Find(Cli.Arg(args, "--replay")), stepsFile = Find(Cli.Arg(args, "--steps"));
            if (replay == null || stepsFile == null) return FromStart(args, "a clip from the standby needs --replay and --steps");
            string inputText = File.ReadAllText(replay);
            var recording = InputRecording.Parse(inputText, replay);
            var steps = FrameSteps.Load(stepsFile);
            if (follower.Matches(inputText, steps) is { } why) return FromStart(args, "the clip's run isn't the one it followed: " + why);
            var social = Cli.Arg(args, "--social") is { } preset ? SocialPreset.Find(preset) : null;
            var (w, h) = Cli.Size(Cli.Arg(args, "--size") ?? "1280x720");
            if (social != null && Cli.Arg(args, "--size") == null) (w, h) = (social.Width, social.Height);
            var settings = new RenderSettings
            {
                Width = w, Height = h,
                Frames = int.Parse(Cli.Arg(args, "--frames") ?? steps.Frames.ToString(inv), inv),
                Layers = Cli.Arg(args, "--layers") ?? "all",
                Encode = args.Contains("--mp4") ? "mp4" : null,
            };
            Cli.ClipSettings(args, settings, steps, social, recording);
            if (settings.StartFrame < follower.Ran) return FromStart(args, $"the clip starts at frame {settings.StartFrame}; the standby is at {follower.Ran}");
            settings.RanFrames = follower.Ran;
            audio?.ClearCapture();   // the clip's sound is counted from here
            int code = Render(session, follower, audio, settings, recording, replay, outDir, w, h);
            Console.WriteLine($"exit {code}");
            return code;
        }
        catch (Exception e) { Console.WriteLine("failed: " + e); return 1; }
        finally { log.Dispose(); }
    }

    /// <summary>The clip rendered from the start by another kettle, as the editor would without a standby (this one ran
    /// on too far, or followed another run).</summary>
    static int FromStart(string[] args, string why)
    {
        Console.WriteLine($"the standby couldn't ({why}): rendering from the start");
        string exe = Environment.ProcessPath ?? "kettle";
        var psi = new System.Diagnostics.ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true };
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) psi.ArgumentList.Add(typeof(Session).Assembly.Location);
        psi.ArgumentList.Add("render");
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (Console.Out) Console.WriteLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (Console.Out) Console.WriteLine(e.Data); };
        p.BeginOutputReadLine(); p.BeginErrorReadLine();
        p.WaitForExit();
        Console.WriteLine($"exit {p.ExitCode}");
        return p.ExitCode;
    }

    static int Render(Session session, ClipFollower follower, Kettle.Audio.AudioSystem audio, RenderSettings settings, InputRecording recording, string replay, string outDir, int w, int h)
    {
        if (session.Renderer.Width != w || session.Renderer.Height != h) session.Renderer.Resize(w, h);
        var source = new RenderSource
        {
            Project = session.Project.Name,
            Commit = Cli.Commit(session.Project.Root),
            Scene = session.Kernel.ActiveScene,
            Recording = Path.GetRelativePath(session.Project.Root, replay).Replace('\\', '/'),
            RecordingHash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(replay))),
            RecordingFrames = recording.LastFrame + 1,
            Marks = recording.Marks,
        };
        Console.WriteLine($"from the standby re-run at frame {follower.Ran} of {settings.Frames}");
        var reports = new OfflineRender(session.Runtime, () => session.Live.Active, session.Renderer, audio, settings, outDir).Run(source);
        int bad = 0;
        foreach (var r in reports)
        {
            Console.WriteLine($"{r.Name}: {r.Frames}/{r.Expected} frames {w}x{h}, {r.Black} black{(r.Sound == null ? "" : r.InSync ? ", in sync" : ", OUT OF SYNC")} → {Path.Combine(outDir, r.Encoded ?? r.Video ?? "")}");
            foreach (var p in r.Problems) Console.WriteLine("  problem: " + p);
            foreach (var n in r.Notes) Console.WriteLine("  note: " + n);
            if (!r.Ok) bad++;
        }
        Console.WriteLine($"manifest → {Path.Combine(outDir, "manifest.json")}");
        return bad == 0 ? 0 : 1;
    }
}
