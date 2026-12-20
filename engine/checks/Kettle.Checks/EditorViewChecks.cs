using System.Numerics;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>The editor's view (SceneRenderer.SetView) as Unity's scene view: a camera of its own with cameraType
/// SceneView, matching the view, for which RenderPipelineManager's camera callbacks fire. Bards' ScatterField,
/// GrassField and GroundDetail draw from beginCameraRendering for the camera they're given (culled by its frustum,
/// RenderParams.camera set to it), so they show in the editor only through that camera.</summary>
static class EditorViewChecks
{
    const int W = 320, H = 180;

    // what ScatterField.Draw does: skip preview and reflection cameras, cull by the camera's frustum, aim the copies at it
    static Mesh cube;
    static Matrix4x4[] props;
    static RenderParams rp;
    static readonly Plane[] planes = new Plane[6];
    static readonly List<(CameraType type, Vector3 at, float fov)> seen = new();
    static int submitted;

    static void Scatter(ScriptableRenderContext context, Camera cam)
    {
        if (cam == null || cam.cameraType == CameraType.Preview || cam.cameraType == CameraType.Reflection) return;
        if (seen.Count < seen.Capacity) seen.Add((cam.cameraType, cam.transform.position, cam.fov));
        GeometryUtility.CalculateFrustumPlanes(cam, planes);
        if (!GeometryUtility.TestPlanesAABB(planes, new Bounds(new Vector3(0, 0.5f, 30), new Vector3(8, 1, 8)))) return;
        rp.camera = cam;
        Graphics.RenderMeshInstanced(rp, cube, 0, props);
        submitted++;
    }

    [Check("render-editor-view", Order = 43)]
    static void EditorView()
    {
        using var rr = RenderChecks.NewRenderer(W, H);
        rr.TemporalAntialiasing = false;
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
        var game = scene.Entities.First(e => e.name == "Camera").GetComponent<Camera>();
        // the field: a patch of copies 30 m down +Z, with the game camera turned away from it, so only the editor's view
        // looks at it
        game.transform.rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
        cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx") ?? throw new CheckFailed("no built-in cube");
        props = new Matrix4x4[64];
        for (int i = 0; i < props.Length; i++)
            props[i] = Matrix4x4.CreateScale(0.6f) * Matrix4x4.CreateTranslation(-3.5f + i % 8, 0.3f, 26.5f + i / 8);
        rp = new RenderParams(new Material(Shader.Find("Universal Render Pipeline/Lit")) { color = new Color(0.8f, 0.3f, 0.1f) });
        seen.Clear(); seen.Capacity = 8;

        // the editor's view, as SceneCamera makes it: from behind and above, looking at the field
        var eye = new Vector3(0, 6, 12);
        var view = Matrix4x4.CreateLookAtLeftHanded(eye, new Vector3(0, 0, 30), Vector3.UnitY);
        var proj = Matrix4x4.CreatePerspectiveFieldOfViewLeftHanded(50 * MathF.PI / 180, (float)W / H, 0.1f, 2000);
        rr.SetView(view, proj, eye);
        var bare = rr.RenderAndRead(scene);   // nothing listening yet
        RenderPipelineManager.beginCameraRendering += Scatter;
        try
        {
            seen.Clear(); submitted = 0;
            var field = rr.RenderAndRead(scene);
            Expect.That(seen.Count == 1 && seen[0].type == CameraType.SceneView, $"the callbacks fire for one SceneView camera: {string.Join(", ", seen)}");
            Expect.That(Vector3.Distance(seen[0].at, eye) < 1e-3f && MathF.Abs(seen[0].fov - 50) < 0.05f, $"where the view is, with its lens: {seen[0].at}, {seen[0].fov:F2}°");
            int drawn = Changed(bare, field);
            Expect.That(submitted == 1 && drawn > 300, $"the field draws in the editor's view: {submitted} submitted, {drawn} px");
            var sv = rr.SceneViewCamera;
            Expect.That(sv != null && Camera.main == game && Array.IndexOf(Camera.allCameras, sv) < 0, "the view's camera is never Camera.main or among allCameras");

            // nothing allocated a frame
            var into = new byte[W * H * 4];
            long bytes = 0;
            seen.Clear();
            for (int f = 0; f < 13; f++)
            {
                r.Step();
                long at = GC.GetAllocatedBytesForCurrentThread();
                rr.RenderAndRead(scene, into);
                if (f >= 3) bytes += GC.GetAllocatedBytesForCurrentThread() - at;
                seen.Clear();
            }
            Expect.That(bytes <= 1024, $"10 frames allocate {bytes} B");

            // the game's view again: the game camera's callbacks, which look away from the field
            rr.UseSceneCamera();
            seen.Clear(); submitted = 0;
            rr.RenderAndRead(scene);
            Expect.That(seen.Count == 1 && seen[0].type == CameraType.Game && submitted == 0, $"the game's view: the game camera, the field culled ({submitted} submitted)");
            Note.Add($"the field: {drawn} px in the editor's view (its SceneView camera), culled in the game's; {bytes} B over 10 frames");
        }
        finally { RenderPipelineManager.beginCameraRendering -= Scatter; rr.UseSceneCamera(); }
    }

    static int Changed(byte[] a, byte[] b)
    {
        int k = 0;
        for (int i = 0; i < a.Length; i += 4) if (Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]) >= 12) k++;
        return k;
    }
}
