using System.Numerics;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>No pipeline is compiled while a scene plays (each one is a hitch on the frame that makes it): after the
/// first frames, <see cref="SceneRenderer.PipelinesBuiltWhileDrawing"/> stays where it is, while the camera moves and a
/// surface detail is switched on and off.</summary>
static class PipelineChecks
{
    const int W = 320, H = 180;

    [Check("render-pipelines-warm", Order = 44)]
    static void Warm()
    {
        int beforeNew = SceneRenderer.PipelinesBuiltWhileDrawing;
        using var rr = RenderChecks.NewRenderer(W, H, "games/Meadow");
        Expect.Equal(beforeNew, SceneRenderer.PipelinesBuiltWhileDrawing, "making a renderer isn't drawing");
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Load(Paths.Of("games/Meadow/scenes/meadow.scene.json")), "meadow");
        var mat = new Material(Shader.Find("Kettle/Flat Lit")) { name = "floor" };
        mat.SetColor("_BaseColor", new Color(0.8f, 0.75f, 0.65f));
        var wall = scene.Spawn("Wall");
        wall.transform.position = new Vector3(0, 0, 2);
        wall.AddComponent<MeshFilter>().sharedMesh = FlatLitChecks.Wall();
        wall.AddComponent<MeshRenderer>().sharedMaterial = mat;

        var into = new byte[W * H * 4];
        for (int f = 0; f < 3; f++) { r.Step(); rr.RenderAndRead(scene, into); }
        int warm = SceneRenderer.PipelinesBuiltWhileDrawing;
        for (int f = 0; f < 12; f++)
        {
            var eye = new Vector3(MathF.Sin(f * 0.5f) * 3, 1.6f, -4 + f * 0.2f);
            rr.SetCamera(eye, RenderChecks.Look(eye, new Vector3(0, 1, 2)), 50);
            mat.SetFloat("_Tiles", f % 4 < 2 ? 1 : 0);   // Meadow's tiles: a variant of its own, made with the details
            r.Step();
            rr.RenderAndRead(scene, into);
        }
        int after = SceneRenderer.PipelinesBuiltWhileDrawing - warm;
        Expect.Equal(0, after, "pipelines compiled after the first 3 frames");
        Note.Add($"{warm - beforeNew} pipeline(s) made in the first 3 frames, 0 in the 12 after (camera moving, a detail on and off)");
    }
}
