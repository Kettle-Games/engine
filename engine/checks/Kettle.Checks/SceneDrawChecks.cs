using System.Numerics;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Every loaded scene is drawn, as in Unity: DontDestroyOnLoad's objects and additively loaded scenes too.</summary>
static class SceneDrawChecks
{
    const int W = 320, H = 180;

    static int Red(byte[] px) { int n = 0; for (int i = 0; i < px.Length; i += 4) if (px[i] > px[i + 1] * 2 && px[i] > px[i + 2] * 2 && px[i] > 60) n++; return n; }

    [Check("render-all-scenes", Order = 42)]
    static void AllScenes()
    {
        using var rr = RenderChecks.NewRenderer(W, H);
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
        var eye = new Vector3(0, 1.6f, -6);
        rr.SetCamera(eye, RenderChecks.Look(eye, new Vector3(0, 1, 0)), 50);
        var cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx") ?? throw new CheckFailed("no built-in cube");
        var red = new Material(Shader.Find("Universal Render Pipeline/Lit")) { color = new Color(0.9f, 0.05f, 0.05f) };
        r.Step();
        int before = Red(rr.RenderAndRead(scene));

        // a cube kept across loads (moved to the persistent scene) still draws
        var kept = scene.Spawn("Kept");
        kept.transform.position = new Vector3(-1.2f, 1, 0);
        kept.AddComponent<MeshFilter>().sharedMesh = cube;
        kept.AddComponent<MeshRenderer>().sharedMaterial = red;
        scene.MoveTo(kept, r.PersistentScene);
        r.Step();
        Expect.That(kept.scene == r.PersistentScene, "the cube is in DontDestroyOnLoad");
        int persistent = Red(rr.RenderAndRead(scene));
        Expect.That(persistent > before + 200, $"DontDestroyOnLoad's cube draws: {persistent} red px (was {before})");

        // and a second scene's
        var other = r.Load(SceneFormat.Read("{\"kettle\": \"scene\", \"version\": 2, \"name\": \"Other\", \"objects\": []}", "other"), "other");
        var second = other.Spawn("Second");
        second.transform.position = new Vector3(1.2f, 1, 0);
        second.AddComponent<MeshFilter>().sharedMesh = cube;
        second.AddComponent<MeshRenderer>().sharedMaterial = red;
        r.Step();
        var px = rr.RenderAndRead(scene);
        GpuDevice.WritePng(Paths.Of("docs/status/render/all-scenes.png"), px, W, H);
        int both = Red(px);
        Expect.That(both > persistent + 200, $"a second scene's cube draws: {both} red px");
        Note.Add($"red px: {before} alone, {persistent} with DontDestroyOnLoad's cube, {both} with a second scene's");
    }
}
