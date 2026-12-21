using System.Numerics;
using SDL;
using static SDL.SDL3;

namespace Kettle.Platform;

/// <summary>Fingers on a touch screen as the window sees them, updated by the window's pump (with the mouse): how
/// many are down, and each one's position in window points, the same space as <see cref="Mouse.Position"/>, in the
/// order they touched (the first one also moves the mouse, as SDL makes it). Nothing allocates.</summary>
public static unsafe class Touch
{
    public const int Max = 10;
    static readonly ulong[] ids = new ulong[Max];
    static readonly Vector2[] at = new Vector2[Max];

    /// <summary>Fingers down now.</summary>
    public static int Count { get; private set; }

    /// <summary>Finger <paramref name="i"/> (0 is the first down) in window points.</summary>
    public static Vector2 Position(int i) => (uint)i < (uint)Count ? at[i] : default;

    /// <summary>Puts finger <paramref name="id"/> down at (or moves it to) <paramref name="p"/>, for checks and scripted
    /// runs: hosts read it as a real finger.</summary>
    public static void Put(ulong id, Vector2 p)
    {
        int i = IndexOf(id);
        if (i < 0)
        {
            if (Count == Max) return;   // more fingers than anyone has
            i = Count++;
            ids[i] = id;
        }
        at[i] = p;
    }

    /// <summary>Lifts finger <paramref name="id"/>; the later ones move up.</summary>
    public static void Lift(ulong id)
    {
        int i = IndexOf(id);
        if (i < 0) return;
        for (int j = i + 1; j < Count; j++) { ids[j - 1] = ids[j]; at[j - 1] = at[j]; }
        Count--;
    }

    /// <summary>Lifts every finger.</summary>
    public static void LiftAll() => Count = 0;

    static int IndexOf(ulong id)
    {
        for (int i = 0; i < Count; i++) if (ids[i] == id) return i;
        return -1;
    }

    internal static void Event(SDL_Event* e)
    {
        switch (e->Type)
        {
            case SDL_EventType.SDL_EVENT_FINGER_DOWN:
            case SDL_EventType.SDL_EVENT_FINGER_MOTION:
                Put((ulong)e->tfinger.fingerID, InWindow(e->tfinger.x, e->tfinger.y, e->tfinger.windowID));
                break;
            case SDL_EventType.SDL_EVENT_FINGER_UP:
            case SDL_EventType.SDL_EVENT_FINGER_CANCELED:
                Lift((ulong)e->tfinger.fingerID);
                break;
        }
    }

    // SDL gives a finger in 0..1 of the window: points, as the mouse
    static Vector2 InWindow(float x, float y, SDL_WindowID window)
    {
        int w = 0, h = 0;
        var win = SDL_GetWindowFromID(window);
        if (win != null) SDL_GetWindowSize(win, &w, &h);
        return new Vector2(x * w, y * h);
    }
}
