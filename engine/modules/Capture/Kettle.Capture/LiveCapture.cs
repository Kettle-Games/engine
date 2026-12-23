using System.Globalization;
using System.Text;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Capture;

/// <summary>
/// Captures what's on screen while the game runs: each rendered frame is copied out through an async GPU readback
/// (no waiting on the GPU), handed to a writer thread through a small ring of buffers made at start, converted and
/// written as Y4M there. Nothing is allocated per frame; when the writer falls behind, frames are dropped and counted.
/// A mark (the Mark key) notes the frame number with a label, saved beside the video.
/// </summary>
public sealed class LiveCapture : IDisposable
{
    readonly GpuReadback readback;
    readonly Y4mWriter video;
    readonly byte[][] ring;
    readonly long[] ringFrame;
    readonly Thread writer;
    readonly object gate = new();
    int filled, writeAt, readAt;     // ring of finished pictures waiting for the writer
    bool stopping;
    readonly List<(long frame, string label)> marks = new();

    public readonly string Path;
    public long Rendered { get; private set; }
    public long Written { get; private set; }
    public long Dropped => readback.Dropped + droppedFull;
    long droppedFull;
    public GpuReadback Readback => readback;
    /// <summary>Wait for the GPU and the writer instead of dropping a frame (a headless run, where time is fixed-step
    /// and nobody watches: every frame is wanted, however slow the GPU).</summary>
    public bool Lossless;

    /// <summary>Why the video stopped short (a full disk, a drive pulled out), or null. Pictures after that are dropped.</summary>
    public string Failed { get; private set; }

    /// <summary>Starts capturing the renderer's output (its size now) into <paramref name="path"/> (.y4m), or into
    /// <paramref name="into"/> instead of that file.</summary>
    public LiveCapture(SceneRenderer renderer, string path, int fps = 60, int buffers = 8, Stream into = null)
    {
        Path = path;
        int w = renderer.Width & ~1, h = renderer.Height & ~1;
        if (w != renderer.Width || h != renderer.Height) throw new ArgumentException($"capture needs an even size; the view is {renderer.Width}x{renderer.Height}");
        video = new Y4mWriter(path, w, h, fps, into);   // first: it throws where the file can't be made
        readback = new GpuReadback(renderer.Device, w, h);
        ring = new byte[buffers][];
        ringFrame = new long[buffers];
        for (int i = 0; i < buffers; i++) ring[i] = new byte[w * h * 4];
        scratch = new byte[w * h * 4];
        writer = new Thread(Write) { Name = "kettle capture", IsBackground = true };
        writer.Start();
    }

    /// <summary>Call once a frame after rendering with <see cref="Readback"/>: moves finished pictures to the writer.</summary>
    public void Frame()
    {
        Rendered++;
        while (true)
        {
            int slot;
            lock (gate)
            {
                if (filled == ring.Length && !Lossless)
                {
                    // the writer is behind: take the picture anyway (freeing the GPU buffer) and drop it
                    if (readback.TryTake(scratch, out _)) droppedFull++;
                    return;
                }
                if (filled == ring.Length) break;   // lossless: the wait below makes room
                slot = writeAt;
            }
            if (!readback.TryTake(ring[slot], out long frame)) break;
            lock (gate)
            {
                ringFrame[slot] = frame;
                writeAt = (writeAt + 1) % ring.Length;
                filled++;
                Monitor.Pulse(gate);
            }
        }
        // lossless: the next frame's copy needs a free readback buffer, so wait for the oldest one now
        while (Lossless && readback.Pending >= readback.Slots) TakeWaiting();
    }

    /// <summary>Waits for room in the ring and the oldest picture in flight, and hands it to the writer.</summary>
    bool TakeWaiting()
    {
        while (true)
        {
            bool room;
            lock (gate) room = filled < ring.Length;
            if (room) break;
            Thread.Sleep(1);
        }
        int slot;
        lock (gate) slot = writeAt;
        if (!readback.TryTake(ring[slot], out long frame, wait: true)) return false;
        lock (gate) { ringFrame[slot] = frame; writeAt = (writeAt + 1) % ring.Length; filled++; Monitor.Pulse(gate); }
        return true;
    }

    readonly byte[] scratch;

    public void Mark(string label) { lock (gate) marks.Add((Rendered, label)); }

    void Write()
    {
        while (true)
        {
            int slot;
            lock (gate)
            {
                while (filled == 0 && !stopping) Monitor.Wait(gate);
                if (filled == 0 && stopping) return;
                slot = readAt;
            }
            // an exception on this thread would end the program; the ring is still emptied, or a lossless run waits for ever
            string failed = Failed;
            if (failed == null)
                try { video.Write(ring[slot]); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed = e.Message; Say(failed); }
            lock (gate)
            {
                readAt = (readAt + 1) % ring.Length;
                filled--;
                if (failed == null) Written++; else droppedFull++;
            }
        }
    }

    void Say(string failed)
    {
        Failed = failed;
        Log.Warn($"capture: {Path} stops at {Written} frames: {failed}");
    }

    /// <summary>Waits for the pictures still in flight, finishes the file and writes the marks (if any).</summary>
    public void Dispose()
    {
        while (readback.Pending > 0)
        {
            bool room;
            lock (gate) room = filled < ring.Length;
            if (!room) { Thread.Sleep(1); continue; }
            int slot;
            lock (gate) slot = writeAt;
            if (!readback.TryTake(ring[slot], out long frame, wait: true)) break;
            lock (gate) { ringFrame[slot] = frame; writeAt = (writeAt + 1) % ring.Length; filled++; Monitor.Pulse(gate); }
        }
        lock (gate) { stopping = true; Monitor.Pulse(gate); }
        writer.Join();
        readback.Dispose();
        try { video.Dispose(); }   // writes what it still holds
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { if (Failed == null) Say(e.Message); }
        if (marks.Count > 0)
        {
            var sb = new StringBuilder();
            foreach (var (f, l) in marks) sb.Append(CultureInfo.InvariantCulture, $"mark {f} {l}\n");
            try { File.WriteAllText(System.IO.Path.ChangeExtension(Path, ".marks"), sb.ToString()); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn("capture: the marks weren't saved: " + e.Message); }
        }
    }
}
