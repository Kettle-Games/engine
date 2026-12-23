using System.Text.Json.Nodes;

namespace Kettle.Checks;

/// <summary>Goal 5: answers an agent can act on. Wrong calls through `kettle mcp` (tools, kernel commands, queries,
/// capture, changes, terrain): each is refused, says why, and names what would work.</summary>
static class McpErrorChecks
{
    /// <summary>A wrong call, and words its answer must have (what would work).</summary>
    record Wrong(string Tool, JsonObject Args, params string[] Says);

    static JsonObject Run(string lines) => new() { ["lines"] = lines };
    static JsonObject Q(string q) => new() { ["query"] = q };

    static Wrong[] Calls() =>
    [
        // tools and their arguments
        new("nope", new JsonObject(), "the tools are run, query"),
        new("run", new JsonObject(), "\"lines\" is required"),
        new("query", new JsonObject(), "\"query\" is required"),
        new("game", new JsonObject { ["action"] = "jump" }, "play, stop, pause, resume, step or advance"),
        new("game", new JsonObject { ["action"] = "advance", ["frames"] = -3 }, "1 to 100000"),
        new("group", new JsonObject { ["action"] = "start" }, "begin or end"),
        new("group", new JsonObject { ["action"] = "end" }, "begin one first"),
        new("undo", new JsonObject { ["steps"] = 0 }, "1 or more"),
        new("undo", new JsonObject { ["steps"] = "two" }, "whole number"),
        new("screenshot", new JsonObject { ["look_at"] = "here" }, "X Y Z [DISTANCE [YAW PITCH]]", "4 0 1"),
        new("screenshot", new JsonObject { ["view_of"] = "nobody" }, "--attach or --join"),
        new("select", new JsonObject { ["objects"] = "World/Nope" }, "did you mean World/Oak"),
        new("objects", new JsonObject { ["under"] = "Wrld" }, "did you mean World"),
        new("objects", new JsonObject { ["with"] = "Lite" }, "did you mean", "Light"),
        new("feed", new JsonObject { ["count"] = "lots" }, "whole number"),
        new("log", new JsonObject { ["level"] = "loud" }, "all, warn or error"),
        new("open", new JsonObject { ["project"] = "/no/such/project" }, "kettle.project.json", "still open"),
        // kernel commands
        new("run", Run("craete Pine"), "did you mean create"),
        new("run", Run("set World/Oak.Transform.localPosition"), "expected a value", "(x, y, z)"),
        new("run", Run("set World/Oak.Transform.localPosition (1, 2, x)"), "doesn't fit a Vector3", "not a number"),
        new("run", Run("set World/Oak.Shape.color #12"), "#RRGGBB"),
        new("run", Run("set World/Oak.Shape.mesh blob"), "plane, cube, sphere, cylinder, capsule, cone"),
        new("run", Run("set World/Oak.Shape.mesh sphre"), "did you mean sphere"),
        new("run", Run("rename World/Oak"), "usage: rename <obj> <name>"),
        new("run", Run("rename World/Nope Tree"), "did you mean World/Oak"),
        new("run", Run("reparent World/Oak World/Oak"), "can't go inside itself"),
        new("run", Run("reparent World/Oak Nowhere"), "children root"),
        new("run", Run("delete"), "usage: delete <obj>"),
        new("run", Run("duplicate World/Oak"), "unknown command \"duplicate\"", "help lists them"),
        new("run", Run("remove World/Oak Light"), "usage: remove <obj>.<Type>"),
        new("run", Run("add World/Oak Transform"), "already has a Transform", "Transform.<field>"),
        new("run", Run("add World/Oak Lite"), "did you mean", "Light"),
        new("run", Run("place nope.prefab.json"), "files lists them"),
        new("run", Run("place prefabs/pine.prefab.json at here"), "(x, y, z)"),
        new("run", Run("open scenes/nope.scene.json"), "scenes/meadow.scene.json"),
        new("run", Run("move World/Oak to 1 2"), "move <obj> to scene"),
        new("run", Run("save nope"), "usage: save"),
        new("run", Run("undo 0"), "usage: undo"),
        new("run", Run("redo"), "nothing to redo"),
        new("run", Run("speed fast"), "above 0", "1 = normal"),
        new("run", Run("speed -1"), "above 0"),
        new("run", Run("frames x"), "1 or more"),
        new("run", Run("look at 1 2"), "look at X Y Z", "4 0 1"),
        new("run", Run("look at here"), "look at X Y Z"),
        new("run", Run("shell nope"), "shells: director, level, start, studio"),
        new("run", Run("file move nope.txt a.txt"), "files lists them"),
        new("run", Run("file delete"), "file delete <path>"),
        new("run", Run("file frob x"), "create, move, rename"),
        new("run", Run("lock World/Nope"), "did you mean World/Oak"),
        new("run", Run("bookmark"), "bookmark <name>"),
        new("run", Run("jump nowhere"), "none yet", "bookmark <name>"),
        new("run", Run("restore World/Oak from nowhere"), "changes restore", "rewind"),
        new("run", Run("rewind World/Oak to yesterday-ish"), "10 minutes ago"),
        new("run", Run("shot"), "shot FILE", "oak.png"),
        new("run", Run("shot ../out.png"), "not a path out of it"),
        // queries
        new("query", Q("get World/Nope"), "did you mean World/Oak"),
        new("query", Q("get World/Oak.Transform.nope"), "its fields: localPosition"),
        new("query", Q("get World/Oak.Nope"), "it has Transform"),
        new("query", Q("children Nope"), "children root"),
        new("query", Q("count Lite"), "did you mean", "Light"),
        new("query", Q("feed many"), "feed [N]"),
        new("query", Q("history x"), "history [N]"),
        new("query", Q("uses nope.png"), "files lists them"),
        new("query", Q("expect get World/Oak.Transform.localPosition == (9, 9, 9)"), "got [3, 0, 2]"),
        new("query", Q("expect nonsense"), "expect <query> == <value>"),
        new("query", Q("live World/Nope"), "did you mean World/Oak"),
        new("query", Q("set World/Oak.Shape.color #FF0000"), "use run to change things"),
        // capture
        new("run", Run("capture"), "capture start", "capture clip"),
        new("run", Run("capture frob"), "capture start", "capture clip"),
        new("run", Run("capture stop"), "no capture is running"),
        new("run", Run("capture clip -5"), "seconds"),
        new("run", Run("capture social round"), "vertical, square or wide"),
        // changes (this copy of Meadow has no git)
        new("run", Run("changes"), "git init", "changes setup"),
        new("run", Run("changes frob"), "save, get, share"),
        new("run", Run("changes resolve World/Oak.Shape.color maybe"), "ours|theirs"),
        new("run", Run("changes pictures sideways"), "since | incoming | conflicts"),
        new("run", Run("changes share"), "git init"),
        // terrain (Meadow has none)
        new("run", Run("terrain frob"), "raise, lower, smooth"),
        new("run", Run("terrain raise"), "usage: terrain <tool>"),
        new("run", Run("terrain raise 1 2"), "terrain <tool> <terrain object", "this scene has no Terrain"),
    ];

    [Check("mcp-errors", Slow = true, Order = 45)]
    static void Errors()
    {
        string dir = Paths.Scratch("mcp-errors");
        KernelChecks.CopyMeadow(dir);
        // the copy has no git of its own; stop git looking above it (a runner's temp folder can be inside a repository)
        var env = new Dictionary<string, string> { ["GIT_CEILING_DIRECTORIES"] = Path.GetDirectoryName(Path.GetFullPath(dir)) };
        using var server = new McpChecks.Server(env, MeadowChecks.EditorPath(), "--project", dir, "--size", "320x180");
        server.Send("initialize", new JsonObject { ["protocolVersion"] = "2025-06-18", ["capabilities"] = new JsonObject(), ["clientInfo"] = new JsonObject { ["name"] = "check", ["version"] = "1" } });
        var report = new System.Text.StringBuilder();
        var bad = new List<string>();
        foreach (var w in Calls())
        {
            JsonObject r;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try { r = server.Send("tools/call", new JsonObject { ["name"] = w.Tool, ["arguments"] = w.Args.DeepClone() }, seconds: 60); }
            catch (CheckFailed e) when (e.Message.Contains("isn't the protocol"))
            {
                File.WriteAllText(Path.Combine(dir, "answers.md"), report.ToString());
                throw new CheckFailed($"{w.Tool} {w.Args.ToJsonString()}: {e.Message}");
            }
            catch (CheckFailed e)
            {
                // no answer (or the server ended): what follows can't be read, so stop here with what it said
                File.WriteAllText(Path.Combine(dir, "answers.md"), report.ToString());
                string errs = server.Errors;
                throw new CheckFailed($"{w.Tool} {w.Args.ToJsonString()} after {clock.Elapsed.TotalSeconds:0.0} s: {e.Message}\nthe server's stderr ended: {errs[Math.Max(0, errs.Length - 1500)..]}");
            }
            catch (IOException e)
            {
                File.WriteAllText(Path.Combine(dir, "answers.md"), report.ToString());
                throw new CheckFailed($"the server ended at {w.Tool} {w.Args.ToJsonString()} ({e.Message}):\n" + string.Join("\n", server.Errors.Split('\n').TakeLast(25)));
            }
            string text = McpChecks.TextOf(r);
            bool refused = McpChecks.Refused(r);
            report.Append($"## {w.Tool} {w.Args.ToJsonString()} ({clock.ElapsedMilliseconds} ms)\n{(refused ? "REFUSED" : "OK")}\n{text}\n\n");
            if (clock.Elapsed.TotalSeconds > 10) bad.Add($"{w.Tool} {w.Args.ToJsonString()}: {clock.Elapsed.TotalSeconds:0} s to answer");
            if (!refused) bad.Add($"{w.Tool} {w.Args.ToJsonString()}: not refused: {text}");
            foreach (var s in w.Says) if (!text.Contains(s)) bad.Add($"{w.Tool} {w.Args.ToJsonString()}: doesn't say \"{s}\": {text}");
        }
        File.WriteAllText(Path.Combine(dir, "answers.md"), report.ToString());
        server.Close();
        Expect.That(bad.Count == 0, $"{bad.Count} answers an agent can't act on (all in {Path.Combine(dir, "answers.md")}):\n" + string.Join("\n", bad));
        Note.Add($"{Calls().Length} wrong calls through kettle mcp: each refused, saying why and what would work");
    }
}
