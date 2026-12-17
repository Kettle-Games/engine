using System;
using System.Collections.Generic;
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
        internal IntPtr handle;   // SDL_Gamepad*, null for injected pads
        public bool Changed => AxesChanged || Buttons.Changed;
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
                    var kind = KindOf(pad != null ? SDL_GetGamepadType(pad) : SDL_GetGamepadTypeForID(e->gdevice.which));
                    string name = pad != null ? SDL_GetGamepadName(pad) : null;
                    var state = AddPad(id, kind, name ?? "Gamepad");
                    state.handle = (IntPtr)pad;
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

        public static GamepadState InjectGamepadAdded(uint id, PadKind kind, string name)
        {
            var existing = Find(id);
            if (existing != null) return existing;
            return AddPad(id, kind, name ?? kind.ToString());
        }

        static GamepadState AddPad(uint id, PadKind kind, string name)
        {
            Recorder?.PadAdded(id, kind, name);
            var s = new GamepadState { Id = id, Kind = kind, Name = name, Connected = true };
            Gamepads.Add(s);
            DeviceVersion++;
            GamepadConnection?.Invoke(s, true);
            return s;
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
            if (CursorLocked != appliedLocked)
            {
                appliedLocked = CursorLocked;
                SDL_SetWindowRelativeMouseMode(window, CursorLocked);
            }
            if (CursorVisible != appliedVisible)
            {
                appliedVisible = CursorVisible;
                if (CursorVisible) SDL_ShowCursor(); else SDL_HideCursor();
            }
            if (warpPending)
            {
                warpPending = false;
                SDL_WarpMouseInWindow(window, warpX / PixelScale, warpY / PixelScale);
            }
        }
    }
}
