using System.Diagnostics;
using System.Globalization;
using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>The power-cut policy for the command log and the history (<see cref="Durable"/>): what flushing each line to
/// the disk would cost an edit, against the batched default (a background flush once edits pause, within a second) and none.</summary>
static class DurableChecks
{
    [Check("fsync-cost", Order = 15)]
    static void Cost()
    {
        const int Edits = 150;
        var was = Durable.Policy;
        var report = new List<string>();
        double every = 0, batched = 0, off = 0;
        try
        {
            foreach (var mode in new[] { Durable.Mode.Off, Durable.Mode.Batched, Durable.Mode.Every })
            {
                Durable.Policy = mode;
                using var k = Kernel.Kernel.Open(KernelChecks.Meadow("fsync-" + mode.ToString().ToLowerInvariant()));
                k.Run("set Sun.Light.intensity 0.5", Who.Check);   // the files exist and are warm
                Durable.Flush();
                long syncs = Durable.Syncs;
                var clock = Stopwatch.StartNew();
                for (int i = 0; i < Edits; i++)
                {
                    var a = k.Run(string.Format(CultureInfo.InvariantCulture, "set Sun.Light.intensity {0}", 1 + i * 0.01), Who.Check);
                    Expect.That(a.Ok, a.Text);
                }
                double ms = clock.Elapsed.TotalMilliseconds / Edits;
                long during = Durable.Syncs - syncs;
                if (mode == Durable.Mode.Batched)
                {
                    // nothing waits on the edit, and within a moment everything is on the disk
                    var wait = Stopwatch.StartNew();
                    while (Durable.Pending && wait.ElapsedMilliseconds < 2000) Thread.Sleep(5);
                    Expect.That(!Durable.Pending, "the batched flush reached the disk within 2 s");
                    Expect.That(Durable.Syncs > syncs, "the batched flush happened");
                    Expect.That(Durable.Syncs - syncs < Edits, $"lines go to the disk together ({Durable.Syncs - syncs} flushes for {Edits} edits)");
                    during = Durable.Syncs - syncs;
                    batched = ms;
                }
                else if (mode == Durable.Mode.Every) { Expect.That(during >= Edits, $"every line flushed ({during} for {Edits} edits)"); every = ms; }
                else off = ms;
                report.Add(string.Format(CultureInfo.InvariantCulture, "{0} {1:0.00} ms an edit ({2} flushes)", mode.ToString().ToLowerInvariant(), ms, during));
            }
        }
        finally { Durable.Policy = was; }
        Note.Add(string.Join("; ", report) + string.Format(CultureInfo.InvariantCulture, " — flushing every line would add {0:0.00} ms to each edit", every - off));
    }

    /// <summary>A save killed part-way: after its "saving" line, with the scene written (or not yet) but no "saved" line
    /// and the command log still there. Reopened, the project is as it was before the kill, its edits not applied
    /// twice, and its history the same.</summary>
    [Check("save-cut-short", Order = 31)]
    static void SaveCutShort()
    {
        foreach (bool written in new[] { true, false })
        {
            string dir = KernelChecks.Meadow("save-cut-short-" + (written ? "written" : "not-yet"));
            string scene = Path.Combine(dir, "scenes", "meadow.scene.json"), history = Path.Combine(dir, ".kettle", "history.jsonl"), log = Path.Combine(dir, ".kettle", "session.log");
            string want, undo, sceneBefore, logBefore;
            using (var k = Kernel.Kernel.Open(dir))
            {
                Expect.That(k.Run("save", Who.Check).Ok, "a first save");
                foreach (var line in new[] { "create Rock in World with Shape mesh=sphere", "set World/Rock.Transform.localPosition (3, 0, 4)", "rename Player Hero", "set Sun.Light.intensity 2" })
                    Expect.That(k.Run(line, Who.Check).Ok, line);
                want = KernelChecks.Text(k);
                undo = string.Join("\n", k.History.UndoStack.Select(e => e.Label));
                sceneBefore = File.ReadAllText(scene);
                // shared: the open kernel keeps its log open for writing, which Windows lets only a sharing reader past
                using (var r = new StreamReader(new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)))
                    logBefore = r.ReadToEnd();
                Expect.That(k.Run("save", Who.Check).Ok, "the save that is cut short");
            }
            // as the kill left it: the saved line never came, nor the log's emptying; the scene written or not yet
            var lines = File.ReadAllLines(history).ToList();
            Expect.That(lines[^1].Contains("\"op\": \"saved\"", StringComparison.Ordinal) && lines[^2].Contains("\"op\": \"saving\"", StringComparison.Ordinal), "a save writes saving, then saved");
            File.WriteAllLines(history, lines.Take(lines.Count - 1));
            File.WriteAllText(log, logBefore);
            if (!written) File.WriteAllText(scene, sceneBefore);
            using (var k = Kernel.Kernel.Open(dir))
            {
                Expect.Equal(want, KernelChecks.Text(k), $"the scene as before the kill ({(written ? "the save had written it" : "not yet written")}), nothing twice");
                Expect.Equal(undo, string.Join("\n", k.History.UndoStack.Select(e => e.Label)), "the same undo history");
                Expect.That(k.Run("undo", Who.Check).Ok && k.Run("get Sun.Light.intensity", Who.Check).Text != "2", "undo goes on from there");
                Expect.That(k.Run("save", Who.Check).Ok, "and it saves");
            }
            using (var k = Kernel.Kernel.Open(dir))
                Expect.Equal(0, k.Recovered, "nothing left to recover after that save");
        }
        Note.Add("a save killed after its saving line, with the scene written or not yet: reopened as before the kill, nothing applied twice, the same undo");
    }
}
