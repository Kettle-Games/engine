using System.Numerics;
using Kettle.GameUI;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Milestone 13: the game UI on the renderer's hooks. A frosted graphic (Graphic.frost) shows the renderer's
/// blurred picture of the scene, under the canvas' underlay; a RawImage shows a camera's RenderTexture; and the game
/// UI keeps its own GPU copies of textures (Texture2D.gpu is the renderer's).</summary>
static class GameUiGlassChecks
{
    [Check("gameui-glass", Order = 48)]
    static void Glass()
    {
        const int W = 640, H = 360;
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var ui = GameUiModule.Register(r, GameUiChecks.Text);
        ui.Width = W; ui.Height = H;
        var scene = r.Load(SceneFormat.Load(Paths.Of("games/Meadow/scenes/meadow.scene.json")), "meadow");

        var hud = scene.Spawn("HUD", typeof(Canvas));
        hud.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
        RectTransform Element(string name, Type type, float x, float y, float w, float h)
        {
            var e = scene.Spawn(name, typeof(RectTransform), type);
            var rt = (RectTransform)e.transform;
            rt.SetParent(hud.transform, false);
            rt.anchorMin = rt.anchorMax = rt.pivot = Vector2.Zero;   // bottom left, in canvas pixels
            rt.anchoredPosition = new Vector2(x, y);
            rt.sizeDelta = new Vector2(w, h);
            return rt;
        }
        // a frosted pane over the left half: no tint, the scene behind as it is, only blurred
        var pane = Element("Pane", typeof(Image), 0, 0, W / 2, H).GetComponent<Image>();
        pane.color = new Color(0, 0, 0, 0);
        pane.frost = new UiGlass { Saturation = 1, Brightness = 1, Opacity = 1 };
        // a camera's picture in the bottom right corner
        var shot = Element("Shot", typeof(RawImage), W - 160, 0, 160, 90).GetComponent<RawImage>();
        var camObject = scene.Spawn("Texture camera");
        camObject.transform.position = new Vector3(0, 30, 0);
        camObject.transform.rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);   // looking down at the grass
        var cam = camObject.AddComponent<Camera>();
        var rtex = new RenderTexture(160, 90, 24, RenderTextureFormat.ARGB32) { name = "shot" };
        cam.targetTexture = rtex;
        shot.texture = rtex;

        SceneRenderer rr;
        try { rr = RenderChecks.NewRenderer(W, H); }
        catch (SkipCheck e) { Note.Add("no picture: " + e.Message); return; }
        using (rr)
        using (var overlay = new GameUiOverlay(rr.Device, rr.Shaders, ui.Text, ui.Canvas))
        {
            rr.Overlay = overlay;
            ui.Drawer.Textures = overlay.Resolve;

            hud.SetActive(false);
            r.Step(); overlay.Canvas = ui.Canvas;
            var plain = rr.RenderAndRead(scene);
            Expect.That(!overlay.WantsBackdrop && rr.Backdrop == null, "no glass: no backdrop is made");

            hud.SetActive(true);
            r.Step(); overlay.Canvas = ui.Canvas; rr.Render(scene);   // the texture camera draws once before the UI shows its picture
            r.Step(); overlay.Canvas = ui.Canvas;
            var px = rr.RenderAndRead(scene);
            GpuDevice.WritePng(Paths.Of("docs/status/m13-glass.png"), px, W, H);
            Expect.That(overlay.WantsBackdrop && rr.Backdrop != null, $"glass on the canvas: the renderer makes the blurred backdrop (wants {overlay.WantsBackdrop}, backdrop {rr.Backdrop != null}, {ui.Canvas.ShapeCount} shapes)");

            // blurred: the same colours on average as the scene behind, with less detail
            var (meanPlain, detailPlain) = Stats(plain, W, 20, 20, W / 2 - 40, H - 40);
            var (meanGlass, detailGlass) = Stats(px, W, 20, 20, W / 2 - 40, H - 40);
            Expect.That(Vector3.Distance(meanPlain, meanGlass) < 30, $"the glass shows the scene's colours ({meanGlass} against {meanPlain})");
            Expect.That(detailGlass < detailPlain * 0.6f, $"…blurred ({detailGlass:F2} of detail against {detailPlain:F2})");
            var (meanRight, _) = Stats(px, W, W / 2 + 20, 100, W / 2 - 40, 150);
            var (meanRightPlain, _) = Stats(plain, W, W / 2 + 20, 100, W / 2 - 40, 150);
            Expect.That(Vector3.Distance(meanRight, meanRightPlain) < 3, $"the scene beside the glass is as it was ({meanRight} against {meanRightPlain})");

            // the RawImage shows its camera's picture, not its plain colour
            Expect.That(rtex.gpuTexture != null, "the texture camera drew");
            var (meanShot, detailShot) = Stats(px, W, W - 150, H - 80, 140, 70);
            Expect.That(meanShot.Y > meanShot.Z + 30 && meanShot.Y > meanShot.X, $"the RawImage draws its render texture: the grass below ({meanShot})");

            // a screen's dark backdrop under every pane
            Canvas.frostUnderlay = new Vector4(0, 0, 0, 1);
            try
            {
                r.Step(); overlay.Canvas = ui.Canvas;
                var dark = rr.RenderAndRead(scene);
                var (meanDark, _) = Stats(dark, W, 20, 20, W / 2 - 40, H - 40);
                Expect.That(meanDark.X + meanDark.Y + meanDark.Z < 30, $"a black underlay darkens what the glass shows ({meanDark})");
            }
            finally { Canvas.frostUnderlay = default; }

            // the overlay's own copy of a texture leaves the renderer's slot alone
            var t = new Texture2D(4, 4) { name = "slot" };
            Expect.That(overlay.Resolve(t) != null && t.gpu == null, "the game UI's texture copy isn't put in Texture2D.gpu");
            // destroyed, it reads false, draws as nothing, and its copy is freed at the next upload
            int copies = overlay.TextureCopies;
            Kettle.Object.Destroy(t);
            Expect.That(!t && t.destroyed && overlay.Resolve(t) == null, "a destroyed texture reads false and resolves to nothing");
            r.Step(); overlay.Canvas = ui.Canvas; rr.Render(scene);
            Expect.Equal(copies - 1, overlay.TextureCopies, "its GPU copy is freed at the next frame, not at the overlay's end");
            Note.Add($"frosted pane over Meadow (detail {detailGlass:F1} against {detailPlain:F1}); RawImage shows a camera's texture; underlay");
        }
        rtex.Release();
    }

    /// <summary>A World Space canvas draws in the scene: in its own plane, its graphics in hierarchy order, placed by its
    /// anchored position, faded by its groups and hidden behind what's nearer (a Bards bard's face).</summary>
    [Check("gameui-world-canvas", Order = 49)]
    static void WorldCanvas()
    {
        const int W = 640, H = 360;
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var ui = GameUiModule.Register(r, GameUiChecks.Text);
        ui.Width = W; ui.Height = H;
        var scene = r.Load(SceneFormat.Load(Paths.Of("games/Meadow/scenes/meadow.scene.json")), "meadow");
        var cam = scene.Entities.First(e => e.GetComponent<Camera>() != null).transform;

        // under a plain object 6 m in front of the camera, turned to face it (a canvas is read looking along its +Z)
        var holder = scene.Spawn("Head");
        holder.transform.position = cam.position + cam.forward * 6 - cam.up * 1;
        holder.transform.rotation = cam.rotation;
        var face = scene.Spawn("Canvas Face", typeof(RectTransform), typeof(Canvas));
        face.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
        var root = (RectTransform)face.transform;
        root.SetParent(holder.transform, false);
        root.sizeDelta = new Vector2(2, 2);
        root.anchorMin = root.anchorMax = Vector2.Zero;
        root.anchoredPosition = new Vector2(0, 1);   // its position: 1 m up, back at the camera's height
        Image Element(string name, Transform parent, Color c, Vector2 at, Vector2 size, bool fill = false)
        {
            var e = scene.Spawn(name, typeof(RectTransform), typeof(Image));
            var rt = (RectTransform)e.transform;
            rt.SetParent(parent, false);
            if (fill) { rt.anchorMin = Vector2.Zero; rt.anchorMax = Vector2.One; }
            rt.anchoredPosition = at;
            rt.sizeDelta = size;
            var img = e.GetComponent<Image>();
            img.color = c;
            return img;
        }
        var back = Element("Back", root, Color.red, Vector2.Zero, Vector2.Zero, fill: true);
        var dot = Element("Dot", back.transform, Color.blue, new Vector2(0.5f, 0), new Vector2(0.4f, 0.4f));

        SceneRenderer rr;
        try { rr = RenderChecks.NewRenderer(W, H); }
        catch (SkipCheck e) { Note.Add("no picture: " + e.Message); return; }
        using (rr)
        {
            (int r, int g, int b) Px(byte[] p, int x, int y) { int i = (y * W + x) * 4; return (p[i], p[i + 1], p[i + 2]); }
            static bool Red((int r, int g, int b) c) => c.r > 90 && c.r > c.g * 2 && c.r > c.b * 2;
            static bool Blue((int r, int g, int b) c) => c.b > 90 && c.b > c.r * 2 && c.b > c.g * 1.5f;
            // 6 m away, 1 m is about this many pixels (the camera's vertical field of view)
            float fov = cam.GetComponent<Camera>().fov;
            int m = (int)(H / 2 / (MathF.Tan(fov * MathF.PI / 360) * 6));
            int cx = W / 2, cy = H / 2, left = cx - m / 2, right = cx + m / 2;

            r.Step();
            var px = rr.RenderAndRead(scene);
            GpuDevice.WritePng(Paths.Of("docs/status/m13-world-canvas.png"), px, W, H);
            Expect.That(Red(Px(px, left, cy)) && Red(Px(px, cx, cy)), $"the canvas draws in the scene at its anchored position: red at the middle and left ({Px(px, cx, cy)}, {Px(px, left, cy)}; {m} px a metre)");
            Expect.That(Blue(Px(px, right, cy)), $"…its child over it, half a metre right as the camera sees it: {Px(px, right, cy)}");
            Expect.That(!Red(Px(px, cx, cy - m * 3 / 2)) && !Red(Px(px, cx, cy + m * 3 / 2)), "…2 m tall, no more");

            // something nearer hides it; the graphics don't draw over it
            var wall = scene.Spawn("Wall");
            wall.transform.position = cam.position + cam.forward * 3 - cam.right * 0.5f;
            wall.transform.rotation = cam.rotation;
            wall.transform.localScale = new Vector3(1, 3, 0.1f);
            wall.AddComponent<Shape>().color = Color.white;
            r.Step();
            px = rr.RenderAndRead(scene);
            Expect.That(!Red(Px(px, left, cy)) && Blue(Px(px, right, cy)), $"a wall nearer the camera hides the left half ({Px(px, left, cy)}) and not the right ({Px(px, right, cy)})");
            scene.Destroy(wall);

            // a camera that leaves out its layer doesn't draw it (Bards' main camera and its Face layer)
            var camera = cam.GetComponent<Camera>();
            int mask = camera.cullingMask;
            face.layer = 6;
            camera.cullingMask = mask & ~(1 << 6);
            r.Step();
            px = rr.RenderAndRead(scene);
            Expect.That(!Red(Px(px, cx, cy)), $"a camera whose culling mask leaves out the canvas's layer doesn't draw it: {Px(px, cx, cy)}");
            camera.cullingMask = mask;

            // a group fades it; a canvas switched off isn't drawn
            var group = face.AddComponent<CanvasGroup>();
            group.alpha = 0;
            r.Step();
            px = rr.RenderAndRead(scene);
            Expect.That(!Red(Px(px, cx, cy)) && !Blue(Px(px, right, cy)), $"a group at alpha 0 hides it: {Px(px, cx, cy)}");
            group.alpha = 1;
            face.SetActive(false);
            r.Step();
            px = rr.RenderAndRead(scene);
            Expect.That(!Red(Px(px, cx, cy)), "a canvas switched off isn't drawn");
            Note.Add($"red and blue Images on a World Space canvas 6 m out ({m} px a metre), hidden by a nearer wall and by the culling mask");
        }
    }

    // mean colour of a region (from the top left, in pixels) and its detail (mean difference between neighbours)
    static (Vector3 mean, float detail) Stats(byte[] px, int w, int x0, int y0, int rw, int rh)
    {
        Vector3 sum = default;
        double detail = 0;
        for (int y = y0; y < y0 + rh; y++)
            for (int x = x0; x < x0 + rw; x++)
            {
                int i = (y * w + x) * 4;
                sum += new Vector3(px[i], px[i + 1], px[i + 2]);
                if (x > x0) detail += Math.Abs(px[i] - px[i - 4]) + Math.Abs(px[i + 1] - px[i - 3]) + Math.Abs(px[i + 2] - px[i - 2]);
            }
        return (sum / (rw * rh), (float)(detail / (rw * rh)));
    }
}
