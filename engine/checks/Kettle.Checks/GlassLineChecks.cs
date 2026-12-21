using System.Numerics;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Bards' radial wheels: a LineRenderer on "Kettle/Frosted Line" draws a wedge of frosted glass (an arc with
/// round ends from <c>_GlassArc</c> in its own space) over the finished picture, in front of everything.</summary>
static class GlassLineChecks
{
    const int W = 480, H = 270;

    static int Changed(byte[] a, byte[] b)
    {
        int k = 0;
        for (int i = 0; i < a.Length; i += 4) if (Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]) >= 12) k++;
        return k;
    }

    [Check("render-frosted-line", Order = 43)]
    static void GlassLine()
    {
        using var rr = RenderChecks.NewRenderer(W, H);
        rr.TemporalAntialiasing = false;
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
        var eye = new Vector3(0, 1.5f, -4);
        rr.SetCamera(eye, RenderChecks.Look(eye, new Vector3(0, 1.5f, 0)), 50);
        int logged = 0;
        void Count(string level, string line) { if (line.Contains("Glass Line")) logged++; }
        Log.Written += Count;
        try
        {
            byte[] Draw() { r.Step(); return rr.RenderAndRead(scene); }
            var bare = Draw();

            // a wheel's wedge as RadialMenu makes one: points along the arc in its own space, facing its Z
            var wheel = scene.Spawn("Wheel");
            wheel.transform.position = new Vector3(0, 1.5f, -1);
            var seg = scene.Spawn("Segment");
            seg.transform.SetParent(wheel.transform, false);
            var lr = seg.AddComponent<LineRenderer>();
            lr.useWorldSpace = false;
            lr.alignment = LineAlignment.TransformZ;
            lr.numCapVertices = 4;
            const float Radius = 0.8f, Thickness = 0.3f, Centre = 90, Aperture = 70;
            lr.positionCount = 12;
            for (int j = 0; j < 12; j++)
            {
                float a = (Centre - Aperture / 2 + Aperture * j / 11f) * MathF.PI / 180;
                lr.SetPosition(j, new Vector3(MathF.Cos(a), MathF.Sin(a), 0) * Radius);
            }
            lr.startWidth = lr.endWidth = Thickness * 1.12f;
            lr.startColor = lr.endColor = new Color(0.9f, 0.95f, 1f, 0.25f);
            lr.sharedMaterial = new Material(Shader.Find("Kettle/Frosted Line")) { name = "Glass Line" };
            var block = new MaterialPropertyBlock();
            block.SetVector("_GlassArc", new Vector4(Centre * MathF.PI / 180, Aperture / 2 * MathF.PI / 180, Radius, Thickness / 2));
            block.SetMatrix("_GlassWorldToLocal", Matrix4x4.Identity);
            lr.SetPropertyBlock(block);

            // something in front of it: Bards draws the wheels over the world
            var box = scene.Spawn("Box");
            box.transform.position = new Vector3(0, 2.0f, -2.2f);
            box.transform.localScale = new Vector3(0.6f, 0.25f, 0.2f);
            box.AddComponent<Shape>().color = new Color(0.8f, 0.1f, 0.1f);
            var boxOnly = Draw();
            seg.SetActive(false); Draw(); seg.SetActive(true);

            var first = Draw();   // the first frame: no backdrop yet, the plain tint
            Expect.That(rr.GlassLinesDrawn == 1, $"one glass wedge: {rr.GlassLinesDrawn}");
            var frosted = Draw(); Draw();
            frosted = Draw();
            GpuDevice.WritePng(Paths.Of("docs/status/render/glass-line.png"), frosted, W, H);
            int wedge = Changed(boxOnly, frosted);
            Expect.That(wedge > 800, $"the wedge shows: {wedge} px");
            Expect.That(Changed(first, frosted) > 300, "frosted once the backdrop is kept");

            // its shape: the wedge's middle (straight up from the wheel's centre) changes, the bottom of the circle doesn't
            // the wheel's centre is the picture's; 0.8 m up or down at 3 m is about 77 px (50° fov, 270 px tall)
            int Px(int x, int y, byte[] img)
            {
                int i = (y * W + x) * 4;
                return Math.Abs(img[i] - boxOnly[i]) + Math.Abs(img[i + 1] - boxOnly[i + 1]) + Math.Abs(img[i + 2] - boxOnly[i + 2]);
            }
            int top = Px(W / 2, H / 2 - 77, frosted), bottom = Px(W / 2, H / 2 + 77, frosted);
            Expect.That(bottom < 12, $"only the wedge, not the circle: {bottom} at the bottom ({top} at the top)");
            // in front of the box: the wedge's top, where the box stands, is the glass's, not the box's red
            int i0 = 0, red = 0;   // the box's pixels, and those the glass changed
            for (int i = 0; i < frosted.Length; i += 4)
            {
                if (Math.Abs(boxOnly[i] - bare[i]) + Math.Abs(boxOnly[i + 1] - bare[i + 1]) + Math.Abs(boxOnly[i + 2] - bare[i + 2]) < 40) continue;
                i0++;
                if (Math.Abs(frosted[i] - boxOnly[i]) + Math.Abs(frosted[i + 1] - boxOnly[i + 1]) + Math.Abs(frosted[i + 2] - boxOnly[i + 2]) >= 12) red++;
            }
            Expect.That(red > 300, $"over the box: {red} of {i0} box px under glass");

            // as Bards draws its wheels: the wedge on a layer only an overlay camera stacked on the main one sees
            var main = scene.Entities.First(e => e.name == "Camera").GetComponent<Camera>();
            seg.layer = 9;
            main.cullingMask = ~(1 << 9);
            var hidden = Draw();
            Expect.That(rr.GlassLinesDrawn == 0, $"the main camera leaves the wedge's layer: {rr.GlassLinesDrawn}");
            var overlayObject = scene.Spawn("Instrument Overlay");
            overlayObject.transform.position = eye;
            overlayObject.transform.rotation = RenderChecks.Look(eye, new Vector3(0, 1.5f, 0));
            var overlay = overlayObject.AddComponent<Camera>();
            overlay.fov = 50;
            overlay.cullingMask = 1 << 9;
            overlay.GetUniversalAdditionalCameraData().renderType = CameraRenderType.Overlay;
            main.GetUniversalAdditionalCameraData().cameraStack.Add(overlay);
            Draw(); Draw();
            var stacked = Draw();
            int overlaid = Changed(hidden, stacked);
            Expect.That(rr.GlassLinesDrawn == 1 && overlaid > 800, $"the overlay camera draws it: {rr.GlassLinesDrawn} wedge, {overlaid} px");
            int Band(byte[] img, int y0, int y1)
            {
                int k = 0;
                for (int y = y0; y < y1; y++)
                    for (int x = 0; x < W; x++) if (Px(x, y, img) >= 12) k++;
                return k;
            }
            int above = Band(stacked, H / 2 - 100, H / 2 - 50), below = Band(stacked, H / 2 + 50, H / 2 + 100);
            Expect.That(above > 300 && below == 0, $"from the overlay's view, the same place: {above} px changed round the wedge, {below} round the circle's bottom");

            // nothing allocated a frame
            var into = new byte[W * H * 4];
            long bytes = 0;
            for (int f = 0; f < 13; f++)
            {
                r.Step();
                long at = GC.GetAllocatedBytesForCurrentThread();
                rr.RenderAndRead(scene, into);
                if (f >= 3) bytes += GC.GetAllocatedBytesForCurrentThread() - at;
            }
            Expect.That(bytes <= 1024, $"10 frames allocate {bytes} B");
            Note.Add($"wedge {wedge} px (top {top}, bottom {bottom}); {red} of {i0} box px under glass; {overlaid} px from an overlay camera; {bytes} B over 10 frames");
        }
        finally { Log.Written -= Count; }
        Expect.Equal(0, logged, "no \"not yet\" for the glass line");
    }
}
