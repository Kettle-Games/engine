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
    public static void Frame() { if (enabled) EmitFrameMark(null); }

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
        return new Zone(loc);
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
    internal Zone(void* location) { this.location = location; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ZoneScope Begin() => Profiler.Enabled && location != null ? new ZoneScope(Profiler.Begin(location), true) : default;
}

/// <summary>An open zone: disposing it closes it.</summary>
public readonly struct ZoneScope : IDisposable
{
    readonly Profiler.ZoneContext context;
    readonly bool open;
    internal ZoneScope(Profiler.ZoneContext context, bool open) { this.context = context; this.open = open; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Dispose() { if (open) Profiler.End(context); }
}

/// <summary>A number drawn over time in the viewer.</summary>
public readonly unsafe struct Plot
{
    readonly byte* name;
    internal Plot(byte* name) { this.name = name; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Set(double value) { if (Profiler.Enabled && name != null) Profiler.Emit(name, value); }
}
