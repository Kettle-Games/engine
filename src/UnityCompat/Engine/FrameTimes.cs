using System.Diagnostics;

namespace Kettle.Compat
{
    /// <summary>Where the frame's time goes, by system, smoothed over about ten frames (the query API reads it; safe live
    /// edits watch <see cref="LastFrameMs"/>). Fixed arrays and timestamps only: nothing allocates.</summary>
    public static class FrameTimes
    {
        public enum Section { Physics, FixedScripts, Scripts, LateScripts, Render, GpuSubmit, Other, Count }
        public static readonly string[] Names = { "physics", "FixedUpdate scripts", "Update scripts and coroutines", "LateUpdate scripts", "render (CPU)", "GPU submit and present", "other engine work" };
        static readonly double[] acc = new double[(int)Section.Count], avg = new double[(int)Section.Count];
        static readonly double toMs = 1000.0 / Stopwatch.Frequency;
        static double frameAvg;
        /// <summary>The whole last frame, in milliseconds of wall time.</summary>
        public static float LastFrameMs { get; private set; }
        public static float AverageFrameMs => (float)frameAvg;

        public static long Now() => Stopwatch.GetTimestamp();
        public static void Add(Section s, long start) => acc[(int)s] += (Stopwatch.GetTimestamp() - start) * toMs;

        /// <summary>Ends a frame that began at <paramref name="start"/>: whatever wasn't counted goes to Other.</summary>
        public static void EndFrame(long start)
        {
            double total = (Stopwatch.GetTimestamp() - start) * toMs, counted = 0;
            for (int i = 0; i < (int)Section.Other; i++) counted += acc[i];
            acc[(int)Section.Other] = System.Math.Max(0, total - counted);
            for (int i = 0; i < acc.Length; i++) { avg[i] = avg[i] * 0.9 + acc[i] * 0.1; acc[i] = 0; }
            LastFrameMs = (float)total;
            frameAvg = frameAvg == 0 ? total : frameAvg * 0.9 + total * 0.1;
        }

        public static float Ms(Section s) => (float)avg[(int)s];
    }
}
