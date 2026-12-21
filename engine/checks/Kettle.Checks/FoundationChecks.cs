using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kettle.Pipeline;

namespace Kettle.Checks;

static class FoundationChecks
{
    // Which layers each layer may reference directly. The arrows only point down.
    static readonly Dictionary<string, string[]> Allowed = new()
    {
        ["platform"] = Array.Empty<string>(),
        ["runtime"] = new[] { "platform", "runtime" },
        ["kernel"] = new[] { "runtime", "kernel" },
        ["module"] = new[] { "runtime", "platform", "module" },
        ["module-kernel"] = new[] { "kernel", "runtime", "module" },
        ["shell"] = new[] { "kernel", "module-kernel", "shell", "runtime", "module" },
        ["pipeline"] = new[] { "runtime" },
        ["host-player"] = new[] { "runtime", "platform", "module" },
        ["host-editor"] = new[] { "runtime", "platform", "module", "kernel", "module-kernel", "shell", "pipeline" },
        ["checks"] = new[] { "runtime", "platform", "module", "kernel", "module-kernel", "shell", "pipeline" },
    };

    sealed record Proj(string Path, string Name, string Layer, List<string> Refs);

    static List<Proj> Projects()
    {
        var list = new List<Proj>();
        foreach (var f in Directory.EnumerateFiles(Paths.Engine, "*.csproj", SearchOption.AllDirectories))
        {
            if (f.Contains("/bin/") || f.Contains("/obj/") || f.Contains("/games/")) continue;
            string text = File.ReadAllText(f);
            var layer = Regex.Match(text, "<KettleLayer>(.*?)</KettleLayer>").Groups[1].Value;
            var refs = Regex.Matches(text, "<ProjectReference Include=\"(.*?)\"").SelectMany(m => Expand(Path.GetDirectoryName(f)!, m.Groups[1].Value)).ToList();
            list.Add(new Proj(Path.GetFullPath(f), Path.GetFileNameWithoutExtension(f), layer, refs));
        }
        return list;
    }

    /// <summary>A project reference's files: a path, or one with wildcards (every shell: shells/*/Kettle.Shell.*/…).</summary>
    static IEnumerable<string> Expand(string dir, string include)
    {
        if (!include.Contains('*')) return new[] { Path.GetFullPath(Path.Combine(dir, include)) };
        IEnumerable<string> at = new[] { dir };
        var parts = include.Replace('\\', '/').Split('/');
        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i];
            bool last = i == parts.Length - 1;
            at = part.Contains('*')
                ? at.SelectMany(d => Directory.Exists(d) ? (last ? Directory.GetFiles(d, part) : Directory.GetDirectories(d, part)) : Array.Empty<string>())
                : at.Select(d => Path.Combine(d, part));
        }
        return at.Select(Path.GetFullPath).Where(File.Exists).Order(StringComparer.Ordinal);
    }

    [Check("layers", Order = -10)]
    static void Layers()
    {
        var projects = Projects();
        var byPath = projects.ToDictionary(p => p.Path);
        int n = 0;
        foreach (var p in projects)
        {
            Expect.That(Allowed.ContainsKey(p.Layer), $"{p.Name}: unknown or missing <KettleLayer> \"{p.Layer}\"");
            foreach (var r in p.Refs)
            {
                Expect.That(byPath.TryGetValue(r, out var target), $"{p.Name}: references {r}, which isn't an engine project");
                Expect.That(Allowed[p.Layer].Contains(target.Layer), $"{p.Name} ({p.Layer}) may not reference {target.Name} ({target.Layer}): arrows only point down");
                n++;
            }
            // every project but the checks has a manifest naming its direct dependencies
            if (p.Layer == "checks") continue;
            string manifest = Path.Combine(Path.GetDirectoryName(p.Path)!, "module.json");
            Expect.That(File.Exists(manifest), $"{p.Name}: no module.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(manifest));
            var m = doc.RootElement;
            Expect.Equal("module", m.GetProperty("kettle").GetString(), $"{manifest}: kettle");
            Expect.Equal(p.Layer, m.GetProperty("layer").GetString(), $"{manifest}: layer");
            // "shells" stands for every shell (the hosts reference them by a wildcard; nothing lists them)
            var declared = m.GetProperty("depends").EnumerateArray().Select(x => x.GetString())
                .SelectMany(x => x == "shells" ? projects.Where(q => q.Layer == "shell" && ModuleName(q) != "Shell").Select(ModuleName) : new[] { x })
                .OrderBy(x => x).ToList();
            var actual = p.Refs.Select(r => ModuleName(byPath[r])).OrderBy(x => x).ToList();
            Expect.Equal(string.Join(",", actual), string.Join(",", declared), $"{p.Name}: module.json depends vs project references");
            Expect.That(m.TryGetProperty("budget", out _), $"{p.Name}: module.json has no budget");
        }
        Note.Add($"{projects.Count} projects, {n} references, all pointing down");
    }

    static string ModuleName(Proj p)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(p.Path)!, "module.json")));
        return doc.RootElement.GetProperty("name").GetString();
    }

    [Check("module-sizes")]
    static void ModuleSizes()
    {
        // Each module's assembly against its own size budget (the IL assembly as built for these checks).
        string bin = AppContext.BaseDirectory;
        int n = 0;
        foreach (var p in Projects().Where(p => p.Layer is not ("checks" or "host-player")))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(p.Path)!, "module.json")));
            var m = doc.RootElement;
            if (!m.GetProperty("budget").TryGetProperty("assemblyKB", out var kb)) continue;
            string dll = Path.Combine(bin, m.GetProperty("assembly").GetString() + ".dll");
            if (!File.Exists(dll)) continue; // not referenced by the checks (hosts)
            long size = new FileInfo(dll).Length;
            Expect.That(size <= kb.GetInt64() * 1024, $"{p.Name}: {size / 1024} KB, over its budget of {kb.GetInt64()} KB");
            n++;
        }
        Note.Add($"{n} assemblies within budget");
    }

    [Check("project")]
    static void ProjectFile()
    {
        var p = Project.Load(Paths.Of("games/Meadow"));
        Expect.Equal("Meadow", p.Name, "name");
        Expect.Equal("scenes/meadow.scene.json", p.StartScene, "start scene");
        Expect.Equal("medium", p.TargetOverrides["steamdeck"]["quality"], "steamdeck override");
        string bad = Paths.Scratch("project-bad");
        File.WriteAllText(Path.Combine(bad, Project.FileName), "{\"kettle\": \"project\", \"version\": 1}");
        Expect.Throws<FormatException>(() => Project.Load(bad), "old project version", "version 1");
    }

    [Check("targets")]
    static void TargetProfiles()
    {
        var meadow = Project.Load(Paths.Of("games/Meadow"));
        var deck = Targets.Resolve("steamdeck", meadow);
        Expect.Equal("medium", deck.Quality, "steamdeck quality (project override)");
        Expect.Equal("1280x800", deck.Resolution, "steamdeck resolution");
        Expect.Equal("high", Targets.Resolve("linux", meadow).Quality, "linux keeps the default");
        Expect.Equal(8, Targets.Defaults.Count, "default profiles");
        foreach (var t in Targets.Defaults) Expect.That(t.Defines.Length > 0 && t.Rid != null && t.BuildOn.Length > 0, t.Name + ": incomplete profile");
        Expect.Throws<ArgumentException>(() => Targets.Default("switch"), "unknown target", "target modules");
        Expect.Throws<InvalidOperationException>(() => Builder.Build(meadow, "web", Paths.Scratch("t-web"), false), "web isn't ready", "not buildable yet");
        if (Targets.HostOs != "macos")
            Expect.Throws<InvalidOperationException>(() => Builder.Build(meadow, "ios", Paths.Scratch("t-ios"), false), "ios from another OS", "builds on macos");
        if (Targets.HostOs != "windows")
            Expect.Throws<InvalidOperationException>(() => Builder.Build(meadow, "windows", Paths.Scratch("t-win"), false), "windows from another OS", "builds on windows");
    }

    [Check("content-cache")]
    static void Cache()
    {
        var src = "{\"a\": 1}"u8.ToArray();
        string k1 = ContentCache.Key(src, "copy", "1"), k2 = ContentCache.Key(src, "bc7", "1"), k3 = ContentCache.Key(src, "copy", "2");
        Expect.That(k1 != k2 && k1 != k3 && k2 != k3, "key covers settings and cooker version");
        Expect.Equal(k1, ContentCache.Key(src, "copy", "1"), "key is stable");
        var cache = new ContentCache(Paths.Scratch("cache"));
        int cooks = 0;
        cache.GetOrCook("linux", k1, () => { cooks++; return src; });
        cache.GetOrCook("linux", k1, () => { cooks++; return src; });
        cache.GetOrCook("steamdeck", k1, () => { cooks++; return src; });
        Expect.Equal(2, cooks, "cooked once per platform");
        Expect.Equal(1, cache.Hits, "hits");
    }

    [Check("build-two-targets", Slow = true, Order = 10)]
    static void BuildTwoTargets()
    {
        var meadow = Project.Load(Paths.Of("games/Meadow"));
        string root = Paths.Scratch("build");
        // two targets from one project state: linux and steamdeck on Linux; on other hosts, what they can build
        // (ios and android have their own checks, in a simulator and an emulator)
        var names = Targets.Defaults.Where(t => t.Ready && t.BuildOn.Contains(Targets.HostOs) && t.Packaging is not ("ipa" or "apk")).Select(t => t.Name).ToArray();
        Expect.That(names.Length > 0, "no target buildable on " + Targets.HostOs);
        foreach (var name in names)
        {
            var r = Builder.Build(meadow, name, Path.Combine(root, name), pack: true);
            Expect.Equal("Meadow" + (name == "windows" ? ".exe" : ""), Path.GetFileName(r.Player), name + ": the program is named after the game");
            Expect.That(r.Aot, name + ": player compiled ahead of time");
            string version = Run(r.Player, "--version").stdout;
            Expect.That(version.Contains(name + " (") && version.Contains("ahead of time"), $"{name}: player says \"{version.Trim()}\"");
            var (code, outText) = Run(r.Player, "--frames", "1");
            Expect.Equal(0, code, name + ": player exit code\n" + outText);
            Expect.That(outText.Contains("Meadow"), name + ": player loaded the project from its content folder");
            // the cooked shaders draw a picture in the shipped program
            string shot = Path.Combine(root, name + ".png");
            var (shotCode, shotText) = Run(r.Player, "--frames", "30", "--shot", shot, "--size", "320x180");
            if (shotText.Contains("no GPU device")) Note.Add($"{name}: no GPU on this machine, screenshot skipped");
            else Expect.That(shotCode == 0 && File.Exists(shot), $"{name}: player screenshot\n{shotText}");
            using var doc = JsonDocument.Parse(File.ReadAllText(Builder.BuildJsonOf(r.Output)));
            Expect.Equal(name, doc.RootElement.GetProperty("target").GetString(), "build.json target");
            Expect.Equal(r.Player, Builder.PlayerOf(r.Output), name + ": build.json names the program");
            Expect.That(doc.RootElement.GetProperty("files").EnumerateArray().Any(f => f.GetProperty("path").GetString() == "kettle.project.json"), "build.json lists the project file");
            Expect.That(!Directory.EnumerateFiles(r.Output, "Kettle.Kernel*", SearchOption.AllDirectories).Any(), name + ": no kernel in the player build");
            Note.Add($"{name} {new FileInfo(r.Player).Length / 1024} KB");
        }
        var again = Builder.Build(meadow, names[0], Path.Combine(root, "again"), publishPlayer: false);
        Expect.Equal(0, again.CacheMisses, "second build re-imports nothing");
    }

    [Check("budgets", Slow = true, Order = 11)]
    static void Budgets()
    {
        string player = BuiltPlayer();
        if (player == null) throw new SkipCheck("needs build-two-targets first");
        using var doc = JsonDocument.Parse(File.ReadAllText(Paths.Of("hosts/Player/module.json")));
        var b = doc.RootElement.GetProperty("budget");
        long kb = new FileInfo(player).Length / 1024;
        Expect.That(kb <= b.GetProperty("playerKB").GetInt64(), $"player is {kb} KB, over its {b.GetProperty("playerKB").GetInt64()} KB budget");
        var best = double.MaxValue;
        for (int i = 0; i < 5; i++)
        {
            var sw = Stopwatch.StartNew();
            Expect.Equal(0, Run(player, "--frames", "0").code, "player run");
            best = Math.Min(best, sw.Elapsed.TotalMilliseconds);
        }
        Expect.That(best <= b.GetProperty("startupMs").GetInt64(), $"startup {best:F0} ms, over its {b.GetProperty("startupMs").GetInt64()} ms budget");
        Note.Add($"player {kb} KB, start to exit {best:F0} ms (best of 5)");
        // Frame time and zero allocations per frame: the loop-allocations, frame-time and render-allocations checks.
    }

    /// <summary>The program build-two-targets made for this machine's desktop target (named in its build.json), or null.</summary>
    internal static string BuiltPlayer()
        => Builder.PlayerOf(Path.Combine(Path.GetTempPath(), "kettle-checks", "build", Targets.HostOs == "linux" ? "linux" : Targets.HostOs));

    static (int code, string stdout) Run(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        // the player's log goes to the per-user folder: keep the checks' runs out of the real one
        string data = Path.Combine(Path.GetTempPath(), "kettle-checks", "user-data");
        psi.Environment["XDG_DATA_HOME"] = data;
        if (OperatingSystem.IsWindows()) psi.Environment["LOCALAPPDATA"] = data;
        if (OperatingSystem.IsMacOS()) psi.Environment["HOME"] = data;   // ~/Library/Application Support under it
        using var p = Process.Start(psi)!;
        string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, o);
    }
}
