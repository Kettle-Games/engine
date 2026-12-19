using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kettle.Kernel;
using Kettle.Pipeline;

namespace Kettle.Checks;

/// <summary>Milestone 5: Meadow, shaped live by a command script in the real <c>kettle</c> program.</summary>
static class MeadowChecks
{
    static readonly string[] HostVerbs = { "frames", "wait", "hold", "release", "press", "shot", "dump" };
    const string Scene = "scenes/meadow.scene.json";

    [Check("meadow", Slow = true, Order = 40)]
    static void Meadow()
    {
        string dir = Paths.Scratch("meadow");
        KernelChecks.CopyMeadow(dir);
        string original = File.ReadAllText(Path.Combine(dir, Scene));

        // 1. the editor program runs the script headless: builds onto the scene, plays input, writes pictures and state
        var (code, text) = Kettle("--headless", "--project", dir, "--script", "checks/shape.kcmd", "--size", "640x360");
        Expect.Equal(0, code, "kettle --headless --script exit code\n" + text);
        string outDir = Path.Combine(dir, "build", "script", "shape");
        foreach (var f in new[] { "1-start.png", "3-jumping.png", "4-end.png", "2-walked.json", "3-jumping.json", "4-end.json" })
            Expect.That(File.Exists(Path.Combine(outDir, f)), "script wrote " + f);
        Expect.That(new FileInfo(Path.Combine(outDir, "3-jumping.png")).Length > 2000, "the jumping picture isn't empty");

        // 2. the saved file holds exactly the commands' edits: the same lines on a fresh copy, with no game running,
        //    save the same file (ids aside, which are random per run)
        string saved = File.ReadAllText(Path.Combine(dir, Scene));
        Expect.That(saved != original, "the script's commands changed the saved scene");
        string replayDir = Paths.Scratch("meadow-replay");
        KernelChecks.CopyMeadow(replayDir);
        int commands = 0;
        using (var k = Kernel.Kernel.Open(replayDir))
        {
            foreach (var raw in File.ReadAllLines(Paths.Of("games/Meadow/checks/shape.kcmd")))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                string verb = line.Split(' ')[0];
                if (HostVerbs.Contains(verb) || verb == "expect") continue;   // input and queries change no saved data
                var a = k.Run(line, Who.Check);
                Expect.That(a.Ok, $"replay `{line}`: {a.Text}");
                commands++;
            }
            k.Save();
        }
        Expect.Equal(Ids(File.ReadAllText(Path.Combine(replayDir, Scene))), Ids(saved), "saved scene = the commands' edits and nothing else");

        // 3. the movement is never saved, but it happened
        var savedData = SceneFormat.Read(saved);
        Expect.Equal(new Vector3(-4, 1, -3), Position(savedData, "Hero"), "Hero's saved position is the commanded one");
        Expect.Equal(Vector3.Zero, Position(savedData, "Player"), "the Walker's walk isn't saved");
        var walked = Position(Dump(outDir, "2-walked.json"), "Hero");
        Expect.That(Vector3.Distance(walked, new Vector3(0, 1, -3)) < 1e-3f, $"walked 4 m right, got {walked}");
        var jumping = Position(Dump(outDir, "3-jumping.json"), "Hero");
        Expect.That(jumping.Y > 2.0f, $"in the air mid-jump, got {jumping}");
        var end = Position(Dump(outDir, "4-end.json"), "Hero");
        Expect.That(Math.Abs(end.Y - 1) < 1e-3f && Vector3.Distance(end, new Vector3(-4, 1, -3)) > 1, $"landed somewhere else, got {end}");
        Expect.That(Vector3.Distance(Position(Dump(outDir, "4-end.json"), "Player"), Vector3.Zero) > 0.5f, "the Walker walked (live)");

        // 4. a reload rebuilds the same saved state: the file reads and writes back unchanged, and the live scene
        //    built from it differs from it nowhere
        using (var k = Kernel.Kernel.Open(dir))
        {
            Expect.Equal(saved, SceneFormat.Write(k.Workspace.Scene(Scene).Data), "the saved scene reads back the same");
            Expect.Equal(0, k.Save(), "nothing to save after a reload");
            var live = new LiveBridge(k, new Runtime { Deterministic = true });
            live.Start();
            Expect.Equal(0, live.Diff(Scene).Count, "the reloaded live scene is the saved one");
            Expect.Equal("6", Ok(k, "get Hero.Hero.speed"), "the command's speed edit came back");
        }

        // 5. kettle-player has no kernel or shell code
        Note.Add($"{commands} command lines, outputs in {outDir}; " + PlayerHasNoEditorCode());
    }

    /// <summary>Every project kettle-player reaches is runtime, platform or module; and, when a build of it is at hand
    /// (build-two-targets), the program itself names no kernel, shell, pipeline or compiler type.</summary>
    static string PlayerHasNoEditorCode()
    {
        var seen = new HashSet<string>();
        var todo = new Stack<string>();
        todo.Push(Paths.Of("hosts/Player/Kettle.Player.csproj"));
        while (todo.Count > 0)
        {
            string p = Path.GetFullPath(todo.Pop());
            if (!seen.Add(p)) continue;
            string xml = File.ReadAllText(p);
            var layer = Regex.Match(xml, "<KettleLayer>([^<]+)</KettleLayer>").Groups[1].Value;
            Expect.That(layer is "runtime" or "platform" or "module" or "host-player", $"kettle-player reaches {Path.GetFileName(p)} ({layer})");
            Expect.That(!xml.Contains("Microsoft.CodeAnalysis"), $"{Path.GetFileName(p)} brings the compiler into the player");
            foreach (Match m in Regex.Matches(xml, "<ProjectReference Include=\"([^\"]+)\""))
                todo.Push(Path.Combine(Path.GetDirectoryName(p)!, m.Groups[1].Value.Replace('\\', Path.DirectorySeparatorChar)));
        }
        string name = Targets.HostOs == "windows" ? "windows" : "linux";
        string player = Path.Combine(Path.GetTempPath(), "kettle-checks", "build", name, name == "windows" ? "kettle-player.exe" : "kettle-player");
        if (!File.Exists(player)) return $"player reaches {seen.Count} projects, none above the runtime (no build to scan)";
        byte[] bytes = File.ReadAllBytes(player);
        foreach (var word in new[] { "Kettle.Kernel", "Kettle.Pipeline", "Kettle.Shell", "Microsoft.CodeAnalysis", "LiveBridge" })
            Expect.That(Find(bytes, System.Text.Encoding.UTF8.GetBytes(word)) < 0, $"the built player contains \"{word}\"");
        Expect.That(Find(bytes, System.Text.Encoding.UTF8.GetBytes("Walker")) >= 0, "the built player has the game's scripts (sanity)");
        return $"player reaches {seen.Count} projects and its {bytes.Length / 1024} KB program names no kernel, shell or pipeline type";
    }

    static int Find(byte[] hay, byte[] needle) => hay.AsSpan().IndexOf(needle);

    static string Ids(string text)
    {
        var map = new Dictionary<string, int>();
        return Regex.Replace(text, "\"[0-9a-f]{16}\"", m => map.TryGetValue(m.Value, out int i) ? $"\"id{i}\"" : $"\"id{map[m.Value] = map.Count}\"");
    }

    [Check("meadow-physics", Slow = true, Order = 67)]
    static void MeadowPhysics()
    {
        string dir = Paths.Scratch("meadow-physics");
        KernelChecks.CopyMeadow(dir);
        var (code, text) = Kettle("--headless", "--project", dir, "--script", "checks/physics.kcmd", "--size", "640x360");
        Expect.Equal(0, code, "kettle --script checks/physics.kcmd (the hero stands on the rock)\n" + text);
        string outDir = Path.Combine(dir, "build", "script", "physics");

        var landed = Dump(outDir, "3-landed.json");
        var ball = Position(landed, "Ball");
        Expect.That(ball.X < -6 && MathF.Abs(ball.Y - 0.5f) < 0.02f, $"the ball rolled off the ramp's low end and rests on the ground: {ball}");
        var hero = Position(landed, "Hero");
        Expect.That(MathF.Abs(hero.Y - 1) < 1e-3f && hero.Z > -2, $"the hero jumped forward off the rock and landed on the ground: {hero}");

        // the sound: the jump's chirp starts on the frame of the jump, the landing's thud about 50 frames later
        var clip = global::Kettle.Audio.AudioClip.ReadWav(Path.Combine(outDir, "sound.wav"));
        Expect.Equal(131 * 800, clip.samples, "131 frames of sound at 800 samples a frame");
        var bursts = Bursts(clip.data, clip.channels);
        Expect.Equal(2, bursts.Count, "two sounds: " + string.Join(", ", bursts.Select(b => $"{b.start}..{b.end}")));
        Expect.That(bursts[0].start - 51 * 800 is >= 0 and < 48, $"the jump sound starts with the jump (frame 52; its fade-in is 2 ms): sample {bursts[0].start}");
        Expect.That(bursts[1].start > bursts[0].end && bursts[1].start - bursts[0].start is > 45 * 800 and < 56 * 800,
            $"the landing sound comes after it, when the hero lands: sample {bursts[1].start}");
        float zJump = Crossings(clip.data, clip.channels, bursts[0].start), zLand = Crossings(clip.data, clip.channels, bursts[1].start);
        Expect.That(zJump > 2 * zLand, $"the first is the bright chirp, the second the low thud ({zJump:F0} vs {zLand:F0} crossings a second)");
        Note.Add($"ball rolled to ({ball.X:F1}, {ball.Y:F2}); hero on the rock at 1.525, then on the ground; jump at {bursts[0].start / 800}, landing at {bursts[1].start / 800}");
    }

    /// <summary>Runs of sound (left channel above 0.01) separated by at least 20 ms of silence.</summary>
    static List<(int start, int end)> Bursts(float[] data, int channels)
    {
        var list = new List<(int, int)>();
        int n = data.Length / channels, start = -1, quiet = 0;
        for (int i = 0; i < n; i++)
        {
            bool loud = MathF.Abs(data[i * channels]) > 0.01f;
            if (loud) { if (start < 0) start = i; quiet = 0; }
            else if (start >= 0 && ++quiet > 960) { list.Add((start, i - quiet)); start = -1; }
        }
        if (start >= 0) list.Add((start, n));
        return list;
    }

    static float Crossings(float[] data, int channels, int from)
    {
        int count = 0, len = 4800;
        for (int i = from + 1; i < from + len && i * channels < data.Length; i++)
            if ((data[i * channels] >= 0) != (data[(i - 1) * channels] >= 0)) count++;
        return count * 48000f / len / 2;
    }

    static SceneData Dump(string dir, string file) => SceneFormat.Read(File.ReadAllText(Path.Combine(dir, file)));

    static Vector3 Position(SceneData s, string name)
    {
        var o = s.Objects.FirstOrDefault(x => x.Name == name) ?? throw new CheckFailed($"no {name} in the scene");
        var t = o.Components.First(c => c.Type == "Transform");
        var v = t.Get("localPosition");
        if (v == null) return Vector3.Zero;
        Expect.That(v.TryVector3(out var p), name + " position isn't a vector");
        return p;
    }

    static string Ok(Kernel.Kernel k, string line)
    {
        var a = k.Run(line, Who.Check);
        Expect.That(a.Ok, $"`{line}` was refused: {a.Text}");
        return a.Text;
    }

    /// <summary>Runs the editor program (built here first, in the configuration the checks run in).</summary>
    internal static (int code, string output) Kettle(params string[] args)
        => Run("dotnet", new[] { EditorPath() }.Concat(args).ToArray());

    /// <summary>Builds kettle (the editor host) and returns its dll's path.</summary>
    internal static string EditorPath()
    {
        string csproj = Paths.Of("hosts/Editor/Kettle.Editor.csproj");
        string config = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}") ? "Release" : "Debug";
        var (bc, bo) = Run("dotnet", "build", csproj, "-c", config, "--nologo", "-v", "q");
        Expect.Equal(0, bc, "building kettle\n" + bo);
        var (pc, path) = Run("dotnet", "msbuild", csproj, "-p:Configuration=" + config, "-getProperty:TargetPath", "--nologo");
        Expect.Equal(0, pc, "kettle's path\n" + path);
        return path.Trim();
    }

    internal static (int code, string output) Run(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        string o = p.StandardOutput.ReadToEnd() + err.Result;
        p.WaitForExit();
        return (p.ExitCode, o);
    }
}
