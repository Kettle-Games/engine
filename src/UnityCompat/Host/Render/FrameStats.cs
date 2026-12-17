using System;
using System.Diagnostics;

namespace Kettle.Compat
{
    // Every 300 frames: average frame time (whole loop, measured between bridge frames), main-thread bytes allocated per
    // frame and gen-0 collections, so per-frame allocations and slow frames show up in logs/latest.log.
    public sealed partial class RenderBridge
    {
        readonly Stopwatch statsClock = Stopwatch.StartNew();
        long statsAlloc = GC.GetAllocatedBytesForCurrentThread();
        int statsGen0 = GC.CollectionCount(0), statsFrames;
        double statsWorst, statsLast;
        long renderAlloc, renderAllocStart;
        internal void RenderAllocBegin() => renderAllocStart = GC.GetAllocatedBytesForCurrentThread();
        internal void RenderAllocEnd() => renderAlloc += GC.GetAllocatedBytesForCurrentThread() - renderAllocStart;

        void FrameStats()
        {
            double now = statsClock.Elapsed.TotalMilliseconds;
            if (statsFrames > 0) statsWorst = Math.Max(statsWorst, now - statsLast);
            statsLast = now;
            if (++statsFrames < 300) return;
            long alloc = GC.GetAllocatedBytesForCurrentThread();
            int gen0 = GC.CollectionCount(0);
            Log.Info($"frames: {now / statsFrames:0.00} ms average, {statsWorst:0.0} ms worst, {(alloc - statsAlloc) / statsFrames} bytes allocated per frame ({renderAlloc / statsFrames} in rendering), {gen0 - statsGen0} gen-0 GCs in {statsFrames} frames, {Renderer.DrawCallsLastFrame} draws");
            statsAlloc = alloc; statsGen0 = gen0; renderAlloc = 0; statsFrames = 0; statsWorst = 0;
            statsClock.Restart(); statsLast = 0;
        }
    }
}
