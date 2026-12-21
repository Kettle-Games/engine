using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>Goal 9: siblings reordered on both sides merge as both meant. A move on one side is kept, moves of
/// different objects on both sides are both kept (the same either way round), the same move on both is fine, and one
/// object moved to two places keeps ours and is an "(order)" conflict that theirs can settle.</summary>
static class MergeOrderChecks
{
    const string Scene = "scenes/meadow.scene.json";

    static string Text(Kernel.Kernel k) => SceneFormat.Write(k.Workspace.Scene(Scene).Data, k.Workspace.Files.PathOf);

    /// <summary>The scene after these lines, then undone back to where it was.</summary>
    static string Edited(Kernel.Kernel k, params string[] lines)
    {
        string before = Text(k);
        foreach (var l in lines) { var a = k.Run(l, Who.Check); Expect.That(a.Ok, $"`{l}`: {a.Text}"); }
        string after = Text(k);
        while (Text(k) != before) Expect.That(k.Run("undo", Who.Check).Ok, "undo");
        return after;
    }

    static string Roots(string text) { var d = SceneFormat.Read(text, "x"); return string.Join(" ", d.Roots.Select(id => d.Get(id).Name)); }
    static string Under(string text, string path) { var d = SceneFormat.Read(text, "x"); return string.Join(" ", d.FindPath(path).Children.Select(id => d.Get(id).Name)); }

    [Check("scene-merge-order", Order = 18)]
    static void MergeOrder()
    {
        using var k = Kernel.Kernel.Open(KernelChecks.Meadow("scene-merge-order"));
        string b = Text(k);
        Expect.Equal("Sun Camera World Player", Roots(b), "the meadow's roots");

        // moved on one side only: kept (before, ours' order won and theirs' move was lost)
        string o = Edited(k, "set World/Oak.Shape.color #FF0000");
        string t = Edited(k, "reparent Player to root at 0");
        var r = Merge.File(Scene, b, o, t);
        Expect.That(r.Conflicts.Count == 0, "no conflicts: " + string.Join("; ", r.Conflicts));
        Expect.Equal("Player Sun Camera World", Roots(r.Text), "their move is kept");
        Expect.Equal("Player Sun Camera World", Roots(Merge.File(Scene, b, t, o).Text), "and as ours");

        // different objects moved on each side: both moves, and the same order whichever side is ours
        o = Edited(k, "reparent Sun to root at 3");          // Camera World Player Sun
        t = Edited(k, "reparent Player to root at 0");       // Player Sun Camera World
        r = Merge.File(Scene, b, o, t);
        var r2 = Merge.File(Scene, b, t, o);
        Expect.That(r.Conflicts.Count == 0 && r2.Conflicts.Count == 0, "no conflicts: " + string.Join("; ", r.Conflicts.Concat(r2.Conflicts)));
        Expect.Equal("Player Camera World Sun", Roots(r.Text), "the sun last and the player first");
        Expect.Equal(Roots(r.Text), Roots(r2.Text), "the same either way round");

        // a child order and an addition under the same parent, with an edit inside
        o = Edited(k, "reparent World/Oak to World at 0");                                   // World: Oak Ground
        t = Edited(k, "create Bush in World with Shape mesh=sphere", "set World/Ground.Shape.color #00AA00");
        r = Merge.File(Scene, b, o, t);
        Expect.That(r.Conflicts.Count == 0, "no conflicts: " + string.Join("; ", r.Conflicts));
        Expect.Equal("Oak Ground Bush", Under(r.Text, "World"), "our swap, their bush after the ground");

        // the same move on both sides: fine
        o = Edited(k, "reparent Player to root at 0");
        t = Edited(k, "reparent Player to root at 0", "set Sun.Light.intensity 2");
        r = Merge.File(Scene, b, o, t);
        Expect.That(r.Conflicts.Count == 0 && Roots(r.Text) == "Player Sun Camera World", "the same move twice is one move: " + Roots(r.Text));

        // one object moved to two places: ours' place, and a conflict with each side's index
        o = Edited(k, "reparent Player to root at 0");       // Player Sun Camera World
        t = Edited(k, "reparent Player to root at 1");       // Sun Player Camera World
        r = Merge.File(Scene, b, o, t);
        var c = r.Conflicts.SingleOrDefault();
        Expect.That(c != null && c.Property == "(order)" && c.Path == "Player", "one order conflict: " + string.Join("; ", r.Conflicts));
        Expect.Equal("3 0 1", $"{c.Base.ToJson()} {c.Ours.ToJson()} {c.Theirs.ToJson()}", "base, ours and theirs: the player's index each side");
        Expect.Equal("Player Sun Camera World", Roots(r.Text), "the file keeps ours");
        Expect.Equal(c, Conflict.FromValue(Value.ParseJson(c.ToValue().ToJson())), "the conflict round-trips as data");
        // settling with theirs puts it at their index (what Changes.Resolve does for "(order)")
        var merged = SceneFormat.Read(r.Text, Scene);
        SceneDiff.Apply(k, Scene, merged, Who.Check, "merge");
        Expect.That(k.Run($"reparent Player to root at {(int)c.Theirs.AsNumber}", Who.Check).Ok, "theirs");
        Expect.Equal("Sun Player Camera World", Roots(Text(k)), "settled with theirs");
        Note.Add("one-sided moves kept, moves of different objects both kept (the same either way round), a two-way move of one object a conflict with each side's place");
    }
}
