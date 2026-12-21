using System.Diagnostics;
using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>A file edit (a terrain stroke, a file created) in a session whose scene is big and has unsaved edits: the
/// file and the index are written, not the scene. The server's and each client's pump stay quick, the scene file isn't
/// touched until someone saves, and a server killed then has the scene edits back from its log and the file edits
/// once (they were on disk already).</summary>
static class SessionFileEditChecks
{
    const string Scene = "scenes/meadow.scene.json", Terrain = "terrains/field.terrain.json";

    [Check("session-file-edit-cost", Order = 19)]
    static void FileEditCost()
    {
        // the meadow with 21,000 stones beside it: about the size of Bards' Overworld, for everyone
        string serverDir = KernelChecks.Meadow("file-edit-server");
        var scene = SceneFormat.Load(Path.Combine(serverDir, Scene));
        var rnd = new Random(11);
        for (int f = 0; f < 21; f++)
        {
            var field = new ObjectData { Id = ObjectId.New(), Name = "Field " + f };
            field.Components.Add(new ComponentData { Id = ObjectId.New(), Type = "Transform" });
            scene.Insert(field, -1);
            for (int i = 0; i < 1000; i++)
            {
                var o = new ObjectData { Id = ObjectId.New(), Name = "Stone " + i, Parent = field.Id };
                var t = new ComponentData { Id = ObjectId.New(), Type = "Transform" };
                t.Set("localPosition", Value.Array(new[] { Value.Of(rnd.NextSingle() * 40), Value.Of(0), Value.Of(rnd.NextSingle() * 40) }));
                o.Components.Add(t);
                scene.Insert(o, -1);
            }
        }
        SceneFormat.Save(scene, Path.Combine(serverDir, Scene));
        long sceneBytes = new FileInfo(Path.Combine(serverDir, Scene)).Length;

        var server = new SessionServer(Kernel.Kernel.Open(serverDir));
        var people = new Dictionary<string, SessionClient>();
        Kernel.Kernel recovered = null;
        try
        {
            foreach (var name in new[] { "ada", "bo" })
            {
                string dir = KernelChecks.Meadow("file-edit-" + name);
                File.Copy(Path.Combine(serverDir, Scene), Path.Combine(dir, Scene), overwrite: true);
                var (a, b) = MemoryWire.Pair();
                server.Connect(b);
                people[name] = new SessionClient(Kernel.Kernel.Open(dir), a, name, Role.Editor, null);
            }
            var ada = people["ada"]; var bo = people["bo"];
            var serverPumps = new List<double>(); var clientPumps = new List<double>();
            void Settle()
            {
                for (int round = 0; round < 1000; round++)
                {
                    var clock = Stopwatch.StartNew();
                    int n = server.Pump();
                    if (n > 0) serverPumps.Add(clock.Elapsed.TotalMilliseconds);
                    foreach (var c in people.Values)
                    {
                        clock.Restart();
                        int m = c.Pump();
                        if (m > 0) clientPumps.Add(clock.Elapsed.TotalMilliseconds);
                        n += m;
                    }
                    if (n == 0) return;
                }
                throw new CheckFailed("the session never settled");
            }
            void Ok(SessionClient c, string line) { var a = c.Run(line, Who.Check); Expect.That(a.Ok, $"{c.Name}: `{line}` refused: {a.Text}"); }
            Settle();
            Expect.Equal(0, server.FullWelcomes, "everyone started from the same big scene");

            // a scene edit nobody has saved, then file edits on top of it
            Ok(ada, "set World/Oak.Shape.color #FF0000");
            Settle();
            var written = new[] { serverDir, people["ada"].Kernel.Workspace.Root, people["bo"].Kernel.Workspace.Root }
                .ToDictionary(d => d, d => File.GetLastWriteTimeUtc(Path.Combine(d, Scene)));
            serverPumps.Clear(); clientPumps.Clear();
            Ok(ada, $"file create {Terrain} \"{{\\\"kettle\\\": \\\"terrain\\\", \\\"version\\\": 1, \\\"size\\\": [64, 16, 64], \\\"resolution\\\": 65}}\"");
            Settle();
            for (int i = 0; i < 3; i++)
            {
                Ok(i % 2 == 0 ? bo : ada, $"terrain raise {Terrain} at ({10 + i * 8}, 10) radius 4");
                Settle();
            }
            foreach (var (dir, when) in written)
                Expect.Equal(when, File.GetLastWriteTimeUtc(Path.Combine(dir, Scene)), $"{dir}: the big scene isn't written by a file edit ({sceneBytes / 1024} KB)");
            foreach (var k in new[] { server.Kernel, ada.Kernel, bo.Kernel })
            {
                Expect.That(k.Workspace.Scene(Scene).Dirty, "the scene's edit is still unsaved");
                Expect.That(k.Run($"terrain strokes {Terrain}", Who.Check).Text.Contains("3 raise"), "three raises, everywhere");
            }
            double serverMax = serverPumps.Max(), clientMax = clientPumps.Max();
            // the mtimes above are the proof; the times are a loose guard (CI runners stall now and then: a client's pump
            // once took 200 ms there), well under the seconds writing the 4.8 MB scene on each raise used to cost
            Expect.That(serverMax < 500, $"the server's pump with a file edit took {serverMax:0.0} ms at most (want under 500 ms; writing the scene took far longer)");
            Expect.That(clientMax < 500, $"a client's pump with a file edit took {clientMax:0.0} ms at most (want under 500 ms)");

            // the server killed now: its log has the scene edit, not the file edits (they're on disk)
            string log = string.Join("\n", CommandLog.SharedLines(Path.Combine(serverDir, ".kettle", "session.log")));   // the server still writes it
            Expect.That(log.Contains("FF0000") && !log.Contains("file-"), "the server's log has the scene edit and no file edit");
            server.Kernel.Log.Dispose();   // as a kill would: Windows won't let a second kernel open a log another still writes
            recovered = Kernel.Kernel.Open(serverDir);
            // all five unsaved steps come back on its history (the scene edit applied again; the file edits are on disk)
            Expect.Equal(5, recovered.Recovered, "a server opened after a kill recovers its five unsaved steps");
            Expect.Equal("\"#FF0000\"", recovered.Run("get World/Oak.Shape.color", Who.Check).Text, "the scene edit among them");
            Expect.That(recovered.Run($"terrain strokes {Terrain}", Who.Check).Text.Contains("3 raise"), "and the raises once each (from disk, not replayed)");
            recovered.Dispose(); recovered = null;

            // Save writes the scene, and the log empties
            Ok(ada, "save");
            Settle();
            Expect.That(File.GetLastWriteTimeUtc(Path.Combine(serverDir, Scene)) > written[serverDir], "Save writes the scene");
            Expect.That(!File.Exists(Path.Combine(serverDir, ".kettle", "session.log")), "and empties the log");
            Note.Add($"{server.Kernel.Scene.Count:N0} objects ({sceneBytes / 1024:N0} KB scene), an unsaved edit, then a terrain file and 3 raises: " +
                     $"the scene not written; the server's busiest pump {serverMax:0.0} ms, a client's {clientMax:0.0} ms; a killed server recovers the scene edit, the raises once");
        }
        finally
        {
            recovered?.Dispose();
            foreach (var c in people.Values) { c.Kernel.Dispose(); c.Dispose(); }
            server.Kernel.Dispose(); server.Dispose();
        }
    }
}
