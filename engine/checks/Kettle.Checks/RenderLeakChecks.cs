using Kettle.Pipeline;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Render's static hooks don't keep a finished game's scripts: RenderPipelineManager's events forget a
/// script's handlers (ScriptHandlers) and a queued Graphics.Blit holds its runtime weakly and lets its material go.</summary>
static class RenderLeakChecks
{
    const string Script = """
        using Kettle;
        using Kettle.Render;
        public sealed class Watcher : Behaviour
        {
            public static int heard;
            Material sim;
            RenderTexture rt;
            protected override void Awake()
            {
                RenderPipelineManager.beginContextRendering += (c, cams) => heard++;
                RenderPipelineManager.endContextRendering += (c, cams) => heard++;
                RenderPipelineManager.beginCameraRendering += Camera;
                RenderPipelineManager.endCameraRendering += Camera;
                sim = new Material(Shader.Find("Hidden/Kettle/Ground Fog Sim"));
                rt = new RenderTexture(8, 8, 0);
            }
            void Camera(ScriptableRenderContext c, Kettle.Render.Camera cam) => heard++;
            protected override void Update() => Graphics.Blit(null, rt, sim);
        }
        """;

    const string Scene = """
        {"kettle": "scene", "version": 2, "name": "RenderLeak", "objects": [
          {"$id": "7310000000000001", "name": "Eye", "components": [
            {"$type": "Transform", "$id": "7310000010000001"},
            {"$type": "Watcher", "$id": "7310000010000002"}
          ]}
        ]}
        """;

    [Check("render-script-handlers", Order = 61)]
    static void Handlers()
    {
        var gone = RunAndLetGo();
        for (int i = 0; i < 10 && gone.IsAlive; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
        Expect.That(!gone.IsAlive, "the script's load context was collected (its render handlers and queued blit let go)");
        Note.Add("a script on RenderPipelineManager's four events, blitting each step, collected after Dispose");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static WeakReference RunAndLetGo()
    {
        string dir = Paths.Scratch("render-script-handlers");
        File.WriteAllText(Path.Combine(dir, "Watcher.cs"), Script);
        var refs = new[] { typeof(Behaviour).Assembly, typeof(PlatformInfo).Assembly, typeof(Graphics).Assembly }.Select(a => a.Location);
        var host = new ScriptHost(dir, "RenderLeakCheck", refs);
        var asm = host.Load();
        Expect.That(asm != null, "the script compiles: " + string.Join("; ", host.Errors));
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        r.Types.Register(asm);
        r.Load(SceneFormat.Read(Scene), "render-leak.scene.json");
        r.Step(1);
        r.Step(1);
        Expect.That(Graphics.BlitsQueued > 0, "the script's blits are queued");
        r.Dispose();
        host.Dispose();
        Expect.That(Graphics.BlitsQueued == 0, "its runtime gone, its blits are too");
        return host.Previous;
    }
}
