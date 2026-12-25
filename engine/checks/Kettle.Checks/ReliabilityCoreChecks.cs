using System.Numerics;

namespace Kettle.Checks;

// Scripts and systems that misbehave in every way a game's can: each must cost at most itself, never the program, the
// frame after it or the other objects. (The checks' own behaviours, like a game's scripts.)

/// <summary>Destroys its own object as it's destroyed (Unity's Destroy waits for the frame's end, so games do this).</summary>
public sealed class DestroysItself : Behaviour
{
    public static int Ends;
    public bool inDisable, parentToo;
    protected override void OnDisable() { if (inDisable) Object.Destroy(entity); }
    protected override void OnDestroy() { Ends++; Object.Destroy(entity); if (parentToo && entity.parent != null) Object.Destroy(entity.parent); }
}

/// <summary>Takes its siblings and its scene's other objects with it.</summary>
public sealed class TakesOthers : Behaviour
{
    protected override void OnDestroy()
    {
        var all = entity.parent?.children ?? scene.roots;
        while (all.Count > 0 && all[0] != entity) Object.Destroy(all[0]);
    }
}

/// <summary>Switches itself on as it goes off, and off as it comes on.</summary>
public sealed class Flickers : Behaviour
{
    protected override void OnEnable() => entity.SetActive(false);
    protected override void OnDisable() => entity.SetActive(true);
}

/// <summary>Copies itself as it wakes, without end.</summary>
public sealed class CopiesItself : Behaviour
{
    protected override void Awake() => Object.Instantiate(entity);
}

public sealed class ThrowsWhenMade : Behaviour
{
    public static bool Armed;
    public int number = 3;
    public ThrowsWhenMade() { if (Armed) throw new InvalidOperationException("thrown when made"); }
}

/// <summary>Makes an object as it's switched off (a hot reload switches every old script off first).</summary>
public sealed class SpawnsWhenOff : Behaviour
{
    protected override void OnDisable() { for (int i = 0; i < 50; i++) scene.Spawn("Spark " + i); }
}

sealed class BadSystem : IRuntimeSystem
{
    public int Starts, Ends;
    public void FrameStart(float dt) { Starts++; throw new InvalidOperationException("bad start"); }
    public void FrameEnd(float dt) { Ends++; throw new InvalidOperationException("bad end"); }
    public void FieldWritten(Behaviour b, string field) => throw new InvalidOperationException("bad written");
    public void SceneUnloaded(LiveScene scene) => throw new InvalidOperationException("bad unloaded");
    public void PutBackForNow() => throw new InvalidOperationException("bad put back");
}

sealed class CountingSystem : IRuntimeSystem
{
    public int Starts, Ends, Unloaded;
    public void FrameStart(float dt) => Starts++;
    public void FrameEnd(float dt) => Ends++;
    public void SceneUnloaded(LiveScene scene) => Unloaded++;
}

sealed class BadGame : Game
{
    public override void OnSceneLoaded(LiveScene scene) => throw new InvalidOperationException("bad game");
}

static class ReliabilityCoreChecks
{
    static Runtime Make()
    {
        var r = new Runtime { Deterministic = true };
        r.Types.Register(typeof(ReliabilityCoreChecks).Assembly);
        return r;
    }

    static ObjectData Obj(string name, params string[] types)
    {
        var o = new ObjectData { Id = ObjectId.New(), Name = name, Active = true };
        foreach (var t in types) o.Components.Add(new ComponentData { Id = ObjectId.New(), Type = t });
        return o;
    }

    static SceneData Scene(string name, params ObjectData[] objects)
    {
        var s = new SceneData { Name = name };
        foreach (var o in objects) s.Insert(o, -1);
        return s;
    }

    [Check("reliability-destroy-itself", Order = 21)]
    static void DestroyItself()
    {
        using var r = Make();
        var s = r.Load(Scene("a", Obj("Keep", "Walker")), "a");
        DestroysItself.Ends = 0;
        var parent = s.Spawn("Parent");
        var child = s.Spawn("Child", parent);
        child.AddComponent<DestroysItself>().parentToo = true;
        var other = s.Spawn("Other");
        other.AddComponent<DestroysItself>().inDisable = true;
        r.Step(2);
        s.Destroy(child);
        s.Destroy(other);
        r.Step(2);
        Expect.Equal(2, DestroysItself.Ends, "OnDestroy runs once for each");
        Expect.That(child.destroyed && parent.destroyed && other.destroyed, "all three are gone");
        Expect.Equal(1, s.Count, "the rest of the scene stays");
        // the same as the scene unloads (Stop, or another scene)
        s.Spawn("Again").AddComponent<DestroysItself>().inDisable = true;
        r.Step(1);
        r.Unload(s);
        Expect.Equal(0, s.Count, "an unloaded scene is empty");
    }

    [Check("reliability-destroy-others", Order = 21)]
    static void DestroyOthers()
    {
        using var r = Make();
        var s = r.Load(Scene("a"), "a");
        var parent = s.Spawn("Parent");
        for (int i = 0; i < 6; i++) s.Spawn("Child " + i, parent);
        s.Spawn("Last", parent).AddComponent<TakesOthers>();
        for (int i = 0; i < 6; i++) s.Spawn("Root " + i);
        s.Spawn("Last root").AddComponent<TakesOthers>();
        r.Step(1);
        r.Unload(s);   // Stop unloads just so: a throw here would end the editor
        Expect.Equal(0, s.Count, "everything went");
        Expect.Equal(0, r.Scenes.Count, "and the scene");
    }

    [Check("reliability-endless-callbacks", Order = 21, Errors = ["Flickers", "CopiesItself", "too deep"])]
    static void EndlessCallbacks()
    {
        using var r = Make();
        var s = r.Load(Scene("a", Obj("Walk", "Walker")), "a");
        s.Spawn("Flicker").AddComponent<Flickers>();
        r.Step(1);
        s.Spawn("Copy").AddComponent<CopiesItself>();
        r.Step(1);
        Expect.That(r.Problems.Any(p => p.Contains("too deep")), "it's said: " + string.Join("; ", r.Problems));
        float z = s.Find("Walk").transform.position.Z;
        r.Step(1);
        Expect.That(s.Find("Walk").transform.position.Z > z, "the other scripts go on");
    }

    [Check("reliability-systems", Order = 21, Errors = ["BadSystem"])]
    static void Systems()
    {
        using var r = Make();
        var bad = r.Add(new BadSystem());
        var good = r.Add(new CountingSystem());
        r.Load(Scene("a", Obj("Walk", "Walker")), "a");
        r.Step(2);
        r.Stop();   // the editor opens stopped, and its frames run the systems too
        var s = r.Load(Scene("a", Obj("Walk", "Walker")), "a");
        r.Step(2);
        Expect.Equal(4, bad.Starts, "the bad one is still asked");
        Expect.Equal(4, good.Starts, "the ones after it run, playing and stopped");
        Expect.Equal(4, good.Ends, "at the frame's end too");
        Expect.Equal(1, good.Unloaded, "and hear of the scene unloading");
        s.Write(s.Find("Walk").GetComponent<Walker>(), "speed", Value.Of(4), notify: true);
        Expect.Equal(4f, s.Find("Walk").GetComponent<Walker>().speed, "a field is still written");
        r.Play();
        Expect.That(r.Playing, "Play still plays");
    }

    [Check("reliability-scene-events", Order = 21, Errors = ["bad game", "bad handler", "bad file"])]
    static void SceneEvents()
    {
        using var r = Make();
        r.Boot(new BadGame());
        int reads = 0, heard = 0;
        r.FindScene = name => { reads++; return name == "broken" ? throw new FormatException("bad file") : (name, Scene(name, Obj("Walk", "Walker"))); };
        Action<LiveScene, LoadSceneMode> bad = (_, _) => throw new InvalidOperationException("bad handler"), good = (_, _) => heard++;
        Action<LiveScene> badUnload = _ => throw new InvalidOperationException("bad handler");
        Action<LiveScene, LiveScene> badActive = (_, _) => throw new InvalidOperationException("bad handler");
        SceneManager.sceneLoaded += bad; SceneManager.sceneLoaded += good;
        SceneManager.sceneUnloaded += badUnload; SceneManager.activeSceneChanged += badActive;
        try
        {
            r.Load(Scene("first"), "first");
            SceneManager.LoadScene("second");
            r.Step(3);
            Expect.Equal(1, reads, "the scene is loaded once, not again every frame");
            Expect.Equal(2, heard, "the handler after the bad one hears of both");
            Expect.Equal("second", r.ActiveScene.path, "the game is in the new scene");
            SceneManager.LoadScene("broken");
            r.Step(3);
            Expect.Equal(2, reads, "a scene that can't be read is tried once");
            Expect.Equal("second", r.ActiveScene.path, "and the game stays where it was");
            var load = r.LoadInSections("later", () => throw new FormatException("bad file"));
            for (int i = 0; i < 200 && !load.Done; i++) { Thread.Sleep(1); r.Step(1); }
            Expect.That(load.Done && load.Error != null, "a background load that fails ends");
            r.ActiveScene = r.Load(Scene("third"), "third");
            Expect.Equal("third", r.ActiveScene.path, "the active scene changes past a bad handler");
        }
        finally
        {
            SceneManager.sceneLoaded -= bad; SceneManager.sceneLoaded -= good;
            SceneManager.sceneUnloaded -= badUnload; SceneManager.activeSceneChanged -= badActive;
        }
    }

    [Check("reliability-made-badly", Order = 21, Errors = ["thrown when made"])]
    static void MadeBadly()
    {
        ThrowsWhenMade.Armed = true;
        try
        {
            using var r = new Runtime { Deterministic = true };
            int types = r.Types.Register(typeof(ReliabilityCoreChecks).Assembly);   // reads each type's defaults from one it makes
            Expect.That(types > 5, "the other scripts register");
            r.WatchStatics(typeof(ReliabilityCoreChecks).Assembly);
            var saved = Obj("Bad", "ThrowsWhenMade");
            saved.Components[0].Fields.Add(new("number", Value.Of(8)));
            var unnamed = Obj("Unnamed", new string[] { null });   // a component with no type (a hand-edited file)
            var s = r.Load(Scene("a", saved, unnamed, Obj("Walk", "Walker")), "a");
            Expect.Equal(3, s.Count, "the scene loads");
            var kept = s.Find("Bad").components.OfType<DataComponent>().FirstOrDefault();
            Expect.That(kept != null && kept.typeName == "ThrowsWhenMade" && kept.Get("number")?.AsNumber == 8, "the script that can't be made is kept as data");
            r.Step(2);
            Expect.That(s.Find("Walk").transform.position.Z > 0, "and the game runs");
        }
        finally { ThrowsWhenMade.Armed = false; }
    }

    [Check("reliability-reload-spawns", Order = 21)]
    static void ReloadSpawns()
    {
        using var r = Make();
        var s = r.Load(Scene("a", Obj("One", "SpawnsWhenOff"), Obj("Two", "SpawnsWhenOff")), "a");
        r.Step(1);
        var a = typeof(ReliabilityCoreChecks).Assembly;
        r.HotSwap(a, a);
        r.Step(1);
        Expect.That(s.Find("One").GetComponent<SpawnsWhenOff>() != null, "the scripts are swapped");
        Expect.That(s.Count >= 102, "what they made on the way is there");
    }

    // one class whose statics can't be set up costs only its own: the others' still carry over a reload
    [Check("reliability-bad-statics", Order = 21, Errors = ["BadStatics"])]
    static void BadStatics()
    {
        string dir = Paths.Scratch("reliability-bad-statics");
        const string code = """
            using Kettle;
            public static class ABadStatics { public static int Number = Fail(); static int Fail() => throw new System.InvalidOperationException("on purpose"); }
            public static class Score { public static int Points; }
            public sealed class Adds : Behaviour { protected override void Update() => Score.Points += 1; }
            """;
        string file = Path.Combine(dir, "Scripts.cs");
        File.WriteAllText(file, code);
        using var host = new Kettle.Pipeline.ScriptHost(dir, "BadStaticsCheck", new[] { typeof(Behaviour).Assembly, typeof(Kettle.Platform.PlatformInfo).Assembly }.Select(a => a.Location));
        using var r = new Runtime { Deterministic = true };
        host.Load();
        r.Types.Register(host.Assembly);
        r.WatchStatics(host.Assembly);
        r.Load(Scene("a", Obj("One", "Adds")), "a");
        r.Step(5);
        File.WriteAllText(file, code.Replace("+= 1", "+= 100"));
        Expect.That(host.Reload(r) != null, "and load again");
        r.Step(1);
        var points = (int)host.Assembly.GetType("Score")!.GetField("Points")!.GetValue(null)!;
        Expect.Equal(105, points, "the other class kept its statics");
    }

    [Check("reliability-frame-guard", Order = 21, Errors = ["on purpose"])]
    static void Guard()
    {
        var guard = new FrameGuard("one", "two");
        int said = 0;
        guard.New += _ => { said++; throw new Exception("the toast fails too"); };
        int drawn = 0, errors = Log.Errors;
        for (int i = 0; i < 50; i++)
        {
            try { if (i is >= 10 and < 30) throw new InvalidOperationException("on purpose " + i); guard.Fine(0); }
            catch (Exception e) { guard.Caught(0, e); }
            try { drawn++; guard.Fine(1); }
            catch (Exception e) { guard.Caught(1, e); }
            if (i == 29) Expect.That(guard.InARow(0) == 20 && guard.FailingFor(0) >= 0 && guard.InARow(1) == 0, "it counts the frames that failed");
        }
        Expect.Equal(50, drawn, "the next step runs every frame");
        Expect.That(guard.InARow(0) == 0 && guard.FailingFor(0) == 0, "and forgets them once one finishes");
        Expect.That(said == 1 && Log.Errors == errors + 1, "the same error is said once, not twenty times");
    }

    [Check("reliability-log", Order = 21)]
    static void Logging()
    {
        int heard = 0;
        Action<string, string> throws = (_, _) => throw new InvalidOperationException("a listener on purpose");
        Action<string, string> logs = (_, _) => Log.Info("a listener that logs");
        Action<string, string> hears = (_, m) => { if (m == "said") heard++; };
        Log.Written += throws; Log.Written += logs; Log.Written += hears;
        try { Log.Info("said"); }
        finally { Log.Written -= throws; Log.Written -= logs; Log.Written -= hears; }
        Expect.Equal(1, heard, "a listener that throws or logs takes nothing from the next");
    }

    // a script that calls itself without end ends the process, which nothing inside it can catch: the process that
    // started the editor writes the report
    [Check("reliability-editor-dies", Slow = true, Order = 40)]
    static void EditorDies()
    {
        string root = Paths.Scratch("reliability-editor-dies");
        string home = Path.Combine(root, "home"), project = Path.Combine(root, "Garden");
        Directory.CreateDirectory(home);
        var (code, text) = MeadowChecks.Kettle("new", project);
        Expect.Equal(0, code, "kettle new\n" + text);
        Directory.CreateDirectory(Path.Combine(project, "scripts"));
        File.WriteAllText(Path.Combine(project, "scripts", "Endless.cs"), """
            using Kettle;
            public sealed class EndlessScript : Behaviour { protected override void Update() => Deeper(1); static int Deeper(int n) => Deeper(n + 1) + n; }
            """);
        string script = Path.Combine(root, "play.kcmd");
        File.WriteAllText(script, "add Camera EndlessScript\nplay\nwait 5\n");
        var psi = new System.Diagnostics.ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { MeadowChecks.EditorPath(), "--project", project, "--headless", "--script", script, "--out", root }) psi.ArgumentList.Add(a);
        psi.Environment["KETTLE_EDITOR_SETTINGS"] = Path.Combine(home, "editor.json");
        psi.Environment.Remove("DOTNET_MODIFIABLE_ASSEMBLIES");
        using var p = System.Diagnostics.Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        text = p.StandardOutput.ReadToEnd() + err.Result;
        p.WaitForExit();
        Expect.That(p.ExitCode != 0, "the editor died\n" + text);
        var reports = Directory.GetFiles(home, "crash-*.txt");
        Expect.Equal(1, reports.Length, "one crash report\n" + text);
        string report = File.ReadAllText(reports[0]);
        Expect.That(report.Contains("EndlessScript.Deeper"), "it names the script's method\n" + report);
        Note.Add(report.Split('\n').FirstOrDefault(l => l.Contains("overflow")) ?? "exit " + p.ExitCode);
    }

    [Check("reliability-bad-picture", Order = 21)]
    static void BadPicture()
    {
        using var r = Make();
        var rng = new Random(5);
        var png = new byte[400];
        rng.NextBytes(png);
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52 }.CopyTo(png, 0);
        for (int cut = 0; cut < 400; cut += 7)
        {
            var bytes = png[..cut];
            r.ReadFile = _ => bytes;
            Expect.That(r.Asset($"pictures/{cut}.png", typeof(Texture2D)) == null, "a broken picture is no picture");
            Expect.That(r.Asset($"pictures/{cut}.png", typeof(Sprite)) == null, "nor a sprite");
        }
    }
}
