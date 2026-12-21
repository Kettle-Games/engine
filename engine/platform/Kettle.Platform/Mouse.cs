using System.Numerics;
using SDL;
using static SDL.SDL3;

namespace Kettle.Platform;

/// <summary>The mouse as the window sees it, updated by <see cref="GpuDevice.Pump"/>: position in pixels from the
/// top left, buttons held, presses and releases this frame, wheel this frame.</summary>
public static unsafe class Mouse
{
    public enum Button { Left, Middle, Right }
    public static Vector2 Position { get; private set; }
    public static float Wheel { get; private set; }
    /// <summary>How far the mouse moved since the last pump, in pixels (y down), relative mode included.</summary>
    public static Vector2 Delta { get; private set; }
    static readonly bool[] held = new bool[3], pressed = new bool[3], released = new bool[3];

    public static bool Held(Button b) => held[(int)b];
    public static bool Pressed(Button b) => pressed[(int)b];
    public static bool Released(Button b) => released[(int)b];

    /// <summary>Holds a button down (or lets it go) as if pressed, for checks and scripted runs: hosts and games read it
    /// as the mouse's own.</summary>
    public static void Hold(Button b, bool down)
    {
        if (held[(int)b] == down) return;
        held[(int)b] = down;
        if (down) pressed[(int)b] = true; else released[(int)b] = true;
    }

    /// <summary>Moves the mouse by <paramref name="delta"/> pixels as if pushed, for checks and scripted runs: the delta
    /// stands until the next pump or the next call (pass zero to stop).</summary>
    public static void Move(Vector2 delta)
    {
        Delta = delta;
        Position += delta;
    }

    /// <summary>Lets go every button <see cref="Hold"/> holds and stops a <see cref="Move"/>.</summary>
    public static void ReleaseHeld()
    {
        for (int i = 0; i < held.Length; i++) Hold((Button)i, false);
        Delta = Vector2.Zero;
    }

    internal static void BeginFrame()
    {
        Wheel = 0;
        Delta = Vector2.Zero;
        Array.Clear(pressed);
        Array.Clear(released);
    }

    internal static void Event(SDL_Event* e)
    {
        Touch.Event(e);   // fingers come with the pointer (the window's pump hands every event here)
        switch (e->Type)
        {
            case SDL_EventType.SDL_EVENT_MOUSE_MOTION:
                Position = new Vector2(e->motion.x, e->motion.y);
                Delta += new Vector2(e->motion.xrel, e->motion.yrel);
                break;
            case SDL_EventType.SDL_EVENT_MOUSE_WHEEL: Wheel += e->wheel.y; break;
            case SDL_EventType.SDL_EVENT_MOUSE_BUTTON_DOWN:
            case SDL_EventType.SDL_EVENT_MOUSE_BUTTON_UP:
            {
                int i = e->button.button switch { 1 => 0, 2 => 1, 3 => 2, _ => -1 };
                if (i < 0) break;
                bool down = e->Type == SDL_EventType.SDL_EVENT_MOUSE_BUTTON_DOWN;
                Position = new Vector2(e->button.x, e->button.y);
                held[i] = down;
                if (down) pressed[i] = true; else released[i] = true;
                break;
            }
        }
    }
}
