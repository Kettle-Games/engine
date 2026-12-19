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
            Note.Add($"frosted pane over Meadow (detail {detailGlass:F1} against {detailPlain:F1}); RawImage shows a camera's texture; underlay");
        }
        rtex.Release();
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
