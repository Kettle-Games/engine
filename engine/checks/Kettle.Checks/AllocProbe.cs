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

/// <summary>"Nothing allocates per frame", measured so that a one-off can't fail it: the frames run once counted; if
/// any allocated, they run again, and only a second pass that allocates too fails. A real per-frame allocation repeats;
/// a one-off doesn't (in full runs a window has seen about 8 KB once, with no JIT, exception or collection, in UI
/// checks that pass alone: the size of the runtime's allocation context, so most likely its accounting, not our code).
/// The one-off is kept in <see cref="SteadyAlloc.Note"/> with the frames it hit.</summary>
static class SteadyAlloc
{
    /// <summary>What a pass that allocated looked like, when the second didn't (null: none did).</summary>
    public static string Note { get; private set; }

    /// <summary>Bytes the frames allocated on this thread: 0 when either pass allocated nothing. A failure message for
    /// <see cref="Describe"/> lists the frames that allocated in both passes.</summary>
    public static long Frames(int n, Action frame)
    {
        Note = null;
        var first = Pass(n, frame, out string where1);
        if (first == 0) return 0;
        var second = Pass(n, frame, out string where2);
        if (second == 0)
        {
            Note = $"a one-off {first} B (frames {where1}; {AllocProbe.Describe()}), none the second time";
            Console.WriteLine("      " + Note);
            return 0;
        }
        last = $"first pass {first} B at {where1}; second {second} B at {where2}";
        return second;
    }

    static string last;
    /// <summary>The frames that allocated in both passes, and what else happened, for a failure message.</summary>
    public static string Describe() => last + "; " + AllocProbe.Describe();

    static long Pass(int n, Action frame, out string where)
    {
        AllocProbe.Reset();
        long total = 0;
        var sb = new System.Text.StringBuilder();
        long[] bytes = new long[n];
        for (int i = 0; i < n; i++) { AllocProbe.Start(); frame(); total += bytes[i] = AllocProbe.Stop(); }
        for (int i = 0; i < n; i++) if (bytes[i] > 0) sb.Append(sb.Length > 0 ? " " : "").Append(i).Append(':').Append(bytes[i]);
        where = sb.ToString();
        return total;
    }
}
