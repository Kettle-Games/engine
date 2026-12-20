using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>Terrain brush strokes in a live session: two people stroke the same terrain's layer at once, then undo
/// their own in the other order. Every copy's terrain file stays the server's, and each undo takes out its own
/// stroke, wherever the other's has moved it; the same for paint layers.</summary>
static class SessionTerrainChecks
{
    const string Terrain = "terrains/field.terrain.json";

    [Check("live-sessions-terrain", Order = 18)]
    static void Strokes()
    {
        using var room = new SessionChecks.Room("session-terrain");
        room.Join("ada", Role.Editor);
        room.Join("bo", Role.Editor);
        room.Ok("ada", $"file create {Terrain} \"{{\\\"kettle\\\": \\\"terrain\\\", \\\"version\\\": 1, \\\"size\\\": [64, 16, 64], \\\"resolution\\\": 65}}\"");
        room.Settle();
        string File(string who) => System.IO.File.ReadAllText(Path.Combine(who == "server" ? room.ServerFolder : room.Folders[who], Terrain));
        void Same(string when)
        {
            room.Settle();
            string truth = File("server");
            foreach (var p in new[] { "ada", "bo" }) Expect.Equal(truth, File(p), $"{when}: {p}'s terrain file is the server's");
        }
        string Strokes(string who) => (who == "server" ? room.Server.Kernel.Run($"terrain strokes {Terrain}", Who.Check) : room.People[who].Run($"terrain strokes {Terrain}", Who.Check)).Text;

        // at once: both before either hears the other
        room.Ok("ada", $"terrain raise {Terrain} at (10, 10) radius 4");
        room.Ok("bo", $"terrain lower {Terrain} at (30, 30) radius 6");
        Same("two strokes at once");
        Expect.That(Strokes("ada").Contains("1 raise") && Strokes("ada").Contains("1 lower"), "both strokes are in: " + Strokes("ada"));
        room.Ok("ada", $"terrain smooth {Terrain} at (12, 12) radius 3");
        Same("a third");

        // undo in the other order: bo's lower first sits between ada's two
        room.Ok("bo", "undo mine");
        Same("bo's undo");
        Expect.That(!Strokes("server").Contains("lower") && Strokes("server").Contains("1 raise") && Strokes("server").Contains("1 smooth"), "bo's undo took his lower: " + Strokes("server"));
        room.Ok("ada", "undo mine");
        room.Ok("ada", "undo mine");
        Same("ada's undos");
        Expect.That(!Strokes("server").Contains("raise") && !Strokes("server").Contains("smooth"), $"ada's undos took hers: {Strokes("server")}; ada heard: {string.Join(" | ", room.People["ada"].Messages)}");
        room.Ok("bo", "redo mine");
        Same("bo's redo");
        Expect.That(Strokes("server").Contains("1 lower"), "bo's redo put his back: " + Strokes("server"));
        // paint layers the same: each undo takes out its own by name
        room.Ok("ada", $"terrain paint-layer {Terrain} \"Moss\" color #3A6A2A");
        room.Ok("bo", $"terrain paint-layer {Terrain} \"Sand\" color #C8B070");
        Same("two paint layers at once");
        room.Ok("ada", "undo mine");
        Same("ada's paint-layer undo");
        Expect.That(!File("server").Contains("\"Moss\"") && File("server").Contains("\"Sand\""), "ada's undo took out her paint layer, not bo's");
        Expect.Equal(0, room.Server.Refused, "nothing refused");
        Note.Add($"{room.Server.Seq} edits: two strokes at once into one layer, undone and redone across each other; every terrain file the server's");
    }
}
