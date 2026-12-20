using System.Text;
using Kettle;

/// <summary>A long run's readings (--soak N): every N frames the live heap after a full collection, the process's
/// memory and the runtime's census, one line each; then a summary of what grew between the first reading and the
/// last. Collecting is slow, so it's for checks, not play.</summary>
sealed class Soak(int every)
{
    public readonly int Every = every;
    /// <summary>Frame i ends with a reading (with --shot-only it's drawn too, so the renderer is in the census).</summary>
    public bool Reads(int i) => (i + 1) % Every == 0;
    readonly List<(int frame, double seconds, Dictionary<string, long> counts)> readings = new();

    public string Reading(Runtime runtime, int frame)
    {
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        var counts = new Dictionary<string, long>(StringComparer.Ordinal)
        {
            ["live heap KB"] = GC.GetTotalMemory(false) / 1024,
            ["working set MB"] = Environment.WorkingSet >> 20,
            // what the GC holds from the system: with the live heap, tells managed growth from native (drivers, physics)
            ["gc committed MB"] = GC.GetGCMemoryInfo().TotalCommittedBytes >> 20,
            ["allocated MB"] = GC.GetTotalAllocatedBytes() >> 20,
        };
        runtime.Census((name, n) => counts[name] = counts.TryGetValue(name, out long had) ? had + n : n);
        readings.Add((frame, runtime.Seconds, counts));
        var line = new StringBuilder($"soak: frame {frame} ({runtime.Seconds:F0} s, {runtime.ActiveScene?.name ?? "no scene"})");
        foreach (var (name, n) in counts) line.Append($"; {name} {n}");
        return line.ToString();
    }

    /// <summary>First reading in the last scene loaded against the last reading: each count's change, per minute of
    /// game time for the heap.</summary>
    public string Summary()
    {
        if (readings.Count < 3) return "soak: too few readings to compare";
        // from the second reading on (the first is still settling: caches filling, the scene's first frames)
        var (f0, s0, c0) = readings[1];
        var (f1, s1, c1) = readings[^1];
        double minutes = Math.Max(1e-9, (s1 - s0) / 60);
        var text = new StringBuilder($"soak: frames {f0}–{f1} ({minutes:F1} game minutes):");
        foreach (var (name, end) in c1)
        {
            long start = c0.TryGetValue(name, out long st) ? st : 0;
            if (name == "allocated MB") { text.Append($" allocated {(end - start) / minutes:F0} MB a minute;"); continue; }
            if (name == "live heap KB") { text.Append($" live heap {start} → {end} KB ({(end - start) / minutes:+0;-0} KB a minute);"); continue; }
            if (end != start) text.Append($" {name} {start} → {end};");
        }
        return text.ToString().TrimEnd(';');
    }
}
