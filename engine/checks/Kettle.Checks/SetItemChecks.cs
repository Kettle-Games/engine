using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary><c>set Obj.Type.field[N][.member] value</c>: one item of a long list (Bards' 17,736 scatter trees) set
/// without sending the list; one undo; the log line carries the item alone; the delta is the field's.</summary>
static class SetItemChecks
{
    static string Run(Kernel.Kernel k, string line, Who who = Who.Check)
    {
        var a = k.Run(line, who);
        Expect.That(a.Ok, $"`{line}` was refused: {a.Text}");
        return a.Text;
    }

    [Check("set-item", Order = 28)]
    static void SetItemCheck()
    {
        string dir = Paths.Scratch("set-item");
        KernelChecks.CopyMeadow(dir);
        using var k = Kernel.Kernel.Open(dir);
        Run(k, "set World/Oak.Shape.instances [{\"kind\": 0, \"position\": [1, 2, 3], \"scale\": 1}, {\"kind\": 1, \"position\": [4, 5, 6], \"scale\": 2}]");
        string Get() => Run(k, "get World/Oak.Shape.instances").Replace(" ", "");

        Run(k, "set World/Oak.Shape.instances[1].position (7, 8, 9)", Who.Mouse);
        Expect.Equal("[{\"kind\":0,\"position\":[1,2,3],\"scale\":1},{\"kind\":1,\"position\":[7,8,9],\"scale\":2}]", Get(), "one member of one item");
        var last = k.History.Timeline[^1];
        Expect.That(last.Deltas.Count == 1 && last.Deltas[0].Kind == DeltaKind.FieldSet && last.Deltas[0].Field == "instances" && last.Deltas[0].New.Count == 2,
            "the delta is the field's: the live game and History see an ordinary field change");
        string logged = new SetItem(k.ActiveScene, ObjectId.Parse("4661720000000001"), ObjectId.Parse("4661720000000002"), "instances", 1, "position", Value.ParseJson("[7, 8, 9]")).ToValue().ToJson();
        Expect.That(logged.Length < 300 && !logged.Contains("scale"), "its log form carries the item, not the list: " + logged);
        var back = Command.FromValue(Value.ParseJson(logged));
        Expect.That(back is SetItem { Item: 1, Member: "position" }, "and reads back as the same command");

        Run(k, "set World/Oak.Shape.instances[0] {\"kind\": 2, \"position\": [0, 0, 0], \"scale\": 3}", Who.Mouse);
        Expect.That(Get().StartsWith("[{\"kind\":2,"), "a whole item: " + Get());
        Run(k, "undo", Who.Mouse);
        Run(k, "undo", Who.Mouse);
        Expect.Equal("[{\"kind\":0,\"position\":[1,2,3],\"scale\":1},{\"kind\":1,\"position\":[4,5,6],\"scale\":2}]", Get(), "each is one undo");
        Run(k, "redo", Who.Mouse);
        Expect.That(Get().Contains("[7,8,9]"), "redo puts the item back");

        Expect.That(!k.Run("set World/Oak.Shape.instances[5].position (1, 1, 1)", Who.Check).Ok, "an item that isn't there is refused");
        Expect.That(!k.Run("set World/Oak.Shape.instances[0].nope 1", Who.Check).Ok, "a member that isn't there is refused");
        Expect.That(!k.Run("set World/Oak.Shape.mesh[0] 1", Who.Check).Ok, "a field that isn't a list is refused");
        Note.Add("set field[N].member: one item of a long list, one undo, a small log line, the field's delta");
    }
}
