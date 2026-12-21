using System.Collections;
using System.Reflection;
using Kettle.Pipeline;

namespace Kettle.Checks;

/// <summary>Goal 1's state rule for a reload that rebuilds (a field added, removed or retyped): every field by name,
/// the game's own objects rebuilt deeply with shared references and cycles intact, statics, handlers rebound, values
/// that no longer fit kept as data and given back later, OnDisable before and OnEnable after, one line of report.</summary>
static class ReloadStateChecks
{
    const string Common = """
        using Kettle;
        using System;
        using System.Collections;
        using System.Collections.Generic;
        public enum Kind { Plain, Shiny }
        public struct Stat { public int hp; public Kind kind; }
        public sealed class Item { public string name; public Item next; public Stat stat; }
        """;

    const string Body = """
            public static int Made;
            public static Bag Main;
            public static readonly List<Item> All = new();
            public List<Item> items = new();
            public Dictionary<string, Item> byName = new();
            public Item[] slots = new Item[2];
            public Item first;
            public Stat best;
            public Action<int> onHit;
            public UnityEvent clicked = new();
            public int enables, disables, hits, clicks;
            protected override void Awake()
            {
                Made++; Main = this;
                var a = new Item { name = "a", stat = new Stat { hp = 7, kind = Kind.Shiny } };
                var b = new Item { name = "b", next = a };
                a.next = b;
                items.Add(a); items.Add(b);
                byName["a"] = a; slots[0] = a; first = a; best = a.stat;
                All.Add(a);
                onHit = n => hits += n;
                clicked.AddListener(OnClick);
            }
            protected override void OnEnable() => enables++;
            protected override void OnDisable() => disables++;
            protected override void Start() => StartCoroutine(Tick());
            IEnumerator Tick() { while (true) yield return null; }
            void OnClick() => clicks++;
        """;

    // v1: speed is an int, mood a string
    const string V1 = Common + "public sealed class Bag : Behaviour\n{\n" + Body + "\n    public int speed = 3;\n    public string mood = \"calm\";\n    public int Version() => 1;\n}\n";
    // v2: speed becomes a float, mood is gone, a field is added
    const string V2 = Common + "public sealed class Bag : Behaviour\n{\n" + Body + "\n    public float speed = 1;\n    public int extra = 5;\n    public int Version() => 2;\n}\n";
    // v3: mood is back
    const string V3 = Common + "public sealed class Bag : Behaviour\n{\n" + Body + "\n    public float speed = 1;\n    public int extra = 5;\n    public string mood = \"fresh\";\n    public int Version() => 3;\n}\n";

    const string Scene = """
        { "kettle": "scene", "version": 2, "name": "State", "objects": [
          {"$id": "7400000000000001", "name": "Bag", "components": [
            {"$type": "Transform", "$id": "7400000010000001"}, {"$type": "Bag", "$id": "7400000010000002"}]}
        ] }
        """;

    [Check("reload-state", Order = 60)]
    static void ReloadState()
    {
        string dir = Paths.Scratch("reload-state");
        string file = Path.Combine(dir, "Bag.cs");
        File.WriteAllText(file, V1);
        var refs = new[] { typeof(Behaviour).Assembly, typeof(Kettle.Platform.PlatformInfo).Assembly }.Select(a => a.Location);
        using var host = new ScriptHost(dir, "StateCheck", refs);
        var (runtime, scene) = Start(host);
        using var done = runtime;

        string line = ToV2(host, runtime, scene, file);
        Expect.That(host.PreviousCollected(), "generation 1's load context was collected: nothing kept the old code");
        string back = ToV3(host, runtime, scene, file);
        Expect.That(host.PreviousCollected(), "generation 2's load context was collected");
        Note.Add($"v2: {line}; v3: {back}");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static (Runtime, LiveScene) Start(ScriptHost host)
    {
        var asm = host.Load();
        var runtime = new Runtime { Deterministic = true };
        runtime.Types.Register(asm);
        var scene = runtime.Load(SceneFormat.Read(Scene), "state.scene.json");
        runtime.Step(2);
        var bag = Bag(scene);
        Set(bag, "mood", "sad");
        Set(bag, "speed", 4);
        return (runtime, scene);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static string ToV2(ScriptHost host, Runtime runtime, LiveScene scene, string file)
    {
        File.WriteAllText(file, V2);
        var report = host.Reload(runtime);
        Expect.That(report is { InPlace: false }, $"a field removed and one retyped: a full reload ({report})");
        var bag = Bag(scene);
        var t = bag.GetType();
        Expect.Equal(2, (int)t.GetMethod("Version")!.Invoke(bag, null)!, "the new code runs");

        // the game's own objects, rebuilt on the new code, shared and cyclic as they were
        var items = (IList)Field(bag, "items");
        var a = items[0];
        Expect.That(a.GetType().Assembly == host.Assembly, "the list's items are the new code's Item");
        Expect.That(ReferenceEquals(Field(bag, "first"), a) && ReferenceEquals(((Array)Field(bag, "slots")).GetValue(0), a)
            && ReferenceEquals(((IDictionary)Field(bag, "byName"))["a"], a), "one item shared by a field, an array, a list and a dictionary stays one");
        Expect.That(ReferenceEquals(Field(Field(a, "next"), "next"), a), "the cycle a → b → a is intact");
        Expect.Equal(7, (int)Field(Field(a, "stat"), "hp"), "a struct inside an object carried");
        Expect.Equal("Shiny", Field(Field(bag, "best"), "kind").ToString(), "an enum inside a struct carried by name");

        // a field whose type changed: carried when it converts
        Expect.Equal(4f, (float)Field(bag, "speed"), "an int that became a float");
        Expect.Equal(5, (int)Field(bag, "extra"), "a new field starts at its initializer");

        // statics
        Expect.Equal(1, (int)t.GetField("Made")!.GetValue(null)!, "a static counter carried (Awake didn't run again)");
        Expect.That(ReferenceEquals(t.GetField("Main")!.GetValue(null), bag), "a static referencing a behaviour follows it");
        var all = (IList)t.GetField("All")!.GetValue(null)!;
        Expect.That(all.Count == 1 && ReferenceEquals(all[0], a), "a readonly static list refilled with the same new item");

        // handlers: a lambda on a field, and an engine UnityEvent's listener
        var hit = (Delegate)Field(bag, "onHit");
        hit.DynamicInvoke(5);
        Expect.Equal(5, (int)Field(bag, "hits"), "the lambda rebound to the new behaviour");
        ((UnityEvent)Field(bag, "clicked")).Invoke();
        Expect.Equal(1, (int)Field(bag, "clicks"), "the UnityEvent's listener rebound to the new behaviour");

        // switched off and on around the swap
        Expect.Equal(1, (int)Field(bag, "disables"), "OnDisable ran on the old behaviour (its count carried)");
        Expect.Equal(2, (int)Field(bag, "enables"), "OnEnable ran on the new one");

        // mood is gone: kept as data, and the coroutine is dropped, all in one line
        Expect.Equal(1, report.Parked, $"mood's value kept as data ({report})");
        Expect.That(report.Dropped.SequenceEqual(new[] { "coroutine" }), $"only the coroutine dropped: {string.Join(", ", report.Dropped)}");
        string line = report.ToString();
        foreach (var part in new[] { "1 behaviour swapped", "carried", "3 statics", "kept as data", "dropped 1: coroutine" })
            Expect.That(line.Contains(part), $"the report says \"{part}\": {line}");
        runtime.Step(1);
        return line;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static string ToV3(ScriptHost host, Runtime runtime, LiveScene scene, string file)
    {
        File.WriteAllText(file, V3);
        var report = host.Reload(runtime);
        Expect.That(report is { InPlace: false }, $"a field added back: a full reload ({report})");
        var bag = Bag(scene);
        Expect.Equal("sad", (string)Field(bag, "mood"), $"mood's value from before v2 is back ({report})");
        Expect.Equal(1, report.Restored, "one value restored");
        return report.ToString();
    }

    static Behaviour Bag(LiveScene s) => s.Find("Bag").components.First(c => c.GetType().Name == "Bag");

    static object Field(object o, string name)
        => o.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(o)
           ?? throw new CheckFailed($"{o.GetType().Name} has no field {name}");

    static void Set(object o, string name, object v) => o.GetType().GetField(name)!.SetValue(o, v);
}
