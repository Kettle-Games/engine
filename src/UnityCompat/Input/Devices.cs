using System;
using System.Collections.Generic;
using Kettle.Input;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.Layouts;
using UnityEngine.InputSystem.Utilities;

namespace UnityEngine.InputSystem.Layouts
{
    [Serializable]
    public struct InputDeviceDescription
    {
        public string interfaceName { get; set; }
        public string deviceClass { get; set; }
        public string manufacturer { get; set; }
        public string product { get; set; }
        public string serial { get; set; }
        public string version { get; set; }
        public string capabilities { get; set; }
        public bool empty => string.IsNullOrEmpty(interfaceName) && string.IsNullOrEmpty(deviceClass) && string.IsNullOrEmpty(product);
        public override string ToString() => $"{manufacturer} {product} ({interfaceName})";
    }
}

namespace UnityEngine.InputSystem
{
    public enum InputDeviceChange
    {
        Added, Removed, Disconnected, Reconnected, Enabled, Disabled, UsageChanged, ConfigurationChanged, SoftReset, HardReset,
    }

    /// <summary>A device: the root of a tree of controls. Kettle builds Keyboard and Mouse at start and a Gamepad per
    /// connected pad (from InputHub); their leaves are sampled once per frame.</summary>
    public class InputDevice : InputControl
    {
        public const int InvalidDeviceId = 0;
        static int s_NextId = 1;
        internal int m_DeviceId;
        internal InputDeviceDescription m_Description;
        internal bool m_Added, m_Enabled = true;
        internal InputControl[] m_AllControls = Array.Empty<InputControl>();
        internal InputControl[] m_Leaves = Array.Empty<InputControl>();
        internal StickControl[] m_Sticks = Array.Empty<StickControl>();
        internal bool m_ChangedThisFrame;
        internal double m_LastUpdateTime;
        internal int m_LastUpdateFrame = -1;
        List<InputControl> buildChildren;

        public InputDevice() { m_DeviceId = s_NextId++; }

        public int deviceId => m_DeviceId;
        public InputDeviceDescription description => m_Description;
        public bool added => m_Added;
        public bool enabled => m_Enabled;
        public bool canRunInBackground => true;
        public bool native => true;
        public bool remote => false;
        public bool updateBeforeRender => false;
        public double lastUpdateTime => m_LastUpdateTime;
        public bool wasUpdatedThisFrame => m_LastUpdateFrame == InputSystem.s_UpdateCount;
        public ReadOnlyArray<InputControl> allControls => new ReadOnlyArray<InputControl>(m_AllControls);
        public override Type valueType => typeof(byte[]);
        public override int valueSizeInBytes => 0;
        public override object ReadValueAsObject() => null;

        public virtual void MakeCurrent() { }
        protected virtual void OnAdded() { }
        protected virtual void OnRemoved() { }
        internal void CallOnAdded() => OnAdded();
        internal void CallOnRemoved() => OnRemoved();

        // ---- building (once, when the device is created)

        internal T Add<T>(InputControl parent, T control, string name, string display, string layout, string shortDisplay = null) where T : InputControl
        {
            control.m_Name = name; control.m_DisplayName = display; control.m_ShortDisplayName = shortDisplay; control.m_Layout = layout;
            control.m_Parent = parent;
            control.m_Device = this;
            if (parent is InputDevice d) (d.buildChildren ??= new List<InputControl>()).Add(control);
            else (pending ??= new List<(InputControl, InputControl)>()).Add((parent, control));
            return control;
        }
        List<(InputControl parent, InputControl child)> pending;

        internal ButtonControl Button(InputControl parent, string name, string display, Func<float> source, string shortDisplay = null)
            => Add(parent, new ButtonControl { m_Source = source }, name, display, "Button", shortDisplay);

        internal AxisControl Axis(InputControl parent, string name, string display, Func<float> source)
            => Add(parent, new AxisControl { m_Source = source }, name, display, "Axis");

        internal TV Vector<TV>(InputControl parent, TV control, string name, string display, string layout, Func<float> x, Func<float> y, bool buttons, bool positionLike = false, string shortDisplay = null) where TV : Vector2Control
        {
            Add(parent, control, name, display, layout, shortDisplay);
            var ax = Axis(control, "x", "X", x);
            var ay = Axis(control, "y", "Y", y);
            ax.m_NoMagnitude = ay.m_NoMagnitude = positionLike;
            control.x = ax; control.y = ay;
            if (buttons)
            {
                ButtonControl up = Button(control, "up", "Up", () => Math.Max(0f, y()));
                ButtonControl down = Button(control, "down", "Down", () => Math.Max(0f, -y()));
                ButtonControl left = Button(control, "left", "Left", () => Math.Max(0f, -x()));
                ButtonControl right = Button(control, "right", "Right", () => Math.Max(0f, x()));
                up.m_Synthetic = down.m_Synthetic = left.m_Synthetic = right.m_Synthetic = true;
                if (control is DeltaControl dc) { dc.up = up; dc.down = down; dc.left = left; dc.right = right; }
                if (control is StickControl sc) { sc.up = up; sc.down = down; sc.left = left; sc.right = right; }
            }
            return control;
        }

        /// <summary>Wires children arrays, paths and the leaf list after all Add calls.</summary>
        internal void FinishBuild()
        {
            m_Device = this;
            var childLists = new Dictionary<InputControl, List<InputControl>>();
            if (pending != null)
                foreach (var (p, c) in pending)
                {
                    if (!childLists.TryGetValue(p, out var l)) childLists[p] = l = new List<InputControl>();
                    l.Add(c);
                }
            m_Children = buildChildren?.ToArray() ?? Array.Empty<InputControl>();
            foreach (var kv in childLists) kv.Key.m_Children = kv.Value.ToArray();
            buildChildren = null; pending = null;

            var all = new List<InputControl>();
            var leaves = new List<InputControl>();
            var sticks = new List<StickControl>();
            void Walk(InputControl c)
            {
                foreach (var child in c.m_Children)
                {
                    child.m_Path = null;
                    all.Add(child);
                    if (child.m_Children.Length == 0) leaves.Add(child);
                    if (child is AxisControl ax && (c is DeltaControl || c.m_Parent is DeltaControl)) ax.m_IsDelta = true;
                    if (child is StickControl s) sticks.Add(s);
                    Walk(child);
                }
            }
            m_Path = null;
            Walk(this);
            m_AllControls = all.ToArray();
            m_Leaves = leaves.ToArray();
            m_Sticks = sticks.ToArray();
        }

        /// <summary>Reads every leaf from InputHub (once per frame); true if anything changed.</summary>
        internal bool SampleAll()
        {
            bool changed = false;
            var leaves = m_Leaves;
            for (int i = 0; i < leaves.Length; i++) { leaves[i].Sample(); changed |= leaves[i].Changed; }
            var sticks = m_Sticks;
            for (int i = 0; i < sticks.Length; i++) sticks[i].SampleVector();
            m_ChangedThisFrame = changed;
            return changed;
        }

        internal static void Rename(InputDevice d, string name) { d.m_Name = name; d.m_Path = null; foreach (var c in d.m_AllControls) c.m_Path = null; }
    }

    // ------------------------------------------------------------------ Keyboard

    public class Keyboard : InputDevice
    {
        public const int KeyCount = (int)Key.OEM5;
        static Keyboard s_Current;
        public static Keyboard current { get { InputSystem.EnsureInitialized(); return s_Current; } private set => s_Current = value; }

        internal KeyControl[] m_Keys = new KeyControl[KeyCount + 1];
        KeyControl[] m_AllKeys;
        public event Action<char> onTextInput;
        public event Action<IMECompositionString> onIMECompositionChange;

        public ReadOnlyArray<KeyControl> allKeys => new ReadOnlyArray<KeyControl>(m_AllKeys);
        public AnyKeyControl anyKey { get; private set; }
        public ButtonControl shiftKey { get; private set; }
        public ButtonControl ctrlKey { get; private set; }
        public ButtonControl altKey { get; private set; }
        public ButtonControl imeSelected { get; private set; }
        public string keyboardLayout => "US";

        public KeyControl this[Key key]
        {
            get
            {
                int i = (int)key;
                if (i <= 0 || i > KeyCount) throw new ArgumentOutOfRangeException(nameof(key));
                return m_Keys[i];
            }
        }

        public void SetIMEEnabled(bool enabled) { }
        public void SetIMECursorPosition(Vector2 position) { }
        public override void MakeCurrent() => current = this;
        protected override void OnRemoved() { if (current == this) current = null; }

        internal Keyboard()
        {
            m_Name = "Keyboard"; m_DisplayName = "Keyboard"; m_Layout = "Keyboard";
            m_Description = new InputDeviceDescription { interfaceName = "Kettle", deviceClass = "Keyboard", product = "Keyboard" };
            var down = InputHub.Keys.Down;
            anyKey = Add(this, new AnyKeyControl
            {
                m_Source = () => { if (InputHub.GameKeyboardBlocked) return 0f; for (int i = 0; i < down.Length; i++) if (down[i]) return 1f; return 0f; },
                m_Synthetic = true,
            }, "anyKey", "Any Key", "AnyKey");
            var table = KeyTable.Keys;
            var list = new List<KeyControl>();
            for (int k = 1; k <= KeyCount && k < table.Length; k++)
            {
                int sc = table[k].Scancode;
                var kc = new KeyControl { m_Key = (Key)k, m_ScanCode = sc, m_Source = sc >= 0 ? () => down[sc] && !InputHub.GameKeyboardBlocked ? 1f : 0f : (Func<float>)(() => 0f) };
                Add(this, kc, table[k].Name, table[k].Display, "Key");
                if (k == (int)Key.Enter) kc.m_Usages = new[] { "Submit" };
                if (k == (int)Key.Escape) kc.m_Usages = new[] { "Back", "Cancel" };
                if (k == (int)Key.LeftMeta) kc.m_Aliases = new[] { "leftWindows", "leftApple", "leftCommand" };
                if (k == (int)Key.RightMeta) kc.m_Aliases = new[] { "rightWindows", "rightApple", "rightCommand" };
                if (k == (int)Key.RightAlt) kc.m_Aliases = new[] { "AltGr" };
                m_Keys[k] = kc;
                list.Add(kc);
            }
            m_AllKeys = list.ToArray();
            int ls = table[(int)Key.LeftShift].Scancode, rs = table[(int)Key.RightShift].Scancode;
            int lc = table[(int)Key.LeftCtrl].Scancode, rc = table[(int)Key.RightCtrl].Scancode;
            int la = table[(int)Key.LeftAlt].Scancode, ra = table[(int)Key.RightAlt].Scancode;
            shiftKey = Button(this, "shift", "Shift", () => down[ls] || down[rs] ? 1f : 0f); shiftKey.m_Synthetic = true;
            ctrlKey = Button(this, "ctrl", "Control", () => down[lc] || down[rc] ? 1f : 0f); ctrlKey.m_Synthetic = true;
            altKey = Button(this, "alt", "Alt", () => down[la] || down[ra] ? 1f : 0f); altKey.m_Synthetic = true;
            imeSelected = Button(this, "imeSelected", "IME Selected", () => 0f); imeSelected.m_Synthetic = true;
            FinishBuild();
        }

        internal void RaiseText(char c)
        {
            var h = onTextInput;
            if (h == null) return;
            try { h(c); } catch (Exception e) { Kettle.Log.Exception(e, "Keyboard.onTextInput"); }
        }

        public KeyControl spaceKey => m_Keys[(int)Key.Space];
        public KeyControl enterKey => m_Keys[(int)Key.Enter];
        public KeyControl tabKey => m_Keys[(int)Key.Tab];
        public KeyControl backquoteKey => m_Keys[(int)Key.Backquote];
        public KeyControl quoteKey => m_Keys[(int)Key.Quote];
        public KeyControl semicolonKey => m_Keys[(int)Key.Semicolon];
        public KeyControl commaKey => m_Keys[(int)Key.Comma];
        public KeyControl periodKey => m_Keys[(int)Key.Period];
        public KeyControl slashKey => m_Keys[(int)Key.Slash];
        public KeyControl backslashKey => m_Keys[(int)Key.Backslash];
        public KeyControl leftBracketKey => m_Keys[(int)Key.LeftBracket];
        public KeyControl rightBracketKey => m_Keys[(int)Key.RightBracket];
        public KeyControl minusKey => m_Keys[(int)Key.Minus];
        public KeyControl equalsKey => m_Keys[(int)Key.Equals];
        public KeyControl aKey => m_Keys[(int)Key.A];
        public KeyControl bKey => m_Keys[(int)Key.B];
        public KeyControl cKey => m_Keys[(int)Key.C];
        public KeyControl dKey => m_Keys[(int)Key.D];
        public KeyControl eKey => m_Keys[(int)Key.E];
        public KeyControl fKey => m_Keys[(int)Key.F];
        public KeyControl gKey => m_Keys[(int)Key.G];
        public KeyControl hKey => m_Keys[(int)Key.H];
        public KeyControl iKey => m_Keys[(int)Key.I];
        public KeyControl jKey => m_Keys[(int)Key.J];
        public KeyControl kKey => m_Keys[(int)Key.K];
        public KeyControl lKey => m_Keys[(int)Key.L];
        public KeyControl mKey => m_Keys[(int)Key.M];
        public KeyControl nKey => m_Keys[(int)Key.N];
        public KeyControl oKey => m_Keys[(int)Key.O];
        public KeyControl pKey => m_Keys[(int)Key.P];
        public KeyControl qKey => m_Keys[(int)Key.Q];
        public KeyControl rKey => m_Keys[(int)Key.R];
        public KeyControl sKey => m_Keys[(int)Key.S];
        public KeyControl tKey => m_Keys[(int)Key.T];
        public KeyControl uKey => m_Keys[(int)Key.U];
        public KeyControl vKey => m_Keys[(int)Key.V];
        public KeyControl wKey => m_Keys[(int)Key.W];
        public KeyControl xKey => m_Keys[(int)Key.X];
        public KeyControl yKey => m_Keys[(int)Key.Y];
        public KeyControl zKey => m_Keys[(int)Key.Z];
        public KeyControl digit1Key => m_Keys[(int)Key.Digit1];
        public KeyControl digit2Key => m_Keys[(int)Key.Digit2];
        public KeyControl digit3Key => m_Keys[(int)Key.Digit3];
        public KeyControl digit4Key => m_Keys[(int)Key.Digit4];
        public KeyControl digit5Key => m_Keys[(int)Key.Digit5];
        public KeyControl digit6Key => m_Keys[(int)Key.Digit6];
        public KeyControl digit7Key => m_Keys[(int)Key.Digit7];
        public KeyControl digit8Key => m_Keys[(int)Key.Digit8];
        public KeyControl digit9Key => m_Keys[(int)Key.Digit9];
        public KeyControl digit0Key => m_Keys[(int)Key.Digit0];
        public KeyControl leftShiftKey => m_Keys[(int)Key.LeftShift];
        public KeyControl rightShiftKey => m_Keys[(int)Key.RightShift];
        public KeyControl leftAltKey => m_Keys[(int)Key.LeftAlt];
        public KeyControl rightAltKey => m_Keys[(int)Key.RightAlt];
        public KeyControl leftCtrlKey => m_Keys[(int)Key.LeftCtrl];
        public KeyControl rightCtrlKey => m_Keys[(int)Key.RightCtrl];
        public KeyControl leftMetaKey => m_Keys[(int)Key.LeftMeta];
        public KeyControl rightMetaKey => m_Keys[(int)Key.RightMeta];
        public KeyControl leftWindowsKey => m_Keys[(int)Key.LeftMeta];
        public KeyControl rightWindowsKey => m_Keys[(int)Key.RightMeta];
        public KeyControl leftAppleKey => m_Keys[(int)Key.LeftMeta];
        public KeyControl rightAppleKey => m_Keys[(int)Key.RightMeta];
        public KeyControl leftCommandKey => m_Keys[(int)Key.LeftMeta];
        public KeyControl rightCommandKey => m_Keys[(int)Key.RightMeta];
        public KeyControl contextMenuKey => m_Keys[(int)Key.ContextMenu];
        public KeyControl escapeKey => m_Keys[(int)Key.Escape];
        public KeyControl leftArrowKey => m_Keys[(int)Key.LeftArrow];
        public KeyControl rightArrowKey => m_Keys[(int)Key.RightArrow];
        public KeyControl upArrowKey => m_Keys[(int)Key.UpArrow];
        public KeyControl downArrowKey => m_Keys[(int)Key.DownArrow];
        public KeyControl backspaceKey => m_Keys[(int)Key.Backspace];
        public KeyControl pageDownKey => m_Keys[(int)Key.PageDown];
        public KeyControl pageUpKey => m_Keys[(int)Key.PageUp];
        public KeyControl homeKey => m_Keys[(int)Key.Home];
        public KeyControl endKey => m_Keys[(int)Key.End];
        public KeyControl insertKey => m_Keys[(int)Key.Insert];
        public KeyControl deleteKey => m_Keys[(int)Key.Delete];
        public KeyControl capsLockKey => m_Keys[(int)Key.CapsLock];
        public KeyControl numLockKey => m_Keys[(int)Key.NumLock];
        public KeyControl printScreenKey => m_Keys[(int)Key.PrintScreen];
        public KeyControl scrollLockKey => m_Keys[(int)Key.ScrollLock];
        public KeyControl pauseKey => m_Keys[(int)Key.Pause];
        public KeyControl numpadEnterKey => m_Keys[(int)Key.NumpadEnter];
        public KeyControl numpadDivideKey => m_Keys[(int)Key.NumpadDivide];
        public KeyControl numpadMultiplyKey => m_Keys[(int)Key.NumpadMultiply];
        public KeyControl numpadPlusKey => m_Keys[(int)Key.NumpadPlus];
        public KeyControl numpadMinusKey => m_Keys[(int)Key.NumpadMinus];
        public KeyControl numpadPeriodKey => m_Keys[(int)Key.NumpadPeriod];
        public KeyControl numpadEqualsKey => m_Keys[(int)Key.NumpadEquals];
        public KeyControl numpad0Key => m_Keys[(int)Key.Numpad0];
        public KeyControl numpad1Key => m_Keys[(int)Key.Numpad1];
        public KeyControl numpad2Key => m_Keys[(int)Key.Numpad2];
        public KeyControl numpad3Key => m_Keys[(int)Key.Numpad3];
        public KeyControl numpad4Key => m_Keys[(int)Key.Numpad4];
        public KeyControl numpad5Key => m_Keys[(int)Key.Numpad5];
        public KeyControl numpad6Key => m_Keys[(int)Key.Numpad6];
        public KeyControl numpad7Key => m_Keys[(int)Key.Numpad7];
        public KeyControl numpad8Key => m_Keys[(int)Key.Numpad8];
        public KeyControl numpad9Key => m_Keys[(int)Key.Numpad9];
        public KeyControl f1Key => m_Keys[(int)Key.F1];
        public KeyControl f2Key => m_Keys[(int)Key.F2];
        public KeyControl f3Key => m_Keys[(int)Key.F3];
        public KeyControl f4Key => m_Keys[(int)Key.F4];
        public KeyControl f5Key => m_Keys[(int)Key.F5];
        public KeyControl f6Key => m_Keys[(int)Key.F6];
        public KeyControl f7Key => m_Keys[(int)Key.F7];
        public KeyControl f8Key => m_Keys[(int)Key.F8];
        public KeyControl f9Key => m_Keys[(int)Key.F9];
        public KeyControl f10Key => m_Keys[(int)Key.F10];
        public KeyControl f11Key => m_Keys[(int)Key.F11];
        public KeyControl f12Key => m_Keys[(int)Key.F12];
        public KeyControl oem1Key => m_Keys[(int)Key.OEM1];
        public KeyControl oem2Key => m_Keys[(int)Key.OEM2];
        public KeyControl oem3Key => m_Keys[(int)Key.OEM3];
        public KeyControl oem4Key => m_Keys[(int)Key.OEM4];
        public KeyControl oem5Key => m_Keys[(int)Key.OEM5];
    }

    public struct IMECompositionString
    {
        readonly string text;
        public IMECompositionString(string characters) { text = characters; }
        public int Count => text?.Length ?? 0;
        public char this[int index] => text[index];
        public override string ToString() => text ?? "";
    }

    // ------------------------------------------------------------------ Pointer / Mouse

    public class Pointer : InputDevice
    {
        static Pointer s_Current;
        public static Pointer current { get { InputSystem.EnsureInitialized(); return s_Current; } internal set => s_Current = value; }
        public Vector2Control position { get; protected set; }
        public DeltaControl delta { get; protected set; }
        public ButtonControl press { get; protected set; }
        public AxisControl pressure { get; protected set; }
        public Vector2Control radius { get; protected set; }
        public override void MakeCurrent() => current = this;
        protected override void OnRemoved() { if (current == this) current = null; }
    }

    public class Mouse : Pointer
    {
        static Mouse s_Current;
        public static new Mouse current { get { InputSystem.EnsureInitialized(); return s_Current; } private set => s_Current = value; }
        public DeltaControl scroll { get; private set; }
        public ButtonControl leftButton { get; private set; }
        public ButtonControl rightButton { get; private set; }
        public ButtonControl middleButton { get; private set; }
        public ButtonControl forwardButton { get; private set; }
        public ButtonControl backButton { get; private set; }
        public IntegerControl clickCount { get; private set; }

        public override void MakeCurrent() { base.MakeCurrent(); current = this; }
        protected override void OnRemoved() { base.OnRemoved(); if (current == this) current = null; }

        /// <summary>Moves the cursor (Unity screen coordinates, origin bottom-left).</summary>
        public void WarpCursorPosition(Vector2 position)
        {
            InputHub.WarpMouse(position.x, InputHub.WindowHeight - position.y);
        }

        internal Mouse()
        {
            m_Name = "Mouse"; m_DisplayName = "Mouse"; m_Layout = "Mouse";
            m_Description = new InputDeviceDescription { interfaceName = "Kettle", deviceClass = "Mouse", product = "Mouse" };
            var b = InputHub.MouseButtons.Down;
            position = Vector(this, new Vector2Control(), "position", "Position", "Vector2",
                () => InputHub.MouseX, () => InputHub.WindowHeight - InputHub.MouseY, buttons: false, positionLike: true);
            position.m_Usages = new[] { "Point" };
            delta = Vector(this, new DeltaControl(), "delta", "Delta", "Delta", () => InputHub.GameMouseBlocked ? 0f : InputHub.MouseDeltaX, () => InputHub.GameMouseBlocked ? 0f : -InputHub.MouseDeltaY, buttons: true);
            delta.m_Usages = new[] { "Secondary2DMotion" };
            scroll = Vector(this, new DeltaControl(), "scroll", "Scroll", "Delta", () => InputHub.GameMouseBlocked ? 0f : InputHub.ScrollX, () => InputHub.GameMouseBlocked ? 0f : InputHub.ScrollY, buttons: true);
            scroll.m_Usages = new[] { "ScrollHorizontal", "ScrollVertical" };
            leftButton = Button(this, "leftButton", "Left Button", () => b[0] && !InputHub.GameMouseBlocked ? 1f : 0f, "LMB");
            leftButton.m_Usages = new[] { "PrimaryAction" };
            rightButton = Button(this, "rightButton", "Right Button", () => b[1] && !InputHub.GameMouseBlocked ? 1f : 0f, "RMB");
            rightButton.m_Usages = new[] { "SecondaryAction" };
            middleButton = Button(this, "middleButton", "Middle Button", () => b[2] && !InputHub.GameMouseBlocked ? 1f : 0f, "MMB");
            backButton = Button(this, "backButton", "Back Button", () => b[3] && !InputHub.GameMouseBlocked ? 1f : 0f);
            forwardButton = Button(this, "forwardButton", "Forward Button", () => b[4] && !InputHub.GameMouseBlocked ? 1f : 0f);
            press = Button(this, "press", "Press", () => b[0] && !InputHub.GameMouseBlocked ? 1f : 0f); press.m_Synthetic = true;
            clickCount = Add(this, new IntegerControl { m_Source = () => 0 }, "clickCount", "Click Count", "Integer");
            FinishBuild();
        }
    }

    public class Touchscreen : Pointer
    {
        public static new Touchscreen current => null;
    }

    public class TrackedDevice : InputDevice { }

    // ------------------------------------------------------------------ Gamepad

    public enum GamepadButton
    {
        DpadUp = 0, DpadDown = 1, DpadLeft = 2, DpadRight = 3,
        North = 4, East = 5, South = 6, West = 7,
        LeftStick = 8, RightStick = 9, LeftShoulder = 10, RightShoulder = 11,
        Start = 12, Select = 13, LeftTrigger = 32, RightTrigger = 33,
        X = West, Y = North, A = South, B = East,
        Cross = South, Square = West, Triangle = North, Circle = East,
    }

    public class Gamepad : InputDevice
    {
        static readonly List<Gamepad> s_All = new List<Gamepad>();
        static Gamepad[] s_AllArray = Array.Empty<Gamepad>();
        static Gamepad s_Current;
        public static Gamepad current { get { InputSystem.EnsureInitialized(); return s_Current; } private set => s_Current = value; }
        public static ReadOnlyArray<Gamepad> all { get { InputSystem.EnsureInitialized(); return new ReadOnlyArray<Gamepad>(s_AllArray); } }

        internal GamepadState m_State;

        public ButtonControl buttonWest { get; private set; }
        public ButtonControl buttonNorth { get; private set; }
        public ButtonControl buttonSouth { get; private set; }
        public ButtonControl buttonEast { get; private set; }
        public ButtonControl leftStickButton { get; private set; }
        public ButtonControl rightStickButton { get; private set; }
        public ButtonControl startButton { get; private set; }
        public ButtonControl selectButton { get; private set; }
        public DpadControl dpad { get; private set; }
        public ButtonControl leftShoulder { get; private set; }
        public ButtonControl rightShoulder { get; private set; }
        public StickControl leftStick { get; private set; }
        public StickControl rightStick { get; private set; }
        public ButtonControl leftTrigger { get; private set; }
        public ButtonControl rightTrigger { get; private set; }
        public ButtonControl aButton => buttonSouth;
        public ButtonControl bButton => buttonEast;
        public ButtonControl xButton => buttonWest;
        public ButtonControl yButton => buttonNorth;
        public ButtonControl crossButton => buttonSouth;
        public ButtonControl circleButton => buttonEast;
        public ButtonControl squareButton => buttonWest;
        public ButtonControl triangleButton => buttonNorth;

        public ButtonControl this[GamepadButton button] => button switch
        {
            GamepadButton.North => buttonNorth,
            GamepadButton.South => buttonSouth,
            GamepadButton.East => buttonEast,
            GamepadButton.West => buttonWest,
            GamepadButton.Start => startButton,
            GamepadButton.Select => selectButton,
            GamepadButton.LeftShoulder => leftShoulder,
            GamepadButton.RightShoulder => rightShoulder,
            GamepadButton.LeftTrigger => leftTrigger,
            GamepadButton.RightTrigger => rightTrigger,
            GamepadButton.LeftStick => leftStickButton,
            GamepadButton.RightStick => rightStickButton,
            GamepadButton.DpadUp => dpad.up,
            GamepadButton.DpadDown => dpad.down,
            GamepadButton.DpadLeft => dpad.left,
            GamepadButton.DpadRight => dpad.right,
            _ => throw new InvalidOperationException("Unknown gamepad button " + button),
        };

        public void SetMotorSpeeds(float lowFrequency, float highFrequency) => InputHub.SetMotorSpeeds(m_State, lowFrequency, highFrequency);
        public void PauseHaptics() => InputHub.SetMotorSpeeds(m_State, 0, 0);
        public void ResumeHaptics() { }
        public void ResetHaptics() => InputHub.SetMotorSpeeds(m_State, 0, 0);

        public override void MakeCurrent() => current = this;
        protected override void OnAdded()
        {
            s_All.Add(this); s_AllArray = s_All.ToArray();
            current = this;
        }
        protected override void OnRemoved()
        {
            s_All.Remove(this); s_AllArray = s_All.ToArray();
            if (current == this) current = s_All.Count > 0 ? s_All[s_All.Count - 1] : null;
        }

        // the layout Unity's own input system would give the pad on Windows, which is what Bards' InputFamilies
        // tests (DualShockGamepad / SwitchProControllerHID / anything else = Xbox). A pad labelled the Nintendo way
        // (A east) counts as a Switch pad so its glyphs match its labels; Steam virtual pads and generic ones look
        // like XInput pads, as they do to Unity.
        static string LayoutOf(GamepadState s) => s.Kind switch
        {
            PadKind.PlayStation4 => "DualShock4GamepadHID",
            PadKind.PlayStation5 => "DualSenseGamepadHID",
            PadKind.SwitchPro => "SwitchProControllerHID",
            _ when s.NintendoLayout => "SwitchProControllerHID",
            _ => "XInputControllerWindows",
        };

        static string InterfaceOf(string layout) => layout == "XInputControllerWindows" ? "XInput" : "HID";

        /// <summary>The engine-side state behind this pad (SDL type, vendor/product, gyro, touchpad, ...).</summary>
        public GamepadState kettleState => m_State;

        // display names: { south, east, west, north, LB, RB, LT, RT, start, select, LS, RS }
        static readonly string[] XboxNames = { "A", "B", "X", "Y", "LB", "RB", "LT", "RT", "Menu", "View", "LS", "RS" };
        static readonly string[] PlayStationNames = { "Cross", "Circle", "Square", "Triangle", "L1", "R1", "L2", "R2", "Options", "Share", "L3", "R3" };
        static readonly string[] SwitchNames = { "B", "A", "Y", "X", "L", "R", "ZL", "ZR", "+", "-", "LS", "RS" };

        internal Gamepad(GamepadState state)
        {
            m_State = state;
            m_Layout = LayoutOf(state);
            m_Name = m_Layout;
            m_DisplayName = state.Name;
            m_Description = new InputDeviceDescription
            {
                interfaceName = InterfaceOf(m_Layout), deviceClass = "Gamepad", product = state.Name,
                manufacturer = state.Kind switch
                {
                    PadKind.PlayStation4 or PadKind.PlayStation5 => "Sony Interactive Entertainment",
                    PadKind.SwitchPro => "Nintendo",
                    PadKind.Xbox => "Microsoft",
                    PadKind.Steam => "Valve",
                    _ => "",
                },
                capabilities = state.SdlType ?? "",
            };
            var names = state.Kind switch
            {
                PadKind.PlayStation4 or PadKind.PlayStation5 => PlayStationNames,
                _ when state.NintendoLayout => SwitchNames,
                _ => XboxNames,
            };
            var btn = state.Buttons.Down;
            var axes = state.Axes;
            Func<float> B(PadButton b) => () => btn[(int)b] ? 1f : 0f;

            var s = InputSystem.settings;
            float dzMin = s.defaultDeadzoneMin, dzMax = s.defaultDeadzoneMax;

            dpad = Add(this, new DpadControl(), "dpad", "D-Pad", "Dpad");
            dpad.up = Button(dpad, "up", "D-Pad Up", B(PadButton.DpadUp));
            dpad.down = Button(dpad, "down", "D-Pad Down", B(PadButton.DpadDown));
            dpad.left = Button(dpad, "left", "D-Pad Left", B(PadButton.DpadLeft));
            dpad.right = Button(dpad, "right", "D-Pad Right", B(PadButton.DpadRight));
            var dx = Axis(dpad, "x", "X", () => (btn[(int)PadButton.DpadRight] ? 1f : 0f) - (btn[(int)PadButton.DpadLeft] ? 1f : 0f));
            var dy = Axis(dpad, "y", "Y", () => (btn[(int)PadButton.DpadUp] ? 1f : 0f) - (btn[(int)PadButton.DpadDown] ? 1f : 0f));
            dpad.x = dx; dpad.y = dy;
            dx.m_Synthetic = dy.m_Synthetic = true;

            buttonSouth = Button(this, "buttonSouth", names[0], B(PadButton.South));
            buttonSouth.m_Aliases = new[] { "a", "cross" };
            buttonEast = Button(this, "buttonEast", names[1], B(PadButton.East));
            buttonEast.m_Aliases = new[] { "b", "circle" };
            buttonWest = Button(this, "buttonWest", names[2], B(PadButton.West));
            buttonWest.m_Aliases = new[] { "x", "square" };
            buttonNorth = Button(this, "buttonNorth", names[3], B(PadButton.North));
            buttonNorth.m_Aliases = new[] { "y", "triangle" };
            // Submit / Cancel: the face button that means it on this make (a Switch pad's A is its east button).
            if (state.NintendoLayout)
            {
                buttonEast.m_Usages = new[] { "PrimaryAction", "Submit" };
                buttonSouth.m_Usages = new[] { "Back", "Cancel" };
            }
            else
            {
                buttonSouth.m_Usages = new[] { "PrimaryAction", "Submit" };
                buttonEast.m_Usages = new[] { "Back", "Cancel" };
            }
            leftStickButton = Button(this, "leftStickPress", names[10], B(PadButton.LeftStick));
            rightStickButton = Button(this, "rightStickPress", names[11], B(PadButton.RightStick));
            leftShoulder = Button(this, "leftShoulder", names[4], B(PadButton.LeftShoulder));
            rightShoulder = Button(this, "rightShoulder", names[5], B(PadButton.RightShoulder));
            startButton = Button(this, "start", names[8], B(PadButton.Start));
            startButton.m_Usages = new[] { "Menu" };
            selectButton = Button(this, "select", names[9], B(PadButton.Back));

            leftStick = MakeStick("leftStick", "Left Stick", "LS", PadAxis.LeftX, PadAxis.LeftY, axes, dzMin, dzMax);
            leftStick.m_Usages = new[] { "Primary2DMotion" };
            rightStick = MakeStick("rightStick", "Right Stick", "RS", PadAxis.RightX, PadAxis.RightY, axes, dzMin, dzMax);
            rightStick.m_Usages = new[] { "Secondary2DMotion" };

            leftTrigger = Button(this, "leftTrigger", names[6], () => axes[(int)PadAxis.LeftTrigger]);
            leftTrigger.m_Usages = new[] { "SecondaryTrigger" };
            rightTrigger = Button(this, "rightTrigger", names[7], () => axes[(int)PadAxis.RightTrigger]);
            rightTrigger.m_Usages = new[] { "SecondaryTrigger" };
            FinishBuild();
        }

        StickControl MakeStick(string name, string display, string shortDisplay, PadAxis ax, PadAxis ay, float[] axes, float dzMin, float dzMax)
        {
            int ix = (int)ax, iy = (int)ay;
            Func<float> rawX = () => axes[ix];
            Func<float> rawY = () => -axes[iy];   // SDL: +y down; Unity: +y up
            Func<float> dzX = () => AxisControl.AxisDeadzone(axes[ix], dzMin, dzMax);
            Func<float> dzY = () => AxisControl.AxisDeadzone(-axes[iy], dzMin, dzMax);
            var stick = Vector(this, new StickControl(), name, display, "Stick", rawX, rawY, buttons: false, shortDisplay: shortDisplay);
            stick.m_RawX = rawX; stick.m_RawY = rawY;
            stick.x.m_DeadzoneMin = dzMin; stick.x.m_DeadzoneMax = dzMax;
            stick.y.m_DeadzoneMin = dzMin; stick.y.m_DeadzoneMax = dzMax;
            stick.up = Button(stick, "up", display + " Up", () => Math.Max(0f, dzY()));
            stick.down = Button(stick, "down", display + " Down", () => Math.Max(0f, -dzY()));
            stick.left = Button(stick, "left", display + " Left", () => Math.Max(0f, -dzX()));
            stick.right = Button(stick, "right", display + " Right", () => Math.Max(0f, dzX()));
            stick.up.m_Synthetic = stick.down.m_Synthetic = stick.left.m_Synthetic = stick.right.m_Synthetic = true;
            return stick;
        }
    }
}
