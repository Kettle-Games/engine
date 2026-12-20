using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Kettle.Platform;

/// <summary>
/// Tracy (BSD), the engine's profiler: named zones, frame marks and plots, seen live in Tracy's viewer. Off until
/// <see cref="Start"/> (a player's <c>--profile</c>, the editor's too, or <c>KETTLE_PROFILE=1</c>): the native client
/// isn't even loaded, and every call is one branch. On, nothing allocates: zones and plots are made once, ahead.
/// The native client comes from the Tracy-CSharp package (Windows and Linux x64); elsewhere Start says no.
/// </summary>
public static unsafe partial class Profiler
{
    const string Library = "TracyClient";
    static bool enabled;

    /// <summary>Whether zones are being sent.</summary>
    public static bool Enabled => enabled;

    /// <summary>Loads Tracy's client and starts sending. False (with the reason) where there's no client.</summary>
    public static bool Start(out string why)
    {
        why = null;
        if (enabled) return true;
        try
        {
            // the client starts listening for the viewer when it loads
            if (!NativeLibrary.TryLoad(Library, typeof(Profiler).Assembly, null, out _)) { why = "no Tracy client library for " + RuntimeInformation.RuntimeIdentifier; return false; }
            enabled = true;
            fixed (byte* name = "main"u8) SetThreadName(name);
            return true;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            why = e.Message;
            return false;
        }
    }

    /// <summary>Whether Tracy's viewer is connected.</summary>
    public static bool Connected => enabled && TracyConnected() != 0;

    /// <summary>A frame ended (after presenting).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Frame() { if (enabled) EmitFrameMark(null); if (stats) StatsFrame(); }

    /// <summary>Names this thread in the viewer (audio, loading).</summary>
    public static void NameThread(string name)
    {
        if (!enabled) return;
        // Tracy keeps the pointer: the name lives as long as the process
        SetThreadName((byte*)Marshal.StringToCoTaskMemUTF8(name));
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SourceLocation { public byte* Name, Function, File; public uint Line, Color; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ZoneContext { public uint Id; public int Active; }

    /// <summary>Makes a zone to time (once, ahead: a static field or a pass's setup). The strings stay in native memory
    /// for the life of the process, as Tracy wants.</summary>
    public static Zone Zone(string name, uint color = 0, [CallerMemberName] string function = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        var loc = (SourceLocation*)NativeMemory.AllocZeroed((nuint)sizeof(SourceLocation));
        loc->Name = (byte*)Marshal.StringToCoTaskMemUTF8(name);
        loc->Function = (byte*)Marshal.StringToCoTaskMemUTF8(function);
        loc->File = (byte*)Marshal.StringToCoTaskMemUTF8(Path.GetFileName(file));
        loc->Line = (uint)line;
        loc->Color = color;
        return new Zone(loc, Slot(name));
    }

    static readonly Dictionary<string, Zone> named = new();

    /// <summary>The zone with this name, made the first time (for names made at run time, like a render pass's: a
    /// rebuilt frame reuses them).</summary>
    public static Zone Named(string name)
    {
        lock (named)
        {
            if (!named.TryGetValue(name, out var z)) named[name] = z = Zone(name, function: name, file: "", line: 0);
            return z;
        }
    }

    /// <summary>Makes a plot (a number drawn over time in the viewer: draws, lights, milliseconds).</summary>
    public static Plot Plot(string name) => new((byte*)Marshal.StringToCoTaskMemUTF8(name));

    internal static ZoneContext Begin(void* loc) => EmitZoneBegin(loc, 1);
    internal static void End(ZoneContext c) => EmitZoneEnd(c);
    internal static void Emit(byte* name, double value) => EmitPlot(name, value);

    // ---- stats: zones timed in the process itself, without Tracy (a headless player's --stats) ----

    const int MaxSlots = 2048;
    static bool stats;
    static int slotCount;
    static readonly string[] slotNames = new string[MaxSlots];
    static readonly long[] slotTicks = new long[MaxSlots], slotCalls = new long[MaxSlots], slotBytes = new long[MaxSlots],
        frameTicks = new long[MaxSlots], maxTicks = new long[MaxSlots];
    static readonly Dictionary<string, int> slotByName = new(StringComparer.Ordinal);
    static long windowBytes, statFrames, frameStarted, frameBytesStarted, maxFrame, frameTotal, maxFrameBytes, framesAllocating, allBytesStarted, windowStarted;
    static int gen0Started, gen1Started, gen2Started;

    /// <summary>Whether zones are timed in the process (<see cref="StartStats"/>).</summary>
    public static bool Stats => stats;

    /// <summary>Times every zone in the process from now on, with the bytes the thread allocated inside it, frame by
    /// frame (<see cref="Frame"/>); <see cref="StatsReport"/> says where the time went. Nothing allocates per frame.</summary>
    public static void StartStats() { stats = true; ResetStats(); }

    /// <summary>Stops timing zones in the process.</summary>
    public static void StopStats() => stats = false;

    /// <summary>Starts a new window of stats (what came before is forgotten).</summary>
    public static void ResetStats()
    {
        Array.Clear(slotTicks); Array.Clear(slotCalls); Array.Clear(slotBytes); Array.Clear(frameTicks); Array.Clear(maxTicks);
        windowBytes = statFrames = maxFrame = frameTotal = maxFrameBytes = framesAllocating = 0;
        frameStarted = windowStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        frameBytesStarted = GC.GetAllocatedBytesForCurrentThread();
        allBytesStarted = GC.GetTotalAllocatedBytes(false);
        gen0Started = GC.CollectionCount(0); gen1Started = GC.CollectionCount(1); gen2Started = GC.CollectionCount(2);
    }

    /// <summary>The stats slot for a name (made the first time): a zone has one, and so can anything timed with
    /// <see cref="StatStart"/> and <see cref="StatEnd"/> (a script type's Update).</summary>
    public static int Slot(string name)
    {
        lock (slotByName)
        {
            if (slotByName.TryGetValue(name, out int s)) return s;
            if (slotCount == MaxSlots) return -1;
            slotNames[slotCount] = name;
            slotByName[name] = slotCount;
            return slotCount++;
        }
    }

    /// <summary>The clock, for <see cref="StatEnd"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long StatStart(out long bytes) { bytes = GC.GetAllocatedBytesForCurrentThread(); return System.Diagnostics.Stopwatch.GetTimestamp(); }

    /// <summary>Adds the time and bytes since <see cref="StatStart"/> to a slot.</summary>
    public static void StatEnd(int slot, long started, long bytes)
    {
        if (slot < 0) return;
        long t = System.Diagnostics.Stopwatch.GetTimestamp() - started;
        Interlocked.Add(ref slotTicks[slot], t);
        Interlocked.Add(ref frameTicks[slot], t);
        Interlocked.Increment(ref slotCalls[slot]);
        Interlocked.Add(ref slotBytes[slot], GC.GetAllocatedBytesForCurrentThread() - bytes);
    }

    static void StatsFrame()
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp(), bytes = GC.GetAllocatedBytesForCurrentThread();
        long frame = now - frameStarted, allocated = bytes - frameBytesStarted;
        frameTotal += frame;
        if (frame > maxFrame) maxFrame = frame;
        if (allocated > maxFrameBytes) maxFrameBytes = allocated;
        if (allocated != 0) framesAllocating++;
        windowBytes += allocated;
        statFrames++;
        int n = slotCount;
        for (int i = 0; i < n; i++)
        {
            long f = frameTicks[i];
            if (f == 0) continue;
            if (f > maxTicks[i]) maxTicks[i] = f;
            frameTicks[i] = 0;
        }
        frameStarted = now;
        frameBytesStarted = bytes;
    }

    /// <summary>The window so far: frame time and allocations, then each zone that ran (most time first): its
    /// milliseconds a frame (mean and worst), calls a frame and bytes a frame. <paramref name="top"/> zones at most.</summary>
    public static string StatsReport(string title, int top = 40)
    {
        static double Ms(long ticks) => ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        long frames = Math.Max(1, statFrames);
        var sb = new System.Text.StringBuilder();
        long all = GC.GetTotalAllocatedBytes(false) - allBytesStarted;
        sb.Append($"stats: {title}: {statFrames} frames, {Ms(frameTotal) / frames:F2} ms a frame (worst {Ms(maxFrame):F2}); ")
          .Append($"main thread {(double)windowBytes / frames:F0} B a frame (worst frame {maxFrameBytes} B, {framesAllocating} frames allocate), ")
          .Append($"all threads {all / frames} B a frame; collections {GC.CollectionCount(0) - gen0Started}/{GC.CollectionCount(1) - gen1Started}/{GC.CollectionCount(2) - gen2Started} (gen0/1/2)\n");
        var order = new List<int>();
        for (int i = 0; i < slotCount; i++) if (slotCalls[i] > 0) order.Add(i);
        order.Sort((a, b) => slotTicks[b].CompareTo(slotTicks[a]));
        sb.Append("  zone                                         ms/frame    worst  calls/frame  B/frame\n");
        foreach (int i in order.Take(top))
            sb.Append($"  {Trim(slotNames[i], 44),-44} {Ms(slotTicks[i]) / frames,8:F3} {Ms(maxTicks[i]),8:F2} {(double)slotCalls[i] / frames,12:F1} {(double)slotBytes[i] / frames,8:F0}\n");
        return sb.ToString().TrimEnd();

        static string Trim(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";
    }

    [LibraryImport(Library, EntryPoint = "___tracy_emit_zone_begin")] private static partial ZoneContext EmitZoneBegin(void* srcloc, int active);
    [LibraryImport(Library, EntryPoint = "___tracy_emit_zone_end")] private static partial void EmitZoneEnd(ZoneContext ctx);
    [LibraryImport(Library, EntryPoint = "___tracy_emit_frame_mark")] private static partial void EmitFrameMark(byte* name);
    [LibraryImport(Library, EntryPoint = "___tracy_emit_plot")] private static partial void EmitPlot(byte* name, double value);
    [LibraryImport(Library, EntryPoint = "___tracy_set_thread_name")] private static partial void SetThreadName(byte* name);
    [LibraryImport(Library, EntryPoint = "___tracy_connected")] private static partial int TracyConnected();
}

/// <summary>A place in the code to time. <c>using var _ = zone.Begin();</c></summary>
public readonly unsafe struct Zone
{
    readonly void* location;
    readonly int slot;
    internal Zone(void* location, int slot) { this.location = location; this.slot = slot; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ZoneScope Begin()
    {
        if (Profiler.Stats && location != null)
        {
            long t = Profiler.StatStart(out long bytes);
            return new ZoneScope(Profiler.Enabled ? Profiler.Begin(location) : default, Profiler.Enabled, slot, t, bytes);
        }
        return Profiler.Enabled && location != null ? new ZoneScope(Profiler.Begin(location), true) : default;
    }
}

/// <summary>An open zone: disposing it closes it.</summary>
public readonly struct ZoneScope : IDisposable
{
    readonly Profiler.ZoneContext context;
    readonly bool open, timed;
    readonly int slot;
    readonly long started, bytes;
    internal ZoneScope(Profiler.ZoneContext context, bool open) { this.context = context; this.open = open; }
    internal ZoneScope(Profiler.ZoneContext context, bool open, int slot, long started, long bytes)
    {
        this.context = context; this.open = open; timed = true; this.slot = slot; this.started = started; this.bytes = bytes;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Dispose()
    {
        if (open) Profiler.End(context);
        if (timed) Profiler.StatEnd(slot, started, bytes);
    }
}

/// <summary>A number drawn over time in the viewer.</summary>
public readonly unsafe struct Plot
{
    readonly byte* name;
    internal Plot(byte* name) { this.name = name; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Set(double value) { if (Profiler.Enabled && name != null) Profiler.Emit(name, value); }
}
