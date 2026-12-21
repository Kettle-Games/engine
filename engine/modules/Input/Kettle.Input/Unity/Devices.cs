using System.Numerics;
using Kb = Kettle.Platform.Keyboard;
using Ms = Kettle.Platform.Mouse;
using Pad = Kettle.Platform.Gamepad;

namespace Kettle.InputSystem;

/// <summary>Feeds the Input slots of the controls in use from the real devices, once a frame (the host's
/// <see cref="InputDevices.Read"/> calls it). Allocates nothing.</summary>
internal static class Devices
{
    static readonly List<AxisControl> fed = new();
    /// <summary>Unity's default stick dead zone: below 0.125 reads 0, above 0.925 reads 1.</summary>
    public const float StickMin = 0.125f, StickMax = 0.925f;

    internal static void Feed(AxisControl c) { if (!fed.Contains(c)) fed.Add(c); }

    /// <summary>Which devices had input this frame, a value that changed (for <see cref="InputSystem.onEvent"/>).</summary>
    internal static bool keyboardActive, mouseActive, padActive;

    internal static void Read()
    {
        keyboardActive = mouseActive = padActive = false;
        for (int i = 0; i < fed.Count; i++)
        {
            var c = fed[i];
            float v = Value(c);
            bool down = c is ButtonControl && v >= ButtonControl.pressPoint;
            if (c is ButtonControl) Input.Set(c.Slot, v == 1 ? 0 : v, down);
            else Input.Set(c.Slot, v, false);
            // a device has input this frame when one of its values changed, as Unity's state events come: a resting
            // pointer's position (never 0 on screen) or a held stick isn't new input; motion and scrolling always are
            bool relative = c.source is Source.MouseDelta or Source.MouseScroll;
            c.changed = v != c.lastRead || (relative && v != 0);
            c.lastRead = v;
            if (c.changed)
            {
                if (c.device is Keyboard) keyboardActive = true;
                else if (c.device is Mouse) mouseActive = true;
                else padActive = true;
            }
        }
    }

    static float Value(AxisControl c)
    {
        switch (c.source)
        {
            case Source.Key:
                return c.index switch
                {
                    -1 => AnyKey() ? 1 : 0,
                    -2 => Kb.DownScancode(225) || Kb.DownScancode(229) ? 1 : 0,
                    -3 => Kb.DownScancode(224) || Kb.DownScancode(228) ? 1 : 0,
                    -4 => Kb.DownScancode(226) || Kb.DownScancode(230) ? 1 : 0,
                    _ => Kb.DownScancode(c.index) ? 1 : 0,
                };
            case Source.MouseButton: return Ms.Held((Ms.Button)c.index) ? 1 : 0;
            case Source.MouseDelta: return c.component == 0 ? Ms.Delta.X : -Ms.Delta.Y;
            case Source.MouseScroll: return c.component == 0 ? 0 : Ms.Wheel * 120f;
            case Source.MousePosition: return c.component == 0 ? Ms.Position.X : Screen.height - Ms.Position.Y;
            case Source.PadAxis: return Pad.Read((Pad.Axis)c.index);
            case Source.PadButton:
                if (c.index >= 0) return Pad.Down((Pad.Button)c.index) ? 1 : 0;
                float l = Pad.Down(Pad.Button.DpadLeft) ? 1 : 0, r = Pad.Down(Pad.Button.DpadRight) ? 1 : 0;
                float u = Pad.Down(Pad.Button.DpadUp) ? 1 : 0, d = Pad.Down(Pad.Button.DpadDown) ? 1 : 0;
                return Component(new Vector2(r - l, u - d), c.component);
            case Source.PadStick:
                var raw = c.index == 0 ? new Vector2(Pad.Read(Pad.Axis.LeftX), -Pad.Read(Pad.Axis.LeftY))
                                       : new Vector2(Pad.Read(Pad.Axis.RightX), -Pad.Read(Pad.Axis.RightY));
                return Component(DeadZone(raw), c.component);
        }
        return 0;
    }

    static bool AnyKey()
    {
        for (int s = 4; s <= 231; s++) if (Kb.DownScancode(s)) return true;
        return false;
    }

    /// <summary>A radial dead zone, rescaled so just past it reads near 0 and StickMax reads 1.</summary>
    internal static Vector2 DeadZone(Vector2 v)
    {
        float len = v.Length();
        if (len < StickMin) return Vector2.Zero;
        float scaled = Math.Min(1, (len - StickMin) / (StickMax - StickMin));
        return v * (scaled / len);
    }

    static float Component(Vector2 v, int component) => component switch
    {
        0 => v.X, 1 => v.Y, 2 => MathF.Max(0, v.Y), 3 => MathF.Max(0, -v.Y), 4 => MathF.Max(0, -v.X), _ => MathF.Max(0, v.X),
    };
}
