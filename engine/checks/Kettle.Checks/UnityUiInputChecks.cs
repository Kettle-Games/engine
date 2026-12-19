using System.Numerics;
using Kettle.GameUI;
using Kettle.InputSystem;
using Kettle.Render;

namespace Kettle.Checks;

public sealed class ProbeButton : Button
{
    public string State => currentSelectionState.ToString();
}

/// <summary>Milestone 13: Unity's UI taking input, as Bards' menus do: layout groups, buttons and a slider clicked,
/// dragged and moved between with the arrows, and Unity's default UI actions.</summary>
static class UnityUiInputChecks
{
    const int W = 640, H = 360;

    static RectTransform Element(LiveScene scene, string name, Entity parent, params Type[] types)
    {
        var e = scene.Spawn(name, new[] { typeof(RectTransform) }.Concat(types).ToArray());
        var rt = (RectTransform)e.transform;
        rt.SetParent(parent.transform, false);
        return rt;
    }

    static bool Near(Rect a, Rect b) => MathF.Abs(a.x - b.x) < 0.01f && MathF.Abs(a.y - b.y) < 0.01f && MathF.Abs(a.width - b.width) < 0.01f && MathF.Abs(a.height - b.height) < 0.01f;

    /// <summary>The pointer at the middle of an element, as the game UI's input has it (pixels from the top left).</summary>
    static void PointAt(GameUiSystem ui, RectTransform rt, bool down)
    {
        var r = rt.canvasRect;
        ui.Input.ClearPointers();
        ui.Input.AddPointer(0, r.x + r.width * 0.5f, H - (r.y + r.height * 0.5f), down);
    }

    [Check("unity-ui-input", Order = 47)]
    static void UiInput()
    {
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var ui = GameUiModule.Register(r, GameUiChecks.Text);
        ui.Width = W; ui.Height = H;
        var scene = r.Load(new SceneData { Name = "menu" }, "menu");
        var canvas = scene.Spawn("Menu", typeof(Canvas));

        // a column of rows, as Bards' game menu builds it
        var panel = Element(scene, "Panel", canvas, typeof(Image), typeof(VerticalLayoutGroup));
        panel.sizeDelta = new Vector2(300, 260);
        var column = panel.GetComponent<VerticalLayoutGroup>();
        column.padding = new RectOffset(10, 10, 10, 10);
        column.spacing = 10;
        column.childControlWidth = column.childControlHeight = true;
        column.childForceExpandWidth = true; column.childForceExpandHeight = false;
        var buttons = new ProbeButton[3];
        var clicks = new int[3];
        for (int i = 0; i < 3; i++)
        {
            var b = Element(scene, "Button " + i, panel.entity, typeof(Image), typeof(ProbeButton), typeof(LayoutElement));
            b.GetComponent<LayoutElement>().preferredHeight = 40;
            buttons[i] = b.GetComponent<ProbeButton>();
            int at = i;
            buttons[i].onClick.AddListener(() => clicks[at]++);
        }
        var sliderRow = Element(scene, "Slider", panel.entity, typeof(Image), typeof(Slider), typeof(LayoutElement));
        sliderRow.GetComponent<LayoutElement>().preferredHeight = 30;
        var fill = Element(scene, "Fill", sliderRow.entity, typeof(Image));
        fill.offsetMin = fill.offsetMax = Vector2.Zero;
        var slider = sliderRow.GetComponent<Slider>();
        slider.fillRect = fill;
        float changed = -1;
        slider.onValueChanged.AddListener(v => changed = v);
        slider.SetValueWithoutNotify(0.5f);

        // a row sharing its width by flexible size, and a label sized to its text
        var row = Element(scene, "Row", canvas, typeof(HorizontalLayoutGroup));
        row.anchorMin = row.anchorMax = row.pivot = Vector2.Zero;
        row.sizeDelta = new Vector2(400, 20);
        var left = Element(scene, "Left", row.entity, typeof(LayoutElement));
        var right = Element(scene, "Right", row.entity, typeof(LayoutElement));
        left.GetComponent<LayoutElement>().flexibleWidth = 1;
        right.GetComponent<LayoutElement>().flexibleWidth = 3;
        var label = Element(scene, "Label", canvas, typeof(TextMeshProUGUI), typeof(ContentSizeFitter));
        label.GetComponent<TextMeshProUGUI>().text = "Settings";
        label.anchorMin = label.anchorMax = label.pivot = new Vector2(0, 1);
        label.GetComponent<ContentSizeFitter>().horizontalFit = ContentSizeFitter.FitMode.PreferredSize;

        var events = scene.Spawn("EventSystem", typeof(EventSystem)).GetComponent<EventSystem>();
        r.Step();

        // layout
        var p = panel.canvasRect;
        for (int i = 0; i < 3; i++)
            Expect.That(Near(buttons[i].rectTransform().canvasRect, new Rect(p.x + 10, p.y + p.height - 10 - 40 - i * 50, 280, 40)),
                $"button {i} stacked under the one before, the panel's width less its padding: {buttons[i].rectTransform().canvasRect}");
        Expect.That(Near(sliderRow.canvasRect, new Rect(p.x + 10, p.y + p.height - 10 - 150 - 30, 280, 30)), $"the slider row after them: {sliderRow.canvasRect}");
        Expect.That(Near(left.canvasRect, new Rect(0, 0, 100, 20)) && Near(right.canvasRect, new Rect(100, 0, 300, 20)),
            $"flexible widths share the row 1:3: {left.canvasRect} {right.canvasRect}");
        float textWidth = label.GetComponent<TextMeshProUGUI>().GetPreferredValues().X;
        Expect.That(MathF.Abs(label.rect.width - textWidth) < 0.01f && textWidth > 40, $"the label fits its text ({label.rect.width} for {textWidth})");
        Expect.That(MathF.Abs(fill.anchorMax.X - 0.5f) < 1e-5f, "the slider's fill shows its value");

        // the pointer: hover, press (selects), release over it (clicks)
        PointAt(ui, buttons[1].rectTransform(), false);
        r.Step();
        Expect.Equal("Highlighted", buttons[1].State, "under the pointer");
        Expect.That(events.IsPointerOverGameObject(), "IsPointerOverGameObject");
        PointAt(ui, buttons[1].rectTransform(), true);
        r.Step();
        Expect.That(buttons[1].State == "Pressed" && events.currentSelectedGameObject == buttons[1].entity && clicks[1] == 0, "pressed and selected, not yet clicked");
        PointAt(ui, buttons[1].rectTransform(), false);
        r.Step();
        Expect.That(clicks[1] == 1 && buttons[1].State == "Selected", $"clicked on release ({clicks[1]}), then shown selected ({buttons[1].State})");
        // pressed on one, released on another: no click
        PointAt(ui, buttons[0].rectTransform(), true); r.Step();
        PointAt(ui, buttons[2].rectTransform(), false); r.Step();
        Expect.That(clicks[0] == 0 && clicks[2] == 0, "a press dragged off isn't a click");
        // a click on nothing lets the selection go
        ui.Input.ClearPointers(); ui.Input.AddPointer(0, W - 5, H - 5, true); r.Step();
        ui.Input.ClearPointers(); ui.Input.AddPointer(0, W - 5, H - 5, false); r.Step();
        Expect.That(events.currentSelectedGameObject == null && !events.IsPointerOverGameObject() && buttons[0].State == "Normal", "a click on empty screen deselects");
        ui.Input.ClearPointers();

        // the arrows: down from the first, skipping one that can't be used, then submit
        buttons[0].Select();
        buttons[1].interactable = false;
        r.Step();
        Expect.Equal("Disabled", buttons[1].State, "a button that can't be used");
        ui.Input.Down = true; r.Step(); ui.Input.Down = false; r.Step();
        Expect.That(events.currentSelectedGameObject == buttons[2].entity, $"down skips the disabled button: {events.currentSelectedGameObject?.name}");
        ui.Input.Down = true;
        for (int i = 0; i < 40; i++) r.Step();   // held: once, then again after half a second
        ui.Input.Down = false; r.Step();
        Expect.That(events.currentSelectedGameObject == sliderRow.entity, $"held down reaches the slider and stops at the end: {events.currentSelectedGameObject?.name}");
        ui.Input.Right = true; r.Step(); ui.Input.Right = false; r.Step();
        Expect.That(MathF.Abs(slider.value - 0.6f) < 1e-4f && MathF.Abs(changed - 0.6f) < 1e-4f, $"right on a slider steps it a tenth: {slider.value}");
        ui.Input.Up = true; r.Step(); ui.Input.Up = false; r.Step();
        ui.Input.Submit = true; r.Step(); ui.Input.Submit = false; r.Step();
        Expect.That(events.currentSelectedGameObject == buttons[2].entity && clicks[2] == 1, "up, then Submit clicks the selected button");
        buttons[1].interactable = true;

        // dragging the slider
        var sr = sliderRow.canvasRect;
        ui.Input.AddPointer(0, sr.x + sr.width * 0.25f, H - (sr.y + sr.height * 0.5f), true); r.Step();
        ui.Input.ClearPointers(); ui.Input.AddPointer(0, sr.x + sr.width * 0.75f, H - (sr.y + sr.height * 0.5f), true); r.Step();
        Expect.That(MathF.Abs(slider.value - 0.75f) < 0.01f, $"the slider follows a drag: {slider.value} (over UI {events.IsPointerOverGameObject()}, {sr}, selected {events.currentSelectedGameObject?.name})");
        ui.Input.ClearPointers(); ui.Input.AddPointer(0, sr.x + sr.width * 0.75f, H - (sr.y + sr.height * 0.5f), false); r.Step();
        r.Step();
        Expect.That(MathF.Abs(fill.anchorMax.X - slider.value) < 1e-5f, "its fill follows");

        // a CanvasGroup that isn't interactable keeps clicks out
        var group = panel.entity.AddComponent<CanvasGroup>();
        group.interactable = false;
        r.Step();
        PointAt(ui, buttons[0].rectTransform(), true); r.Step();
        PointAt(ui, buttons[0].rectTransform(), false); r.Step();
        Expect.That(clicks[0] == 0 && buttons[0].State == "Disabled", "a non-interactable group disables what's in it");
        group.interactable = true;
        ui.Input.ClearPointers();

        // Unity's default UI actions, as Bards sets its EventSystem up
        var module = events.entity.AddComponent<InputSystemUIInputModule>();
        module.AssignDefaultActions();
        Expect.That(module.actionsAsset?.FindAction("UI/Navigate") is { enabled: true }, "AssignDefaultActions makes and enables the UI map");
        buttons[0].Select();
        Input.SetButton("<Keyboard>/downArrow", true); r.Step();
        var nav = module.move.action.ReadValue<Vector2>();
        Input.SetButton("<Keyboard>/downArrow", false); r.Step();
        Expect.That(events.currentSelectedGameObject == buttons[1].entity, $"the down arrow moves the selection: {events.currentSelectedGameObject?.name} (navigate read {nav}; {string.Join(", ", module.move.action.bindings.Select(b => b.path))})");
        Input.SetButton("<Keyboard>/enter", true); r.Step();
        Input.SetButton("<Keyboard>/enter", false); r.Step();
        Expect.Equal(2, clicks[1], "Enter clicks it");
        var b0 = buttons[0].rectTransform().canvasRect;
        Input.SetValue("<Mouse>/position/x", b0.x + 5); Input.SetValue("<Mouse>/position/y", b0.y + 5);
        Input.SetButton("<Mouse>/leftButton", true); r.Step();
        Input.SetButton("<Mouse>/leftButton", false); r.Step();
        Expect.Equal(1, clicks[0], "the mouse clicks through the Point and Click actions");

        // a frame of all this allocates nothing
        r.Step(); r.Step();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) r.Step();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Expect.That(bytes == 0, $"{bytes} bytes allocated over 100 frames");
        module.UnassignActions();
        Note.Add("vertical and horizontal layout groups, flexible widths, a fitted label; hover, press, click, drag; arrows with repeat, "
                 + "disabled buttons skipped, Submit; a slider stepped and dragged; a non-interactable group; Unity's default UI actions; 0 B a frame");
    }

    static RectTransform rectTransform(this Selectable s) => (RectTransform)s.transform;
}
