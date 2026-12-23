using SDL;
using static SDL.SDL3;

namespace Kettle.Platform;

/// <summary>The first connected gamepad (SDL's standard layout: Xbox names, south = A). Opened when it connects,
/// read once a frame by the Input module. With no gamepad subsystem (headless, a box without one) everything reads 0,
/// unless a script holds the pad (<see cref="Hold"/>, <see cref="Tilt"/>).</summary>
public static unsafe class Gamepad
{
    public enum Axis { LeftX, LeftY, RightX, RightY, LeftTrigger, RightTrigger }
    public enum Button { South, East, West, North, Back, Start, LeftShoulder, RightShoulder, DpadUp, DpadDown, DpadLeft, DpadRight, LeftStick, RightStick }

    static SDL_Gamepad* pad;
    static SDL_JoystickID padId;
    static bool started;

    public static bool Connected => pad != null || scripted;

    // a pad held by a script (checks, the player's --pad): a Steam Deck's controls, read as a connected pad's
    static bool scripted;
    static readonly bool[] heldButtons = new bool[14];
    static readonly float[] heldAxes = new float[6];

    /// <summary>Holds a pad button down (or lets it go) as if pressed, for checks and scripted runs. The first call
    /// connects a scripted pad (a Steam Deck's) when no real one is there.</summary>
    public static void Hold(Button b, bool down) { scripted = true; heldButtons[(int)b] = down; }

    /// <summary>Tilts a stick or presses a trigger to <paramref name="value"/> (sticks -1..1 with Y down positive, as
    /// SDL reports them; triggers 0..1), for checks and scripted runs; 0 lets it go.</summary>
    public static void Tilt(Axis a, float value) { scripted = true; heldAxes[(int)a] = a >= Axis.LeftTrigger ? Math.Clamp(value, 0, 1) : Math.Clamp(value, -1, 1); }

    /// <summary>Lets go everything <see cref="Hold"/> and <see cref="Tilt"/> hold, and disconnects the scripted pad.</summary>
    public static void ReleaseHeld() { scripted = false; Array.Clear(heldButtons); Array.Clear(heldAxes); }

    /// <summary>Who made the pad, for its button prompts: a Switch pad's A is its east button.</summary>
    public enum Make { Xbox, PlayStation, Switch, Steam, Other }

    /// <summary>The connected pad's make (Xbox with none connected).</summary>
    public static Make Kind
    {
        get
        {
            if (pad == null) return scripted ? Make.Steam : Make.Xbox;
            return SDL_GetGamepadType(pad) switch
            {
                SDL_GamepadType.SDL_GAMEPAD_TYPE_XBOX360 or SDL_GamepadType.SDL_GAMEPAD_TYPE_XBOXONE => Make.Xbox,
                SDL_GamepadType.SDL_GAMEPAD_TYPE_PS3 or SDL_GamepadType.SDL_GAMEPAD_TYPE_PS4 or SDL_GamepadType.SDL_GAMEPAD_TYPE_PS5 => Make.PlayStation,
                SDL_GamepadType.SDL_GAMEPAD_TYPE_NINTENDO_SWITCH_PRO or SDL_GamepadType.SDL_GAMEPAD_TYPE_NINTENDO_SWITCH_JOYCON_LEFT
                    or SDL_GamepadType.SDL_GAMEPAD_TYPE_NINTENDO_SWITCH_JOYCON_RIGHT or SDL_GamepadType.SDL_GAMEPAD_TYPE_NINTENDO_SWITCH_JOYCON_PAIR => Make.Switch,
                SDL_GamepadType.SDL_GAMEPAD_TYPE_STEAM => Make.Steam,
                _ => Make.Other,
            };
        }
    }

    /// <summary>Starts SDL's gamepad subsystem; the window does this. Fails soft.</summary>
    public static void Start()
    {
        if (started) return;
        started = true;
        if (!SDL_InitSubSystem(SDL_InitFlags.SDL_INIT_GAMEPAD)) { started = false; return; }
        OpenFirst();
    }

    static void OpenFirst()
    {
        int n;
        var ids = SDL_GetGamepads(&n);
        for (int i = 0; ids != null && i < n && pad == null; i++) Open(ids[i]);
        if (ids != null) SDL_free(ids);
    }

    /// <summary>Before SDL quits with the window's device: the pad's handle goes with it, and the next window starts
    /// the subsystem again.</summary>
    internal static void Stop()
    {
        if (pad != null) SDL_CloseGamepad(pad);
        pad = null; started = false;
    }

    static void Open(SDL_JoystickID id)
    {
        if (pad != null) return;
        pad = SDL_OpenGamepad(id);
        if (pad != null) padId = id;
    }

    internal static void Event(SDL_Event* e)
    {
        if (!started) return;
        if (e->Type == SDL_EventType.SDL_EVENT_GAMEPAD_ADDED) Open(e->gdevice.which);
        else if (e->Type == SDL_EventType.SDL_EVENT_GAMEPAD_REMOVED && pad != null && e->gdevice.which == padId)
        {
            SDL_CloseGamepad(pad);
            pad = null;
            OpenFirst();   // another still connected takes over
        }
    }

    /// <summary>-1..1 (sticks, Y down is positive as SDL reports it) or 0..1 (triggers).</summary>
    public static float Read(Axis a)
    {
        float held = heldAxes[(int)a];
        if (pad == null) return held;
        short v = SDL_GetGamepadAxis(pad, (SDL_GamepadAxis)(int)a);
        return held != 0 ? held : Math.Clamp(v / 32767f, -1f, 1f);
    }

    public static bool Down(Button b)
    {
        if (heldButtons[(int)b]) return true;
        if (pad == null) return false;
        var sdl = b switch
        {
            Button.South => SDL_GamepadButton.SDL_GAMEPAD_BUTTON_SOUTH, Button.East => SDL_GamepadButton.SDL_GAMEPAD_BUTTON_EAST,
            Button.West => SDL_GamepadButton.SDL_GAMEPAD_BUTTON_WEST, Button.North => SDL_GamepadButton.SDL_GAMEPAD_BUTTON_NORTH,
            Button.Back => SDL_GamepadButton.SDL_GAMEPAD_BUTTON_BACK, Button.Start => SDL_GamepadButton.SDL_GAMEPAD_BUTTON_START,
            Button.LeftShoulder => SDL_GamepadButton.SDL_GAMEPAD_BUTTON_LEFT_SHOULDER, Button.RightShoulder => SDL_GamepadButton.SDL_GAMEPAD_BUTTON_RIGHT_SHOULDER,
            Button.DpadUp => SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_UP, Button.DpadDown => SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_DOWN,
            Button.DpadLeft => SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_LEFT, Button.DpadRight => SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_RIGHT,
            Button.LeftStick => SDL_GamepadButton.SDL_GAMEPAD_BUTTON_LEFT_STICK, _ => SDL_GamepadButton.SDL_GAMEPAD_BUTTON_RIGHT_STICK,
        };
        return SDL_GetGamepadButton(pad, sdl);
    }
}
