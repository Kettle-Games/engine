using System.Numerics;
using Kettle.GameUI;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Milestone 13: Unity's UI made in code, as Bards makes its menus and HUD: a canvas scaled with the screen,
/// RectTransforms anchored in their parents, nine-sliced sprites from textures made in code, filled bars, a faded
/// group and TextMesh Pro text, drawn by the game UI over a scene.</summary>
static class UnityUiChecks
{
    /// <summary>A rounded square: opaque inside a circle of the texture's size grown into a square with round corners.</summary>
    static Sprite Rounded()
    {
        const int S = 64, R = 24;
        var tex = new Texture2D(S, S, TextureFormat.RGBA32, false) { name = "rounded", wrapMode = TextureWrapMode.Clamp };
        for (int y = 0; y < S; y++)
            for (int x = 0; x < S; x++)
            {
                float cx = Math.Clamp(x + 0.5f, R, S - R), cy = Math.Clamp(y + 0.5f, R, S - R);
                float d = MathF.Sqrt((x + 0.5f - cx) * (x + 0.5f - cx) + (y + 0.5f - cy) * (y + 0.5f - cy));
                tex.SetPixel(x, y, new Color(1, 1, 1, Math.Clamp(R - d, 0, 1)));
            }
        tex.Apply();
        return Sprite.Create(tex, new Rect(0, 0, S, S), new Vector2(0.5f, 0.5f), 100, 0, SpriteMeshType.FullRect, new Vector4(R, R, R, R));
    }

    static RectTransform Element(LiveScene scene, string name, Entity parent, params Type[] types)
    {
        var all = new Type[types.Length + 1];
        all[0] = typeof(RectTransform);
        types.CopyTo(all, 1);
        var e = scene.Spawn(name, all);
        var rt = (RectTransform)e.transform;
        rt.SetParent(parent.transform, false);
        return rt;
    }

    [Check("unity-ui", Order = 46)]
    static void Ui()
    {
        const int W = 640, H = 360;
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var ui = GameUiModule.Register(r, GameUiChecks.Text);
        ui.Width = W; ui.Height = H;
        var scene = r.Load(SceneFormat.Load(Paths.Of("games/Meadow/scenes/meadow.scene.json")), "meadow");

        // as Bards builds its HUD: new GameObject(name, typeof(Canvas), typeof(CanvasScaler))
        var hud = scene.Spawn("HUD", typeof(Canvas), typeof(CanvasScaler));
        Expect.That(hud.transform is RectTransform && hud.components.Count(c => c is Transform) == 1, "a canvas's Transform becomes a RectTransform");
        // as Bards' menus make theirs: new GameObject(name), then AddComponent<Image>() (Unity's [RequireComponent])
        var plain = scene.Spawn("Plain");
        var plainImage = plain.AddComponent<Image>();
        Expect.That(plainImage.rectTransform != null && plain.components.Count(c => c is Transform) == 1, "AddComponent<Image> makes the Transform a RectTransform first");
        var raycast = scene.Spawn("Raycast").AddComponent<GraphicRaycaster>();
        Expect.That(raycast.GetComponent<Canvas>() != null && raycast.transform is RectTransform, "a GraphicRaycaster brings its Canvas (and the canvas its RectTransform)");
        // the player's --click: a button found by the text under it
        var labelled = scene.Spawn("Labelled").AddComponent<Button>();
        var caption = scene.Spawn("Caption").AddComponent<TextMeshProUGUI>();
        caption.transform.SetParent(labelled.transform, false);
        caption.text = " Play Offline ";
        int clicks = 0;
        labelled.onClick.AddListener(() => clicks++);
        Expect.That(Selectable.ClickLabelled("play offline") && clicks == 1 && !Selectable.ClickLabelled("Host Game") && clicks == 1,
            "a button is clicked by its label (case and spaces aside), and none by another");
        Kettle.Object.Destroy(plain); Kettle.Object.Destroy(raycast.entity); Kettle.Object.Destroy(labelled.entity);
        var canvas = hud.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        var scaler = hud.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1280, 720);
        scaler.matchWidthOrHeight = 0.5f;

        var rounded = Rounded();
        var panel = Element(scene, "Panel", hud, typeof(Image));
        panel.sizeDelta = new Vector2(600, 300);
        panel.anchoredPosition = new Vector2(0, 40);
        var panelImage = panel.GetComponent<Image>();
        panelImage.sprite = rounded; panelImage.type = Image.Type.Sliced; panelImage.color = new Color(0.1f, 0.12f, 0.25f, 0.92f);

        var title = Element(scene, "Title", panel.entity, typeof(TextMeshProUGUI));
        title.anchorMin = new Vector2(0, 1); title.anchorMax = new Vector2(1, 1); title.pivot = new Vector2(0.5f, 1);
        title.sizeDelta = new Vector2(0, 80); title.anchoredPosition = new Vector2(0, -10);
        var titleText = title.GetComponent<TextMeshProUGUI>();
        titleText.text = "Meadow"; titleText.fontSize = 56; titleText.fontStyle = FontStyles.Bold;
        titleText.alignment = TextAlignmentOptions.Center; titleText.color = new Color(1, 0.92f, 0.75f);

        var bar = Element(scene, "Bar", panel.entity, typeof(Image));
        bar.anchorMin = Vector2.Zero; bar.anchorMax = new Vector2(1, 0);
        bar.offsetMin = new Vector2(40, 40); bar.offsetMax = new Vector2(-40, 80);
        bar.GetComponent<Image>().color = new Color(0.85f, 0.85f, 0.85f);
        var fill = Element(scene, "Fill", bar.entity, typeof(Image));
        fill.anchorMin = Vector2.Zero; fill.anchorMax = Vector2.One; fill.offsetMin = fill.offsetMax = Vector2.Zero;
        var fillImage = fill.GetComponent<Image>();
        fillImage.sprite = Sprite.Create(Texture2D.whiteTexture, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f));
        fillImage.type = Image.Type.Filled; fillImage.fillMethod = Image.FillMethod.Horizontal; fillImage.fillAmount = 0.6f;
        fillImage.color = new Color(0.95f, 0.55f, 0.2f);

        var faded = Element(scene, "Faded", panel.entity, typeof(CanvasGroup), typeof(Image));
        faded.sizeDelta = new Vector2(120, 60); faded.anchoredPosition = new Vector2(0, -30);
        faded.GetComponent<CanvasGroup>().alpha = 0;
        faded.GetComponent<Image>().color = Color.red;

        var score = Element(scene, "Score", hud, typeof(TextMeshProUGUI));
        score.anchorMin = score.anchorMax = score.pivot = Vector2.Zero;
        score.anchoredPosition = new Vector2(24, 24); score.sizeDelta = new Vector2(400, 50);
        var scoreText = score.GetComponent<TextMeshProUGUI>();
        scoreText.text = "<b>Score</b>: 12"; scoreText.fontSize = 36; scoreText.alignment = TextAlignmentOptions.MidlineLeft;

        // Bards' list bullets: a square turned on its corner (localRotation 45° about z) draws as a diamond
        var diamond = Element(scene, "Diamond", hud, typeof(Image));
        diamond.anchorMin = diamond.anchorMax = new Vector2(1, 0);
        diamond.sizeDelta = new Vector2(80, 80); diamond.anchoredPosition = new Vector2(-100, 100);
        diamond.localRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 4);
        diamond.GetComponent<Image>().color = Color.white;
        // italic (Bards' hints): the glyphs lean right, as TextMesh Pro slants them
        var lean = Element(scene, "Lean", hud, typeof(TextMeshProUGUI));
        lean.anchorMin = lean.anchorMax = lean.pivot = Vector2.One;
        lean.sizeDelta = new Vector2(120, 160); lean.anchoredPosition = new Vector2(-20, -20);
        var leanText = lean.GetComponent<TextMeshProUGUI>();
        leanText.text = "l"; leanText.fontSize = 120; leanText.fontStyle = FontStyles.Italic;
        leanText.alignment = TextAlignmentOptions.Center; leanText.color = Color.white;

        r.Step();
        Expect.That(MathF.Abs(canvas.scaleFactor - 0.5f) < 1e-5f, $"scaled with the screen: 640×360 against 1280×720 → {canvas.scaleFactor}");
        Expect.That(Near(panel.canvasRect, new Rect(340, 250, 600, 300)), $"the panel is centred, 40 up: {panel.canvasRect}");
        Expect.That(Near(bar.canvasRect, new Rect(380, 290, 520, 40)), $"the bar stretches along the panel's bottom, inset by its offsets: {bar.canvasRect}");
        Expect.That(Near(title.canvasRect, new Rect(340, 460, 600, 80)), $"the title spans the top: {title.canvasRect}");
        Expect.That(bar.offsetMin == new Vector2(40, 40) && bar.offsetMax == new Vector2(-40, 80) && bar.sizeDelta == new Vector2(-80, 40), "offsets read back");
        panel.localPosition = new Vector3(10, 20, 0);
        Expect.Equal(new Vector2(10, 20), panel.anchoredPosition, "setting localPosition moves the anchored position");
        panel.anchoredPosition = new Vector2(0, 40);
        Expect.That(MathF.Abs(panel.rect.width - 600) < 1e-4f && MathF.Abs(bar.rect.width - 520) < 1e-4f, "rect sizes");
        var one = titleText.GetPreferredValues("Meadow");
        var two = titleText.GetPreferredValues("Meadow Meadow");
        Expect.That(one.X > 50 && two.X > one.X * 1.8f && one.Y > 40, $"preferred sizes from the font: {one}, {two}");
        Expect.Equal(scoreText.GetPreferredValues("Score: 12"), scoreText.GetPreferredValues(), "rich-text tags are taken out");

        SceneRenderer rr;
        try { rr = RenderChecks.NewRenderer(W, H); }
        catch (SkipCheck e) { Note.Add("no picture: " + e.Message); return; }
        using (rr)
        using (var overlay = new GameUiOverlay(rr.Device, rr.Shaders, ui.Text, ui.Canvas))
        {
            rr.Overlay = overlay;
            ui.Drawer.Textures = overlay.Resolve;
            r.Step();
            var px = rr.RenderAndRead(scene);
            GpuDevice.WritePng(Paths.Of("docs/status/m13-ui.png"), px, W, H);
            (int r, int g, int b) At(int x, int y) { int i = (y * W + x) * 4; return (px[i], px[i + 1], px[i + 2]); }

            var inside = At(320, 150);
            Expect.That(inside.b > inside.r && inside.r + inside.g + inside.b < 200, $"the panel is drawn, dark blue ({inside})");
            var filled = At(250, 205);
            Expect.That(filled.r > 180 && filled.r > filled.b + 80, $"the bar is filled orange on the left ({filled})");
            var empty = At(420, 205);
            Expect.That(empty.r > 180 && empty.g > 180 && empty.b > 180, $"…and light grey past 60% ({empty})");
            var underFaded = At(320, 182);
            Expect.That(!(underFaded.r > 150 && underFaded.g < 80), $"the faded group isn't drawn ({underFaded})");
            var tip = At(590, 310 - 25);
            var squareCorner = At(590 + 18, 310 + 18);
            Expect.That(tip.r > 230 && tip.g > 230 && tip.b > 230 && !(squareCorner.r > 230 && squareCorner.g > 230 && squareCorner.b > 230),
                $"a square turned 45° is a diamond: white at its tip {tip}, not at the square's corner {squareCorner}");
            float MeanX(int y0, int y1)
            {
                float sum = 0; int n = 0;
                for (int y = y0; y < y1; y++) for (int x = 560; x < 630; x++) { var c = At(x, y); if (c.r > 220 && c.g > 220 && c.b > 220) { sum += x; n++; } }
                return n > 0 ? sum / n : float.NaN;
            }
            int top = -1, bottom = -1;
            for (int y = 8; y < 95; y++) for (int x = 560; x < 630; x++) { var c = At(x, y); if (c.r > 220 && c.g > 220 && c.b > 220) { if (top < 0) top = y; bottom = y; } }
            float upper = top < 0 ? float.NaN : MeanX(top, top + 6), lower = top < 0 ? float.NaN : MeanX(bottom - 5, bottom + 1);
            Expect.That(top >= 0 && bottom - top > 20 && upper - lower > 3, $"italic leans right: the l's top at x {upper:F1}, its foot at {lower:F1} (rows {top}-{bottom})");
            var corner = At(171, 86);
            Expect.That(!(corner.b > corner.r && corner.r + corner.g + corner.b < 200), $"the sliced sprite's corner is round, the scene shows there ({corner})");
            int ink = 0;
            for (int y = 92; y < 128; y++) for (int x = 250; x < 390; x++) { var c = At(x, y); if (c.r > 200 && c.g > 180) ink++; }
            Expect.That(ink > 60, $"the title's glyphs are drawn ({ink} light pixels)");
            int scoreInk = 0;
            for (int y = H - 37; y < H - 12; y++) for (int x = 12; x < 120; x++) { var c = At(x, y); if (c.r > 230 && c.g > 230 && c.b > 230) scoreInk++; }
            Expect.That(scoreInk > 20, $"the score is drawn in the bottom-left corner ({scoreInk} white pixels)");

            for (int i = 0; i < 5; i++) { r.Step(); rr.Render(scene); }
            long b0 = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 30; i++) { r.Step(); rr.Render(scene); }
            long perFrame = (GC.GetAllocatedBytesForCurrentThread() - b0) / 30;
            Expect.That(perFrame == 0, $"0 bytes a frame, got {perFrame}");
            Note.Add($"a canvas scaled with the screen, a sliced panel, a filled bar, a faded group, a turned square, italic and two texts over Meadow; {overlay.DrawCalls} draws; 0 bytes a frame");
        }
    }

    static bool Near(Rect a, Rect b) => MathF.Abs(a.x - b.x) < 0.01f && MathF.Abs(a.y - b.y) < 0.01f && MathF.Abs(a.width - b.width) < 0.01f && MathF.Abs(a.height - b.height) < 0.01f;
}
