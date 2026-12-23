using System.Text.Unicode;
using SDL;
using static SDL.SDL3;

namespace Kettle.Platform;

/// <summary>Typing, for editor text fields: the characters typed this frame (UTF-8 from the window, after the
/// system's keyboard layout and input method) and the editing keys pressed, with key repeat. Off until
/// <see cref="GpuDevice.StartTextInput"/>, or while a game's text field has focus (<see cref="Wanted"/>: on a Steam
/// Deck it raises the keyboard).</summary>
public static unsafe class TextInput
{
    [Flags]
    public enum Keys
    {
        None = 0, Enter = 1, Escape = 2, Backspace = 4, Delete = 8, Tab = 16, Left = 32, Right = 64, Up = 128, Down = 256,
        Home = 512, End = 1024, Z = 2048, Y = 4096, S = 8192, A = 16384, C = 1 << 15, V = 1 << 16, X = 1 << 17, Ctrl = 1 << 20, Shift = 1 << 21,
    }

    /// <summary>A game asks for typing while one of its text fields has focus; the window turns it on then, and off
    /// after (the editor keeps it on).</summary>
    public static bool Wanted { get; set; }

    static readonly char[] typed = new char[256];
    static int count;
    public static Keys Pressed { get; private set; }

    /// <summary>What was typed this frame (no allocation: a view of a buffer reused each frame).</summary>
    public static ReadOnlySpan<char> Typed => typed.AsSpan(0, count);

    internal static void BeginFrame() { count = 0; Pressed = Keys.None; }

    internal static void Event(SDL_Event* e)
    {
        if (e->Type == SDL_EventType.SDL_EVENT_TEXT_INPUT)
        {
            byte* s = e->text.text;
            if (s == null) return;
            int len = 0;
            while (s[len] != 0) len++;
            if (len == 0) return;
            // what fits: a long paste or a burst from an input method in one frame can hold more than the buffer
            Utf8.ToUtf16(new ReadOnlySpan<byte>(s, len), typed.AsSpan(count), out _, out int chars);
            count += chars;
        }
        else if (e->Type == SDL_EventType.SDL_EVENT_KEY_DOWN)
        {
            var k = e->key.scancode switch
            {
                SDL_Scancode.SDL_SCANCODE_RETURN or SDL_Scancode.SDL_SCANCODE_KP_ENTER => Keys.Enter,
                SDL_Scancode.SDL_SCANCODE_ESCAPE => Keys.Escape,
                SDL_Scancode.SDL_SCANCODE_BACKSPACE => Keys.Backspace,
                SDL_Scancode.SDL_SCANCODE_DELETE => Keys.Delete,
                SDL_Scancode.SDL_SCANCODE_TAB => Keys.Tab,
                SDL_Scancode.SDL_SCANCODE_LEFT => Keys.Left,
                SDL_Scancode.SDL_SCANCODE_RIGHT => Keys.Right,
                SDL_Scancode.SDL_SCANCODE_UP => Keys.Up,
                SDL_Scancode.SDL_SCANCODE_DOWN => Keys.Down,
                SDL_Scancode.SDL_SCANCODE_HOME => Keys.Home,
                SDL_Scancode.SDL_SCANCODE_END => Keys.End,
                SDL_Scancode.SDL_SCANCODE_Z => Keys.Z,
                SDL_Scancode.SDL_SCANCODE_Y => Keys.Y,
                SDL_Scancode.SDL_SCANCODE_S => Keys.S,
                SDL_Scancode.SDL_SCANCODE_A => Keys.A,
                SDL_Scancode.SDL_SCANCODE_C => Keys.C,
                SDL_Scancode.SDL_SCANCODE_V => Keys.V,
                SDL_Scancode.SDL_SCANCODE_X => Keys.X,
                _ => Keys.None,
            };
            if (k == Keys.None) return;
            var mod = e->key.mod;
            if ((mod & (SDL_Keymod.SDL_KMOD_CTRL | SDL_Keymod.SDL_KMOD_GUI)) != 0) k |= Keys.Ctrl;
            if ((mod & SDL_Keymod.SDL_KMOD_SHIFT) != 0) k |= Keys.Shift;
            Pressed |= k;
        }
    }
}
