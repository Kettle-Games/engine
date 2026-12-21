using System.Numerics;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>A game's data object with a mesh and materials, as a scatter kind holds them.</summary>
sealed class OverlayKind
{
    public string name = "crate";
    public Mesh[] meshes;
    public Material[] materials;
}

/// <summary>
/// The viewport overlay shells use instead of the renderer's own types (docs/Shells.md): a look found in a game's data
/// object and drawn at a matrix in the editor's view only, a live object's drawn box, and a scene camera's view with its
/// own projection. Nothing allocated a frame while drawing a look.
/// </summary>
static class ViewOverlayChecks
{
    const int W = 320, H = 180;

    static int Changed(byte[] a, byte[] b)
    {
        int k = 0;
        for (int i = 0; i < a.Length; i += 4) if (Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]) >= 12) k++;
        return k;
    }

    [Check("render-view-overlay", Order = 43)]
    static void Overlay()
    {
        using var rr = RenderChecks.NewRenderer(W, H);
        rr.TemporalAntialiasing = false;
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
        var gameCam = scene.Entities.First(e => e.name == "Camera");
        gameCam.transform.rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);   // turned away from the ghost

        // the look: the first mesh and the materials among a data object's fields
        var cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx") ?? throw new CheckFailed("no built-in cube");
        var mat = new Material(Shader.Find("Universal Render Pipeline/Lit")) { color = new Color(0.9f, 0.2f, 0.6f) };
        var look = SceneRenderer.LookOf(new OverlayKind { meshes = [null, cube], materials = [mat] });
        Expect.That(!look.IsEmpty && look.Bounds.size == cube.bounds.size, $"the look: the kind's mesh ({look.Bounds.size})");
        Expect.That(look.Vertices().Length == cube.vertexCount, "and its vertices, for a hull");
        Expect.That(SceneRenderer.LookOf(new OverlayKind()).IsEmpty && SceneRenderer.LookOf(null).IsEmpty, "no mesh: an empty look");

        // drawn in the editor's view
        var eye = new Vector3(0, 6, 12);
        var view = Matrix4x4.CreateLookAtLeftHanded(eye, new Vector3(0, 0, 30), Vector3.UnitY);
        var proj = Matrix4x4.CreatePerspectiveFieldOfViewLeftHanded(50 * MathF.PI / 180, (float)W / H, 0.1f, 2000);
        var at = Matrix4x4.CreateScale(2) * Matrix4x4.CreateTranslation(0, 1, 26);
        byte[] Frame() { var px = rr.RenderAndRead(scene); r.Step(); return px; }   // a frame, then the next one's step (as the editor runs)
        rr.SetView(view, proj, eye);
        Frame();
        var bare = Frame();
        rr.DrawInView(look, at);
        var ghost = Frame();
        int drawn = Changed(bare, ghost);
        Expect.That(drawn > 300, $"the look draws in the editor's view: {drawn} px");
        int after = Changed(bare, Frame());
        Expect.That(after == 0, $"for that frame only ({after} px differ the next)");

        // never in the game's camera, even turned to look at it
        rr.UseSceneCamera();
        gameCam.transform.rotation = Quaternion.Identity;
        gameCam.transform.position = new Vector3(0, 3, 14);
        Frame();
        var game = Frame();
        rr.DrawInView(look, at);
        Expect.That(Changed(game, Frame()) == 0, "no editor's view: nothing drawn in the game's");

        // a live object's drawn box; nothing for one that draws nothing
        var drawnThing = scene.Entities.First(e => e.GetComponent<Renderer>() != null);
        Expect.That(SceneRenderer.TryLocalBounds(scene, drawnThing.id, out var box) && box.size.Length() > 0, $"{drawnThing.name}'s box: {box.size}");
        Expect.That(!SceneRenderer.TryLocalBounds(scene, gameCam.id, out _), "a camera draws no box");
        Expect.That(!SceneRenderer.TryLocalBounds(scene, ObjectId.None, out _), "nor an object that isn't there");

        // looking through the game's camera: where it is and its own lens
        Expect.That(SceneRenderer.TryCameraView(scene, gameCam.id, 16 / 9f, out var cv, out var cp, out var ceye), "the camera's view");
        Expect.That(Vector3.Distance(ceye, new Vector3(0, 3, 14)) < 1e-4f, $"from where it is ({ceye})");
        var cam = gameCam.GetComponent<Camera>();
        float m22 = 1 / MathF.Tan(cam.fov * MathF.PI / 360);
        Expect.That(MathF.Abs(cp.M22 - m22) < 1e-3f, $"with its field of view ({cp.M22:F3} against {m22:F3})");
        Expect.That(Vector3.Distance(Vector3.Transform(ceye + Vector3.UnitZ, cv), new Vector3(0, 0, 1)) < 1e-4f, "looking down its +z");
        Expect.That(!SceneRenderer.TryCameraView(scene, drawnThing.id, 1, out _, out _, out _), "no camera, no view");

        // nothing allocated a frame drawing a look
        rr.SetView(view, proj, eye);
        var into = new byte[W * H * 4];
        long bytes = 0;
        for (int f = 0; f < 13; f++)
        {
            r.Step();
            long b0 = GC.GetAllocatedBytesForCurrentThread();
            rr.DrawInView(look, at);
            rr.RenderAndRead(scene, into);
            if (f >= 3) bytes += GC.GetAllocatedBytesForCurrentThread() - b0;
        }
        rr.UseSceneCamera();
        Expect.That(bytes <= 1024, $"10 frames allocate {bytes} B");
        Note.Add($"a kind's look drawn in the editor's view only ({drawn} px); boxes and a camera's view by id; {bytes} B over 10 frames");
    }
}
