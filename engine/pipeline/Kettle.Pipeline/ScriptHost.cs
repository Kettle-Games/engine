using System.Reflection;
using System.Runtime.Loader;

namespace Kettle.Pipeline;

/// <summary>A game's scripts in the editor: compiled in memory, each generation in its own collectible load context.
/// <see cref="Reload"/> patches edited method bodies into the running code in place (when the process allows it, see
/// <see cref="ScriptBuild"/>), or else compiles the next generation and swaps it in under the running objects; a compile
/// error keeps the running code.</summary>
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
    /// <summary>Whether the current generation was read from the cache rather than compiled.</summary>
    public bool FromCache => build.FromCache;
    /// <summary>Waits for the compiler's warm-up after an open from the cache (see <see cref="ScriptBuild.Settle"/>).</summary>
    public TimeSpan Settle() => build.Settle();
    /// <summary>Method-body patches applied in place since the last generation.</summary>
    public int Patches { get; private set; }
    readonly ScriptBuild build;

    /// <param name="plugins">A folder of libraries the scripts use: compiled against, and loaded once (in a context of
    /// their own, shared by every generation) when the scripts first need them.</param>
    /// <param name="cache">A folder for the compiled scripts, so the next open of the same scripts loads them instead of
    /// compiling (the project's .kettle/cache/scripts in the editor).</param>
    public ScriptHost(string folder, string name, IEnumerable<string> references, IEnumerable<string> defines = null, string plugins = null, string cache = null)
    {
        this.folder = folder; this.name = name; this.plugins = plugins;
        var pluginFiles = plugins != null && Directory.Exists(plugins) ? Directory.GetFiles(plugins, "*.dll") : [];
        this.references = references.Concat(pluginFiles).ToArray();
        this.defines = (defines ?? new[] { "KETTLE_EDITOR" }).ToArray();
        build = new ScriptBuild(folder, this.references, this.defines) { Cache = cache };
    }

    /// <summary>The first generation. Scripts that don't compile throw; with <paramref name="orNone"/> (the editor, where
    /// they are about to be fixed) that is logged and null is returned: the project opens without its scripts, its
    /// components kept as data, and the first <see cref="Reload"/> that compiles brings them in.</summary>
    public Assembly Load(bool orNone = false)
    {
        var r = Compile();
        if (!r.Ok)
        {
            string why = $"{name} doesn't compile:\n  " + string.Join("\n  ", r.Errors);
            if (!orNone) throw new InvalidOperationException(why);
            Log.Error(why);
            return null;
        }
        Take(r, Make(r));
        return Assembly;
    }

    ScriptCompiler.Result Compile()
    {
        var r = build.Full($"{name}.{Generation + 1}");
        Errors = r.Errors;
        Files = r.Files;
        foreach (var w in r.Warnings) Log.Warn(w);
        return r;
    }

    (AssemblyLoadContext, Assembly) Make(ScriptCompiler.Result r)
    {
        var c = new AssemblyLoadContext($"{name} {Generation + 1}", isCollectible: true);
        if (plugins != null) c.Resolving += (_, asm) => Plugin(asm);
        var a = c.LoadFromStream(new MemoryStream(r.Assembly), new MemoryStream(r.Symbols));
        return (c, a);
    }

    void Take(ScriptCompiler.Result r, (AssemblyLoadContext, Assembly) made)
    {
        last = r;
        Generation++;
        (context, Assembly) = made;
    }

    AssemblyLoadContext pluginContext;

    /// <summary>A plugin library, loaded once for every generation of the scripts (they don't change when the scripts
    /// do): its objects carry across a reload as they are, and it isn't loaded again each time.</summary>
    Assembly Plugin(AssemblyName wanted)
    {
        string path = Path.Combine(plugins, wanted.Name + ".dll");
        if (!File.Exists(path)) return null;
        lock (this)
        {
            if (pluginContext == null)
            {
                pluginContext = new AssemblyLoadContext($"{name} plugins", isCollectible: true);
                pluginContext.Resolving += (_, asm) => Plugin(asm);   // plugins that use each other
            }
            foreach (var a in pluginContext.Assemblies) if (a.GetName().Name == wanted.Name) return a;
            return pluginContext.LoadFromStream(new MemoryStream(File.ReadAllBytes(path)));
        }
    }

    /// <summary>Compiles the scripts again and swaps the new code in under <paramref name="runtime"/>'s live objects.
    /// Returns null and keeps the old code when they don't compile (see <see cref="Errors"/>).</summary>
    public SwapReport Reload(Runtime runtime)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (Patch(clock, runtime) is { } patched) return patched.Methods < 0 ? null : patched.Report;
        var r = Compile();
        double compiled = clock.Elapsed.TotalMilliseconds;
        if (!r.Ok)
        {
            Log.Warn($"{name}: compile errors, the running code stays:\n  " + string.Join("\n  ", r.Errors));
            return null;
        }
        var old = Assembly;
        var oldContext = context;
        Take(r, Make(r));
        var report = runtime.HotSwap(old, Assembly);
        Previous = Unload(oldContext);
        Patches = 0;
        Log.Info(FormattableString.Invariant($"{name}: generation {Generation} — compiled in {compiled:0} ms, swapped in {clock.Elapsed.TotalMilliseconds - compiled:0} ms — {report}"));
        if (Verbose) foreach (var d in report.Details) Log.Info("  reload: " + d);
        return report;
    }

    ScriptCompiler.Result last;

    /// <summary>Logs each value a full reload kept as data, restored or dropped, under its one line
    /// (KETTLE_RELOAD_VERBOSE=1 sets it).</summary>
    public static bool Verbose = Environment.GetEnvironmentVariable("KETTLE_RELOAD_VERBOSE") == "1";

    /// <summary>Edited method bodies patched into the running assembly: null when the edit needs the full build;
    /// Methods -1 when the edited files don't compile (the running code stays).</summary>
    (int Methods, SwapReport Report)? Patch(System.Diagnostics.Stopwatch clock, Runtime runtime)
    {
        if (Assembly == null) return null;
        ScriptBuild.Patch p;
        try { p = build.TryPatch(); }
        catch (Exception e) when (e is not OutOfMemoryException) { Log.Warn($"{name}: no patch ({e.Message}), compiling everything"); return null; }
        if (p == null) return null;
        if (p.Errors.Count > 0)
        {
            Errors = p.Errors;
            Log.Warn($"{name}: compile errors, the running code stays:\n  " + string.Join("\n  ", p.Errors));
            return (-1, null);
        }
        if (p.Delta != null)
        {
            try { System.Reflection.Metadata.MetadataUpdater.ApplyUpdate(Assembly, p.Delta.Metadata, p.Delta.IL, p.Delta.Pdb); }
            catch (Exception e) when (e is InvalidOperationException or NotSupportedException or ArgumentException)
            {
                Log.Warn($"{name}: the patch didn't apply ({e.Message}), compiling everything");
                return null;
            }
        }
        build.Accept(p);
        double handlers = clock.Elapsed.TotalMilliseconds;
        if (p.Delta != null) AfterUpdate(Changed(p.ChangedTypes));
        handlers = clock.Elapsed.TotalMilliseconds - handlers;
        Errors = Array.Empty<string>();
        if (p.Delta != null) Patches++;
        if (p.AddedTypes > 0) runtime.Types.RegisterNew(Assembly);   // a new behaviour can be added at once
        if (p.AddedFields.Count > 0) runtime.FieldsAdded(Assembly, p.AddedFields.Select(f => (f.Type, f.Name, f.Initialized)));
        var report = new SwapReport { Patched = p.Methods, AddedMethods = p.AddedMethods, AddedTypes = p.AddedTypes, AddedFields = p.AddedFields.Count, InPlace = true };
        Log.Info(FormattableString.Invariant($"{name}: generation {Generation} patched in {clock.Elapsed.TotalMilliseconds:0} ms (update handlers {handlers:0}) — {report}"));
        return (p.Methods, report);
    }

    /// <summary>What a hot reload agent does after an update: each loaded assembly's [MetadataUpdateHandler] clears its
    /// caches, then updates. The runtime's own handler empties reflection's caches, so a field or method a patch added
    /// is seen by reflection (the inspector's field lists) at once.</summary>
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "editor only")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "editor only")]
    static void AfterUpdate(Type[] changed)
    {
        var all = AppDomain.CurrentDomain.GetAssemblies();
        if (all.Length != handlersSeen)   // assemblies only come; the handler list is kept until more load
        {
            handlersSeen = all.Length;
            handlerSteps.Clear();
            var handlers = new List<Type>();
            foreach (var a in all)
            {
                if (a.IsDynamic) continue;
                try { foreach (var h in a.GetCustomAttributes<System.Reflection.Metadata.MetadataUpdateHandlerAttribute>()) handlers.Add(h.HandlerType); }
                catch (Exception e) when (e is TypeLoadException or FileNotFoundException or CustomAttributeFormatException) { }
            }
            foreach (var step in new[] { "ClearCache", "UpdateApplication" })
                foreach (var h in handlers)
                    if (h.GetMethod(step, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, [typeof(Type[])]) is { } m)
                        handlerSteps.Add(m);
        }
        foreach (var m in handlerSteps)
            try { m.Invoke(null, [changed]); }
            catch (TargetInvocationException e) { Log.Warn($"hot reload: {m.DeclaringType?.Name}.{m.Name} threw {e.InnerException?.Message}"); }
    }

    static int handlersSeen = -1;
    static readonly List<MethodInfo> handlerSteps = new();

    /// <summary>The patch's changed types as the running assembly has them; null (every type) if one can't be found.</summary>
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "editor only")]
    Type[] Changed(List<int> tokens)
    {
        var types = new Type[tokens.Count];
        for (int i = 0; i < tokens.Count; i++)
            try { types[i] = Assembly.ManifestModule.ResolveType(tokens[i]); }
            catch (ArgumentException) { return null; }
        return types;
    }

    /// <summary>Unity's domain reload on entering Play: the same compiled code loaded afresh and swapped in, so every
    /// static starts as the code sets it (Bards' offline spawner remembers its player in one). Nothing is compiled.
    /// Call it with the scenes unloaded (<see cref="Runtime.Play"/> does, through <see cref="Runtime.FreshStatics"/>).</summary>
    public SwapReport Fresh(Runtime runtime)
    {
        if (last == null || Assembly == null) return null;
        var old = Assembly;
        var oldContext = context;
        var made = Make(last);
        // the same image again: the patches made since it was built go on in order
        foreach (var d in build.Deltas) System.Reflection.Metadata.MetadataUpdater.ApplyUpdate(made.Item2, d.Metadata, d.IL, d.Pdb);
        Take(last, made);
        var report = runtime.HotSwap(old, Assembly, carryStatics: false);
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
        if (pluginContext != null)
        {
            foreach (var a in pluginContext.Assemblies) ScriptHandlers.Forget(a);
            PluginsGone = Unload(pluginContext);
            pluginContext = null;
        }
    }

    /// <summary>The plugins' load context once the host is disposed (collected when nothing holds the plugins).</summary>
    public WeakReference PluginsGone { get; private set; }
}
