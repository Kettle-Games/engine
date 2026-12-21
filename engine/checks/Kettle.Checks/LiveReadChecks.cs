using System.Numerics;
using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>LiveBridge's reads by id (LiveRead.cs), what shells use in place of the runtime's objects: what runs, where it
/// is, a component's values (cheaply when they're plain), its fields with the code's defaults, what moves it, and the
/// cameras; the per-frame reads allocate nothing.</summary>
static class LiveReadChecks
{
    [Check("live-read", Order = 21)]
    static void LiveRead()
    {
        string dir = Paths.Scratch("live-read");
        KernelChecks.CopyMeadow(dir);
        using var k = Kernel.Kernel.Open(dir);
        var r = new Runtime { Deterministic = true };
        r.Types.Register(typeof(LiveChecks).Assembly);
        var live = new LiveBridge(k, r);
        live.Start();

        var player = k.Scene.FindPath("Player")!;
        var oak = k.Scene.FindPath("World/Oak")!;
        var walker = player.GetComponent("Walker")!;
        Expect.That(live.Exists(player.Id) && !live.Exists(ObjectId.New()), "what runs is there; an id that isn't, isn't");
        Expect.That(!live.Spawned(player.Id) && live.Name(player.Id) == "Player", "the scene's own object, by its name");

        // where it is: the game's place (the walker has walked), its parent's, its own rotation and scale
        for (int i = 0; i < 30; i++) r.Tick(1 / 60f);
        Expect.That(live.TryWorld(player.Id, out var world) && world.Translation.Z > 0.1f, $"the player walked forward: {world.Translation}");
        Expect.That(live.TryParentWorld(oak.Id, out var parent) && live.TryWorld(k.Scene.FindPath("World")!.Id, out var worldOfWorld) && parent == worldOfWorld, "Oak's parent is World");
        Expect.That(live.TryLocal(oak.Id, out var euler, out var scale) && euler == Vector3.Zero && scale == Vector3.One, "Oak's own rotation and scale");

        // components: by the scene's component id; plain fields as raw floats, any field as a value
        Expect.That(live.HasComponent(player.Id, walker.Id) && live.Has(player.Id, "Walker") && !live.Has(player.Id, "Light"), "the walker is there, no light");
        Expect.That(live.TryRaw(player.Id, walker.Id, "speed", out var raw) && raw.X == 4, $"speed reads raw: {raw}");
        Expect.That(!live.TryRaw(player.Id, walker.Id, "target", out _), "a reference doesn't read raw");
        Expect.That(live.Read(player.Id, walker.Id, "target") is { IsRef: true } t && t.RefId == oak.Id, "a reference reads as a value");
        var fields = new List<(string name, Value code)>();
        Expect.That(live.StartFields(player.Id, walker.Id, fields), "the walker's fields");
        Expect.That(fields.Any(f => f.name == "speed" && f.code is { Kind: ValueKind.Number, AsNumber: 1 }),
            "speed with the code's default (1): " + string.Join(", ", fields.Select(f => $"{f.name}={f.code?.ToJson() ?? "null"}")));
        Expect.That(live.DefaultOf("Walker", "speed") is { AsNumber: 1 }, "the code's default by type");
        Expect.That(live.MovedBy(player.Id) == "Walker" && live.MovedBy(oak.Id) == null, $"the walker moves the player ({live.MovedBy(player.Id)}); nothing moves Oak");

        var typeFields = new List<LiveBridge.TypeField>();
        Expect.That(live.FieldsOf("Walker", typeFields) && typeFields.Select(f => f.Name).SequenceEqual(new[] { "speed", "target" }) && !live.FieldsOf("NoSuchType", typeFields),
            "the walker's card fields, in the code's order; an unknown type has none");

        // a change for this run only
        Expect.That(!live.EditedForNow(player.Id, walker.Id, "speed"), "not changed for now yet");
        Expect.That(k.Run("now Player.Walker.speed 6", Who.Check).Ok, "now Player.Walker.speed 6");
        Expect.That(live.EditedForNow(player.Id, walker.Id, "speed") && live.TryRaw(player.Id, walker.Id, "speed", out raw) && raw.X == 6, "changed for now, and the game has 6");

        var copy = live.CopyWith(player.Id, new[] { ((walker.Id, "speed"), Value.Of(6.0)) });
        Expect.That(copy != null && copy.GetComponent("Walker")!.Get("speed") is { AsNumber: 6 } && player.GetComponent("Walker")!.Get("speed") is not { AsNumber: 6 },
            "a copy with the game's speed; the scene's own object untouched");

        // the cameras
        var cams = new List<ObjectId>();
        live.ObjectsWith("Camera", cams);
        Expect.That(cams.Count == 1 && cams[0] == k.Scene.FindPath("Camera")!.Id, "one camera, the scene's");

        // what the game spawned: a top one under a scene object, its own child, and one at the root
        var scene = live.Active!;
        var arrow = scene.Spawn("Arrow", scene.Find(player.Id));
        var tip = scene.Spawn("Tip", arrow);
        var cloud = scene.Spawn("Cloud");
        var top = new List<ObjectId>();
        live.SpawnedTop(top);
        Expect.That(top.Count == 2 && top.Contains(arrow.id) && top.Contains(cloud.id), $"the top spawned ones: arrow and cloud, not the tip ({top.Count})");
        Expect.That(live.Parent(arrow.id) == player.Id && live.Parent(cloud.id) == ObjectId.None && live.Path(tip.id) == "Player/Arrow/Tip", $"where they hang: {live.Path(tip.id)}");
        var kids = new List<ObjectId>();
        live.SpawnedChildren(arrow.id, kids);
        Expect.That(kids.Count == 1 && kids[0] == tip.id && live.Spawned(tip.id) && live.ActiveSelf(tip.id), "the arrow's spawned child, on");
        live.SpawnedChildren(player.Id, kids);
        Expect.That(kids.Count == 1 && kids[0] == arrow.id, "the player's spawned child (its own children aside)");

        // what an object draws, in its own space (a renderer through ILocalBounds; here a stand-in)
        var crate = scene.Spawn("Crate", typeof(DrawsABox));
        Expect.That(live.TryLocalBounds(crate.id, true, out var centre, out var size) && centre == new Vector3(0, 0.5f, 0) && size == new Vector3(2, 1, 3),
            $"the crate's box: {centre} {size}");
        Expect.That(!live.TryLocalBounds(arrow.id, false, out _, out _), "the arrow draws nothing");
        crate.GetComponent<DrawsABox>()!.enabled = false;
        Expect.That(!live.TryLocalBounds(crate.id, true, out _, out _) && live.TryLocalBounds(crate.id, false, out _, out _), "switched off: only when asked for any");

        // the per-frame reads allocate nothing
        for (int i = 0; i < 50; i++) { live.TryWorld(player.Id, out _); live.TryRaw(player.Id, walker.Id, "speed", out _); live.HasComponent(player.Id, walker.Id); }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            live.TryWorld(player.Id, out _); live.TryParentWorld(oak.Id, out _); live.TryLocal(oak.Id, out _, out _);
            live.TryRaw(player.Id, walker.Id, "speed", out _); live.HasComponent(player.Id, walker.Id); live.Exists(oak.Id);
            live.EditedForNow(player.Id, walker.Id, "speed"); live.MovedBy(player.Id);
            live.SpawnedTop(top); live.SpawnedChildren(arrow.id, kids); live.Parent(tip.id); live.ActiveSelf(tip.id);
            live.TryLocalBounds(crate.id, false, out _, out _);
        }
        Expect.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before, "a thousand rounds of reads allocate nothing");
        Note.Add($"walker fields: {string.Join(", ", fields.Select(f => f.name))}; player at {world.Translation}");
    }
}

/// <summary>Draws nothing, but knows a box around it as a renderer would (live-read).</summary>
sealed class DrawsABox : Behaviour, ILocalBounds
{
    public bool TryLocalBounds(out Bounds local) { local = new Bounds(new Vector3(0, 0.5f, 0), new Vector3(2, 1, 3)); return true; }
}
