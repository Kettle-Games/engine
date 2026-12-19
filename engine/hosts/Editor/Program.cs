using Kettle;
using Kettle.Pipeline;
using Kettle.Platform;

// kettle: the editor program. Commands: build. (Running a project arrives with the live scenes, milestone 3.)
return Cli.Run(args);

static class Cli
{
    public static int Run(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help") { Help(); return 0; }
        if (args[0] == "--version") { Console.WriteLine($"kettle {KettleInfo.Version} {PlatformInfo.Describe()}"); return 0; }
        try
        {
            switch (args[0])
            {
                case "build": return Build(args);
                case "targets": return ListTargets(args);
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
        kettle build [--project <folder>] (--target <name> | --all) [--out <folder>]
        kettle targets [--project <folder>]      list targets with the project's overrides applied
        kettle --version
        """);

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

    static string Arg(string[] a, string name)
    {
        int i = Array.IndexOf(a, name);
        return i >= 0 && i + 1 < a.Length ? a[i + 1] : null;
    }
}
