using System.Numerics;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Where the view reaches past the sun's shadow cascades, the ground is lit: no dark wedges from
/// sampling the shadow atlas outside a cascade's tile.</summary>
static class ShadowEdgeChecks
{
    const int W = 960, H = 400;

    [Check("render-shadow-edges", Order = 36)]
    static void ShadowEdges()
    {
        using var rr = RenderChecks.NewRenderer(W, H);
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Load(Paths.Of("games/Meadow/scenes/meadow.scene.json")), "meadow");
        // open ground to the horizon with nothing on it: any darkening by the sun's shadows is wrong
        scene.Find("World/Ground").transform.localScale = new Vector3(400, 1, 400);
        foreach (var e in scene.Entities)
            if (e.name is "Oak" or "Player") e.transform.localPosition += new Vector3(0, -5000, 0);
        scene.Find("Sun").transform.localEulerAngles = new Vector3(12, -60, 0);   // low sun: long light-space reach

        var shots = new (string name, Matrix4x4 view, Matrix4x4 proj, Vector3 eye)[]
        {
            EditorView("editor", new Vector3(0, 0, 0), 35, 12, 30, panels: true),
            EditorView("editor-low", new Vector3(5, 0, 20), 200, 3, 8, panels: true),
            EditorView("wide", new Vector3(0, 0, 0), 80, 20, 60, panels: false),
            TopDown("top", new Vector3(0, 0, 0), 6),
        };
        int worst = 0; string worstName = "";
        var dir = Paths.Scratch("shadow-edges");
        foreach (var (name, view, proj, eye) in shots)
        {
            rr.SetView(view, proj, eye);
            rr.ShadowCascades = 4;
            var on = rr.RenderAndRead(scene);
            rr.ShadowCascades = 0;
            var off = rr.RenderAndRead(scene);
            rr.ShadowCascades = 4;
            GpuDevice.WritePng(Path.Combine(dir, name + ".png"), on, W, H);
            int darker = 0;
            for (int i = 0; i < on.Length; i += 4)
                if ((on[i] + on[i + 1] + on[i + 2]) - (off[i] + off[i + 1] + off[i + 2]) < -24) darker++;
            if (darker > worst) { worst = darker; worstName = name; }
            Expect.That(darker <= W * H / 2000, $"{name}: {darker} pixels of open ground darkened by shadows");
        }
        rr.UseSceneCamera();

        // an overlay camera draws with the main view's cascades: the overlay looks back the way the main camera
        // came, at ground none of the cascades cover
        var mainObject = scene.Find("Camera");
        var main = mainObject.GetComponent<Camera>();
        mainObject.transform.localPosition = new Vector3(0, 2, 0);
        mainObject.transform.rotation = RenderChecks.Look(new Vector3(0, 2, 0), new Vector3(0, 0, 10));
        var overlayObject = scene.Spawn("Overlay");
        overlayObject.transform.position = new Vector3(0, 2, 0);
        overlayObject.transform.rotation = RenderChecks.Look(new Vector3(0, 2, 0), new Vector3(0, 0, -10));
        var overlay = overlayObject.AddComponent<Camera>();
        overlay.GetUniversalAdditionalCameraData().renderType = CameraRenderType.Overlay;
        main.GetUniversalAdditionalCameraData().cameraStack.Add(overlay);
        var stackOn = rr.RenderAndRead(scene);
        rr.ShadowCascades = 0;
        var stackOff = rr.RenderAndRead(scene);
        rr.ShadowCascades = 4;
        GpuDevice.WritePng(Path.Combine(dir, "overlay.png"), stackOn, W, H);
        GpuDevice.WritePng(Paths.Of("docs/status/render/shadow-edges.png"), stackOn, W, H);
        int overlayDark = 0, changed = 0;
        for (int i = 0; i < stackOn.Length; i += 4)
        {
            int d = (stackOn[i] + stackOn[i + 1] + stackOn[i + 2]) - (stackOff[i] + stackOff[i + 1] + stackOff[i + 2]);
            if (d < -24) overlayDark++;
            if (d != 0) changed++;
        }
        Expect.That(overlayDark <= W * H / 2000, $"overlay camera's ground: {overlayDark} pixels darkened outside the cascades");
        main.GetUniversalAdditionalCameraData().cameraStack.Remove(overlay);
        Object.Destroy(overlayObject);

        // the fix mustn't lose real shadows: the oak still casts one
        foreach (var e in scene.Entities)
            if (e.name is "Oak") e.transform.localPosition -= new Vector3(0, -5000, 0);
        var (_, v2, p2, e2) = (EditorView("oak", new Vector3(3, 0, 2), 35, 30, 6, panels: true));
        rr.SetView(v2, p2, e2);
        var shadowed = rr.RenderAndRead(scene);
        GpuDevice.WritePng(Path.Combine(dir, "oak.png"), shadowed, W, H);
        rr.ShadowCascades = 0;
        var flat = rr.RenderAndRead(scene);
        rr.ShadowCascades = 4;
        rr.UseSceneCamera();
        int cast = 0;
        for (int i = 0; i < shadowed.Length; i += 4)
            if ((shadowed[i] + shadowed[i + 1] + shadowed[i + 2]) - (flat[i] + flat[i + 1] + flat[i + 2]) < -24) cast++;
        Expect.That(cast > 200, $"the oak's shadow: {cast} pixels");
        Note.Add($"4 editor views: at most {worst} px darkened{(worst > 0 ? $" ({worstName})" : "")}; an overlay camera outside the cascades: {overlayDark} px darkened ({changed} changed); the oak still casts {cast} px");
    }

    /// <summary>The editor's camera: an off-centre frustum whose middle is a view rectangle left of docked panels.</summary>
    static (string, Matrix4x4, Matrix4x4, Vector3) EditorView(string name, Vector3 pivot, float yaw, float pitch, float distance, bool panels)
    {
        float y = yaw * MathF.PI / 180, p = pitch * MathF.PI / 180;
        var forward = new Vector3(MathF.Sin(y) * MathF.Cos(p), -MathF.Sin(p), MathF.Cos(y) * MathF.Cos(p));
        var eye = pivot - forward * distance;
        var view = Matrix4x4.CreateLookAtLeftHanded(eye, pivot, Vector3.UnitY);
        // the view rectangle: the window less a 300-point panel on the right and 120 at the bottom
        var vc = panels ? new Vector2((W - 300) / 2f, (H - 120) / 2f) : new Vector2(W / 2f, H / 2f);
        float viewH = panels ? H - 120 : H;
        float near = Math.Clamp(distance * 0.005f, 0.02f, 1), far = Math.Max(2000, distance * 20);
        float s = near * MathF.Tan(50 * MathF.PI / 360) / (viewH / 2);
        var proj = Matrix4x4.CreatePerspectiveOffCenterLeftHanded(-vc.X * s, (W - vc.X) * s, -(H - vc.Y) * s, vc.Y * s, near, far);
        return (name, view, proj, eye);
    }

    static (string, Matrix4x4, Matrix4x4, Vector3) TopDown(string name, Vector3 pivot, float zoom)
    {
        var eye = pivot + new Vector3(0, 500, 0);
        var view = Matrix4x4.CreateLookAtLeftHanded(eye, pivot, Vector3.UnitZ);
        var vc = new Vector2((W - 300) / 2f, (H - 120) / 2f);
        var proj = Matrix4x4.CreateOrthographicOffCenterLeftHanded(-vc.X / zoom, (W - vc.X) / zoom, -(H - vc.Y) / zoom, vc.Y / zoom, 0.1f, 2000);
        return (name, view, proj, eye);
    }
}
