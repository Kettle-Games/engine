using System.Numerics;
using Kettle.GameUI;

namespace Kettle.InputSystem;

/// <summary>
/// Unity's InputSystemUIInputModule: the EventSystem's pointer and navigation from input actions. Without actions of
/// its own, <see cref="AssignDefaultActions"/> gives it the Input System's defaults: point and click with the mouse,
/// navigate with the arrows, WASD, the left stick or the d-pad, submit with Enter, Space or the pad's south button,
/// cancel with Escape or east.
/// </summary>
public sealed class InputSystemUIInputModule : BaseInputModule
{
    public InputActionAsset actionsAsset { get; set; }
    public InputActionReference point { get; set; }
    public InputActionReference leftClick { get; set; }
    public InputActionReference move { get; set; }
    public InputActionReference submit { get; set; }
    public InputActionReference cancel { get; set; }
    public InputActionReference scrollWheel { get; set; }
    public float moveRepeatDelay = 0.5f, moveRepeatRate = 0.1f;
    public bool deselectOnBackgroundClick = true;

    const string Defaults = """
        { "name": "DefaultInputActions", "maps": [ { "name": "UI", "actions": [
            { "name": "Navigate", "type": "PassThrough", "expectedControlType": "Vector2" },
            { "name": "Submit", "type": "Button" },
            { "name": "Cancel", "type": "Button" },
            { "name": "Point", "type": "PassThrough", "expectedControlType": "Vector2" },
            { "name": "Click", "type": "PassThrough", "expectedControlType": "Button" },
            { "name": "ScrollWheel", "type": "PassThrough", "expectedControlType": "Vector2" } ],
          "bindings": [
            { "path": "<Gamepad>/leftStick", "action": "Navigate" },
            { "path": "<Gamepad>/dpad", "action": "Navigate" },
            { "name": "WASD", "path": "2DVector", "action": "Navigate", "isComposite": true },
            { "name": "up", "path": "<Keyboard>/w", "action": "Navigate", "isPartOfComposite": true },
            { "name": "down", "path": "<Keyboard>/s", "action": "Navigate", "isPartOfComposite": true },
            { "name": "left", "path": "<Keyboard>/a", "action": "Navigate", "isPartOfComposite": true },
            { "name": "right", "path": "<Keyboard>/d", "action": "Navigate", "isPartOfComposite": true },
            { "name": "Arrows", "path": "2DVector", "action": "Navigate", "isComposite": true },
            { "name": "up", "path": "<Keyboard>/upArrow", "action": "Navigate", "isPartOfComposite": true },
            { "name": "down", "path": "<Keyboard>/downArrow", "action": "Navigate", "isPartOfComposite": true },
            { "name": "left", "path": "<Keyboard>/leftArrow", "action": "Navigate", "isPartOfComposite": true },
            { "name": "right", "path": "<Keyboard>/rightArrow", "action": "Navigate", "isPartOfComposite": true },
            { "path": "<Keyboard>/enter", "action": "Submit" },
            { "path": "<Keyboard>/space", "action": "Submit" },
            { "path": "<Gamepad>/buttonSouth", "action": "Submit" },
            { "path": "<Keyboard>/escape", "action": "Cancel" },
            { "path": "<Gamepad>/buttonEast", "action": "Cancel" },
            { "path": "<Mouse>/position", "action": "Point" },
            { "path": "<Mouse>/leftButton", "action": "Click" },
            { "path": "<Mouse>/scroll", "action": "ScrollWheel" } ] } ] }
        """;

    public void AssignDefaultActions()
    {
        var asset = InputActionAsset.FromJson(Defaults);
        actionsAsset = asset;
        point = InputActionReference.Create(asset.FindAction("UI/Point"));
        leftClick = InputActionReference.Create(asset.FindAction("UI/Click"));
        move = InputActionReference.Create(asset.FindAction("UI/Navigate"));
        submit = InputActionReference.Create(asset.FindAction("UI/Submit"));
        cancel = InputActionReference.Create(asset.FindAction("UI/Cancel"));
        scrollWheel = InputActionReference.Create(asset.FindAction("UI/ScrollWheel"));
        if (isActiveAndEnabled) asset.Enable();
    }
    public void UnassignActions() { actionsAsset?.Disable(); actionsAsset = null; point = leftClick = move = submit = cancel = scrollWheel = null; }

    protected override void OnEnable() => actionsAsset?.Enable();
    protected override void OnDisable() => actionsAsset?.Disable();

    internal override void Read(GameUiSystem ui, ref UiFrameInput input)
    {
        if (point?.action is { enabled: true } p)
        {
            input.HasPointer = true;
            input.Pointer = p.ReadValue<Vector2>();
        }
        if (leftClick?.action is { enabled: true } c) input.Down = c.IsPressed();
        if (move?.action is { enabled: true } m) input.Move = m.ReadValue<Vector2>();
        if (submit?.action is { enabled: true } s) input.Submit = s.IsPressed();
        if (cancel?.action is { enabled: true } x) input.Cancel = x.IsPressed();
        // the Input System's scroll is 120 a notch (as Windows reports it); the UI takes notches
        if (scrollWheel?.action is { enabled: true } w) input.Scroll = w.ReadValue<Vector2>() / 120f;
    }
}
