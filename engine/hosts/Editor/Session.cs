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
    public Assembly Scripts => ScriptHost?.Assembly;
    public readonly ScriptHost ScriptHost;
    public GpuDevice Device { get; private set; }
    public Renderer Renderer { get; private set; }
    public Func<string, ShaderStage, byte[]> Shaders { get; private set; }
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
        return path;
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
    }

    /// <summary>Opens the project, compiles its scripts and starts its first scene. Deterministic sessions run every
    /// frame at the same fixed step whatever the wall clock does (scripts and checks use this).</summary>
    public static Session Open(string folder, bool deterministic)
    {
        var project = Project.Load(folder);
        var kernel = Kettle.Kernel.Kernel.Open(project.Root);
        try
        {
            var host = project.Scripts == null ? null : new ScriptHost(project.PathOf(project.Scripts), project.Name + ".Scripts",
                new[] { typeof(Behaviour).Assembly, typeof(Shape).Assembly, typeof(Kettle.Physics.Collider).Assembly, typeof(Kettle.Audio.AudioSource).Assembly, typeof(InputRecording).Assembly, typeof(PlatformInfo).Assembly }.Select(a => a.Location));
            var scripts = host?.Load();
            if (host != null) Log.Info($"compiled {host.Files} script file{(host.Files == 1 ? "" : "s")}");
            var runtime = new Runtime { Deterministic = deterministic };
            RenderModule.Register(runtime.Types);
            Kettle.Physics.PhysicsModule.Register(runtime);
            Kettle.Audio.AudioModule.Register(runtime, project.Root, offline: deterministic);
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
            kernel.Dispose();
            throw;
        }
    }

    static Game MakeGame(Assembly scripts, string name)
    {
        if (scripts == null || string.IsNullOrEmpty(name)) return null;
        var t = scripts.GetTypes().FirstOrDefault(x => x.Name == name && typeof(Game).IsAssignableFrom(x));
        if (t == null) { Log.Warn($"game class {name} isn't in the scripts"); return null; }
        return (Game)Activator.CreateInstance(t);
    }

    /// <summary>Hot reload: the scripts compiled again and swapped in under the running game. Null (old code kept)
    /// if they don't compile.</summary>
    public SwapReport ReloadScripts() => ScriptHost?.Reload(Runtime);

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
        if (Capture != null) Log.Info("capture: " + StopCapture());
        Runtime.System<Kettle.Audio.AudioSystem>()?.Dispose();   // before the device, which shuts SDL down
        Renderer?.Dispose();
        Device?.Dispose();
        Kernel.Dispose();
        Runtime.System<Kettle.Physics.PhysicsSystem>()?.Dispose();
        ScriptHost?.Dispose();
    }
}
