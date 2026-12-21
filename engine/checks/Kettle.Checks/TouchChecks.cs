using System.Numerics;
using System.Reflection;
using Kettle.Platform;
using SDL;

namespace Kettle.Checks;

/// <summary>Touch: fingers down in the order they touched, moved and lifted (the later ones move up), from SDL's finger
/// events as from scripted ones; nothing allocated.</summary>
static class TouchChecks
{
    [Check("platform-touch", Order = 8)]
    static unsafe void Fingers()
    {
        Touch.LiftAll();
        Touch.Put(7, new Vector2(10, 20));
        Touch.Put(9, new Vector2(30, 40));
        Expect.That(Touch.Count == 2 && Touch.Position(0) == new Vector2(10, 20) && Touch.Position(1) == new Vector2(30, 40), "two fingers, in order");
        Touch.Put(7, new Vector2(11, 21));
        Expect.Equal(new Vector2(11, 21), Touch.Position(0), "the first moved");
        Touch.Lift(7);
        Expect.That(Touch.Count == 1 && Touch.Position(0) == new Vector2(30, 40), "the first lifted: the second is first now");
        Expect.Equal(default(Vector2), Touch.Position(3), "a finger that isn't down");

        // SDL's events (no window here: positions are the window's fraction of nothing)
        var feed = typeof(Touch).GetMethod("Event", BindingFlags.Static | BindingFlags.NonPublic)!;
        void Send(SDL_EventType type, ulong finger)
        {
            var e = new SDL_Event();
            e.tfinger.type = type;
            e.tfinger.fingerID = (SDL_FingerID)finger;
            e.tfinger.x = 0.5f; e.tfinger.y = 0.5f;
            feed.Invoke(null, [Pointer.Box(&e, typeof(SDL_Event*))]);
        }
        Send(SDL_EventType.SDL_EVENT_FINGER_DOWN, 1);
        Expect.Equal(2, Touch.Count, "a finger down from SDL");
        Send(SDL_EventType.SDL_EVENT_FINGER_MOTION, 1);
        Expect.Equal(2, Touch.Count, "moving isn't another finger");
        Send(SDL_EventType.SDL_EVENT_FINGER_CANCELED, 1);
        Send(SDL_EventType.SDL_EVENT_FINGER_UP, 9);
        Expect.Equal(0, Touch.Count, "up and cancelled lift them");

        // per frame: putting and moving fingers allocates nothing
        Touch.Put(1, Vector2.One); Touch.Lift(1);
        long at = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) { Touch.Put(1, new Vector2(i, i)); Touch.Put(2, new Vector2(-i, i)); _ = Touch.Position(1); Touch.Lift(1); Touch.Lift(2); }
        Expect.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - at, "bytes for 1000 rounds of two fingers");
    }
}
