using System.Reflection;
using System.Runtime.Loader;

namespace Kettle.Pipeline;

/// <summary>A game's scripts in the editor: compiled in memory, each generation in its own collectible load context.
/// <see cref="Reload"/> compiles the next generation and swaps it in under the running objects; a compile error
/// keeps the running code.</summary>
public sealed class ScriptHost : IDisposable
{
    readonly string folder, name;
    readonly string[] references;
    readonly string[] defines;
    readonly string plugins;
    AssemblyLoadContext context;
    public Assembly Assembly { get; private set; }
    public int Generation { get; private set; }
    /// <summary>The previous generation's load context, to see that it was collected.</summary>
    public WeakReference Previous { get; private set; }
    public IReadOnlyList<string> Errors { get; private set; } = Array.Empty<string>();
    public int Files { get; private set; }

    /// <param name="plugins">A folder of libraries the scripts use: compiled against, and loaded beside each
    /// generation when the scripts first need them.</param>
    public ScriptHost(string folder, string name, IEnumerable<string> references, IEnumerable<string> defines = null, string plugins = null)
    {
        this.folder = folder; this.name = name; this.plugins = plugins;
        var pluginFiles = plugins != null && Directory.Exists(plugins) ? Directory.GetFiles(plugins, "*.dll") : [];
        this.references = references.Concat(pluginFiles).ToArray();
        this.defines = (defines ?? new[] { "KETTLE_EDITOR" }).ToArray();
    }

    /// <summary>The first generation. Throws if the scripts don't compile (there is nothing to keep running).</summary>
    public Assembly Load()
    {
        var r = Compile();
        if (!r.Ok) throw new InvalidOperationException($"{name} doesn't compile:\n  " + string.Join("\n  ", r.Errors));
        (context, Assembly) = Make(r);
        return Assembly;
    }

    ScriptCompiler.Result Compile()
    {
        var r = ScriptCompiler.Compile(folder, $"{name}.{Generation + 1}", references, defines);
        Errors = r.Errors;
        Files = r.Files;
        foreach (var w in r.Warnings) Log.Warn(w);
        return r;
    }

    (AssemblyLoadContext, Assembly) Make(ScriptCompiler.Result r)
    {
        last = r;
        Generation++;
        var c = new AssemblyLoadContext($"{name} {Generation}", isCollectible: true);
        if (plugins != null)
            c.Resolving += (ctx, asm) => File.Exists(Path.Combine(plugins, asm.Name + ".dll")) ? ctx.LoadFromStream(new MemoryStream(File.ReadAllBytes(Path.Combine(plugins, asm.Name + ".dll")))) : null;
        var a = c.LoadFromStream(new MemoryStream(r.Assembly), new MemoryStream(r.Symbols));
        return (c, a);
    }

    /// <summary>Compiles the scripts again and swaps the new code in under <paramref name="runtime"/>'s live objects.
    /// Returns null and keeps the old code when they don't compile (see <see cref="Errors"/>).</summary>
    public SwapReport Reload(Runtime runtime)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var r = Compile();
        double compiled = clock.Elapsed.TotalMilliseconds;
        if (!r.Ok)
        {
            Log.Warn($"{name}: compile errors, the running code stays:\n  " + string.Join("\n  ", r.Errors));
            return null;
        }
        var old = Assembly;
        var oldContext = context;
        (context, Assembly) = Make(r);
        var report = runtime.HotSwap(old, Assembly);
        Previous = Unload(oldContext);
        Log.Info(FormattableString.Invariant($"{name}: generation {Generation} — compiled in {compiled:0} ms, swapped in {clock.Elapsed.TotalMilliseconds - compiled:0} ms — {report}"));
        return report;
    }

    ScriptCompiler.Result last;

    /// <summary>Unity's domain reload on entering Play: the same compiled code loaded afresh and swapped in, so every
    /// static starts as the code sets it (Bards' offline spawner remembers its player in one). Nothing is compiled.
    /// Call it with the scenes unloaded (<see cref="Runtime.Play"/> does, through <see cref="Runtime.FreshStatics"/>).</summary>
    public SwapReport Fresh(Runtime runtime)
    {
        if (last == null || Assembly == null) return null;
        var old = Assembly;
        var oldContext = context;
        (context, Assembly) = Make(last);
        var report = runtime.HotSwap(old, Assembly);
        Previous = Unload(oldContext);
        return report;
    }

    // not inlined, so no local here keeps the old context alive
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static WeakReference Unload(AssemblyLoadContext c)
    {
        if (c == null) return null;
        c.Unload();
        var gone = new WeakReference(c);
        Kettle.Platform.Leaks.Unloading("script context " + c.Name, gone);
        return gone;
    }

    /// <summary>Whether the previous generation has been collected (runs the collector a few times).</summary>
    public bool PreviousCollected()
    {
        if (Previous == null) return true;
        for (int i = 0; i < 10 && Previous.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        return !Previous.IsAlive;
    }

    public void Dispose()
    {
        if (context != null) foreach (var a in context.Assemblies) ScriptHandlers.Forget(a);   // its handlers on static events
        if (context != null) Previous = Unload(context);
        context = null;
    }
}
