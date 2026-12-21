using System.Numerics;
using Pad = Kettle.Platform.Gamepad;

namespace Kettle.InputSystem;

/// <summary>
/// One readable thing on a device (Unity Input System's InputControl): a key, a button, a stick, a stick's x. Each
/// leaf control is an Input slot named by its path (<c>&lt;Keyboard&gt;/w</c>, <c>&lt;Gamepad&gt;/leftStick/x</c>),
/// so recordings, replays and scripted <c>press</c> lines drive it like any other input; the host feeds the slots
/// from the real devices. A slot is made the first time its control is read or bound.
/// </summary>
public abstract class InputControl
{
    public string name { get; }
    public string displayName { get; internal set; }
    public string shortDisplayName => displayName;
    public InputDevice device { get; internal set; }
    public InputControl parent { get; internal set; }
    internal readonly List<InputControl> children = new();

    /// <summary>The control's path on its device ("/Keyboard/w", "/Gamepad/leftStick/up").</summary>
    public string path => parent == null ? "/" + name : parent.path + "/" + name;
    /// <summary>The layout: the device's for a device, else the kind of control (Key, Button, Axis, Stick, Vector2).</summary>
    public virtual string layout => GetType().Name.Replace("Control", "");

    protected InputControl(string name, string displayName = null)
    {
        this.name = name;
        this.displayName = displayName ?? name;
    }

    /// <summary>How far it is pushed: 0 at rest, 1 fully (a vector's length).</summary>
    public abstract float EvaluateMagnitude();
    public abstract object ReadValueAsObject();
    /// <summary>The type its value reads as (float for a button or axis, Vector2 for a stick); null for a device.</summary>
    public virtual Type valueType => null;
    public ReadOnlyArray<InputControl> allControls => new(children);

    internal T Add<T>(T child) where T : InputControl
    {
        child.parent = this;
        child.device = device;
        children.Add(child);
        return child;
    }

    /// <summary>A control below this one by a path of names ("leftStick/up"), case ignored; null if there's none.</summary>
    public InputControl this[string path] => InputControlPath.TryFindChild(this, path);

    public override string ToString() => $"{layout}:{path}";
}

public abstract class InputControl<TValue> : InputControl where TValue : struct
{
    protected InputControl(string name, string displayName = null) : base(name, displayName) { }
    public abstract TValue ReadValue();
    public TValue value => ReadValue();
    public override Type valueType => typeof(TValue);
    public override object ReadValueAsObject() => ReadValue();
}

/// <summary>Where a leaf control's value comes from on the real devices (fed once a frame by <see cref="Devices"/>).</summary>
internal enum Source { None, Key, MouseButton, MouseDelta, MouseScroll, MousePosition, PadAxis, PadButton, PadStick }

/// <summary>A value along one axis (Unity's AxisControl), read from its Input slot.</summary>
public class AxisControl : InputControl<float>
{
    internal Source source;
    internal int index, component;
    int slot = -1;
    /// <summary>The value the devices read last frame, and whether this frame's differs (Unity sends a device's state
    /// only when it changes: a pointer resting anywhere, or a key held, is no new input).</summary>
    internal float lastRead;
    internal bool changed;

    public AxisControl(string name, string displayName = null) : base(name, displayName) { }

    /// <summary>The Input slot (registered on first use; the devices feed it from then on).</summary>
    internal int Slot
    {
        get
        {
            if (slot >= 0) return slot;
            slot = Input.SlotOf("<" + device.layout + ">" + path[(device.name.Length + 1)..]);
            Devices.Feed(this);
            return slot;
        }
    }

    public override float ReadValue() => Input.ValueAt(Slot);
    public override float EvaluateMagnitude() => MathF.Abs(ReadValue());
}

/// <summary>A button (Unity's ButtonControl): pressed at half way or more, as analog triggers are.</summary>
public class ButtonControl : AxisControl
{
    public const float pressPoint = 0.5f;
    public ButtonControl(string name, string displayName = null) : base(name, displayName) { }
    public bool isPressed => Input.HeldAt(Slot);
    public bool wasPressedThisFrame => Input.PressedAt(Slot);
    public bool wasReleasedThisFrame => Input.ReleasedAt(Slot);
    public override float ReadValue() => Input.ValueAt(Slot);
}

public class KeyControl : ButtonControl
{
    public Key keyCode { get; }
    internal KeyControl(string name, string displayName, Key key) : base(name, displayName) { keyCode = key; }
}

/// <summary>Two axes (Unity's Vector2Control).</summary>
public class Vector2Control : InputControl<Vector2>
{
    public AxisControl x { get; internal set; }
    public AxisControl y { get; internal set; }
    public Vector2Control(string name, string displayName = null) : base(name, displayName) { }
    public override Vector2 ReadValue() => new(x.ReadValue(), y.ReadValue());
    public override float EvaluateMagnitude() => ReadValue().Length();
}

/// <summary>A stick, or the d-pad: x and y with up/down/left/right as buttons.</summary>
public class StickControl : Vector2Control
{
    public ButtonControl up { get; internal set; }
    public ButtonControl down { get; internal set; }
    public ButtonControl left { get; internal set; }
    public ButtonControl right { get; internal set; }
    public StickControl(string name, string displayName = null) : base(name, displayName) { }
}

public sealed class DpadControl : StickControl
{
    public DpadControl(string name, string displayName = null) : base(name, displayName) { }
}

/// <summary>A device (Unity's InputDevice): the keyboard, the mouse or the gamepad. One of each, as SDL gives Kettle.</summary>
public abstract class InputDevice : InputControl
{
    protected InputDevice(string name) : base(name) { device = this; }
    public override string layout => name;
    public bool added => true;
    public bool enabled => true;
    public int deviceId => name.GetHashCode();
    public double lastUpdateTime => Time.unscaledTime;
    public InputDeviceDescription description => new() { product = displayName, manufacturer = "", interfaceName = "SDL" };

    public override float EvaluateMagnitude() => 0;
    public override object ReadValueAsObject() => null;

    private protected ButtonControl Button(string name, string display, Source source, int index, int component = 0)
    {
        var b = Add(new ButtonControl(name, display));
        b.source = source; b.index = index; b.component = component;
        return b;
    }

    private protected AxisControl Axis(InputControl under, string name, Source source, int index, int component)
    {
        var a = under.Add(new AxisControl(name));
        a.source = source; a.index = index; a.component = component;
        return a;
    }

    private protected StickControl Stick(string name, string display, Source source, int index, bool dpad = false)
    {
        var s = Add(dpad ? new DpadControl(name, display) : new StickControl(name, display));
        s.x = Axis(s, "x", source, index, 0);
        s.y = Axis(s, "y", source, index, 1);
        foreach (var (n, c) in new[] { ("up", 2), ("down", 3), ("left", 4), ("right", 5) })
        {
            var b = s.Add(new ButtonControl(n));
            b.source = source; b.index = index; b.component = c;
            switch (n) { case "up": s.up = b; break; case "down": s.down = b; break; case "left": s.left = b; break; default: s.right = b; break; }
        }
        return s;
    }

    private protected Vector2Control Pair(string name, string display, Source source)
    {
        var v = Add(new Vector2Control(name, display));
        v.x = Axis(v, "x", source, 0, 0);
        v.y = Axis(v, "y", source, 0, 1);
        return v;
    }
}

public struct InputDeviceDescription
{
    public string interfaceName, deviceClass, manufacturer, product, serial, version, capabilities;
}

/// <summary>The keyboard (Unity's Keyboard): a key control for every <see cref="Key"/>, by index or by name.</summary>
public sealed class Keyboard : InputDevice
{
    public static Keyboard current { get; } = new();
    readonly KeyControl[] keys = new KeyControl[(int)Key.OEM5 + 1];

    Keyboard() : base("Keyboard")
    {
        foreach (var (key, control, display, scancode) in KeyTable.All)
        {
            var k = Add(new KeyControl(control, display, key));
            k.source = Source.Key; k.index = scancode;
            keys[(int)key] = k;
        }
        anyKey = Add(new ButtonControl("anyKey", "Any Key"));
        anyKey.source = Source.Key; anyKey.index = -1;
        shiftKey = Add(new ButtonControl("shift", "Shift")); shiftKey.source = Source.Key; shiftKey.index = -2;
        ctrlKey = Add(new ButtonControl("ctrl", "Control")); ctrlKey.source = Source.Key; ctrlKey.index = -3;
        altKey = Add(new ButtonControl("alt", "Alt")); altKey.source = Source.Key; altKey.index = -4;
    }

    public KeyControl this[Key key] => keys[(int)key];
    public IReadOnlyList<KeyControl> allKeys => keys.Where(k => k != null).ToList();
    public ButtonControl anyKey { get; }
    public ButtonControl shiftKey { get; }
    public ButtonControl ctrlKey { get; }
    public ButtonControl altKey { get; }

    public KeyControl spaceKey => this[Key.Space];
    public KeyControl enterKey => this[Key.Enter];
    public KeyControl escapeKey => this[Key.Escape];
    public KeyControl tabKey => this[Key.Tab];
    public KeyControl backspaceKey => this[Key.Backspace];
    public KeyControl leftShiftKey => this[Key.LeftShift];
    public KeyControl rightShiftKey => this[Key.RightShift];
    public KeyControl leftCtrlKey => this[Key.LeftCtrl];
    public KeyControl rightCtrlKey => this[Key.RightCtrl];
    public KeyControl leftAltKey => this[Key.LeftAlt];
    public KeyControl rightAltKey => this[Key.RightAlt];
    public KeyControl upArrowKey => this[Key.UpArrow];
    public KeyControl downArrowKey => this[Key.DownArrow];
    public KeyControl leftArrowKey => this[Key.LeftArrow];
    public KeyControl rightArrowKey => this[Key.RightArrow];
    public KeyControl aKey => this[Key.A];
    public KeyControl dKey => this[Key.D];
    public KeyControl eKey => this[Key.E];
    public KeyControl fKey => this[Key.F];
    public KeyControl qKey => this[Key.Q];
    public KeyControl rKey => this[Key.R];
    public KeyControl sKey => this[Key.S];
    public KeyControl wKey => this[Key.W];
    public KeyControl f1Key => this[Key.F1];
    public KeyControl f2Key => this[Key.F2];
    public KeyControl f3Key => this[Key.F3];
    public KeyControl f4Key => this[Key.F4];
    public KeyControl f5Key => this[Key.F5];
    public KeyControl f12Key => this[Key.F12];
    public KeyControl digit1Key => this[Key.Digit1];
    public KeyControl digit0Key => this[Key.Digit0];
}

/// <summary>The mouse (Unity's Mouse): position from the bottom left, delta per frame (y up), scroll, three buttons.</summary>
public sealed class Mouse : InputDevice
{
    public static Mouse current { get; } = new();

    Mouse() : base("Mouse")
    {
        position = Pair("position", "Position", Source.MousePosition);
        delta = Pair("delta", "Delta", Source.MouseDelta);
        scroll = Pair("scroll", "Scroll", Source.MouseScroll);
        leftButton = Button("leftButton", "Left Button", Source.MouseButton, 0);
        rightButton = Button("rightButton", "Right Button", Source.MouseButton, 2);
        middleButton = Button("middleButton", "Middle Button", Source.MouseButton, 1);
        press = leftButton;
    }

    public Vector2Control position { get; }
    public Vector2Control delta { get; }
    /// <summary>Wheel movement this frame: 120 a notch, as Unity reports it on Windows.</summary>
    public Vector2Control scroll { get; }
    public ButtonControl leftButton { get; }
    public ButtonControl rightButton { get; }
    public ButtonControl middleButton { get; }
    public ButtonControl press { get; }
    public void WarpCursorPosition(Vector2 position) { }
}

/// <summary>The gamepad (Unity's Gamepad, SDL's standard layout with Xbox names: south is A). <see cref="current"/>
/// is null while none is connected, unless one is added for a test with <see cref="InputSystem.AddDevice{T}"/>.</summary>
public sealed class Gamepad : InputDevice
{
    internal static readonly Gamepad pad = new();
    internal static bool simulated;

    public static Gamepad current => Pad.Connected || simulated ? pad : null;
    public static IReadOnlyList<Gamepad> all => current == null ? Array.Empty<Gamepad>() : new[] { pad };

    Gamepad() : base("Gamepad")
    {
        leftStick = Stick("leftStick", "Left Stick", Source.PadStick, 0);
        rightStick = Stick("rightStick", "Right Stick", Source.PadStick, 1);
        dpad = Stick("dpad", "D-Pad", Source.PadButton, -1, dpad: true);
        buttonSouth = Button("buttonSouth", "A", Source.PadButton, (int)Pad.Button.South);
        buttonEast = Button("buttonEast", "B", Source.PadButton, (int)Pad.Button.East);
        buttonWest = Button("buttonWest", "X", Source.PadButton, (int)Pad.Button.West);
        buttonNorth = Button("buttonNorth", "Y", Source.PadButton, (int)Pad.Button.North);
        startButton = Button("start", "Start", Source.PadButton, (int)Pad.Button.Start);
        selectButton = Button("select", "Select", Source.PadButton, (int)Pad.Button.Back);
        leftShoulder = Button("leftShoulder", "Left Shoulder", Source.PadButton, (int)Pad.Button.LeftShoulder);
        rightShoulder = Button("rightShoulder", "Right Shoulder", Source.PadButton, (int)Pad.Button.RightShoulder);
        leftStickButton = Button("leftStickPress", "Left Stick Press", Source.PadButton, (int)Pad.Button.LeftStick);
        rightStickButton = Button("rightStickPress", "Right Stick Press", Source.PadButton, (int)Pad.Button.RightStick);
        leftTrigger = Button("leftTrigger", "Left Trigger", Source.PadAxis, (int)Pad.Axis.LeftTrigger);
        rightTrigger = Button("rightTrigger", "Right Trigger", Source.PadAxis, (int)Pad.Axis.RightTrigger);
    }

    public StickControl leftStick { get; }
    public StickControl rightStick { get; }
    public StickControl dpad { get; }
    public ButtonControl buttonSouth { get; }
    public ButtonControl buttonEast { get; }
    public ButtonControl buttonWest { get; }
    public ButtonControl buttonNorth { get; }
    public ButtonControl aButton => buttonSouth;
    public ButtonControl bButton => buttonEast;
    public ButtonControl xButton => buttonWest;
    public ButtonControl yButton => buttonNorth;
    public ButtonControl crossButton => buttonSouth;
    public ButtonControl circleButton => buttonEast;
    public ButtonControl squareButton => buttonWest;
    public ButtonControl triangleButton => buttonNorth;
    public ButtonControl startButton { get; }
    public ButtonControl selectButton { get; }
    public ButtonControl leftShoulder { get; }
    public ButtonControl rightShoulder { get; }
    public ButtonControl leftStickButton { get; }
    public ButtonControl rightStickButton { get; }
    public ButtonControl leftTrigger { get; }
    public ButtonControl rightTrigger { get; }

    /// <summary>Who made the connected pad (Kettle's; Unity tells by layout). Xbox with none connected, or a
    /// simulated one unless a test sets <see cref="simulatedMake"/>.</summary>
    public GamepadMake make => simulated && !Pad.Connected ? simulatedMake : (GamepadMake)(int)Pad.Kind;
    internal static GamepadMake simulatedMake;
    GamepadMake named = GamepadMake.Xbox;

    /// <summary>The face buttons' names follow the make ("Cross" on a PlayStation pad, "B" for a Switch pad's south).</summary>
    internal void Name()
    {
        var m = make;
        if (m == named) return;
        named = m;
        (buttonSouth.displayName, buttonEast.displayName, buttonWest.displayName, buttonNorth.displayName) = m switch
        {
            GamepadMake.PlayStation => ("Cross", "Circle", "Square", "Triangle"),
            GamepadMake.Switch => ("B", "A", "Y", "X"),
            _ => ("A", "B", "X", "Y"),
        };
        (startButton.displayName, selectButton.displayName) = m switch
        {
            GamepadMake.PlayStation => ("Options", "Share"),
            GamepadMake.Switch => ("Plus", "Minus"),
            _ => ("Start", "Select"),
        };
    }

    public void SetMotorSpeeds(float lowFrequency, float highFrequency) { }
    public void ResetHaptics() { }
    public void PauseHaptics() { }
    public void ResumeHaptics() { }
}

/// <summary>Who made a gamepad (<see cref="Gamepad.make"/>).</summary>
public enum GamepadMake { Xbox, PlayStation, Switch, Steam, Other }

/// <summary>Finds controls by path.</summary>
public static class InputControlPath
{
    /// <summary>A control under <paramref name="under"/> by names ("leftStick/up"), case ignored; usages in braces
    /// ("{Submit}", "{Cancel}") pick the gamepad's face buttons.</summary>
    public static InputControl TryFindChild(InputControl under, string path)
    {
        if (under == null || string.IsNullOrEmpty(path)) return null;
        var c = under;
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            InputControl next = null;
            if (part.StartsWith('{') && c is Gamepad g)
                next = part.Trim('{', '}').ToLowerInvariant() switch
                {
                    "submit" or "primaryaction" => g.buttonSouth,
                    "cancel" or "back" or "secondaryaction" => g.buttonEast,
                    "menu" => g.startButton,
                    "primary2dmotion" => g.leftStick,
                    "secondary2dmotion" => g.rightStick,
                    _ => null,
                };
            else if (part.StartsWith('{') && c is Keyboard k)
                next = part.Trim('{', '}').ToLowerInvariant() switch { "submit" => k[Key.Enter], "cancel" or "back" => k[Key.Escape], _ => null };
            else
                foreach (var ch in c.children)
                    if (string.Equals(ch.name, part, StringComparison.OrdinalIgnoreCase)) { next = ch; break; }
            if (next == null && c is Gamepad pad)
                next = part.ToLowerInvariant() switch
                {
                    "buttona" or "a" or "cross" => pad.buttonSouth, "buttonb" or "b" or "circle" => pad.buttonEast,
                    "buttonx" or "x" or "square" => pad.buttonWest, "buttony" or "y" or "triangle" => pad.buttonNorth,
                    "leftstickbutton" => pad.leftStickButton, "rightstickbutton" => pad.rightStickButton,
                    "back" or "view" => pad.selectButton, "menu" or "options" => pad.startButton,
                    _ => null,
                };
            if (next == null) return null;
            c = next;
        }
        return c;
    }

    /// <summary>The device a binding path names ("&lt;Gamepad&gt;/start" → the gamepad), whether or not one is connected.</summary>
    internal static InputDevice Device(string layout) => layout.ToLowerInvariant() switch
    {
        "keyboard" => Keyboard.current,
        "mouse" or "pointer" => Mouse.current,
        "gamepad" or "xinputcontroller" or "dualshockgamepad" or "dualsensegamepadhid" or "switchprocontrollerhid" or "joystick" or "*" => Gamepad.pad,
        _ => null,
    };

    /// <summary>The control a binding path names: "&lt;Keyboard&gt;/w", "&lt;Gamepad&gt;/leftStick/up",
    /// "&lt;Mouse&gt;/scroll/y", "&lt;Gamepad&gt;/{Submit}"; null for a device Kettle doesn't have.</summary>
    public static InputControl Resolve(string path)
    {
        if (string.IsNullOrEmpty(path) || path[0] != '<' && path[0] != '*') return null;
        int close = path[0] == '*' ? 0 : path.IndexOf('>');
        if (close < 0) return null;
        string layout = path[0] == '*' ? "*" : path[1..close];
        var device = Device(layout);
        string rest = path[(close + 1)..].TrimStart('/');
        return rest.Length == 0 ? device : TryFindChild(device, rest);
    }
}
