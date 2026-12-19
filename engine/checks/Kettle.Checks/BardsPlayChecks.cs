using System.Numerics;
using System.Reflection;
using Kettle.Pipeline;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Milestone 13 end to end: the converted Bards (bards-convert's output) played with its own scripts, as the
/// player runs it: the rewritten scripts compiled, every module registered, the menu scene loaded and stepped. What it
/// reports is the list of problems the game hits, so the port's runtime gaps are visible here (with stacks) rather
/// than only in a built player's log.</summary>
static class BardsPlayChecks
{
    [Check("bards-play", Order = 49, Slow = true)]
    static void BardsPlay()
    {
        string root = Path.Combine(Path.GetTempPath(), "kettle-checks", "bards-converted");   // bards-convert's output, kept
        if (!File.Exists(Path.Combine(root, "kettle.project.json")) || !Directory.Exists(Path.Combine(root, "scripts")))
            throw new SkipCheck("no converted Bards (run bards-convert first)");
        var project = Kettle.Project.Load(root);
        var refs = new[]
        {
            typeof(Behaviour).Assembly, typeof(Shape).Assembly, typeof(Kettle.Physics.Collider).Assembly, typeof(Kettle.Audio.AudioSource).Assembly,
            typeof(InputRecording).Assembly, typeof(Kettle.Platform.PlatformInfo).Assembly, typeof(Kettle.Net.NetworkObject).Assembly, typeof(Kettle.Animation.Animator).Assembly,
            typeof(Kettle.Terrain.Terrain).Assembly, typeof(Kettle.GameUI.Ui).Assembly, typeof(Kettle.XR.XrOrigin).Assembly,
        }.Select(a => a.Location);
        using var host = new ScriptHost(project.PathOf(project.Scripts), "Bards.Scripts", refs,
            plugins: project.Plugins == null ? null : project.PathOf(project.Plugins));
        var scripts = host.Load();
        Expect.That(scripts != null, "the converted scripts compile: " + string.Join("; ", host.Errors.Take(5)));

        var log = new List<string>();   // the problems with the stack frames the runtime logs beside them
        Action<string, string> written = (level, line) => { lock (log) log.Add(line); };
        Log.Written += written;
        try { Play(project, root, scripts, log, out int types, out int objects, out int worldObjects, out int worldProblems, out float walked, out var problems); Report(types, objects, worldObjects, worldProblems, walked, problems, log, root); }
        finally { Log.Written -= written; }
    }

    static void Report(int types, int objects, int worldObjects, int worldProblems, float walked, IReadOnlyList<string> problems, List<string> log, string root)
    {
        var faults = problems.Where(p => p.Contains(" threw in ")).ToList();
        lock (log) File.WriteAllLines(Path.Combine(root, "play-problems.txt"), log.Where(l => !l.Contains(": CS0")));
        Note.Add($"{types} script types; the menu: {objects} objects; Play Offline: the Overworld, {worldObjects} objects, W walks the bard {walked:F1} m; {problems.Count} problems ({worldProblems} in the Overworld; {faults.Count} scripts threw), listed in play-problems.txt");
        foreach (var f in faults.Take(3)) Note.Add(f);
    }

    static void Play(Kettle.Project project, string root, Assembly scripts, List<string> log, out int types, out int objects, out int worldObjects, out int worldProblems, out float walked, out IReadOnlyList<string> problems)
    {
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        Kettle.Physics.PhysicsModule.Register(r, simulate: Kettle.Physics.PhysicsModule.Available, projectRoot: root);
        Kettle.Net.NetModule.Register(r);
        Kettle.Animation.AnimationModule.Register(r);
        Kettle.Terrain.TerrainModule.Register(r, root);
        Kettle.InputSystem.InputActionAsset.LoadAll(root);
        var ui = Kettle.GameUI.GameUiModule.Register(r, GameUiChecks.Text);
        ui.Width = 1280; ui.Height = 720;
        using var audio = Kettle.Audio.AudioModule.Register(r, root, offline: true);   // as the headless player does
        string streaming = Application.streamingAssetsPath;
        Application.streamingAssetsPath = Path.Combine(root, "StreamingAssets");
        try { Run(project, root, scripts, log, r, out types, out objects, out worldObjects, out worldProblems, out walked, out problems); }
        finally { Application.streamingAssetsPath = streaming; }
    }

    static void Run(Kettle.Project project, string root, Assembly scripts, List<string> log, Runtime r, out int types, out int objects, out int worldObjects, out int worldProblems, out float walked, out IReadOnlyList<string> problems)
    {
        types = r.Types.Register(scripts);
        r.ReadFile = path => File.Exists(Path.Combine(root, path)) ? File.ReadAllBytes(Path.Combine(root, path)) : null;
        r.FindPrefab = path => File.Exists(Path.Combine(root, path)) ? SceneFormat.Load(Path.Combine(root, path)) : null;
        Resources.Loader = r.Resource;
        r.FindScene = name =>
        {
            string path = project.Scenes.FirstOrDefault(p => p == name || Runtime.SceneName(p) == name);
            return path == null ? null : (path, SceneFormat.Load(Path.Combine(root, path)));
        };
        r.Boot(null);
        r.InitializeOnLoad(scripts);
        var menu = r.Load(SceneFormat.Load(Path.Combine(root, project.StartScene)), project.StartScene);
        for (int i = 0; i < 120; i++) r.Step();
        objects = menu.Count;
        int menuProblems = r.Problems.Count;
        lock (log) log.Add("---- Play Offline: the Overworld ----");

        // Play Offline, as the menu's button does: the session controller loads the game scene with no session
        var session = r.Scenes.SelectMany(sc => sc.Entities).Select(e => e.GetComponents<Behaviour>().FirstOrDefault(b => b.GetType().Name == "SessionController"))
            .FirstOrDefault(b => b != null);
        Expect.That(session != null, "the menu has a SessionController");
        session.GetType().GetMethod("PlayOffline")!.Invoke(session, [null]);
        for (int i = 0; i < 10 && SceneManager.GetActiveScene()?.name != "Overworld"; i++) r.Step();
        var world = SceneManager.GetActiveScene();
        Expect.Equal("Overworld", world?.name, "Play Offline loads the Overworld");
        for (int i = 0; i < 120; i++) r.Step();
        worldObjects = world.Count;

        // walking: W held for two seconds, read as the player reads the keyboard; the bard goes forward on the ground
        var bard = r.Scenes.SelectMany(sc => sc.Entities).Select(e => e.GetComponents<Behaviour>().FirstOrDefault(b => b.GetType().Name == "PlayerController"))
            .FirstOrDefault(b => b != null);
        Expect.That(bard != null, "a PlayerController in the Overworld");
        // the body the controller drives (Bards keeps it on "Player View", beside the controller's object)
        var body = (bard.GetType().GetProperty("Body")?.GetValue(bard) as Kettle.Physics.Rigidbody)?.transform ?? bard.transform;
        var start = body.position;
        Kettle.Platform.Keyboard.Hold(26, true);   // W
        try { for (int i = 0; i < 120; i++) { InputDevices.Read(); r.Step(); } }
        finally { Kettle.Platform.Keyboard.ReleaseHeld(); InputDevices.Read(); }
        var end = body.position;
        walked = new Vector2(end.X - start.X, end.Z - start.Z).Length();
        lock (log) log.Add($"---- walked {walked:F2} m: {start} → {end} ----");
        Expect.That(walked > 4, $"holding W walks the bard (its pace is 3.5 m/s) ({start} → {end})");
        Expect.That(MathF.Abs(end.Y - start.Y) < 3, $"on the ground, not through it or flung ({start.Y:F2} → {end.Y:F2})");
        problems = r.Problems.ToList();
        worldProblems = problems.Count - menuProblems;
    }
}
