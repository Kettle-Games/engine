using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Kettle;
using Kettle.Platform;

// kettle-player: runs a built game from the content folder beside it. No editor code is in this program.
// Until the window and GPU arrive (milestone 4) it runs headless: --frames N runs N frames, then prints the state.
return Player.Run(args);

static class Player
{
    public static int Run(string[] args)
    {
        var sw = Stopwatch.StartNew();
        if (args.Contains("--version")) { Console.WriteLine($"kettle-player {KettleInfo.Version} {PlatformInfo.Describe()}"); return 0; }
        string content = ArgValue(args, "--content") ?? Path.Combine(AppContext.BaseDirectory, "content");
        try
        {
            var project = Project.Load(content);
            Log.Info($"kettle-player {KettleInfo.Version}: {project.Name} on {PlatformInfo.Describe()}");
            var runtime = new Runtime { Deterministic = args.Contains("--deterministic") };
            int types = runtime.Types.Register(typeof(Player).Assembly);
            runtime.WatchStatics(typeof(Player).Assembly);
            runtime.Boot(MakeGame(project.Game));
            LiveScene scene = null;
            if (project.StartScene != null)
                scene = runtime.Load(SceneFormat.Load(Path.Combine(project.Root, project.StartScene)), project.StartScene);
            Log.Info($"startup: {sw.Elapsed.TotalMilliseconds:F1} ms ({types} script types, {scene?.Count ?? 0} objects)");

            if (ArgValue(args, "--frames") is { } f)
            {
                int frames = int.Parse(f);
                var clock = Stopwatch.StartNew();
                double last = 0;
                for (int i = 0; i < frames; i++)
                {
                    double now = clock.Elapsed.TotalSeconds;
                    runtime.Tick(now - last);
                    last = now;
                }
                Log.Info($"{frames} frames in {clock.Elapsed.TotalMilliseconds:F1} ms; {runtime.Problems.Count} problem(s)");
                if (ArgValue(args, "--dump") is { } dump && scene != null) { File.WriteAllText(dump, SceneFormat.Write(scene.Dump())); Log.Info("state → " + dump); }
            }
            return 0;
        }
        catch (Exception e) when (e is IOException or FormatException or InvalidOperationException or UnauthorizedAccessException)
        {
            Log.Error(e.Message);
            return 1;
        }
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

    static string ArgValue(string[] a, string name)
    {
        int i = Array.IndexOf(a, name);
        return i >= 0 && i + 1 < a.Length ? a[i + 1] : null;
    }
}
