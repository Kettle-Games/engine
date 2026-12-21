using System.Diagnostics;

namespace Kettle.Kernel;

/// <summary>
/// When the editor's append-only files (the command log, the history) reach the disk itself, not just the operating
/// system's cache: a killed editor loses nothing either way (the cache survives the process), a power cut loses what
/// the cache held. The policy, <c>KETTLE_FSYNC</c>:
/// <list type="bullet">
/// <item><c>batched</c> (the default): a background thread flushes each written file to the disk within
/// <see cref="WindowMs"/> of its first unflushed line, one flush for however many lines came meanwhile. The edit itself
/// never waits for the disk; a power cut loses at most the last tenth of a second.</item>
/// <item><c>every</c>: each line is flushed to the disk before the edit returns (the cost: see the fsync-cost check).</item>
/// <item><c>off</c>: left to the operating system (a power cut can lose its last seconds).</item>
/// </list>
/// A save always flushes what it wrote (<see cref="AtomicFile"/>) and the history's save line before the log is emptied.
/// </summary>
public static class Durable
{
    public enum Mode { Batched, Every, Off }

    public static Mode Policy = Environment.GetEnvironmentVariable("KETTLE_FSYNC")?.ToLowerInvariant() switch
    {
        "every" => Mode.Every,
        "off" or "0" or "no" => Mode.Off,
        _ => Mode.Batched,
    };

    public const int WindowMs = 100;

    static readonly object gate = new();
    static readonly HashSet<string> pending = new(), working = new();
    static readonly AutoResetEvent wake = new(false);
    static Thread thread;
    static int inFlight;

    /// <summary>Flushes to the disk so far, and their total time (ms).</summary>
    public static long Syncs => Interlocked.Read(ref syncs);
    public static double SyncMs => Interlocked.Read(ref syncTicks) * 1000.0 / Stopwatch.Frequency;
    static long syncs, syncTicks;

    /// <summary>A line was appended to <paramref name="path"/>: it reaches the disk as the policy says.</summary>
    public static void Soon(string path)
    {
        switch (Policy)
        {
            case Mode.Off: return;
            case Mode.Every: Now(path); return;
        }
        lock (gate)
        {
            pending.Add(path);   // the same path string each time: no allocation once it's in
            if (thread == null)
            {
                thread = new Thread(Loop) { IsBackground = true, Name = "kettle durable", Priority = ThreadPriority.BelowNormal };
                thread.Start();
            }
        }
        wake.Set();
    }

    /// <summary>Flushes <paramref name="path"/> to the disk now (a file that is gone is nothing to flush).</summary>
    public static void Now(string path)
    {
        long t = Stopwatch.GetTimestamp();
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            f.Flush(flushToDisk: true);
        }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        catch (IOException e) { Log.Warn($"{path}: not flushed to the disk ({e.Message})"); return; }
        catch (UnauthorizedAccessException) { return; }
        Interlocked.Increment(ref syncs);
        Interlocked.Add(ref syncTicks, Stopwatch.GetTimestamp() - t);
    }

    /// <summary>Waits until everything written so far is on the disk (a save, a check).</summary>
    public static void Flush()
    {
        string[] now;
        lock (gate) { now = pending.ToArray(); pending.Clear(); }
        foreach (var p in now) Now(p);
        // and what the background thread has in hand
        while (Volatile.Read(ref inFlight) != 0) Thread.Sleep(1);
    }

    /// <summary>Lines written but not yet on the disk (waiting for the background flush).</summary>
    public static bool Pending { get { lock (gate) return pending.Count > 0 || Volatile.Read(ref inFlight) != 0; } }

    static void Loop()
    {
        while (true)
        {
            wake.WaitOne();
            Thread.Sleep(WindowMs);   // the lines of this tenth of a second go together
            lock (gate)
            {
                foreach (var p in pending) working.Add(p);
                pending.Clear();
                Volatile.Write(ref inFlight, working.Count);
            }
            foreach (var p in working) Now(p);
            working.Clear();
            Volatile.Write(ref inFlight, 0);
        }
    }
}
