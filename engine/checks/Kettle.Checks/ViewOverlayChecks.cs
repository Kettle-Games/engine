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
/// own projection, by id in the scene the renderer last drew. Nothing allocated a frame while drawing a look.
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

        // an object's drawn box in the scene the renderer last drew, alone or with its children; nothing for one
        // that draws nothing
        var drawnThing = scene.Entities.First(e => e.GetComponent<Renderer>() != null);
        Expect.That(rr.TryBounds(drawnThing.id, false, out var box) && box.size.Length() > 0, $"{drawnThing.name}'s box: {box.size}");
        var own = drawnThing.GetComponent<Renderer>().bounds;
        Expect.That(Vector3.Distance(box.center, own.center) < 1e-4f && Vector3.Distance(box.size, own.size) < 1e-4f, "in world space");
        var holder = scene.Spawn("Holder");
        holder.transform.position = new Vector3(40, 0, 0);
        var child = scene.Spawn("Child");
        child.transform.SetParent(holder.transform, false);
        child.transform.localPosition = new Vector3(0, 0, 5);
        child.AddComponent<MeshFilter>().sharedMesh = cube;
        child.AddComponent<MeshRenderer>().sharedMaterial = mat;
        Frame();
        Expect.That(!rr.TryBounds(holder.id, false, out _), "a holder alone draws nothing");
        Expect.That(rr.TryBounds(holder.id, true, out var held) && Vector3.Distance(held.center, new Vector3(40, 0, 5)) < 1e-3f,
            $"with its children, their box ({held.center})");
        Expect.That(!rr.TryBounds(gameCam.id, true, out _), "a camera draws no box");
        Expect.That(!rr.TryBounds(ObjectId.None, false, out _), "nor an object that isn't there");

        // looking through the game's camera: where it is and its own lens
        Expect.That(rr.TryCameraView(gameCam.id, 16 / 9f, out var cv, out var cp, out var ceye), "the camera's view");
        Expect.That(Vector3.Distance(ceye, new Vector3(0, 3, 14)) < 1e-4f, $"from where it is ({ceye})");
        var cam = gameCam.GetComponent<Camera>();
        float m22 = 1 / MathF.Tan(cam.fov * MathF.PI / 360);
        Expect.That(MathF.Abs(cp.M22 - m22) < 1e-3f, $"with its field of view ({cp.M22:F3} against {m22:F3})");
        Expect.That(Vector3.Distance(Vector3.Transform(ceye + Vector3.UnitZ, cv), new Vector3(0, 0, 1)) < 1e-4f, "looking down its +z");
        Expect.That(!rr.TryCameraView(drawnThing.id, 1, out _, out _, out _), "no camera, no view");
        Object.Destroy(holder);   // its child with it

        // a tinted ghost: the look in another colour
        rr.SetView(view, proj, eye);
        Frame();
        rr.DrawInView(look, at);
        var pink = Frame();
        rr.DrawInView(look, at, new Color(0.1f, 0.8f, 0.2f));
        var green = Frame();
        int tinted = Changed(pink, green);
        Expect.That(tinted > 300, $"a tint recolours it: {tinted} px");

        // nothing allocated a frame drawing a look
        var into = new byte[W * H * 4];
        long bytes = 0, queued = 0;
        var tint = new Color(0.1f, 0.8f, 0.2f, 0.5f);
        var frames = new System.Text.StringBuilder();   // which frames allocated, and where (macOS saw 6856 B in 10)
        for (int f = 0; f < 13; f++)
        {
            r.Step();
            long b0 = GC.GetAllocatedBytesForCurrentThread();
            rr.DrawInView(look, at);
            rr.DrawInView(look, at * Matrix4x4.CreateTranslation(4, 0, 0), tint);
            long b1 = GC.GetAllocatedBytesForCurrentThread();
            rr.RenderAndRead(scene, into);
            long b2 = GC.GetAllocatedBytesForCurrentThread();
            if (f < 3) continue;
            bytes += b2 - b0; queued += b1 - b0;
            if (b2 > b0) frames.Append($" {f}:{b1 - b0}+{b2 - b1}");
        }
        rr.UseSceneCamera();
        Expect.That(bytes <= 1024, $"10 frames allocate {bytes} B ({queued} B queuing the looks; frame:queuing+drawing{frames})");
        Note.Add($"a kind's look drawn in the editor's view only ({drawn} px), tinted ({tinted} px); boxes (with children) and a camera's view by id; {bytes} B over 10 frames");
    }
}
