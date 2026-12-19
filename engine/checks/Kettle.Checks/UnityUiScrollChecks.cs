using System.Numerics;
using Kettle.GameUI;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>A mesh graphic as Bards' map trail builds one: a square of dots, each its own quad.</summary>
public sealed class DotGrid : MaskableGraphic
{
    protected override void OnPopulateMesh(VertexHelper vh)
    {
        vh.Clear();
        var r = rectTransform.rect;
        Color32 c = color;
        for (int y = 0; y < 2; y++)
            for (int x = 0; x < 2; x++)
            {
                // a quarter of the rectangle each, inset by a tenth
                float w = r.width / 2, h = r.height / 2, x0 = r.x + x * w + w * 0.1f, y0 = r.y + y * h + h * 0.1f, x1 = x0 + w * 0.8f, y1 = y0 + h * 0.8f;
                int v = vh.currentVertCount;
                vh.AddVert(new Vector3(x0, y0, 0), c, new Vector4(0, 0, 0, 0));
                vh.AddVert(new Vector3(x0, y1, 0), c, new Vector4(0, 1, 0, 0));
                vh.AddVert(new Vector3(x1, y1, 0), c, new Vector4(1, 1, 0, 0));
                vh.AddVert(new Vector3(x1, y0, 0), c, new Vector4(1, 0, 0, 0));
                vh.AddTriangle(v, v + 1, v + 2);
                vh.AddTriangle(v + 2, v + 3, v);
            }
        Built++;
    }
    public int Built;
}

/// <summary>Milestone 13: the rest of Unity's UI that Bards' screens build: a scroll view (wheel, clamping, a
/// scrollbar sized to it and hidden while all fits), a grid layout, a typed input field with a validator and a limit,
/// a mesh graphic, a round Mask, Canvas.willRenderCanvases and RectTransformUtility.</summary>
static class UnityUiScrollChecks
{
    const int W = 640, H = 360;

    static RectTransform Element(LiveScene scene, string name, Entity parent, params Type[] types)
    {
        var e = scene.Spawn(name, new[] { typeof(RectTransform) }.Concat(types).ToArray());
        var rt = (RectTransform)e.transform;
        rt.SetParent(parent.transform, false);
        return rt;
    }

    static void Wheel(GameUiSystem ui, RectTransform over, float notches)
    {
        var r = over.canvasRect;
        ui.Input.ClearPointers();
        ui.Input.AddPointer(0, r.x + r.width * 0.5f, H - (r.y + r.height * 0.5f), false, notches);
    }

    [Check("unity-ui-scroll", Order = 48)]
    static void Scroll()
    {
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var ui = GameUiModule.Register(r, GameUiChecks.Text);
        ui.Width = W; ui.Height = H;
        var scene = r.Load(new SceneData { Name = "caravan" }, "caravan");
        var canvas = scene.Spawn("Screen", typeof(Canvas));
        int willRender = 0;
        Canvas.WillRenderCanvases count = () => willRender++;
        Canvas.willRenderCanvases += count;

        // a scroll view, as the caravan screen builds its column: a viewport, content fitted to a grid of slots
        var viewport = Element(scene, "Viewport", canvas, typeof(Image), typeof(RectMask2D), typeof(ScrollRect));
        viewport.anchorMin = viewport.anchorMax = viewport.pivot = new Vector2(0, 1);
        viewport.anchoredPosition = new Vector2(20, -20);
        viewport.sizeDelta = new Vector2(220, 200);
        var content = Element(scene, "Content", viewport.entity, typeof(GridLayoutGroup), typeof(ContentSizeFitter));
        content.anchorMin = new Vector2(0, 1); content.anchorMax = new Vector2(1, 1);
        content.pivot = new Vector2(0.5f, 1);
        content.offsetMin = content.offsetMax = Vector2.Zero;
        var grid = content.GetComponent<GridLayoutGroup>();
        grid.cellSize = new Vector2(100, 50);
        grid.spacing = new Vector2(20, 10);
        grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
        grid.constraintCount = 2;
        content.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        var slots = new RectTransform[9];
        for (int i = 0; i < slots.Length; i++) slots[i] = Element(scene, "Slot " + i, content.entity, typeof(Image));
        var barRect = Element(scene, "Scrollbar", canvas, typeof(Image), typeof(Scrollbar));
        barRect.anchorMin = barRect.anchorMax = barRect.pivot = new Vector2(0, 1);
        barRect.anchoredPosition = new Vector2(250, -20);
        barRect.sizeDelta = new Vector2(12, 200);
        var area = Element(scene, "Sliding Area", barRect.entity);
        area.anchorMin = Vector2.Zero; area.anchorMax = Vector2.One; area.offsetMin = area.offsetMax = Vector2.Zero;
        var handle = Element(scene, "Handle", area.entity, typeof(Image));
        handle.offsetMin = handle.offsetMax = Vector2.Zero;
        var bar = barRect.GetComponent<Scrollbar>();
        bar.handleRect = handle;
        bar.direction = Scrollbar.Direction.BottomToTop;
        var scroll = viewport.GetComponent<ScrollRect>();
        scroll.viewport = viewport;
        scroll.content = content;
        scroll.horizontal = false;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 15;
        scroll.verticalScrollbar = bar;
        scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
        scene.Spawn("EventSystem", typeof(EventSystem));
        r.Step(); r.Step();

        // the grid: two to a row, rows 60 apart; the content fitted to five rows (290 tall)
        var c0 = content.canvasRect;
        Expect.That(MathF.Abs(content.rect.height - 290) < 0.01f, $"the content fits five rows of the grid: {content.rect.height}");
        var s3 = slots[3].canvasRect;
        Expect.That(MathF.Abs(s3.x - (c0.x + 120)) < 0.01f && MathF.Abs(s3.y - (c0.y + c0.height - 110)) < 0.01f && MathF.Abs(s3.width - 100) < 0.01f,
            $"slot 3 is the second row's right: {s3} in {c0}");
        Expect.That(MathF.Abs(scroll.verticalNormalizedPosition - 1) < 1e-4f && barRect.entity.activeSelf, $"at the top ({scroll.verticalNormalizedPosition}), with a scrollbar");
        Expect.That(MathF.Abs(bar.size - 200f / 290f) < 1e-3f && MathF.Abs(handle.anchorMax.Y - 1) < 1e-4f, $"the handle is the view's share, at the top: {bar.size} {handle.anchorMin.Y}..{handle.anchorMax.Y}");

        // the wheel: down two notches scrolls 30, and the view can't scroll past the bottom
        Wheel(ui, viewport, -2); r.Step();
        ui.Input.ClearPointers(); r.Step();
        Expect.That(MathF.Abs(content.anchoredPosition.Y - 30) < 0.01f, $"two notches down move the content up 30: {content.anchoredPosition.Y}");
        float pos = scroll.verticalNormalizedPosition;
        Expect.That(MathF.Abs(pos - (1 - 30f / 90f)) < 1e-3f && MathF.Abs(bar.value - pos) < 1e-4f, $"the position and the scrollbar follow: {pos}, {bar.value}");
        Wheel(ui, viewport, -50); r.Step();
        ui.Input.ClearPointers(); r.Step();
        Expect.That(MathF.Abs(content.anchoredPosition.Y - 90) < 0.01f && scroll.verticalNormalizedPosition < 1e-4f, $"clamped at the bottom: {content.anchoredPosition.Y}");

        // the scrollbar: dragged to the top, the view follows
        var br = barRect.canvasRect;
        ui.Input.ClearPointers(); ui.Input.AddPointer(0, br.x + 6, H - (br.y + 20), true); r.Step();
        ui.Input.ClearPointers(); ui.Input.AddPointer(0, br.x + 6, H - (br.y + br.height + 50), true); r.Step();
        ui.Input.ClearPointers(); ui.Input.AddPointer(0, br.x + 6, H - (br.y + br.height + 50), false); r.Step();
        ui.Input.ClearPointers(); r.Step();
        Expect.That(bar.value > 0.999f && MathF.Abs(content.anchoredPosition.Y) < 0.01f, $"the scrollbar dragged up scrolls to the top: {bar.value}, {content.anchoredPosition.Y}");

        // fewer slots than fill the view: the scrollbar hides
        for (int i = 4; i < slots.Length; i++) slots[i].entity.SetActive(false);
        r.Step(); r.Step();
        Expect.That(!barRect.entity.activeSelf, "AutoHide: no scrollbar while everything fits");

        // an input field, as the main menu's room code: letters and digits only, six at most
        var field = Element(scene, "Code", canvas, typeof(Image), typeof(TMP_InputField));
        field.anchorMin = field.anchorMax = field.pivot = new Vector2(1, 1);
        field.anchoredPosition = new Vector2(-20, -20);
        field.sizeDelta = new Vector2(200, 40);
        var shown = Element(scene, "Text", field.entity, typeof(TextMeshProUGUI));
        var hint = Element(scene, "Placeholder", field.entity, typeof(TextMeshProUGUI));
        foreach (var t in new[] { shown, hint })
        {
            t.anchorMin = Vector2.Zero; t.anchorMax = Vector2.One; t.offsetMin = new Vector2(10, 4); t.offsetMax = new Vector2(-10, -4);
            var tmp = t.GetComponent<TextMeshProUGUI>();
            tmp.fontSize = 24; tmp.color = new Color(0.1f, 0.1f, 0.2f); tmp.alignment = TextAlignmentOptions.Center;
        }
        hint.GetComponent<TextMeshProUGUI>().text = "Room code";
        var input = field.GetComponent<TMP_InputField>();
        input.textComponent = shown.GetComponent<TextMeshProUGUI>();
        input.placeholder = hint.GetComponent<TextMeshProUGUI>();
        input.characterLimit = 6;
        input.onValidateInput = (_, _, c) => char.IsLetterOrDigit(c) ? char.ToUpperInvariant(c) : '\0';
        string changed = null, submitted = null;
        input.onValueChanged.AddListener(v => changed = v);
        input.onSubmit.AddListener(v => submitted = v);
        r.Step();
        Expect.That(hint.GetComponent<TextMeshProUGUI>().enabled && !input.isFocused, "empty: the placeholder shows; not focused yet");
        var fr = field.canvasRect;
        ui.Input.ClearPointers(); ui.Input.AddPointer(0, fr.x + 10, H - (fr.y + 10), true); r.Step();
        ui.Input.ClearPointers(); ui.Input.AddPointer(0, fr.x + 10, H - (fr.y + 10), false); r.Step();
        ui.Input.ClearPointers();
        Expect.That(input.isFocused && TMP_InputField.TypingWanted == 1, "a click focuses it, and asks the platform for typing");
        void Type(string s) { ui.Input.TextLength = 0; ui.Input.AddText(s); r.Step(); ui.Input.TextLength = 0; r.Step(); }
        void Press(UiKey k) { ui.Input.KeysDown[(int)k] = true; r.Step(); ui.Input.KeysDown[(int)k] = false; r.Step(); }
        Type("ab-c d");
        Expect.That(input.text == "ABCD" && changed == "ABCD" && input.textComponent.text == "ABCD" && !hint.GetComponent<TextMeshProUGUI>().enabled,
            $"typed through the validator: {input.text}");
        Type("12345");
        Expect.Equal("ABCD12", input.text, "the limit stops it at six");
        Press(UiKey.Backspace);
        Press(UiKey.Home);
        Type("Z");
        Expect.Equal("ZABCD1", input.text, "Backspace, Home, then typing at the start");
        Press(UiKey.Enter);
        Expect.That(submitted == "ZABCD1" && !input.isFocused && TMP_InputField.TypingWanted == 0, $"Enter submits and lets go ({submitted})");
        Type("Q");
        Expect.Equal("ZABCD1", input.text, "unfocused, typing goes nowhere");

        // RectTransformUtility, in screen pixels from the bottom left
        var vr = viewport.canvasRect;
        Expect.That(RectTransformUtility.RectangleContainsScreenPoint(viewport, new Vector2(vr.x + 5, vr.y + 5), null)
            && !RectTransformUtility.RectangleContainsScreenPoint(viewport, new Vector2(vr.x - 5, vr.y + 5), null), "RectangleContainsScreenPoint");
        RectTransformUtility.ScreenPointToLocalPointInRectangle((RectTransform)canvas.transform, new Vector2(W / 2 + 30, H / 2 - 40), null, out var local);
        Expect.That(Vector2.Distance(local, new Vector2(30, -40)) < 0.01f, $"a screen point on the canvas, from its middle: {local}");

        // a mesh graphic and a round mask: four dots drawn, the disc's corners clipped away
        var disc = new Texture2D(32, 32);
        for (int y = 0; y < 32; y++) for (int x = 0; x < 32; x++)
            disc.SetPixel(x, y, (x - 15.5f) * (x - 15.5f) + (y - 15.5f) * (y - 15.5f) <= 16 * 16 ? Color.white : new Color(1, 1, 1, 0));
        disc.Apply();
        var maskRect = Element(scene, "Circle", canvas, typeof(Image), typeof(Mask));
        maskRect.anchorMin = maskRect.anchorMax = maskRect.pivot = new Vector2(0, 0);
        maskRect.anchoredPosition = new Vector2(380, 20);
        maskRect.sizeDelta = new Vector2(200, 200);
        maskRect.GetComponent<Image>().sprite = Sprite.Create(disc, new Rect(0, 0, 32, 32), new Vector2(0.5f, 0.5f));
        maskRect.GetComponent<Mask>().showMaskGraphic = false;
        var dotsRect = Element(scene, "Dots", maskRect.entity, typeof(DotGrid));
        dotsRect.anchorMin = Vector2.Zero; dotsRect.anchorMax = Vector2.One; dotsRect.offsetMin = dotsRect.offsetMax = Vector2.Zero;
        var dots = dotsRect.GetComponent<DotGrid>();
        dots.color = new Color(1, 0.2f, 0.1f);
        viewport.entity.SetActive(false);
        r.Step();
        int built = dots.Built;
        r.Step();
        Expect.That(built >= 1 && dots.Built == built, $"the mesh is built once and kept ({dots.Built})");
        dots.SetVerticesDirty(); r.Step();
        Expect.Equal(built + 1, dots.Built, "SetVerticesDirty builds it again");
        Expect.That(willRender >= 5, $"willRenderCanvases each frame ({willRender})");
        Canvas.willRenderCanvases -= count;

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
            GpuDevice.WritePng(Paths.Of("docs/status/m13-ui-mesh-mask.png"), px, W, H);
            (int r, int g, int b) At(float cx, float cy) { int x = (int)cx, y = H - 1 - (int)cy; int i = (y * W + x) * 4; return (px[i], px[i + 1], px[i + 2]); }
            bool Red((int r, int g, int b) c) => c.r > 180 && c.g < 120 && c.b < 120;
            // canvas units are pixels here; the mask is 380..580 × 20..220, the dots are its quarters inset a tenth
            var nearMiddle = At(480 - 30, 120 - 30);
            var outerCorner = At(380 + 15, 20 + 15);
            var gap = At(480, 120);
            Expect.That(Red(nearMiddle), $"a dot is drawn inside the circle ({nearMiddle})");
            Expect.That(!Red(outerCorner), $"the dot's outer corner is outside the circle, clipped ({outerCorner})");
            Expect.That(!Red(gap), $"between the dots, nothing ({gap})");
        }
        Note.Add("a grid of slots in a scroll view: wheel, clamping, a scrollbar dragged and auto-hidden; an input field typed, validated, "
                 + "capped and submitted; RectTransformUtility; a mesh graphic in a round mask (docs/status/m13-ui-mesh-mask.png)");
    }
}
