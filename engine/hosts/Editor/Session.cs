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
sealed class Session : IDisposable
{
    public readonly Project Project;
    public readonly Kernel Kernel;
    public readonly Runtime Runtime;
    public readonly LiveBridge Live;
    public readonly Assembly Scripts;
    public GpuDevice Device { get; private set; }
    public Renderer Renderer { get; private set; }
    public Func<string, ShaderStage, byte[]> Shaders { get; private set; }
    readonly AssemblyLoadContext context;

    Session(Project project, Kernel kernel, Runtime runtime, LiveBridge live, Assembly scripts, AssemblyLoadContext context)
    {
        Project = project; Kernel = kernel; Runtime = runtime; Live = live; Scripts = scripts; this.context = context;
    }

    /// <summary>Opens the project, compiles its scripts and starts its first scene. Deterministic sessions run every
    /// frame at the same fixed step whatever the wall clock does (scripts and checks use this).</summary>
    public static Session Open(string folder, bool deterministic)
    {
        var project = Project.Load(folder);
        var kernel = Kettle.Kernel.Kernel.Open(project.Root);
        try
        {
            var (scripts, context) = LoadScripts(project);
            var runtime = new Runtime { Deterministic = deterministic };
            RenderModule.Register(runtime.Types);
            int types = scripts != null ? runtime.Types.Register(scripts) : 0;
            if (scripts != null) runtime.WatchStatics(scripts);
            runtime.Boot(MakeGame(scripts, project.Game));
            var live = new LiveBridge(kernel, runtime);
            if (kernel.ActiveScene != null) live.Start();
            Log.Info($"{project.Name}: {types} script types, scene {kernel.ActiveScene ?? "(none)"} with {live.Active?.Count ?? 0} objects");
            return new Session(project, kernel, runtime, live, scripts, context);
        }
        catch
        {
            kernel.Dispose();
            throw;
        }
    }

    static (Assembly, AssemblyLoadContext) LoadScripts(Project project)
    {
        if (project.Scripts == null) return (null, null);
        var refs = new[] { typeof(Behaviour).Assembly, typeof(Shape).Assembly, typeof(PlatformInfo).Assembly }.Select(a => a.Location);
        var r = ScriptCompiler.Compile(project.PathOf(project.Scripts), project.Name + ".Scripts", refs, new[] { "KETTLE_EDITOR" });
        foreach (var w in r.Warnings) Log.Warn(w);
        if (!r.Ok) throw new InvalidOperationException($"{project.Name}'s scripts don't compile:\n  " + string.Join("\n  ", r.Errors));
        // a collectible context of its own, so a later generation can replace it (hot reload, milestone 7)
        var context = new AssemblyLoadContext(project.Name + " scripts", isCollectible: true);
        var asm = context.LoadFromStream(new MemoryStream(r.Assembly), new MemoryStream(r.Symbols));
        Log.Info($"compiled {r.Files} script file{(r.Files == 1 ? "" : "s")}");
        return (asm, context);
    }

    static Game MakeGame(Assembly scripts, string name)
    {
        if (scripts == null || string.IsNullOrEmpty(name)) return null;
        var t = scripts.GetTypes().FirstOrDefault(x => x.Name == name && typeof(Game).IsAssignableFrom(x));
        if (t == null) { Log.Warn($"game class {name} isn't in the scripts"); return null; }
        return (Game)Activator.CreateInstance(t);
    }

    /// <summary>Makes the GPU device and renderer: a window, or an offscreen target when headless.</summary>
    public void OpenRenderer(bool headless, int width, int height)
    {
        if (Renderer != null) return;
        Device = new GpuDevice(headless, width, height, Project.Name);
        Log.Info($"GPU: {Device.Driver} ({Device.Adapter})");
        var cache = new ContentCache(Path.Combine(Project.Root, ".kettle", "cache"));
        Shaders = ShaderCompiler.Library(Builder.EngineRoot(), Device.Bytecode, cache);
        Renderer = new Renderer(Device, Shaders, Device.Width, Device.Height);
    }

    public void Dispose()
    {
        Renderer?.Dispose();
        Device?.Dispose();
        Kernel.Dispose();
        context?.Unload();
    }
}
