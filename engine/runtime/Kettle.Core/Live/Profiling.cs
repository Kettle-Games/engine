using Kettle.Platform;

namespace Kettle;

/// <summary>A named stretch of code to time (Unity's ProfilerMarker), shown as a Tracy zone when the profiler is on:
/// <c>using (marker.Auto()) { … }</c>, or <c>Begin()</c> … <c>End()</c> on the same thread. Allocates nothing.</summary>
public readonly struct ProfilerMarker
{
    readonly Zone zone;
    public ProfilerMarker(string name) { zone = Profiler.Named(name); }
    public ProfilerMarker(ProfilerCategory category, string name) : this(name) { }

    public ZoneScope Auto() => zone.Begin();

    [ThreadStatic] static Stack<ZoneScope> open;

    public void Begin() => (open ??= new Stack<ZoneScope>()).Push(zone.Begin());
    public void Begin(object contextUnityObject) => Begin();
    public void End() { if (open is { Count: > 0 }) open.Pop().Dispose(); }
}

/// <summary>Unity's profiler categories (kept for the constructor; Kettle's zones have no category).</summary>
public readonly struct ProfilerCategory
{
    public readonly string name;
    public ProfilerCategory(string name) { this.name = name; }
    public static ProfilerCategory Render => new("Render");
    public static ProfilerCategory Scripts => new("Scripts");
    public static ProfilerCategory Physics => new("Physics");
    public static ProfilerCategory Audio => new("Audio");
    public static ProfilerCategory Ai => new("Ai");
    public static ProfilerCategory Gui => new("Gui");
    public static ProfilerCategory Memory => new("Memory");
    public static ProfilerCategory Internal => new("Internal");
}
