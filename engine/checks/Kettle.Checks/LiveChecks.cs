using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Kettle.Kernel;

namespace Kettle.Checks;

// ---- behaviours the checks use (a game's scripts would look like these) ----

public sealed class Walker : Behaviour
{
    public float speed = 1;
    public Entity target;
    [LiveOnly] public int fieldChanges;
    protected override void Update() => transform.position += new Vector3(0, 0, speed * Time.deltaTime);
    protected override void OnFieldChanged(string field) => fieldChanges++;
}

public sealed class Spinner : Behaviour
{
    public float degreesPerSecond = 90;
    protected override void Update() => transform.rotation = Quaternion.Normalize(transform.rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitY, degreesPerSecond * Time.deltaTime * MathF.PI / 180));
    protected override void FixedUpdate() => transform.position += new Vector3(scene.random.Range(-0.01f, 0.01f), 0, 0);
}

/// <summary>Writes every phase it gets into a shared journal.</summary>
public class Journal : Behaviour
{
    public static readonly List<string> Lines = new();
    public string label = "j";
    [StartupOnly] public float size = 1;
    [LiveOnly] public int awakes;
    void Say(string phase) => Lines.Add(label + ":" + phase);
    protected override void Awake() { awakes++; Say("Awake"); }
    protected override void OnEnable() => Say("OnEnable");
    protected override void Start() => Say("Start");
    protected override void FixedUpdate() => Say("FixedUpdate");
    protected override void Update() => Say("Update");
    protected override void LateUpdate() => Say("LateUpdate");
    protected override void OnDisable() => Say("OnDisable");
    protected override void OnDestroy() => Say("OnDestroy");
    protected override void OnFieldChanged(string field) => Say("OnFieldChanged " + field);
}

[Order(-10)]
public sealed class EarlyJournal : Journal { }

public sealed class Thrower : Behaviour
{
    public int updates;
    protected override void Update() { updates++; if (updates == 3) throw new InvalidOperationException("boom"); }
}

public sealed class Spawner : Behaviour
{
    protected override void Start() { var e = scene.Spawn("Spark", entity); e.AddComponent<Walker>().speed = 5; }
}

public sealed class CheckGame : Game
{
    public static int Boots;
    public static int Score;   // game state in a static: the restart check warns about it
    public override void Boot() => Boots++;
}

static class LiveChecks
{
    const string MeadowScene = "scenes/meadow.scene.json";

    static (Kernel.Kernel k, LiveBridge live, string dir) Open(string name)
    {
        string dir = Paths.Scratch(name);
        KernelChecks.CopyMeadow(dir);
        var k = Kernel.Kernel.Open(dir);
        var r = new Runtime { Deterministic = true };
        r.Types.Register(typeof(LiveChecks).Assembly);
        var live = new LiveBridge(k, r);
        live.Start();
        return (k, live, dir);
    }

    static string Ok(Kernel.Kernel k, string line)
    {
        var a = k.Run(line, Who.Check);
        Expect.That(a.Ok, $"`{line}` was refused: {a.Text}");
        return a.Text;
    }

    static Vector3 V(string json) { Expect.That(Value.ParseJson(json).TryVector3(out var v), json + " isn't a vector"); return v; }
    static bool Near(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 1e-3f;

    /// <summary>A view reading a running field many times a second (the inspector at 4 Hz): FieldBinding.TryRead gives
    /// the field as its own type, no Value made and nothing boxed.</summary>
    [Check("field-typed-read", Order = 20)]
    static void FieldTypedRead()
    {
        var (k, live, _) = Open("field-typed-read");
        using var __ = k;
        var walker = live.Active.Find("Player").GetComponent<Walker>();
        var speed = walker.componentType.Field("speed");
        var target = walker.componentType.Field("target");
        Expect.That(speed.TryRead(walker, out float s) && s == walker.speed, "a float reads as itself");
        Expect.That(target.TryRead(walker, out Entity e) && e == walker.target, "a reference reads as itself");
        Expect.That(!speed.TryRead(walker, out int _), "as another type: false");
        walker.speed = 7.5f;
        Expect.That(speed.TryRead(walker, out s) && s == 7.5f, "and follows the live field");
        float sum = 0;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) if (speed.TryRead(walker, out s)) sum += s;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Expect.Equal(0L, bytes, "1000 reads allocate nothing");
        Note.Add($"1000 reads, {bytes} B (Get made a Value each time)");
    }

    [Check("live-and-saved", Order = 20)]
    static void LiveAndSaved()
    {
        var (k, live, dir) = Open("live-and-saved");
        using var _ = k;
        string file = File.ReadAllText(Path.Combine(dir, MeadowScene));
        var player = live.Active.Find("Player");
        Expect.That(player.GetComponent<Walker>() != null, "Walker built from the saved Player");
        Expect.Equal("World/Oak", player.GetComponent<Walker>().target?.path, "a saved reference resolves to the live object");

        // a script's movement is live only
        live.Runtime.Step(60);
        var moved = V(Ok(k, "live Player.Transform.localPosition"));
        Expect.That(Near(moved, new Vector3(0, 0, 4)), $"walked 4 m in a second at speed 4, got {moved}");
        Expect.Equal("[0, 0, 0]", Ok(k, "get Player.Transform.localPosition"), "saved position untouched");
        Expect.That(Ok(k, "diff Player").Contains("Player.Transform.localPosition"), "diff shows the walk");
        Ok(k, "save");
        Expect.Equal(file, File.ReadAllText(Path.Combine(dir, MeadowScene)), "save writes no live state");

        // a command's change is saved, and live follows at once
        Ok(k, "set Player.Transform.localPosition (5, 0, 5)");
        Expect.Equal("[5, 0, 5]", Ok(k, "live Player.Transform.localPosition"), "live follows a command");
        Ok(k, "set Player.Walker.speed 8");
        Expect.Equal(1, player.GetComponent<Walker>().fieldChanges, "OnFieldChanged ran");
        live.Runtime.Step(30);
        Expect.That(Near(V(Ok(k, "live Player.Transform.localPosition")), new Vector3(5, 0, 9)), "walks at the new speed");
        Ok(k, "undo");
        Expect.Equal("4", Ok(k, "live Player.Walker.speed"), "undo goes live too");
        Ok(k, "save");
        Expect.That(File.ReadAllText(Path.Combine(dir, MeadowScene)).Contains("\"localPosition\": [5, 0, 5]"), "the command's change is saved");

        // structure follows: create, add, rename, reparent, remove, delete
        Ok(k, "create Pine in World with Spinner degreesPerSecond=45");
        Expect.Equal("45", Ok(k, "live World/Pine.Spinner.degreesPerSecond"), "created live with its fields");
        Ok(k, "add World/Pine Journal label=pine");
        Expect.That(Journal.Lines.Contains("pine:Awake") && Journal.Lines.Contains("pine:OnEnable"), "added component woke");
        Ok(k, "rename World/Pine Fir");
        Ok(k, "reparent World/Fir root");
        Expect.Equal("Fir", live.Active.Find("Fir")?.name, "renamed and moved live");
        Journal.Lines.Clear();
        Ok(k, "active Fir off");
        Expect.That(!live.Active.Find("Fir").activeSelf && Journal.Lines.Contains("pine:OnDisable"), "switched off live");
        Ok(k, "undo");
        Expect.That(live.Active.Find("Fir").activeSelf && Journal.Lines.Contains("pine:OnEnable"), "and back on with undo");
        Ok(k, "remove Fir.Journal");
        Expect.That(Journal.Lines.Contains("pine:OnDestroy"), "removed component destroyed");
        Ok(k, "delete Fir");
        Expect.That(live.Active.Find("Fir") == null, "deleted live");
        Ok(k, "undo");
        Expect.That(live.Active.Find("Fir") != null, "undo of a delete brings it back live");

        // unknown component types still read and write
        Ok(k, "set World/Oak.Shape.color #102030");
        Expect.Equal("\"#102030\"", Ok(k, "live World/Oak.Shape.color"), "a component whose type isn't loaded keeps its fields live");

        // a script's spawned object is never saved
        Ok(k, "add Camera Spawner");
        live.Runtime.Step(1);
        Expect.That(Ok(k, "live Camera/Spark").Contains("\"spawned\": true"), "spawned object is live");
        Ok(k, "save");
        Expect.That(!File.ReadAllText(Path.Combine(dir, MeadowScene)).Contains("Spark"), "spawned object not saved");
        Expect.That(Ok(k, "diff").Contains("Camera/Spark (object)"), "diff lists the spawned object");
        Note.Add("walk stays live; commands are saved and live follows; spawned objects never saved");
    }

    [Check("phases", Order = 21, Errors = ["threw in Update: InvalidOperationException: boom"])]
    static void Phases()
    {
        Journal.Lines.Clear();
        var r = new Runtime { Deterministic = true, FrameStep = 1f / 50f };
        r.Types.Register(typeof(LiveChecks).Assembly);
        var data = new SceneData { Name = "phases" };
        ObjectData Obj(string name, params (string type, string label)[] comps)
        {
            var o = new ObjectData { Id = ObjectId.New(), Name = name };
            foreach (var (t, l) in comps) { var c = new ComponentData { Id = ObjectId.New(), Type = t }; if (l != null) c.Set("label", Value.Of(l)); o.Components.Add(c); }
            data.Insert(o, -1);
            return o;
        }
        Obj("A", ("Journal", "a"));
        Obj("B", ("EarlyJournal", "b"));
        Obj("C", ("Thrower", null), ("Journal", "c"));
        var s = r.Load(data, "phases");
        Expect.Equal("a:Awake b:Awake c:Awake a:OnEnable b:OnEnable c:OnEnable", string.Join(" ", Journal.Lines), "Awake for all, then OnEnable for all");
        Journal.Lines.Clear();
        r.Step(1);
        Expect.Equal("b:Start a:Start c:Start b:FixedUpdate a:FixedUpdate c:FixedUpdate b:Update a:Update c:Update b:LateUpdate a:LateUpdate c:LateUpdate",
            string.Join(" ", Journal.Lines), "first frame: Start, FixedUpdate, Update, LateUpdate; [Order(-10)] first, then scene order");
        r.Step(5);
        var thrower = s.Find("C").GetComponent<Thrower>();
        Expect.Equal(3, thrower.updates, "a behaviour that throws stops");
        Expect.Equal(1, r.Problems.Count(p => p.Contains("boom")), "reported once");
        Expect.That(Journal.Lines.Count(l => l == "c:Update") == 6, "its neighbour on the same object keeps running");
        Journal.Lines.Clear();
        var a = s.Find("A").GetComponent<Journal>();
        a.enabled = false;
        r.Step(1);
        a.enabled = true;
        s.Destroy(s.Find("B"));
        Expect.That(Journal.Lines[0] == "a:OnDisable" && !Journal.Lines.Contains("a:Update"), "disable runs OnDisable and stops phases");
        Expect.That(Journal.Lines.Contains("a:OnEnable") && Journal.Lines.Contains("b:OnDisable") && Journal.Lines.Contains("b:OnDestroy"), "enable and destroy");
        // phases a type doesn't override aren't called; inherited and base-calling ones are
        Obj("D", ("InheritsPhase", null), ("CallsBasePhase", null));
        var s2 = r.Load(data, "phases 2");
        r.Step(3);
        Expect.Equal(3, s2.Find("D").GetComponent<InheritsPhase>().lates, "a LateUpdate inherited from a base script runs");
        Expect.Equal(3, s2.Find("D").GetComponent<CallsBasePhase>().updates, "an Update that calls base.Update() runs");
        Note.Add("Unity's phase order; [Order]; a thrower is switched off once; phases a type lacks are skipped");
    }

    [Check("playback", Order = 22)]
    static void Playback()
    {
        var (k, live, dir) = Open("playback");
        using var _ = k;
        var r = live.Runtime;
        Ok(k, "pause");
        long f = r.Frame;
        r.Tick(0.1); r.Tick(0.1);
        Expect.Equal(f, r.Frame, "paused: frames don't run");
        Ok(k, "step 3");
        Expect.Equal(f + 3, r.Frame, "step runs frames while paused");
        Ok(k, "resume");
        Ok(k, "speed 0.25");
        var p0 = V(Ok(k, "live Player.Transform.localPosition"));
        for (int i = 0; i < 60; i++) r.Tick(1 / 60.0);
        var p1 = V(Ok(k, "live Player.Transform.localPosition"));
        Expect.That(MathF.Abs(p1.Z - p0.Z - 1f) < 1e-3f, $"quarter speed: 1 m in a second, got {p1.Z - p0.Z}");
        Ok(k, "speed 1");

        // reset a field, an object, the scene
        Ok(k, "reset Player.Transform.localPosition");
        Expect.Equal("[0, 0, 0]", Ok(k, "live Player.Transform.localPosition"), "field back to saved");
        Ok(k, "add Camera Journal label=cam");
        r.Step(10);
        var cam = live.Active.Find("Camera");
        Ok(k, "reset Camera");
        Expect.That(live.Active.Find("Camera") != cam, "object rebuilt");
        Expect.Equal(1, live.Active.Find("Camera").GetComponent<Journal>().awakes, "rebuilt with Awake");
        r.Step(10);
        Ok(k, "restart scene");
        Expect.Equal("live matches saved", Ok(k, "diff"), "restart scene: live equals saved");

        // startup-only fields say so
        string note = Ok(k, "set Camera.Journal.size 3");
        Expect.That(note.Contains("only read at startup"), "startup-only field noted: " + note);

        // restart game: Boot again, statics warned about
        r.Boot(new CheckGame());
        r.WatchStatics(typeof(CheckGame).Assembly);
        int boots = CheckGame.Boots;
        CheckGame.Score = 99;
        Ok(k, "restart game");
        Expect.Equal(boots + 1, CheckGame.Boots, "Boot ran again");
        Expect.That(r.Problems.Any(p => p.Contains("CheckGame.Score")), "a static the game changed is warned about");
        CheckGame.Score = 0;

        // bookmarks: the live moment comes back, with saved edits made since applied
        r.Step(30);
        var atMark = Ok(k, "live Player.Transform.localPosition");
        Ok(k, "bookmark boss");
        r.Step(30);
        Ok(k, "set World/Oak.Shape.color #FF0000");
        Ok(k, "create Rock with Spinner");
        Ok(k, "jump boss");
        Expect.Equal(atMark, Ok(k, "live Player.Transform.localPosition"), "live position as at the bookmark");
        Expect.Equal("\"#FF0000\"", Ok(k, "live World/Oak.Shape.color"), "edit since the bookmark applied");
        Expect.That(live.Active.Find("Rock") != null, "object created since the bookmark is live");
        Expect.That(k.History.UndoStack.All(e => e.Kind == EntryKind.Do), "playback never enters the undo timeline");
        Expect.That(k.Feed.Recent.Count(e => e.Kind == EntryKind.Playback) >= 11, "playback is in the feed");
        Note.Add("pause, step, speed, reset field/object/scene, restart game, bookmark/jump");
    }

    [Check("active-objects", Order = 22)]
    static void ActiveObjects()
    {
        // Unity's meanings: a switched-off object's behaviours get no Awake until it's first switched on; switching a
        // parent off disables the children's behaviours; switching back on gives OnEnable, not a second Awake
        Journal.Lines.Clear();
        var r = new Runtime { Deterministic = true, FrameStep = 1f / 50f };
        r.Types.Register(typeof(LiveChecks).Assembly);
        var data = new SceneData { Name = "active" };
        var parent = new ObjectData { Id = ObjectId.New(), Name = "Parent" };
        var child = new ObjectData { Id = ObjectId.New(), Name = "Child", Parent = parent.Id };
        var off = new ObjectData { Id = ObjectId.New(), Name = "Off" };
        off.Active = false;
        foreach (var (o, label) in new[] { (parent, "p"), (child, "c"), (off, "o") })
        {
            var c = new ComponentData { Id = ObjectId.New(), Type = "Journal" };
            c.Set("label", Value.Of(label));
            o.Components.Add(c);
            data.Insert(o, -1);
        }
        // "active": false is saved on the object and read back
        string json = SceneFormat.Write(data);
        Expect.That(json.Contains("\"active\": false"), "saved as \"active\": false");
        data = SceneFormat.Read(json, "active");
        Expect.That(!data.Objects.First(o => o.Name == "Off").Active && data.Objects.First(o => o.Name == "Parent").Active, "read back");

        var s = r.Load(data, "active");
        Expect.Equal("p:Awake c:Awake p:OnEnable c:OnEnable", string.Join(" ", Journal.Lines), "the switched-off object isn't woken");
        var offE = s.Find("Off");
        Expect.That(!offE.activeSelf && !offE.GetComponent<Journal>().isActiveAndEnabled, "off and not active");
        r.Step(1);
        Expect.That(!Journal.Lines.Any(l => l.StartsWith("o:")), "it gets no phases while off");

        Journal.Lines.Clear();
        offE.SetActive(true);
        r.Step(1);
        Expect.Equal("o:Awake o:OnEnable o:Start o:FixedUpdate", string.Join(" ", Journal.Lines.Where(l => l.StartsWith("o:")).Take(4)), "switched on: Awake, OnEnable, then Start and the frame");

        Journal.Lines.Clear();
        var p = s.Find("Parent");
        p.SetActive(false);
        Expect.Equal("p:OnDisable c:OnDisable", string.Join(" ", Journal.Lines), "a parent switched off disables its children");
        var childE = s.Find("Parent/Child");
        Expect.That(childE.activeSelf && !childE.activeInHierarchy, "the child is still on itself, but not in the hierarchy");
        Journal.Lines.Clear();
        r.Step(1);
        Expect.That(!Journal.Lines.Any(l => l.StartsWith("p:") || l.StartsWith("c:")), "no phases under a switched-off parent");
        p.SetActive(true);
        Expect.Equal("p:OnEnable c:OnEnable", string.Join(" ", Journal.Lines.Where(l => !l.StartsWith("o:"))), "switched back on: OnEnable, no second Awake");

        // moving an object under a switched-off parent switches it off in the hierarchy
        Journal.Lines.Clear();
        offE.SetActive(false);
        childE.transform.SetParent(offE.transform);
        Expect.That(!childE.activeInHierarchy && Journal.Lines.Contains("c:OnDisable"), "reparented under an off object");
        Note.Add("switched-off objects: saved, no Awake until on, OnEnable/OnDisable down the hierarchy, as in Unity");
    }

    [Check("transform-spaces", Order = 22)]
    static void TransformSpaces()
    {
        // Unity's meanings: local* relative to the parent (and saved); position/rotation/lossyScale in world space
        var r = new Runtime();
        var data = SceneFormat.Read(File.ReadAllText(Paths.Of("games/Meadow/" + MeadowScene)), "meadow");
        var s = r.Load(data, "meadow");
        var world = s.Find("World").transform;
        var oak = s.Find("World/Oak").transform;
        world.localPosition = new Vector3(10, 0, 0);
        world.localRotation = Euler.ToQuaternion(new Vector3(0, 90, 0));
        world.localScale = new Vector3(2, 2, 2);
        Expect.That(Near(oak.localPosition, new Vector3(3, 0, 2)), "local position unchanged by the parent");
        // (3, 0, 2) scaled by 2 → (6, 0, 4), turned 90° about Y → (4, 0, -6), moved by (10, 0, 0) → (14, 0, -6)
        Expect.That(Near(oak.position, new Vector3(14, 0, -6)), $"world position {oak.position}");
        Expect.That(Near(oak.eulerAngles, new Vector3(0, 90, 0)), $"world rotation {oak.eulerAngles}");
        Expect.That(Near(oak.lossyScale, new Vector3(2, 2, 2)), $"lossy scale {oak.lossyScale}");
        oak.position = new Vector3(10, 0, 0);
        Expect.That(Near(oak.localPosition, Vector3.Zero), $"setting the world position sets the local one: {oak.localPosition}");
        oak.rotation = Quaternion.Identity;
        Expect.That(Near(oak.localEulerAngles, new Vector3(0, -90, 0)), $"setting the world rotation: local {oak.localEulerAngles}");
        Expect.That(Near(oak.forward, Vector3.UnitZ), "forward follows the world rotation");
        Expect.That(s.Find("Player").transform.position == s.Find("Player").transform.localPosition, "a root's world and local agree");
        Note.Add("local and world spaces as in Unity");
    }

    [Check("deterministic", Order = 23)]
    static void Deterministic()
    {
        string Run(double[] realSteps)
        {
            var r = new Runtime { Deterministic = true };
            r.Types.Register(typeof(LiveChecks).Assembly);
            var data = SceneFormat.Load(Paths.Of("games/Meadow/" + MeadowScene));
            data.FindPath("World/Oak").Components.Add(new ComponentData { Id = new ObjectId(0x5350494e4e4552), Type = "Spinner" });
            var s = r.Load(data, MeadowScene);
            foreach (var d in realSteps) r.Tick(d);
            return SceneFormat.Write(s.Dump());
        }
        var rng = new Random(7);
        var a = Run(Enumerable.Repeat(1 / 60.0, 300).ToArray());
        var b = Run(Enumerable.Range(0, 300).Select(_ => rng.NextDouble() * 0.05).ToArray());
        Expect.Equal(a, b, "same frames, same state, whatever the real clock did");
        Note.Add("300 frames identical under two different real clocks");
    }

    [Check("sectioned-loading", Order = 24)]
    static void Sectioned()
    {
        var data = new SceneData { Name = "big" };
        var rng = new Random(1);
        for (int i = 0; i < 3000; i++)
        {
            var o = new ObjectData { Id = ObjectId.New(), Name = "o" + i, Parent = i >= 10 ? data.Roots[rng.Next(10)] : ObjectId.None };
            var t = new ComponentData { Id = ObjectId.New(), Type = "Transform" };
            t.Set("localPosition", Value.Vector(i, 0, 0));
            o.Components.Add(t);
            var tag = new ComponentData { Id = ObjectId.New(), Type = "Tag" };   // a type the runtime doesn't know: kept as data
            tag.Set("n", Value.Of(i));
            o.Components.Add(tag);
            o.Components.Add(new ComponentData { Id = ObjectId.New(), Type = "Walker" });
            data.Insert(o, -1);
        }
        string text = SceneFormat.Write(data);
        var r = new Runtime { Deterministic = true };
        r.Types.Register(typeof(LiveChecks).Assembly);
        var load = r.LoadInSections("big", () => SceneFormat.Read(text, "big"), perFrame: 500);
        int frames = 0;
        var clock = Stopwatch.StartNew();
        while (!load.Done && clock.Elapsed.TotalSeconds < 20) { r.Tick(1 / 60.0); frames++; Thread.Sleep(1); }
        Expect.That(load.Done && load.Error == null, "loaded: " + load.Error);
        Expect.That(load.Sections >= 6, $"built in sections ({load.Sections})");
        Expect.That(frames >= 6, $"the game kept running while it loaded ({frames} frames)");
        var sr = new Runtime { Deterministic = true };
        sr.Types.Register(typeof(LiveChecks).Assembly);
        var sync = sr.Load(SceneFormat.Read(text, "big"), "big2");
        sr.Step(frames: 2);  // the sectioned scene ran the frame it joined in, and one more
        r.Step(frames: 1);
        Expect.Equal(SceneFormat.Write(sync.Dump()), SceneFormat.Write(load.Scene.Dump()), "same scene as a direct load");
        Note.Add($"3000 objects in {load.Sections} sections over {frames} frames");
    }

    static (Runtime r, LiveScene s) Busy(int n)
    {
        var r = new Runtime { Deterministic = true };
        r.Types.Register(typeof(LiveChecks).Assembly);
        var data = new SceneData { Name = "busy" };
        for (int i = 0; i < n; i++)
        {
            var o = new ObjectData { Id = ObjectId.New(), Name = "o" + i };
            o.Components.Add(new ComponentData { Id = ObjectId.New(), Type = "Transform" });
            o.Components.Add(new ComponentData { Id = ObjectId.New(), Type = i % 2 == 0 ? "Spinner" : "Walker" });
            data.Insert(o, -1);
        }
        return (r, r.Load(data, "busy"));
    }

    static JsonElement CoreBudget()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Paths.Of("runtime/Kettle.Core/module.json")));
        return doc.RootElement.GetProperty("budget").Clone();
    }

    [Check("loop-allocations", Order = 25)]
    static void Allocations()
    {
        var (r, s) = Busy(1000);
        // a path found every frame (Bards' rigs look up their parts so) walks the names in place
        var arm = s.Spawn("Arm"); s.Spawn("Elbow", arm); var hand = s.Spawn("Hand", s.Spawn("Forearm", arm));
        Transform found = null;
        for (int i = 0; i < 3; i++) found = arm.transform.Find("Forearm/Hand");
        long findBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) found = arm.transform.Find("Forearm/Hand");
        Expect.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - findBefore, "bytes allocated by 100 Find(\"Forearm/Hand\")");
        Expect.That(found == hand.transform && arm.transform.Find("Forearm/Foot") == null && arm.transform.Find("Elbow") != null,
            "Find walks a path, and misses a name that isn't there");
        // warm up: first calls and Start, then long enough for the JIT's second tier and any pool's first growth
        // (a 30-frame warm-up once saw 6 KB, after other checks had run)
        for (int i = 0; i < 300; i++) r.Tick(1 / 60.0);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 600; i++) r.Tick(1 / 60.0);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Expect.Equal(0L, bytes, "bytes allocated in 600 frames of 1000 behaviours");
        Note.Add("0 bytes over 600 frames, 1000 behaviours");
    }

    [Check("frame-time", Order = 26)]
    static void FrameTime()
    {
        var budget = CoreBudget();
        int objects = budget.GetProperty("frameObjects").GetInt32();
        double limit = budget.GetProperty("frameMs").GetDouble();
        var (r, _) = Busy(objects);
        for (int i = 0; i < 60; i++) r.Tick(1 / 60.0);
        var sw = Stopwatch.StartNew();
        const int frames = 600;
        for (int i = 0; i < frames; i++) r.Tick(1 / 60.0);
        double ms = sw.Elapsed.TotalMilliseconds / frames;
        Expect.That(ms <= limit, $"frame {ms:F3} ms over budget {limit} ms");
        Note.Add($"{ms:F3} ms a frame with {objects} behaviours (budget {limit} ms)");
    }
}

public class PhaseBase : Behaviour
{
    public int lates;
    protected override void LateUpdate() => lates++;
}

/// <summary>Has its LateUpdate from <see cref="PhaseBase"/> (phases).</summary>
public sealed class InheritsPhase : PhaseBase { }

/// <summary>An Update that calls the base's empty one (phases).</summary>
public sealed class CallsBasePhase : Behaviour
{
    public int updates;
    protected override void Update() { base.Update(); updates++; }
}
