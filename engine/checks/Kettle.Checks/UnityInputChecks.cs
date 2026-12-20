using System.Numerics;
using Kettle.InputSystem;

namespace Kettle.Checks;

public sealed class InputProbe : Behaviour
{
    public InputActionReference move;
}

static class UnityInputChecks
{
    const string Asset = """
        { "name": "Probe", "maps": [ { "name": "Player", "id": "11111111-0000-0000-0000-000000000001",
          "actions": [
            { "name": "Move", "type": "Value", "id": "11111111-0000-0000-0000-000000000002", "expectedControlType": "Vector2" },
            { "name": "Jump", "type": "Button", "id": "11111111-0000-0000-0000-000000000003" } ],
          "bindings": [
            { "name": "", "path": "<Gamepad>/leftStick", "action": "Move", "isComposite": false, "isPartOfComposite": false },
            { "name": "2D Vector", "path": "2DVector", "action": "Move", "isComposite": true, "isPartOfComposite": false },
            { "name": "up", "path": "<Keyboard>/w", "action": "Move", "isComposite": false, "isPartOfComposite": true },
            { "name": "down", "path": "<Keyboard>/s", "action": "Move", "isComposite": false, "isPartOfComposite": true },
            { "name": "left", "path": "<Keyboard>/a", "action": "Move", "isComposite": false, "isPartOfComposite": true },
            { "name": "right", "path": "<Keyboard>/d", "action": "Move", "isComposite": false, "isPartOfComposite": true },
            { "name": "", "path": "<Keyboard>/space", "action": "Jump", "isComposite": false, "isPartOfComposite": false },
            { "name": "", "path": "<Gamepad>/{Submit}", "action": "Jump", "isComposite": false, "isPartOfComposite": false } ] } ] }
        """;

    [Check("unity-input", Order = 47)]
    static void UnityInput()
    {
        Input.Clear();
        var runtime = new Runtime();
        var scene = runtime.Load(new SceneData { Name = "input" }, "input");

        // a button action made in code, as Bards makes its menu actions
        var toggle = new InputAction("Toggle", InputActionType.Button);
        toggle.AddBinding("<Keyboard>/escape");
        toggle.AddBinding("<Gamepad>/start");
        int started = 0, performed = 0, canceled = 0;
        toggle.started += _ => started++;
        toggle.performed += c => { performed++; Expect.That(c.action == toggle && c.control != null, "the callback's context"); };
        toggle.canceled += _ => canceled++;
        toggle.Enable();
        Input.SetButton("<Keyboard>/escape", true);
        runtime.Step();
        Expect.That(toggle.WasPressedThisFrame() && toggle.IsPressed() && toggle.triggered, "pressed on the frame Escape went down");
        Expect.That(toggle.activeControl is KeyControl { keyCode: Key.Escape } && toggle.activeControl.device is Keyboard, "…by the Escape key: " + toggle.activeControl);
        runtime.Step();
        Expect.That(!toggle.WasPressedThisFrame() && toggle.IsPressed(), "held the next frame, not pressed again");
        Input.SetButton("<Keyboard>/escape", false);
        runtime.Step();
        Expect.That(toggle.WasReleasedThisFrame() && !toggle.IsPressed(), "released");
        Expect.That(started == 1 && performed == 1 && canceled == 1, $"started, performed, canceled once each: {started} {performed} {canceled}");
        toggle.Disable();
        Input.SetButton("<Keyboard>/escape", true);
        runtime.Step();
        Expect.That(!toggle.WasPressedThisFrame() && !toggle.IsPressed(), "a disabled action reads nothing");
        Input.SetButton("<Keyboard>/escape", false);

        // composites: WASD as a vector (normalized on the diagonal), Q/E as an axis; the furthest-pushed binding wins
        var move = new InputAction("Move", InputActionType.Value, "<Gamepad>/leftStick");
        move.AddCompositeBinding("2DVector").With("Up", "<Keyboard>/w").With("Down", "<Keyboard>/s").With("Left", "<Keyboard>/a").With("Right", "<Keyboard>/d");
        var cycle = new InputAction("Cycle", InputActionType.Value);
        cycle.AddCompositeBinding("1DAxis").With("negative", "<Keyboard>/q").With("positive", "<Keyboard>/e");
        move.Enable();
        cycle.Enable();
        Input.SetButton("<Keyboard>/w", true);
        Input.SetButton("<Keyboard>/d", true);
        Input.SetButton("<Keyboard>/q", true);
        Input.SetValue("<Gamepad>/leftStick/x", -0.3f);
        runtime.Step();
        var v = move.ReadValue<Vector2>();
        Expect.That(MathF.Abs(v.X - 0.7071f) < 1e-3f && MathF.Abs(v.Y - 0.7071f) < 1e-3f, $"W+D reads up-right, length 1: {v}");
        Expect.That(move.activeControl?.device is Keyboard && cycle.ReadValue<float>() == -1, $"the keys beat a stick pushed 0.3; Q reads -1: {cycle.ReadValue<float>()}");
        Input.SetButton("<Keyboard>/w", false);
        Input.SetButton("<Keyboard>/d", false);
        Input.SetButton("<Keyboard>/q", false);
        runtime.Step();
        Expect.That(Near(move.ReadValue<Vector2>(), new Vector2(-0.3f, 0)) && move.activeControl is StickControl { name: "leftStick" }, $"then the stick: {move.ReadValue<Vector2>()}");
        Input.SetValue("<Gamepad>/leftStick/x", 0);

        // the devices by hand, as Unity's Keyboard.current / Mouse.current read
        Input.SetButton("<Keyboard>/f", true);
        Input.SetValue("<Mouse>/delta/x", 12);
        runtime.Step();
        Expect.That(Keyboard.current[Key.F].wasPressedThisFrame && Keyboard.current.fKey.isPressed && !Keyboard.current[Key.G].isPressed, "Keyboard.current[Key.F]");
        Expect.That(Mouse.current.delta.ReadValue().X == 12 && Keyboard.current[Key.Digit1 + 1].name == "2", "Mouse.current.delta (pixels, unclamped); Key.Digit1 + 1 is 2");
        Input.SetButton("<Keyboard>/f", false);
        Input.SetValue("<Mouse>/delta/x", 0);
        Expect.That(Gamepad.current == null || Kettle.Platform.Gamepad.Connected, "no gamepad, no Gamepad.current");
        InputSystem.InputSystem.AddDevice<Gamepad>();
        Expect.That(Gamepad.current != null && InputControlPath.TryFindChild(Gamepad.current, "{Cancel}") == Gamepad.current.buttonEast, "a test gamepad; {Cancel} is its east button");
        Expect.That(Gamepad.current.buttonSouth.displayName == "A" && InputSystem.InputSystem.IsFirstLayoutBasedOnSecond("DualSenseGamepadHID", "DualShockGamepad")
            && InputSystem.InputSystem.IsFirstLayoutBasedOnSecond("XInputControllerWindows", "Gamepad") && !InputSystem.InputSystem.IsFirstLayoutBasedOnSecond("Keyboard", "Gamepad"),
            "a pad's buttons are named for its make; layouts are based on Gamepad");
        InputSystem.InputSystem.RemoveDevice(Gamepad.current);

        // which binding a control came from (a composite part's own index), rebinding a part, the value types
        Expect.Equal(move.GetBindingIndexForControl(Keyboard.current[Key.D]), 5, "D is Move's sixth binding (stick, composite, up, down, left, right)");
        move.ApplyBindingOverride(5, "<Keyboard>/rightArrow");
        Expect.That(move.GetBindingIndexForControl(Keyboard.current[Key.RightArrow]) == 5 && move.GetBindingIndexForControl(Keyboard.current[Key.D]) == -1,
            "a composite part rebound to the right arrow");
        move.RemoveAllBindingOverrides();
        Expect.That(Keyboard.current[Key.D].valueType == typeof(float) && Mouse.current.delta.valueType == typeof(System.Numerics.Vector2)
            && Keyboard.current.valueType == null, "value types: a key reads a float, the mouse delta a Vector2");

        // a Unity .inputactions asset: maps, actions, composites; a saved reference finds its action
        InputActionAsset.FromJson(Asset).Register();
        var asset = InputActionAsset.Loaded("Probe");
        Expect.That(asset != null && asset.FindAction("Player/Move") is { bindings.Count: 6 } && asset.FindAction("Jump").type == InputActionType.Button,
            "the asset's maps and actions (Move: stick + a composite of four)");
        Expect.Equal("Up Arrow", Keyboard.current[Key.UpArrow].displayName, "display names");
        Expect.Equal("W/S/A/D", asset.FindAction("Move").GetBindingDisplayString(1), "a composite's display string");
        var r2 = new Runtime();
        var probeType = r2.Types.Register<InputProbe>();
        Expect.That(probeType.Field("move") != null, "an InputActionReference field is authorable");
        var o = new ObjectData { Id = ObjectId.New(), Name = "Player" };
        o.Components.Add(new ComponentData { Type = "Transform", Id = ObjectId.New() });
        var pc = new ComponentData { Type = "InputProbe", Id = ObjectId.New() };
        pc.Fields.Add(new("move", Value.Of("Probe:Player/Move")));
        o.Components.Add(pc);
        var data = new SceneData { Name = "refs" };
        data.Insert(o, -1);
        var live = r2.Load(data, "refs");
        var probe = live.Find("Player").GetComponent<InputProbe>();
        Expect.That(probe.move?.action == asset.FindAction("Player/Move"), "the saved \"Probe:Player/Move\" finds the asset's action");
        Expect.Equal("Probe:Player/Move", FieldBinding.ToValue(probe.move, typeof(InputActionReference)).AsString, "…and is saved back the same");
        probe.move.action.Enable();
        Input.SetButton("<Keyboard>/a", true);
        r2.Step();
        Expect.That(Near(probe.move.action.ReadValue<Vector2>(), new Vector2(-1, 0)), "A moves left through the asset's composite");
        Input.SetButton("<Keyboard>/a", false);
        r2.Step();

        // nothing allocates a frame with actions enabled
        for (int i = 0; i < 10; i++) r2.Step();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) { r2.Step(); _ = probe.move.action.ReadValue<Vector2>(); _ = move.WasPressedThisFrame(); }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Expect.Equal(0L, bytes, "100 frames reading actions allocate nothing");
        move.Disable(); cycle.Disable(); probe.move.action.Disable();
        Input.Clear();
        Note.Add("button and value actions, WASD and 1D composites, Keyboard/Mouse/Gamepad.current, a Unity .inputactions asset and a saved reference, binding indexes and rebound composite parts, pad makes; 0 bytes a frame");
    }

    /// <summary>InputSystem.onEvent comes when a device's state changes, as Unity's state events do: a pointer resting
    /// on screen, or a stick held still, is no new input. Bards' InputMode switches its button prompts between the pad
    /// and the keyboard and mouse on these events; a resting pointer read as input each frame kept a pad player on
    /// keyboard prompts. The devices here are the platform's own (a scripted pad, the mouse moved by hand).</summary>
    [Check("unity-input-events", Order = 47)]
    static void DeviceEvents()
    {
        var runtime = new Runtime { Deterministic = true };
        int mouse = 0, pad = 0, padMoved = 0;
        void On(InputEventPtr e, InputDevice d)
        {
            if (d is Mouse) mouse++;
            else if (d is Gamepad) { pad++; foreach (var _ in e.EnumerateChangedControls(d, 0.4f)) { padMoved++; break; } }
        }
        var point = new InputAction("Point", InputActionType.Value, "<Pointer>/position");
        var move = new InputAction("Move", InputActionType.Value, "<Gamepad>/leftStick");
        point.Enable();
        move.Enable();
        InputSystem.InputSystem.onEvent += On;
        try
        {
            void Frames(int n) { for (int i = 0; i < n; i++) { InputDevices.Read(); runtime.Step(); } }
            Frames(2);
            mouse = pad = padMoved = 0;
            Kettle.Platform.Mouse.Move(new Vector2(300, 200));
            Frames(1);
            Expect.Equal(1, mouse, "the mouse moving is a mouse event");
            Kettle.Platform.Mouse.Move(Vector2.Zero);   // it stops where it is (a window's pump does this each frame)
            Frames(1);
            mouse = 1;
            Frames(10);
            Expect.Equal(1, mouse, "a pointer resting on screen raises no more");
            Kettle.Platform.Gamepad.Tilt(Kettle.Platform.Gamepad.Axis.LeftY, -1);
            Frames(1);
            Expect.That(pad == 1 && padMoved == 1 && Gamepad.current != null, $"the stick pushed: a pad event, with the stick past 0.4 among its changes ({pad}, {padMoved})");
            Frames(10);
            Expect.That(pad == 1 && move.ReadValue<Vector2>().Y > 0.9f, $"held still, no more events; the action still reads it ({pad}, {move.ReadValue<Vector2>()})");
            Kettle.Platform.Gamepad.Tilt(Kettle.Platform.Gamepad.Axis.LeftY, 0);
            Frames(1);
            Expect.That(pad == 2 && padMoved == 1, $"let go: an event, but nothing past 0.4 ({pad}, {padMoved})");
            Expect.Equal(1, mouse, "and still no mouse events");
        }
        finally
        {
            InputSystem.InputSystem.onEvent -= On;
            point.Disable();
            move.Disable();
            Kettle.Platform.Gamepad.ReleaseHeld();
            Kettle.Platform.Mouse.Move(new Vector2(-300, -200));
            Kettle.Platform.Mouse.Move(Vector2.Zero);
        }
        Note.Add("device events only on change: a resting pointer or a held stick raises none");
    }

    static bool Near(Vector2 a, Vector2 b) => Vector2.Distance(a, b) < 1e-3f;
}
