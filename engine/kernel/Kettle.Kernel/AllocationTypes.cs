using System.Diagnostics.Tracing;

namespace Kettle.Kernel;

/// <summary><c>memory types</c>: what the process allocates, by type, from the runtime's own sampling (one allocation
/// in about every 100 KB is reported with its type). For finding what a frame allocates over many frames.</summary>
sealed class AllocationTypes : EventListener
{
    static AllocationTypes listener;
    readonly Dictionary<string, (int samples, long bytes)> seen = new();

    public static void Start()
    {
        listener?.Dispose();
        listener = new AllocationTypes();
    }

    public static string Report()
    {
        if (listener == null) return "not sampling (memory types first)";
        List<KeyValuePair<string, (int samples, long bytes)>> list;
        lock (listener.seen) list = listener.seen.OrderByDescending(x => x.Value.bytes).Take(30).ToList();
        listener.Dispose();
        listener = null;
        return list.Count == 0 ? "no samples (too little allocated)"
            : string.Join("\n", list.Select(x => $"{x.Value.bytes / 1024,8} KB in {x.Value.samples,4} samples  {x.Key}"));
    }

    protected override void OnEventSourceCreated(EventSource source)
    {
        if (source.Name == "Microsoft-Windows-DotNETRuntime") EnableEvents(source, EventLevel.Verbose, (EventKeywords)0x1);   // GC
    }

    protected override void OnEventWritten(EventWrittenEventArgs e)
    {
        if (e.EventName == null || !e.EventName.StartsWith("GCAllocationTick", StringComparison.Ordinal) || e.PayloadNames == null) return;
        int t = e.PayloadNames.IndexOf("TypeName"), a = e.PayloadNames.IndexOf("AllocationAmount64");
        if (t < 0) return;
        string type = e.Payload[t] as string ?? "?";
        long bytes = a >= 0 && e.Payload[a] is ulong u ? (long)u : 100_000;
        lock (seen) { seen.TryGetValue(type, out var v); seen[type] = (v.samples + 1, v.bytes + bytes); }
    }
}
