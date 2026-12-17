using System;
using System.Collections.Generic;
using System.Linq;

namespace Kettle.Compat
{
    /// <summary>Per-frame allocation breakdown for finding garbage in the loop: set KETTLE_ALLOC_PROFILE=1 and the player
    /// loop measures each script message (by type and phase) and each engine hook; every 300 frames the biggest
    /// allocators go to the log. Off by default (one bool check per call).</summary>
    public static class AllocProfile
    {
        public static readonly bool On = Environment.GetEnvironmentVariable("KETTLE_ALLOC_PROFILE") == "1";
        static readonly Dictionary<(string, Type), long> bytes = new Dictionary<(string, Type), long>();
        static int frames;

        public static long Now() => GC.GetAllocatedBytesForCurrentThread();

        public static void Add(string section, Type type, long start)
        {
            long n = GC.GetAllocatedBytesForCurrentThread() - start;
            if (n <= 0) return;
            var k = (section, type);
            bytes.TryGetValue(k, out var v);
            bytes[k] = v + n;
        }

        /// <summary>Times a hook (an Action of engine subsystems).</summary>
        public static void Run(string section, Action a)
        {
            if (a == null) return;
            if (!On) { a(); return; }
            long s = Now();
            a();
            Add(section, null, s);
        }

        public static void EndFrame()
        {
            if (!On || ++frames < 300) return;
            var top = bytes.OrderByDescending(kv => kv.Value).Take(20).ToList();
            Log.Info("allocations per frame by section (KETTLE_ALLOC_PROFILE):");
            foreach (var kv in top) Log.Info($"  {kv.Value / (double)frames,9:0.0} B  {kv.Key.Item1}{(kv.Key.Item2 != null ? " " + kv.Key.Item2.Name : "")}");
            bytes.Clear(); frames = 0;
        }
    }
}
