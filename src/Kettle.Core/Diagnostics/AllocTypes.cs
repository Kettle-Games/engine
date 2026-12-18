using System;
using System.Collections.Generic;
using System.Diagnostics.Tracing;
using System.Linq;

namespace Kettle
{
    /// <summary>KETTLE_ALLOC_TYPES=1: listens to the runtime's GC AllocationTick events (one per ~100 KB allocated, with
    /// the type that crossed the mark) and logs the most sampled types every 10 seconds. A statistical view of what the
    /// garbage is made of, for when a per-frame allocation has no obvious source.</summary>
    public sealed class AllocTypes : EventListener
    {
        static AllocTypes instance;
        readonly Dictionary<string, long> counts = new Dictionary<string, long>();
        DateTime last = DateTime.UtcNow;

        public static void StartIfAsked()
        {
            if (Environment.GetEnvironmentVariable("KETTLE_ALLOC_TYPES") == "1" && instance == null) instance = new AllocTypes();
        }

        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "Microsoft-Windows-DotNETRuntime") EnableEvents(source, EventLevel.Verbose, (EventKeywords)0x1);
        }

        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (e.EventName == null || !e.EventName.StartsWith("GCAllocationTick")) return;
            int i = e.PayloadNames.IndexOf("TypeName");
            string type = i >= 0 ? e.Payload[i] as string ?? "?" : "?";
            lock (counts)
            {
                counts.TryGetValue(type, out var n);
                counts[type] = n + 1;
                if ((DateTime.UtcNow - last).TotalSeconds < 10) return;
                last = DateTime.UtcNow;
                Log.Info("allocation samples (~100 KB each) by type: " + string.Join(", ", counts.OrderByDescending(kv => kv.Value).Take(8).Select(kv => $"{kv.Key} ×{kv.Value}")));
                counts.Clear();
            }
        }
    }
}
