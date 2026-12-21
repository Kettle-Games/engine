using System.Reflection;
using Kettle.Pipeline;

namespace Kettle.Checks;

/// <summary>Milestone 7: hot reload under running objects.</summary>
static class ReloadChecks
{
    const string V1 = """
        using Kettle;
        public enum Mood { Calm, Busy }
        public sealed class Counter : Behaviour
        {
            public float step = 1;
            public Mood mood = Mood.Calm;
            public Counter buddy;
            int count;
            public int reloaded;
            public int Count => count;
            protected override void Update() => count += (int)step;
        }
        public sealed class Doomed : Behaviour { public int lives = 3; }
        public sealed class Tally : Game { public int boots; public override void Boot() => boots++; }
        """;

    const string V2 = """
        using Kettle;
        public enum Mood { Calm, Busy, Sleepy }
        public sealed class Counter : Behaviour
        {
            public float step = 1;
            public Mood mood = Mood.Calm;
            public Counter buddy;
            int count;
            public int reloaded;
            public int extra = 7;
            public int Count => count;
            protected override void Update() => count += (int)step * 100;
            protected override void OnReloaded() => reloaded++;
        }
        public sealed class Tally : Game { public int boots; public int reloads; public override void OnReloaded() => reloads++; }
        """;

    const string Broken = """
        using Kettle;
        public sealed class Counter : Behaviour { protected override void Update() => count += ; }
        """;

    const string Scene = """
        {
          "kettle": "scene",
          "version": 2,
          "name": "Reload",
          "objects": [
            {"$id": "7200000000000001", "name": "A", "components": [
              {"$type": "Transform", "$id": "7200000010000001"},
              {"$type": "Counter", "$id": "7200000010000002", "mood": "Busy"}
            ]},
            {"$id": "7200000000000002", "name": "B", "components": [
              {"$type": "Transform", "$id": "7200000010000003"},
              {"$type": "Counter", "$id": "7200000010000004", "step": 2, "buddy": {"$ref": "7200000000000001", "path": "A"}}
            ]},
            {"$id": "7200000000000003", "name": "C", "components": [
              {"$type": "Transform", "$id": "7200000010000005"},
              {"$type": "Doomed", "$id": "7200000010000006", "lives": 5}
            ]}
          ]
        }
        """;

    [Check("hot-reload", Order = 60)]
    static void HotReload()
    {
        string dir = Paths.Scratch("hot-reload");
        string file = Path.Combine(dir, "Counter.cs");
        File.WriteAllText(file, V1);
        var refs = new[] { typeof(Behaviour).Assembly, typeof(Kettle.Platform.PlatformInfo).Assembly }.Select(a => a.Location);
        using var host = new ScriptHost(dir, "ReloadCheck", refs);
        var (runtime, scene) = Start(host);
        using var done = runtime;   // let go before the host, so its last generation can be collected

        var report = SwapToV2(host, runtime, scene, file);
        Expect.That(host.PreviousCollected(), "generation 1's load context was collected");

        // a compile error keeps the running code
        File.WriteAllText(file, Broken);
        Expect.That(host.Reload(runtime) == null, "broken code isn't swapped in");
        Expect.That(host.Errors.Count > 0, "the errors are reported");
        runtime.Step(1);
        Expect.Equal(210, Count(scene, "A"), "the v2 code keeps running");

        // and fixing it swaps again, and generation 2 goes too
        File.WriteAllText(file, V2);
        Expect.That(host.Reload(runtime) != null, "fixed code swaps in");
        Expect.Equal(210, Count(scene, "A"), "state survives a second reload");
        Expect.That(host.PreviousCollected(), "generation 2's load context was collected");
        Expect.Equal(0, runtime.Types.All.Count(t => t.Type.Assembly != host.Assembly && t.Type.Assembly.GetName().Name!.StartsWith("ReloadCheck")), "no old type is still registered");

        // Doomed's file comes back: the kept component runs again with its value
        File.WriteAllText(file, V2 + "public sealed class Doomed : Behaviour { public int lives = 3; public int woke; protected override void Awake() => woke++; }");
        var back = host.Reload(runtime);
        Expect.That(back is { Revived: 1 }, $"the kept component is back: {back}");
        var doomed = scene.Find("C").components.Single(c => c.GetType().Name == "Doomed");
        Expect.That((int)Field(doomed, "lives") == 5 && (int)Field(doomed, "woke") == 1 && doomed.isActiveAndEnabled, "with its saved value, awake and running");
        Note.Add($"generation {host.Generation}; {report}");
    }

    // its own frame too: debug code keeps call results in hidden locals, which would keep generation 2 alive
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static SwapReport SwapToV2(ScriptHost host, Runtime runtime, LiveScene scene, string file)
    {
        // v2: new behaviour, same state
        File.WriteAllText(file, V2);
        var report = host.Reload(runtime);
        Expect.That(report != null, "v2 compiles: " + string.Join("; ", host.Errors));
        Expect.Equal(2, report.Swapped, "A's and B's counters swapped");
        Expect.Equal(1, report.Kept, "Doomed's type is gone: it's kept as data");
        var a = Counter(scene, "A");
        Expect.Equal(2, a.GetType().Assembly == host.Assembly ? 2 : 0, "A runs the new code");
        Expect.Equal(10, Count(scene, "A"), "A's private count survived");
        Expect.Equal("Busy", Field(a, "mood").ToString(), "an enum carried by name");
        Expect.Equal(7, (int)Field(a, "extra"), "a new field starts at its default");
        Expect.Equal(1, (int)Field(a, "reloaded"), "OnReloaded ran once");
        Expect.That(ReferenceEquals(Field(Counter(scene, "B"), "buddy"), a), "B's reference follows A to its new instance");
        Expect.Equal(2f, (float)Field(Counter(scene, "B"), "step"), "a saved value survived");
        Expect.That(scene.Find("C").components.OfType<DataComponent>().SingleOrDefault() is { typeName: "Doomed" } kept && kept.Get("lives")?.AsNumber == 5,
            "C keeps Doomed as data, its saved value with it (nothing runs it)");
        Expect.Equal("Tally", runtime.Game?.GetType().Name, "the game swapped");
        Expect.Equal(1, (int)Field(runtime.Game, "boots"), "the game's state survived (Boot didn't run again)");
        Expect.Equal(1, (int)Field(runtime.Game, "reloads"), "the game's OnReloaded ran");
        runtime.Step(1);
        Expect.Equal(110, Count(scene, "A"), "the new Update counts a hundred a frame on top of the old count");
        Expect.Equal(220, Count(scene, "B"), "B too, with its step");
        return report;
    }

    // its own frame, not inlined: no local of the check keeps generation 1 alive
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static (Runtime, LiveScene) Start(ScriptHost host)
    {
        var asm = host.Load();
        var runtime = new Runtime { Deterministic = true };
        runtime.Types.Register(asm);
        runtime.Boot((Game)Activator.CreateInstance(asm.GetType("Tally")!));
        var scene = runtime.Load(SceneFormat.Read(Scene), "reload.scene.json");
        runtime.Step(10);
        Expect.Equal(10, Count(scene, "A"), "v1 counts one a frame");
        Expect.Equal(20, Count(scene, "B"), "v1 counts its step a frame");
        return (runtime, scene);
    }

    const string Spawner = """
        using Kettle;
        public sealed class Spawner : Behaviour
        {
            public static int Spawned;
            public static Entity Player;
            protected override void Start() { if (Player != null) return; Player = new Entity("Player"); Spawned++; }
        }
        """;

    const string SpawnerScene = """
        { "kettle": "scene", "version": 2, "name": "Spawn", "objects": [
          {"$id": "7300000000000001", "name": "Spawn", "components": [
            {"$type": "Transform", "$id": "7300000010000001"}, {"$type": "Spawner", "$id": "7300000010000002"}]}
        ] }
        """;

    /// <summary>Unity reloads the domain on entering Play (Bards keeps that setting), so a static from the run before
    /// is gone: the editor's Play loads the same code afresh (<see cref="Runtime.FreshStatics"/>). Bards' offline
    /// spawner keeps its player in a static and spawns none if one is left over.</summary>
    [Check("fresh-statics", Order = 60)]
    static void FreshStatics()
    {
        string dir = Paths.Scratch("fresh-statics");
        File.WriteAllText(Path.Combine(dir, "Spawner.cs"), Spawner);
        var refs = new[] { typeof(Behaviour).Assembly, typeof(Kettle.Platform.PlatformInfo).Assembly }.Select(a => a.Location);
        using var host = new ScriptHost(dir, "FreshCheck", refs);
        var runtime = new Runtime { Deterministic = true };
        runtime.Types.Register(host.Load());
        runtime.FreshStatics = () => host.Fresh(runtime);
        int Spawned() => (int)host.Assembly.GetType("Spawner")!.GetField("Spawned")!.GetValue(null)!;
        var data = SceneFormat.Read(SpawnerScene);
        for (int run = 1; run <= 3; run++)
        {
            runtime.Play();
            var scene = runtime.Load(data, "spawn.scene.json");
            runtime.Step(2);
            Expect.Equal(1, Spawned(), $"run {run}: the spawner's statics start over, so it spawns its player");
            Expect.That(scene.Find("Player") != null, $"run {run}: the player is there");
        }
        Expect.Equal(4, host.Generation, "one load of the same code per Play after the first");
        Expect.That(host.PreviousCollected(), "the run before's code is collected");
        Note.Add("each Play loads the scripts afresh (no compile): statics start over, as Unity's domain reload");
    }

    [Check("editor-reload", Slow = true, Order = 61)]
    static void EditorReload()
    {
        string dir = Paths.Scratch("editor-reload");
        KernelChecks.CopyMeadow(dir);
        var (code, text) = MeadowChecks.Kettle("--headless", "--no-render", "--project", dir, "--script", "checks/reload.kcmd");
        Expect.Equal(0, code, "kettle --script checks/reload.kcmd (new script, changed, broken)\n" + text);
        // the new script and its change go in without a swap (added and patched in place); the broken edit is refused
        var reloads = System.Text.RegularExpressions.Regex.Matches(text, @"\n\s*reload: generation \d+, ([^\n]*)");
        Expect.That(reloads.Count == 2 && text.Contains("old code kept"), "two reloads and a refused one\n" + text);
        Expect.That(reloads[0].Groups[1].Value.Contains("type added") && reloads[1].Groups[1].Value.Contains("patched in place"),
            $"the new script added and its change patched in place: {reloads[0].Groups[1].Value} / {reloads[1].Groups[1].Value}");
        Note.Add("a new script used (added in place), changed under the running oak (patched in place), broken and kept");
    }

    static Behaviour Counter(LiveScene s, string obj) => s.Find(obj).components.First(c => c.GetType().Name == "Counter");
    static int Count(LiveScene s, string obj) => (int)Field(Counter(s, obj), "count");

    static object Field(object o, string name)
        => o.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(o)
           ?? throw new CheckFailed($"{o.GetType().Name} has no field {name}");
}
