using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>A4 / goal 6: a component whose script doesn't compile (no type at all), and a field a script no longer has,
/// keep their saved fields through every write: edits elsewhere, a save, play-mode edits kept, keep, reset, remove and
/// undo, reopening the project.</summary>
static class MissingScriptChecks
{
    const string Scene = "scenes/meadow.scene.json";
    const string GhostId = "4d65616431000070";

    static void Ok(Kernel.Kernel k, string line)
    {
        var a = k.Run(line, Who.Check);
        Expect.That(a.Ok, $"`{line}` was refused: {a.Text}");
    }

    /// <summary>The saved Player's Ghost component and Walker's dropped field, as text, from the file.</summary>
    static (string ghost, string stride) Saved(string dir)
    {
        var scene = Value.ParseJson(File.ReadAllText(Path.Combine(dir, Scene)));
        var player = scene.Get("objects").Items.Single(o => o.Get("name")?.AsString == "Player");
        var comps = player.Get("components").Items;
        string ghost = comps.SingleOrDefault(c => c.Get("$type")?.AsString == "Ghost")?.ToJson();
        string stride = comps.Single(c => c.Get("$type")?.AsString == "Walker").Get("stride")?.ToJson();
        return (ghost, stride);
    }

    [Check("missing-script-write", Order = 27)]
    static void MissingScriptWrite()
    {
        string dir = Paths.Scratch("missing-script-write");
        KernelChecks.CopyMeadow(dir);
        string file = Path.Combine(dir, Scene);
        string text = File.ReadAllText(file);
        // Ghost: no such type anywhere; Walker's "stride": a field its type doesn't have (renamed, say)
        const string ghost = "{\"$type\": \"Ghost\", \"$id\": \"" + GhostId + "\", \"lives\": 5, \"tag\": \"boo\", \"path\": [1, 2, 3], "
                           + "\"friend\": {\"$ref\": \"4d65616430000005\", \"path\": \"World/Oak\"}, \"inner\": {\"a\": 1, \"b\": [true, null]}}";
        text = text.Replace("        \"speed\": 4,\n", "        \"speed\": 4,\n        \"stride\": 7,\n")
                   .Replace("\"target\": {\"$ref\": \"4d65616430000005\", \"path\": \"World/Oak\"}}\n    ]}",
                            "\"target\": {\"$ref\": \"4d65616430000005\", \"path\": \"World/Oak\"}},\n      " + ghost + "\n    ]}");
        File.WriteAllText(file, text);
        var (ghost0, stride0) = Saved(dir);
        Expect.That(ghost0 != null && stride0 == "7", "the copy has Ghost and Walker.stride to start with");

        void Same(string when)
        {
            var (g, s) = Saved(dir);
            Expect.Equal(ghost0, g, "Ghost's fields after " + when);
            Expect.Equal(stride0, s, "Walker.stride after " + when);
        }

        using (var k = Kernel.Kernel.Open(dir))
        {
            var r = new Runtime { Deterministic = true, Editing = true };
            r.Types.Register(typeof(LiveChecks).Assembly);   // Walker compiles; Ghost doesn't exist
            r.ReadFile = path => File.Exists(Path.Combine(dir, path)) ? File.ReadAllBytes(Path.Combine(dir, path)) : null;
            var bridge = new LiveBridge(k, r);
            var live = bridge.Start();
            var player = live.Find("Player");
            Expect.That(player.components.OfType<DataComponent>().SingleOrDefault(c => c.typeName == "Ghost") is { } d && d.Get("lives")?.AsNumber == 5,
                        "Ghost runs as data, its fields with it");

            // edits elsewhere, on the object and on Walker itself, then a save
            Ok(k, "set Player.Transform.localPosition (1, 0, 0)");
            Ok(k, "set Player.Walker.speed 6");
            Ok(k, "set World/Oak.Transform.localPosition (3, 0, 3)");
            Ok(k, "save");
            Same("edits and a save");

            // play-mode edits on the object, kept, then the whole object kept
            Ok(k, "now Player.Walker.speed 9");
            Ok(k, "now Player.Transform.localPosition (2, 0, 0)");
            Ok(k, "keep Player.Walker.speed");
            Ok(k, "keep Player");
            Ok(k, "save");
            Same("keep");
            Expect.Equal(9f, (float)k.Scene.FindPath("Player").GetComponent("Walker").Get("speed").AsNumber, "the kept speed");

            // the running object rebuilt and the scene restarted from saved data, then a save
            bridge.ResetObject(k.ActiveScene, player.id, Who.Check);
            bridge.RestartScene(k.ActiveScene, Who.Check);
            Ok(k, "save");
            Same("reset and restart");

            // Ghost's own fields: one changed, the rest as they were; the old value back by undo
            Ok(k, "set Player.Ghost.lives 6");
            Ok(k, "save");
            Expect.That(Saved(dir).ghost == ghost0.Replace("\"lives\": 5", "\"lives\": 6"), "one Ghost field changed, the rest kept: " + Saved(dir).ghost);
            Ok(k, "undo");
            Ok(k, "save");
            Same("a Ghost field set and undone");

            // removed and back by undo, at the same place, with every field
            Ok(k, "remove Player.Ghost");
            Ok(k, "save");
            Expect.That(Saved(dir).ghost == null, "removed");
            Ok(k, "undo");
            Ok(k, "save");
            Same("remove and undo");

            Ok(k, "stop");
            Ok(k, "save");
            Same("stop");
        }

        // read back and written again: the same text
        using (var k = Kernel.Kernel.Open(dir))
        {
            string before = File.ReadAllText(file);
            Expect.Equal(before, SceneFormat.Write(k.Scene), "the scene writes back as it reads");
            Ok(k, "set World/Oak.Transform.localPosition (3, 0, 4)");
            Ok(k, "save");
            Same("reopening the project");
        }
    }
}
