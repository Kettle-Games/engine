using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using SDL;
using static SDL.SDL3;

namespace Kettle.Input
{
    /// <summary>A set of buttons with this frame's edges. A button pressed and released within one frame stays
    /// down until the next frame (the release is deferred), so every press is seen by a once-per-frame reader.</summary>
    public sealed class ButtonSet
    {
        public readonly bool[] Down;
        public readonly bool[] Pressed;   // went down this frame
        public readonly bool[] Released;  // went up this frame
        readonly bool[] pendingRelease;
        public bool AnyPressed;
        public bool Changed;

        public ButtonSet(int count)
        {
            Down = new bool[count]; Pressed = new bool[count]; Released = new bool[count]; pendingRelease = new bool[count];
        }

        public int Count => Down.Length;

        public void Set(int i, bool down)
        {
            if ((uint)i >= (uint)Down.Length) return;
            if (down)
            {
                pendingRelease[i] = false;
                if (Down[i]) return;
                Down[i] = true; Pressed[i] = true; AnyPressed = true; Changed = true;
            }
            else
            {
                if (!Down[i]) return;
                if (Pressed[i]) { pendingRelease[i] = true; return; } // a tap inside one frame: release next frame
                Down[i] = false; Released[i] = true; Changed = true;
            }
        }

        public void BeginFrame()
        {
            Array.Clear(Pressed); Array.Clear(Released);
            AnyPressed = false; Changed = false;
            for (int i = 0; i < pendingRelease.Length; i++)
                if (pendingRelease[i]) { pendingRelease[i] = false; Down[i] = false; Released[i] = true; Changed = true; }
        }

        public void ReleaseAll()
        {
            for (int i = 0; i < Down.Length; i++) if (Down[i]) Set(i, false);
        }
    }

    public enum PadKind { Xbox, PlayStation4, PlayStation5, SwitchPro, Steam, Generic }

    /// <summary>Same order as SDL_GamepadButton's first 15 entries.</summary>
    public enum PadButton { South, East, West, North, Back, Guide, Start, LeftStick, RightStick, LeftShoulder, RightShoulder, DpadUp, DpadDown, DpadLeft, DpadRight, Count }

    /// <summary>Same order as SDL_GamepadAxis.</summary>
    public enum PadAxis { LeftX, LeftY, RightX, RightY, LeftTrigger, RightTrigger, Count }

    /// <summary>One connected gamepad. Sticks are -1..1 in SDL's convention (y down); triggers 0..1.</summary>
    public sealed class GamepadState
    {
        public uint Id;
        public PadKind Kind;
        public string Name;
        public bool Connected;
        public readonly float[] Axes = new float[(int)PadAxis.Count];
        public readonly ButtonSet Buttons = new ButtonSet((int)PadButton.Count);
        public bool AxesChanged;
        public float LowMotor, HighMotor;
        /// <summary>Nintendo face layout: the south button is labelled B and the east one A (SDL reports buttons by
        /// position, so Submit / Cancel swap on these pads). From SDL_GetGamepadButtonLabel; true for injected Switch pads.</summary>
        public bool NintendoLayout;
        /// <summary>USB vendor / product ids (0 when unknown) and SDL's type name, e.g. "ps5".</summary>
        public ushort VendorId, ProductId;
        public string SdlType;
        /// <summary>Steam Input handle (non-zero when the pad is Steam's virtual pad).</summary>
        public ulong SteamHandle;

        // ---- for later (no compat surface yet): motion sensors, touchpad, trigger rumble, LED, raw effects
        public bool HasGyro, HasAccel, HasRumble, HasTriggerRumble, HasLed;
        /// <summary>Latest gyro (rad/s, x pitch, y yaw, z roll) and accelerometer (m/s², gravity included) readings,
        /// once <see cref="InputHub.EnableMotion"/> turned them on.</summary>
        public readonly float[] Gyro = new float[3], Accel = new float[3];
        public ulong MotionTimestamp;   // sensor clock, ns
        /// <summary>Touchpad fingers (first touchpad; DualShock 4 / DualSense have two fingers).</summary>
        public readonly TouchpadFinger[] Touchpad = new TouchpadFinger[TouchpadFinger.Max];
        public int TouchpadFingers;
        internal IntPtr handle;   // SDL_Gamepad*, null for injected pads
        public bool Changed => AxesChanged || Buttons.Changed;
    }

    public struct TouchpadFinger
    {
        public const int Max = 4;
        public bool Down;
        public float X, Y, Pressure;   // 0..1, top-left origin
    }

    public enum MouseButton { Left, Right, Middle, Back, Forward, Count }

    /// <summary>The device feed: raw keyboard / mouse / gamepad state, fed by SDL events (ProcessEvent) or by the
    /// injection API (replays, tests). The host calls, each frame before scripts run:
    /// <c>BeginFrame()</c>, <c>ProcessEvent(&amp;e)</c> for every SDL event, <c>EndFrame()</c>, then the compat
    /// layer's <c>UnityEngine.InputSystem.InputSystem.KettleUpdate()</c>. Nothing here allocates per frame.
    /// Mouse coordinates are window pixels with the origin top-left (SDL's); the compat layer flips them.</summary>
    public static unsafe class InputHub
    {
        public const int KeyCount = 512;
        public static readonly ButtonSet Keys = new ButtonSet(KeyCount);
        public static readonly ButtonSet MouseButtons = new ButtonSet((int)MouseButton.Count);
        public static float MouseX, MouseY;            // window pixels, top-left origin
        public static float MouseDeltaX, MouseDeltaY;  // this frame (SDL convention: +y down)
        public static float ScrollX, ScrollY;          // this frame, notches (+y away from the user)
        public static bool MouseMoved;                 // position or delta changed this frame
        public static bool ScrollChanged;
        /// <summary>Window size in pixels (used to flip y for Unity's bottom-left origin). ApplyToWindow keeps it
        /// current; headless hosts set it to the offscreen size.</summary>
        public static int WindowWidth = 1280, WindowHeight = 720;
        /// <summary>Pixels per window coordinate (high-DPI): SDL mouse events are in window coordinates, Unity's
        /// mouse in pixels. ApplyToWindow keeps it current.</summary>
        public static float PixelScale = 1f;
        public static bool Focused = true;

        /// <summary>Connected gamepads, in connection order.</summary>
        public static readonly List<GamepadState> Gamepads = new List<GamepadState>();
        /// <summary>Raised from ProcessEvent / injection when a pad connects (true) or disconnects (false).</summary>
        public static event Action<GamepadState, bool> GamepadConnection;
        /// <summary>Bumped whenever the set of gamepads changes.</summary>
        public static int DeviceVersion;

        /// <summary>Text typed this frame (UTF-16).</summary>
        public static readonly char[] Text = new char[256];
        public static int TextLength;

        /// <summary>Cursor state the game asked for (UnityEngine.Cursor); <see cref="ApplyToWindow"/> applies it.</summary>
        public static bool CursorLocked, CursorVisible = true;
        /// <summary>The in-game editor's say over the cursor (it wins over the game's while set).</summary>
        public static bool CursorOverride, OverrideLocked, OverrideVisible = true;
        /// <summary>While set, the game's devices see no mouse buttons, motion and scroll / no keys and text (the editor has them).</summary>
        public static bool GameMouseBlocked, GameKeyboardBlocked;
        static bool appliedLocked, appliedVisible = true, warpPending, textInputStarted;
        static float warpX, warpY;

        /// <summary>Frames begun since start (BeginFrame count).</summary>
        public static int Frame;
        /// <summary>While a replay runs exclusively, live SDL input is ignored.</summary>
        public static bool IgnoreLiveInput;

        internal static InputRecorder Recorder;
        internal static InputReplayer Replayer;

        // ---------------------------------------------------------------- frame

        public static void BeginFrame()
        {
            Frame++;
            Keys.BeginFrame();
            MouseButtons.BeginFrame();
            MouseDeltaX = MouseDeltaY = 0; ScrollX = ScrollY = 0;
            MouseMoved = false; ScrollChanged = false;
            TextLength = 0;
            for (int i = 0; i < Gamepads.Count; i++) { Gamepads[i].Buttons.BeginFrame(); Gamepads[i].AxesChanged = false; }
            Recorder?.BeginFrame(Frame);
        }

        /// <summary>All of this frame's live events are in: replayed events for this frame are injected now.</summary>
        public static void EndFrame()
        {
            Replayer?.InjectFrame();
        }

        // ---------------------------------------------------------------- SDL

        public static void ProcessEvent(SDL_Event* e)
        {
            var type = (SDL_EventType)e->type;
            switch (type)
            {
                case SDL_EventType.SDL_EVENT_WINDOW_FOCUS_LOST:
                    Focused = false;
                    if (!IgnoreLiveInput) { ReleaseAllKeys(); MouseButtons.ReleaseAll(); }
                    return;
                case SDL_EventType.SDL_EVENT_WINDOW_FOCUS_GAINED:
                    Focused = true;
                    return;
            }
            if (IgnoreLiveInput) return;
            switch (type)
            {
                case SDL_EventType.SDL_EVENT_KEY_DOWN:
                case SDL_EventType.SDL_EVENT_KEY_UP:
                    if (e->key.repeat) return;
                    InjectKey((int)e->key.scancode, e->key.down);
                    break;
                case SDL_EventType.SDL_EVENT_TEXT_INPUT:
                {
                    byte* s = e->text.text;
                    if (s == null) break;
                    int len = 0; while (s[len] != 0) len++;
                    if (len == 0) break;
                    char* buf = stackalloc char[len];
                    int n = Encoding.UTF8.GetChars(s, len, buf, len);
                    InjectText(new ReadOnlySpan<char>(buf, n));
                    break;
                }
                case SDL_EventType.SDL_EVENT_MOUSE_MOTION:
                    InjectMouseMotion(e->motion.x * PixelScale, e->motion.y * PixelScale, e->motion.xrel * PixelScale, e->motion.yrel * PixelScale);
                    break;
                case SDL_EventType.SDL_EVENT_MOUSE_BUTTON_DOWN:
                case SDL_EventType.SDL_EVENT_MOUSE_BUTTON_UP:
                {
                    int b = e->button.button switch { 1 => 0, 3 => 1, 2 => 2, 4 => 3, 5 => 4, _ => -1 }; // SDL: 1 left, 2 middle, 3 right, 4 x1, 5 x2
                    if (b >= 0) InjectMouseButton((MouseButton)b, e->button.down);
                    break;
                }
                case SDL_EventType.SDL_EVENT_MOUSE_WHEEL:
                {
                    float sx = e->wheel.x, sy = e->wheel.y;
                    if (e->wheel.direction == SDL_MouseWheelDirection.SDL_MOUSEWHEEL_FLIPPED) { sx = -sx; sy = -sy; }
                    InjectScroll(sx, sy);
                    break;
                }
                case SDL_EventType.SDL_EVENT_GAMEPAD_ADDED:
                {
                    uint id = (uint)e->gdevice.which;
                    if (Find(id) != null) break;
                    SDL_Gamepad* pad = SDL_OpenGamepad(e->gdevice.which);
                    var sdlType = pad != null ? SDL_GetGamepadType(pad) : SDL_GetGamepadTypeForID(e->gdevice.which);
                    var kind = KindOf(sdlType);
                    string name = pad != null ? SDL_GetGamepadName(pad) : null;
                    bool nintendo = pad != null
                        ? SDL_GetGamepadButtonLabel(pad, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_SOUTH) == SDL_GamepadButtonLabel.SDL_GAMEPAD_BUTTON_LABEL_B
                        : kind == PadKind.SwitchPro;
                    var state = NewPad(id, kind, name ?? "Gamepad", nintendo);
                    state.handle = (IntPtr)pad;
                    state.SdlType = SDL_GetGamepadStringForType(sdlType);
                    if (pad != null)
                    {
                        state.VendorId = SDL_GetGamepadVendor(pad);
                        state.ProductId = SDL_GetGamepadProduct(pad);
                        state.SteamHandle = SDL_GetGamepadSteamHandle(pad);
                        state.HasGyro = SDL_GamepadHasSensor(pad, SDL_SensorType.SDL_SENSOR_GYRO);
                        state.HasAccel = SDL_GamepadHasSensor(pad, SDL_SensorType.SDL_SENSOR_ACCEL);
                        var props = SDL_GetGamepadProperties(pad);
                        state.HasRumble = SDL_GetBooleanProperty(props, SDL_PROP_GAMEPAD_CAP_RUMBLE_BOOLEAN, false);
                        state.HasTriggerRumble = SDL_GetBooleanProperty(props, SDL_PROP_GAMEPAD_CAP_TRIGGER_RUMBLE_BOOLEAN, false);
                        state.HasLed = SDL_GetBooleanProperty(props, SDL_PROP_GAMEPAD_CAP_RGB_LED_BOOLEAN, false);
                    }
                    AnnouncePad(state);
                    break;
                }
                case SDL_EventType.SDL_EVENT_GAMEPAD_SENSOR_UPDATE:
                {
                    var state = Find((uint)e->gsensor.which);
                    if (state == null) break;
                    var sensor = (SDL_SensorType)e->gsensor.sensor;
                    float[] dst = sensor == SDL_SensorType.SDL_SENSOR_GYRO ? state.Gyro : sensor == SDL_SensorType.SDL_SENSOR_ACCEL ? state.Accel : null;
                    if (dst == null) break;
                    dst[0] = e->gsensor.data[0]; dst[1] = e->gsensor.data[1]; dst[2] = e->gsensor.data[2];
                    state.MotionTimestamp = e->gsensor.sensor_timestamp;
                    break;
                }
                case SDL_EventType.SDL_EVENT_GAMEPAD_TOUCHPAD_DOWN:
                case SDL_EventType.SDL_EVENT_GAMEPAD_TOUCHPAD_MOTION:
                case SDL_EventType.SDL_EVENT_GAMEPAD_TOUCHPAD_UP:
                {
                    var state = Find((uint)e->gtouchpad.which);
                    int f = e->gtouchpad.finger;
                    if (state == null || e->gtouchpad.touchpad != 0 || (uint)f >= TouchpadFinger.Max) break;
                    ref var finger = ref state.Touchpad[f];
                    finger.Down = type != SDL_EventType.SDL_EVENT_GAMEPAD_TOUCHPAD_UP;
                    finger.X = e->gtouchpad.x; finger.Y = e->gtouchpad.y; finger.Pressure = e->gtouchpad.pressure;
                    state.TouchpadFingers = Math.Max(state.TouchpadFingers, f + 1);
                    break;
                }
                case SDL_EventType.SDL_EVENT_GAMEPAD_REMOVED:
                {
                    var state = Find((uint)e->gdevice.which);
                    if (state != null && state.handle != IntPtr.Zero) { SDL_CloseGamepad((SDL_Gamepad*)state.handle); state.handle = IntPtr.Zero; }
                    InjectGamepadRemoved((uint)e->gdevice.which);
                    break;
                }
                case SDL_EventType.SDL_EVENT_GAMEPAD_AXIS_MOTION:
                {
                    int a = e->gaxis.axis;
                    if (a >= (int)PadAxis.Count) break;
                    float v = a >= (int)PadAxis.LeftTrigger ? Math.Max(0f, e->gaxis.value / 32767f) : Math.Clamp(e->gaxis.value / 32767f, -1f, 1f);
                    InjectGamepadAxis((uint)e->gaxis.which, (PadAxis)a, v);
                    break;
                }
                case SDL_EventType.SDL_EVENT_GAMEPAD_BUTTON_DOWN:
                case SDL_EventType.SDL_EVENT_GAMEPAD_BUTTON_UP:
                    if (e->gbutton.button < (int)PadButton.Count) InjectGamepadButton((uint)e->gbutton.which, (PadButton)e->gbutton.button, e->gbutton.down);
                    break;
            }
        }

        static PadKind KindOf(SDL_GamepadType t) => t switch
        {
            SDL_GamepadType.SDL_GAMEPAD_TYPE_XBOX360 or SDL_GamepadType.SDL_GAMEPAD_TYPE_XBOXONE => PadKind.Xbox,
            SDL_GamepadType.SDL_GAMEPAD_TYPE_PS3 or SDL_GamepadType.SDL_GAMEPAD_TYPE_PS4 => PadKind.PlayStation4,
            SDL_GamepadType.SDL_GAMEPAD_TYPE_PS5 => PadKind.PlayStation5,
            SDL_GamepadType.SDL_GAMEPAD_TYPE_NINTENDO_SWITCH_PRO or SDL_GamepadType.SDL_GAMEPAD_TYPE_NINTENDO_SWITCH_JOYCON_PAIR
                or SDL_GamepadType.SDL_GAMEPAD_TYPE_NINTENDO_SWITCH_JOYCON_LEFT or SDL_GamepadType.SDL_GAMEPAD_TYPE_NINTENDO_SWITCH_JOYCON_RIGHT => PadKind.SwitchPro,
            SDL_GamepadType.SDL_GAMEPAD_TYPE_STEAM => PadKind.Steam,
            SDL_GamepadType.SDL_GAMEPAD_TYPE_STANDARD => PadKind.Xbox,
            _ => PadKind.Generic,
        };

        // ---------------------------------------------------------------- injection (also what SDL events become)

        public static void InjectKey(int scancode, bool down)
        {
            if ((uint)scancode >= KeyCount) return;
            Recorder?.Key(scancode, down);
            Keys.Set(scancode, down);
        }

        public static void InjectText(ReadOnlySpan<char> text)
        {
            if (text.Length == 0) return;
            Recorder?.TextInput(text);
            int n = Math.Min(text.Length, Text.Length - TextLength);
            text.Slice(0, n).CopyTo(Text.AsSpan(TextLength));
            TextLength += n;
        }

        /// <summary>The pointer is at (x, y) window pixels and moved by (dx, dy) (relative motion; still reported
        /// while the cursor is locked).</summary>
        public static void InjectMouseMotion(float x, float y, float dx, float dy)
        {
            Recorder?.MouseMotion(x, y, dx, dy);
            MouseX = x; MouseY = y;
            MouseDeltaX += dx; MouseDeltaY += dy;
            MouseMoved = true;
        }

        public static void InjectMouseButton(MouseButton button, bool down)
        {
            Recorder?.MouseButtonEvent(button, down);
            MouseButtons.Set((int)button, down);
        }

        public static void InjectScroll(float x, float y)
        {
            Recorder?.Scroll(x, y);
            ScrollX += x; ScrollY += y;
            ScrollChanged = true;
        }

        /// <summary>A pad connects. <paramref name="nintendoLayout"/>: face buttons labelled the Nintendo way (A east);
        /// defaults to true for <see cref="PadKind.SwitchPro"/>.</summary>
        public static GamepadState InjectGamepadAdded(uint id, PadKind kind, string name, bool? nintendoLayout = null)
        {
            var existing = Find(id);
            if (existing != null) return existing;
            var s = NewPad(id, kind, name ?? kind.ToString(), nintendoLayout ?? kind == PadKind.SwitchPro);
            AnnouncePad(s);
            return s;
        }

        static GamepadState NewPad(uint id, PadKind kind, string name, bool nintendo) =>
            new GamepadState { Id = id, Kind = kind, Name = name, Connected = true, NintendoLayout = nintendo };

        static void AnnouncePad(GamepadState s)
        {
            Recorder?.PadAdded(s);
            Gamepads.Add(s);
            DeviceVersion++;
            GamepadConnection?.Invoke(s, true);
        }

        public static void InjectGamepadRemoved(uint id)
        {
            var s = Find(id);
            if (s == null) return;
            Recorder?.PadRemoved(id);
            s.Connected = false;
            Gamepads.Remove(s);
            DeviceVersion++;
            GamepadConnection?.Invoke(s, false);
        }

        public static void InjectGamepadAxis(uint id, PadAxis axis, float value)
        {
            var s = Find(id);
            if (s == null || (uint)axis >= (uint)PadAxis.Count) return;
            Recorder?.PadAxis(id, axis, value);
            if (s.Axes[(int)axis] == value) return;
            s.Axes[(int)axis] = value;
            s.AxesChanged = true;
        }

        public static void InjectGamepadButton(uint id, PadButton button, bool down)
        {
            var s = Find(id);
            if (s == null) return;
            Recorder?.PadButtonEvent(id, button, down);
            s.Buttons.Set((int)button, down);
        }

        public static GamepadState Find(uint id)
        {
            for (int i = 0; i < Gamepads.Count; i++) if (Gamepads[i].Id == id) return Gamepads[i];
            return null;
        }

        static void ReleaseAllKeys()
        {
            for (int i = 0; i < KeyCount; i++) if (Keys.Down[i]) InjectKey(i, false);
        }

        // ---------------------------------------------------------------- output: rumble, cursor

        public static void SetMotorSpeeds(GamepadState pad, float low, float high)
        {
            if (pad == null) return;
            low = Math.Clamp(low, 0f, 1f); high = Math.Clamp(high, 0f, 1f);
            if (pad.LowMotor == low && pad.HighMotor == high) return;
            pad.LowMotor = low; pad.HighMotor = high;
            if (pad.handle != IntPtr.Zero)
                SDL_RumbleGamepad((SDL_Gamepad*)pad.handle, (ushort)(low * 65535), (ushort)(high * 65535), low > 0 || high > 0 ? 10000u : 0u);
        }

        /// <summary>Rumble in the triggers (Xbox One / Series impulse triggers), 0..1 each, for <paramref name="ms"/>.</summary>
        public static bool SetTriggerRumble(GamepadState pad, float left, float right, uint ms = 10000)
        {
            if (pad == null || pad.handle == IntPtr.Zero) return false;
            return SDL_RumbleGamepadTriggers((SDL_Gamepad*)pad.handle, (ushort)(Math.Clamp(left, 0f, 1f) * 65535), (ushort)(Math.Clamp(right, 0f, 1f) * 65535), ms);
        }

        /// <summary>Turns the pad's gyro + accelerometer on or off (off by default: they cost bandwidth and battery);
        /// readings arrive in <see cref="GamepadState.Gyro"/> / <see cref="GamepadState.Accel"/>.</summary>
        public static bool EnableMotion(GamepadState pad, bool on)
        {
            if (pad == null || pad.handle == IntPtr.Zero) return false;
            var p = (SDL_Gamepad*)pad.handle;
            bool ok = true;
            if (pad.HasGyro) ok &= SDL_SetGamepadSensorEnabled(p, SDL_SensorType.SDL_SENSOR_GYRO, on);
            if (pad.HasAccel) ok &= SDL_SetGamepadSensorEnabled(p, SDL_SensorType.SDL_SENSOR_ACCEL, on);
            return ok && (pad.HasGyro || pad.HasAccel);
        }

        /// <summary>Sets the light bar / player LED colour (DualShock 4, DualSense, some others).</summary>
        public static bool SetLed(GamepadState pad, byte r, byte g, byte b) =>
            pad != null && pad.handle != IntPtr.Zero && SDL_SetGamepadLED((SDL_Gamepad*)pad.handle, r, g, b);

        /// <summary>Sends a raw, controller-specific effect packet (SDL_SendGamepadEffect): DualSense adaptive
        /// triggers and the like. The packet layout is the controller's (see SDL's testcontroller for DualSense).</summary>
        public static bool SendEffect(GamepadState pad, ReadOnlySpan<byte> packet)
        {
            if (pad == null || pad.handle == IntPtr.Zero || packet.IsEmpty) return false;
            fixed (byte* p = packet) return SDL_SendGamepadEffect((SDL_Gamepad*)pad.handle, (IntPtr)p, packet.Length);
        }

        /// <summary>Gamepads: SDL's built-in mapping database covers Xbox, PlayStation, Switch Pro / Joy-Cons, Steam
        /// Deck / Steam virtual pads and most 8BitDo modes. Extra mappings (a community gamecontrollerdb.txt, or the
        /// SDL_GAMECONTROLLERCONFIG environment variable SDL reads itself) load with this. Returns the count added.</summary>
        public static int AddMappingsFromFile(string path) =>
            File.Exists(path) ? Math.Max(0, SDL_AddGamepadMappingsFromFile(path)) : 0;

        /// <summary>Optional set-up the host may call before SDL_Init: hints for the gamepad drivers (combined Joy-Cons,
        /// HIDAPI PlayStation / Switch drivers so rumble, gyro and the touchpad work), then initialises the gamepad
        /// subsystem if SDL is already up and loads <c>gamecontrollerdb.txt</c> beside the executable if present.</summary>
        public static void ConfigureSdl()
        {
            SDL_SetHint(SDL_HINT_JOYSTICK_HIDAPI_PS4, "1");
            SDL_SetHint(SDL_HINT_JOYSTICK_HIDAPI_PS5, "1");
            SDL_SetHint(SDL_HINT_JOYSTICK_HIDAPI_SWITCH, "1");
            SDL_SetHint(SDL_HINT_JOYSTICK_HIDAPI_JOY_CONS, "1");
            SDL_SetHint(SDL_HINT_JOYSTICK_HIDAPI_COMBINE_JOY_CONS, "1");
            SDL_SetHint(SDL_HINT_JOYSTICK_ALLOW_BACKGROUND_EVENTS, "0");
        }

        public static void InitGamepads()
        {
            SDL_InitSubSystem(SDL_InitFlags.SDL_INIT_GAMEPAD);
            AddMappingsFromFile(Path.Combine(AppContext.BaseDirectory, "gamecontrollerdb.txt"));
        }

        /// <summary>Moves the OS cursor (window pixels, top-left origin); applied by ApplyToWindow.</summary>
        public static void WarpMouse(float x, float y)
        {
            warpX = x; warpY = y; warpPending = true;
            MouseX = x; MouseY = y;
        }

        /// <summary>Applies the cursor lock / visibility / warp the game asked for. The host calls this once per
        /// frame with its window (does nothing headless, or when nothing changed).</summary>
        public static void ApplyToWindow(SDL_Window* window)
        {
            if (window == null) { warpPending = false; return; }
            int w, h, pw, ph;
            if (SDL_GetWindowSize(window, &w, &h) && SDL_GetWindowSizeInPixels(window, &pw, &ph) && w > 0 && h > 0)
            {
                WindowWidth = pw; WindowHeight = ph;
                PixelScale = (float)pw / w;
            }
            if (!textInputStarted)
            {
                // Unity delivers typed text (Keyboard.onTextInput) all the time; SDL only while text input is on.
                textInputStarted = true;
                SDL_StartTextInput(window);
            }
            bool locked = CursorOverride ? OverrideLocked : CursorLocked, visible = CursorOverride ? OverrideVisible : CursorVisible;
            if (locked != appliedLocked)
            {
                appliedLocked = locked;
                SDL_SetWindowRelativeMouseMode(window, locked);
            }
            if (visible != appliedVisible)
            {
                appliedVisible = visible;
                if (visible) SDL_ShowCursor(); else SDL_HideCursor();
            }
            if (warpPending)
            {
                warpPending = false;
                SDL_WarpMouseInWindow(window, warpX / PixelScale, warpY / PixelScale);
            }
        }
    }
}
