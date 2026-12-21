using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace Kettle.Checks;

static partial class McpChecks
{
    /// <summary>A voice tool and the person at the same time: `kettle share` with a scripted person editing the meadow
    /// while `kettle mcp --attach` (driven here as a voice tool would) edits it too, the same Oak included. Nothing is
    /// lost or crossed, and each one's undo takes back their own last edit.</summary>
    [Check("mcp-voice-and-person", Slow = true, Order = 43)]
    static void VoiceAndPerson()
    {
        string dir = Paths.Scratch("mcp-voice-person");
        KernelChecks.CopyMeadow(dir);
        const string Scene = "scenes/meadow.scene.json";
        // the person: waits for the tool's first edit, then makes six of their own between its, undoes their last, waits
        // for all 14 (6 + 6 + an undo each) and saves
        File.WriteAllText(Path.Combine(dir, "person.kcmd"), string.Join("\n",
            "shell studio", "panels focus", "frames 10", "await 1 120",
            "create \"Stone 1\" in World with Transform localPosition=(1, 0, 5)", "frames 3",
            "set World/Oak.Transform.localScale (1.5, 1.5, 1.5)", "frames 3",
            "create \"Stone 2\" in World with Transform localPosition=(2, 0, 5)", "frames 3",
            "create \"Stone 3\" in World with Transform localPosition=(3, 0, 5)", "frames 3",
            "set World/Oak.Transform.localScale (2, 2, 2)", "frames 3",
            "create \"Stone 4\" in World with Transform localPosition=(4, 0, 5)", "frames 3",
            "undo", "await 14 120", "frames 5", "save", "frames 5", ""));
        string dll = MeadowChecks.EditorPath();
        var psi = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { dll, "share", "--project", dir, "--port", "0", "--name", "you", "--headless", "--script", "person.kcmd" }) psi.ArgumentList.Add(a);
        using var share = Process.Start(psi)!;
        var said = new StringBuilder();
        share.OutputDataReceived += (_, e) => { if (e.Data != null) lock (said) said.Append(e.Data).Append('\n'); };
        share.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (said) said.Append(e.Data).Append('\n'); };
        share.BeginOutputReadLine(); share.BeginErrorReadLine();
        string attach = Path.Combine(dir, ".kettle", "attach.json");
        string Said() { lock (said) return said.ToString(); }
        try
        {
            for (int i = 0; i < 600 && !File.Exists(attach); i++) Thread.Sleep(100);
            Expect.That(File.Exists(attach), "the share says where tools attach:\n" + Said());
            using var tool = new Server(dll, "--project", dir, "--attach", "--name", "voice", "--no-render");
            bool Has(string path) => !Refused(tool.Tool("query", new JsonObject { ["query"] = $"get \"{path}\"" }));
            bool firstLine = true;
            // the tool's six, one call each, as a voice tool speaks them: the person's land in between (after its first,
            // the tool waits to see the person's first: a slow machine can't run its six before the person begins)
            foreach (var line in new[]
            {
                "create \"Lamp 1\" in World with Transform localPosition=(1, 0, -5)",
                "set World/Oak.Transform.localPosition (5, 0, -2)",
                "create \"Lamp 2\" in World with Transform localPosition=(2, 0, -5)",
                "create \"Lamp 3\" in World with Transform localPosition=(3, 0, -5)",
                "set World/Oak.Transform.localPosition (6, 0, -2)",
                "create \"Lamp 4\" in World with Transform localPosition=(4, 0, -5)",
            })
            {
                var r = tool.Tool("run", new JsonObject { ["lines"] = line });
                Expect.That(!Refused(r), $"the tool's `{line}`: {TextOf(r)}");
                if (firstLine)
                {
                    firstLine = false;
                    for (int i = 0; i < 600 && !Has("World/Stone 1"); i++) { tool.Tool("run", new JsonObject { ["lines"] = "sync" }); Thread.Sleep(50); }
                    Expect.That(Has("World/Stone 1"), "the person's first edit reaches the tool:\n" + Said());
                }
                Thread.Sleep(40);
            }
            var undo = tool.Tool("run", new JsonObject { ["lines"] = "undo\nsync" });
            Expect.That(!Refused(undo), "the tool undoes its own last: " + TextOf(undo));
            // wait for the person's undo to arrive (their Stone 4 gone), then look at what the tool's copy has
            for (int i = 0; i < 300 && !(Has("World/Stone 3") && !Has("World/Stone 4")); i++) { tool.Tool("run", new JsonObject { ["lines"] = "sync" }); Thread.Sleep(100); }
            foreach (var n in new[] { "Stone 1", "Stone 2", "Stone 3", "Lamp 1", "Lamp 2", "Lamp 3" })
                Expect.That(Has("World/" + n), $"{n} is there, in the tool's copy");
            Expect.That(!Has("World/Stone 4") && !Has("World/Lamp 4"), "each undo took back its own last edit: no Stone 4, no Lamp 4");
            string oak = TextOf(tool.Tool("query", new JsonObject { ["query"] = "get World/Oak.Transform.localPosition" })) + " " +
                         TextOf(tool.Tool("query", new JsonObject { ["query"] = "get World/Oak.Transform.localScale" }));
            Expect.That(oak.Contains("[6, 0, -2]") && oak.Contains("[2, 2, 2]"), "the Oak has the tool's place and the person's size, neither lost: " + oak);
            string feed = TextOf(tool.Tool("feed", new JsonObject { ["count"] = 40 }));
            Expect.That(feed.Contains("you: create \"Stone 1\"") || feed.Contains("you: create Stone 1"), "the tool's feed has the person's edits as theirs:\n" + feed);
            var order = feed.Split('\n').ToList();
            int first = order.FindIndex(l => l.Contains("Lamp 1")), last = order.FindIndex(l => l.Contains("Lamp 4"));
            Expect.That(first >= 0 && last > first && order.Skip(first).Take(last - first).Any(l => l.Contains("you:")),
                "the two really edited at once: a person's edit landed between the tool's first and last:\n" + feed);
            Expect.Equal(0, tool.Close(), "the tool leaves");
            Expect.That(share.WaitForExit(120_000), "the person's script ran to its end:\n" + Said());
            Expect.Equal(0, share.ExitCode, "kettle share's exit code:\n" + Said());
        }
        finally { if (!share.HasExited) share.Kill(true); }
        string saved = File.ReadAllText(Path.Combine(dir, Scene));
        foreach (var n in new[] { "Stone 1", "Stone 2", "Stone 3", "Lamp 1", "Lamp 2", "Lamp 3" })
            Expect.That(saved.Contains($"\"{n}\""), $"the person's saved scene has {n}");
        Expect.That(!saved.Contains("\"Stone 4\"") && !saved.Contains("\"Lamp 4\""), "and neither undone one");
        Expect.That(saved.Contains("[6, 0, -2]") && saved.Contains("[2, 2, 2]"), "and the Oak with both edits");
        Note.Add("a voice tool (kettle mcp --attach) and a scripted person edited the meadow at once, the Oak by both: 12 edits interleaved, " +
                 "nothing lost or crossed; each undo took back its own (Stone 4, Lamp 4); the person's file has the rest");
    }
}
