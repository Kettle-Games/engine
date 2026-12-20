using System.Runtime.ExceptionServices;

namespace Kettle.Checks;

/// <summary>What else happened on this thread while a "nothing allocates" window ran, for the windows that allocate
/// now and then on one platform only (Mac: render-callbacks, render-cameras, inspiration-glow). Counts methods the
/// JIT compiled on this thread (tiering, on-stack replacement, a first call) and exceptions thrown and caught
/// (their objects are kept, not formatted, so watching allocates nothing), so a failure can say which it was.</summary>
static class AllocProbe
{
    static bool hooked;
    static int thrown;
    static readonly Exception[] seen = new Exception[4];
    [ThreadStatic] static bool watching;

    static long at, jitAt, jitTicksAt, jitted, jitTicks; static int exceptions, gen0At, gen0, thrownAt;

    static void FirstChance(object sender, FirstChanceExceptionEventArgs e)
    {
        if (!watching) return;
        if (thrown < seen.Length) seen[thrown] = e.Exception;
        thrown++;
    }

    /// <summary>Forgets what earlier windows saw.</summary>
    public static void Reset()
    {
        if (!hooked) { AppDomain.CurrentDomain.FirstChanceException += FirstChance; hooked = true; }
        thrown = 0; Array.Clear(seen);
        jitted = jitTicks = 0; gen0 = 0;
    }

    /// <summary>Starts a window on this thread (a frame); what it sees adds to the windows since <see cref="Reset"/>.</summary>
    public static void Start()
    {
        gen0At = GC.CollectionCount(0); thrownAt = thrown;
        jitAt = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true);
        jitTicksAt = System.Runtime.JitInfo.GetCompilationTime(currentThread: true).Ticks;
        watching = true;
        at = GC.GetAllocatedBytesForCurrentThread();
    }

    /// <summary>Ends the window: the bytes this thread allocated in it. <paramref name="counted"/> false: a warm-up
    /// frame, whose JIT work and exceptions aren't kept either.</summary>
    public static long Stop(bool counted = true)
    {
        long b = GC.GetAllocatedBytesForCurrentThread() - at;
        watching = false;
        if (!counted) { thrown = thrownAt; return b; }
        jitted += System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true) - jitAt;
        jitTicks += System.Runtime.JitInfo.GetCompilationTime(currentThread: true).Ticks - jitTicksAt;
        exceptions = thrown;
        gen0 += GC.CollectionCount(0) - gen0At;
        return b;
    }

    /// <summary>What the counted windows since Reset saw besides allocations, for a failure message.</summary>
    public static string Describe()
    {
        var s = $"in the window: {jitted} methods JIT-compiled on this thread ({jitTicks / 10000.0:0.#} ms), {exceptions} exceptions, {gen0} gen-0 collections";
        for (int i = 0; i < Math.Min(exceptions, seen.Length); i++)
            s += $"; {seen[i].GetType().Name}: {seen[i].Message} at {seen[i].StackTrace?.Split('\n')[0].Trim()}";
        return s;
    }
}
