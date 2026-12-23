using static SDL.SDL3;
using SDL;

namespace Kettle.Platform;

/// <summary>The keyboard as the window sees it (after <see cref="GpuDevice.Pump"/>). Hosts map keys to the
/// runtime's named axes and buttons; games never read keys directly.</summary>
public static unsafe class Keyboard
{
    public enum Key { W, A, S, D, Up, Down, Left, Right, Space, Enter, Escape, F8, F9 }

    static SDL_Scancode Code(Key k) => k switch
    {
        Key.W => SDL_Scancode.SDL_SCANCODE_W, Key.A => SDL_Scancode.SDL_SCANCODE_A,
        Key.S => SDL_Scancode.SDL_SCANCODE_S, Key.D => SDL_Scancode.SDL_SCANCODE_D,
        Key.Up => SDL_Scancode.SDL_SCANCODE_UP, Key.Down => SDL_Scancode.SDL_SCANCODE_DOWN,
        Key.Left => SDL_Scancode.SDL_SCANCODE_LEFT, Key.Right => SDL_Scancode.SDL_SCANCODE_RIGHT,
        Key.Space => SDL_Scancode.SDL_SCANCODE_SPACE, Key.Enter => SDL_Scancode.SDL_SCANCODE_RETURN,
        Key.F8 => SDL_Scancode.SDL_SCANCODE_F8, Key.F9 => SDL_Scancode.SDL_SCANCODE_F9,
        _ => SDL_Scancode.SDL_SCANCODE_ESCAPE,
    };

    public static bool Down(Key k) => DownScancode((int)Code(k));

    /// <summary>Whether the key at a USB HID usage code (SDL's scancode: A is 4, W 26, Space 44, Left Shift 225) is
    /// held, on the keyboard or by <see cref="Hold"/>.</summary>
    public static bool DownScancode(int scancode)
    {
        if (scancode > 0 && scancode < held.Length && held[scancode]) return true;
        int n;
        var keys = SDL_GetKeyboardState(&n);
        return keys != null && scancode > 0 && scancode < n && keys[scancode];
    }

    static readonly bool[] held = new bool[512];

    /// <summary>Holds a key down (or lets it go) as if pressed, for checks and scripted runs: hosts and games read it as
    /// the keyboard's own.</summary>
    public static void Hold(int scancode, bool down)
    {
        if (scancode > 0 && scancode < held.Length) held[scancode] = down;
    }

    /// <summary>Lets go every key <see cref="Hold"/> holds.</summary>
    public static void ReleaseHeld() => Array.Clear(held);

    static readonly bool[] was = new bool[16];

    /// <summary>True on the frame <paramref name="k"/> went down (call once a frame per key).</summary>
    public static bool Pressed(Key k)
    {
        bool now = Down(k), before = was[(int)k];
        was[(int)k] = now;
        return now && !before;
    }

    static bool fullscreenWas;

    /// <summary>True on the frame F11, or Enter with Alt held, went down: the window's fullscreen toggle, which players
    /// and the editor share (call once a frame).</summary>
    public static bool FullscreenPressed()
    {
        bool alt = DownScancode((int)SDL_Scancode.SDL_SCANCODE_LALT) || DownScancode((int)SDL_Scancode.SDL_SCANCODE_RALT);
        bool now = DownScancode((int)SDL_Scancode.SDL_SCANCODE_F11)
            || (alt && (DownScancode((int)SDL_Scancode.SDL_SCANCODE_RETURN) || DownScancode((int)SDL_Scancode.SDL_SCANCODE_KP_ENTER)));
        bool pressed = now && !fullscreenWas;
        fullscreenWas = now;
        return pressed;
    }

    /// <summary>-1, 0 or 1 from a pair of keys (and their arrow alternatives).</summary>
    public static float Axis(Key negative, Key positive, Key negative2, Key positive2)
        => (Down(positive) || Down(positive2) ? 1 : 0) - (Down(negative) || Down(negative2) ? 1 : 0);
}
