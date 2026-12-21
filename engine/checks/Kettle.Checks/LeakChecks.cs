using Kettle.Pipeline;
using Kettle.Platform;

namespace Kettle.Checks;

/// <summary>The leak report (Godot study L21): native things counted alive while made and not freed, and a game's
/// scripts collected once their runtime and script host are let go, even when they subscribed to static events.</summary>
static class LeakChecks
{
    const string Script = """
        using Kettle;
        public sealed class Listener : Behaviour
        {
            public static int heard;
            protected override void Awake()
            {
                Application.focusChanged += Focus;
                Application.quitting += () => heard += 100;   // a lambda: its method is the script's too
                SceneManager.sceneLoaded += (s, mode) => heard += 10;
            }
            void Focus(bool on) => heard++;
        }
        """;

    const string Scene = """
        {"kettle": "scene", "version": 2, "name": "Leak", "objects": [
          {"$id": "7300000000000001", "name": "Ear", "components": [
            {"$type": "Transform", "$id": "7300000010000001"},
            {"$type": "Listener", "$id": "7300000010000002"}
          ]}
        ]}
        """;

    [Check("leak-report", Order = 60)]
    static void Report()
    {
        // counted: made and not freed shows by kind, freed shows nothing
        var before = Leaks.Counts();
        if (Kettle.Physics.PhysicsModule.Available)
        {
            var world = new Kettle.Physics.PhysicsWorld(64);
            Expect.Equal("1 physics world", Leaks.Since(before), "a world made and not freed");
            world.Dispose();
            world.Dispose();   // twice is once
            Expect.Equal(null, Leaks.Since(before), "freed");
        }

        // a script's handlers on static events don't keep its assembly once the runtime and host are let go
        var gone = RunAndLetGo();
        // (beyond what was alive before it: the checks' shared GPU renderer lives until the runner's end)
        string report = Leaks.Report();
        Expect.That(Leaks.Since(before) == null && report?.Contains("still held") != true, "nothing alive and no script held: " + report);
        Expect.That(!gone.IsAlive, "the script's load context was collected");
        Application.SetFocus(true);   // no handler of the gone script is left to run
        Note.Add("a physics world counted; a script that subscribed to Application and SceneManager events collected after Dispose");
    }

    // its own frame, so no local keeps the script's objects alive
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static WeakReference RunAndLetGo()
    {
        string dir = Paths.Scratch("leak-report");
        File.WriteAllText(Path.Combine(dir, "Listener.cs"), Script);
        var refs = new[] { typeof(Behaviour).Assembly, typeof(PlatformInfo).Assembly }.Select(a => a.Location);
        var host = new ScriptHost(dir, "LeakCheck", refs);
        var asm = host.Load();
        Expect.That(asm != null, "the script compiles: " + string.Join("; ", host.Errors));
        var r = new Runtime { Deterministic = true };
        r.Types.Register(asm);
        r.Load(SceneFormat.Read(Scene), "leak.scene.json");
        r.Step(1);
        var heard = asm.GetType("Listener")!.GetField("heard")!;
        int was = (int)heard.GetValue(null)!;
        Application.SetFocus(false);
        Expect.Equal(was + 1, (int)heard.GetValue(null)!, "the script heard the focus change");
        r.Dispose();
        host.Dispose();
        return host.Previous;
    }
}
