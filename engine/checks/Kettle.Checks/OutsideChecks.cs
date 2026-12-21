using System.Diagnostics;
using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>Goal 6: a project file saved in another program (a texture repainted, a sound re-exported) is picked up as
/// one undoable step, "changed outside Kettle", and undo puts back the version before: from the last checkpoint the
/// first time, from Kettle's own kept versions after that. While Kettle runs (a watcher), while it was closed (at
/// open), and by the <c>outside</c> command; Kettle's own file edits don't count.</summary>
static class OutsideChecks
{
    const string Texture = "textures/grass.png";

    static string Git(string dir, params string[] args)
    {
        var r = SourceControl.Run(dir, args);
        Expect.Equal(0, r.Code, $"git {string.Join(" ", args)}: {r.Message}");
        return r.Out.Trim();
    }

    static string Ok(Kernel.Kernel k, string line)
    {
        var a = k.Run(line, Who.Check);
        Expect.That(a.Ok, $"`{line}` was refused: {a.Text}; to undo: {string.Join(" | ", k.History.UndoStack.Select(e => e.Label))}");
        return a.Text;
    }

    /// <summary>A picture's bytes (a stand-in: Kettle keeps versions of any file the same way), larger than the 32 KB
    /// the file cache samples, and changed in the middle only.</summary>
    static byte[] Picture(byte shade)
    {
        var b = new byte[80_000];
        for (int i = 0; i < b.Length; i++) b[i] = (byte)(i * 7);
        for (int i = 30_000; i < 50_000; i++) b[i] = shade;
        return b;
    }

    [Check("outside-assets", Order = 31)]
    static void Assets()
    {
        string dir = KernelChecks.Meadow("outside-assets");
        string abs = Path.Combine(dir, Texture);
        Directory.CreateDirectory(Path.GetDirectoryName(abs)!);
        File.WriteAllBytes(abs, Picture(1));
        Git(dir, "init", "-q", "-b", "main");
        Git(dir, "add", "-A");
        Git(dir, "-c", "user.name=Check", "-c", "user.email=check@example.com", "commit", "-q", "-m", "start");
        bool Is(byte shade) => File.ReadAllBytes(abs).AsSpan().SequenceEqual(Picture(shade));
        int Steps(Kernel.Kernel k) => k.History.UndoStack.Count(e => e.Label == Texture + " changed outside Kettle");

        using (var k = Kernel.Kernel.Open(dir))
        {
            Expect.Equal("no file changed outside Kettle", Ok(k, "outside"), "nothing changed yet");
            // painted in another program, the same size: the cache's fingerprint (first and last 16 KB) can't tell,
            // the whole content does
            File.WriteAllBytes(abs, Picture(2));
            File.SetLastWriteTimeUtc(abs, DateTime.UtcNow.AddSeconds(2));
            string said = Ok(k, "outside");
            Expect.That(said.StartsWith("1 file", StringComparison.Ordinal), "the outside command picks it up: " + said);
            Expect.Equal(1, Steps(k), "one step on the history");
            var step = k.History.UndoStack[^1];
            Expect.That(step.Who == Who.Disk && step.Deltas.Any(d => d.Field == "content" && d.Path == Texture), "by the disk, a content change of the file (the game loads it again)");
            Ok(k, "undo");
            Expect.That(Is(1), "undo puts back the version before (from the last checkpoint)");
            Ok(k, "redo");
            Expect.That(Is(2), "redo the repainted one");
            Expect.Equal("no file changed outside Kettle", Ok(k, "outside"), "undo and redo are Kettle's own writes, not outside changes");

            // while it runs: a watcher, and a program that saves to a temporary file and renames it in
            k.Workspace.Versions.Watch();
            File.WriteAllBytes(abs + ".part", Picture(3));
            File.Move(abs + ".part", abs, overwrite: true);
            int got = 0;
            var clock = Stopwatch.StartNew();
            while (got == 0 && clock.ElapsedMilliseconds < 5000) { got += k.CheckOutside(); Thread.Sleep(20); }
            Expect.Equal(1, got, "the watcher picked up the save");
            Expect.Equal(2, Steps(k), "a second step");
            // Kettle's own file edits aren't outside changes
            Ok(k, "file create data/tune.json \"{\\\"speed\\\": 1}\"");
            Ok(k, "file set data/tune.json speed 2");
            Thread.Sleep(300);
            Expect.Equal(0, k.CheckOutside(), "Kettle's own file edits aren't taken for outside ones");
            Ok(k, "undo"); Ok(k, "undo");   // the file edits
            Ok(k, "undo");
            Expect.That(Is(2), "undo the watcher's step: the version before (kept by Kettle)");
            Ok(k, "redo");
            Expect.That(Is(3), "and redo");
            Thread.Sleep(300);
            Expect.Equal(0, k.CheckOutside(), "nothing new");
        }

        // while Kettle was closed
        File.WriteAllBytes(abs, Picture(4));
        File.SetLastWriteTimeUtc(abs, DateTime.UtcNow.AddSeconds(4));
        using (var k = Kernel.Kernel.Open(dir))
        {
            Expect.Equal(3, Steps(k), "picked up at open, after the two from before (the history has no seam)");
            Ok(k, "undo");
            Expect.That(Is(3), "undo: the version before, kept from the last session");
            Ok(k, "undo");   // tune's edits were undone before: the watcher's step is next
            Expect.That(Is(2), "the watcher's step undone after a reopen");
            Ok(k, "undo");
            Expect.That(Is(1), "back to the start, step by step");
            Expect.Equal(0, k.History.UndoStack.Count, "nothing else on the history");
        }

        // no checkpoint and no version kept: picked up, said, but nothing to undo to
        string bare = KernelChecks.Meadow("outside-assets-bare");
        string wav = Path.Combine(bare, "sounds", "jump.wav");
        using (var k = Kernel.Kernel.Open(bare))
        {
            // the game running: it's told to load the file again either way
            var runtime = new Kettle.Runtime { Deterministic = true };
            new LiveBridge(k, runtime).Start();
            var heard = new List<string>();
            runtime.FileChanged += heard.Add;
            var bytes = File.ReadAllBytes(wav);
            bytes[^1] ^= 0xFF;
            File.WriteAllBytes(wav, bytes);
            File.SetLastWriteTimeUtc(wav, DateTime.UtcNow.AddSeconds(2));
            Expect.Equal("no file changed outside Kettle", Ok(k, "outside"), "no version before was kept: no step");
            Expect.That(k.Feed.Recent.Any(e => e.Label.Contains("sounds/jump.wav changed outside Kettle (no earlier version kept)", StringComparison.Ordinal)), "but the feed says so");
            Expect.That(heard.Contains("sounds/jump.wav"), "and the running game loads it again (not undoable, still current)");
            bytes[^1] ^= 0x0F;
            File.WriteAllBytes(wav, bytes);
            File.SetLastWriteTimeUtc(wav, DateTime.UtcNow.AddSeconds(4));
            Expect.That(Ok(k, "outside").StartsWith("1 file", StringComparison.Ordinal), "the next change has the version Kettle kept then");
            Expect.Equal(2, heard.Count(p => p == "sounds/jump.wav"), "the game told each time");
        }
        Note.Add("a texture repainted outside (same size, changed mid-file): one undoable step each, while running (watcher, a save by rename), " +
                 "by `outside`, and at open; undo puts back the checkpoint's version first, then Kettle's own kept versions; Kettle's own file edits don't count");
    }
}
