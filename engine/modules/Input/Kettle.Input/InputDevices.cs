using Kettle.Platform;

namespace Kettle;

/// <summary>Feeds the standard names from the devices a window has: WASD/arrows or the left stick move, Space or the
/// south button jumps, Enter, the west button or the right trigger fires. The keyboard wins when both are used.
/// Hosts call <see cref="Read"/> once a frame after pumping the window. Allocates nothing.</summary>
public static class InputDevices
{
    public static float DeadZone = 0.2f;

    public static void Read()
    {
        float kx = Keyboard.Axis(Keyboard.Key.A, Keyboard.Key.D, Keyboard.Key.Left, Keyboard.Key.Right);
        float ky = Keyboard.Axis(Keyboard.Key.S, Keyboard.Key.W, Keyboard.Key.Down, Keyboard.Key.Up);
        float px = Stick(Gamepad.Read(Gamepad.Axis.LeftX)), py = -Stick(Gamepad.Read(Gamepad.Axis.LeftY));
        if (Gamepad.Down(Gamepad.Button.DpadLeft)) px = -1; else if (Gamepad.Down(Gamepad.Button.DpadRight)) px = 1;
        if (Gamepad.Down(Gamepad.Button.DpadDown)) py = -1; else if (Gamepad.Down(Gamepad.Button.DpadUp)) py = 1;
        Input.SetAxis(Input.Horizontal, kx != 0 ? kx : px);
        Input.SetAxis(Input.Vertical, ky != 0 ? ky : py);
        Input.SetButton(Input.Jump, Keyboard.Down(Keyboard.Key.Space) || Gamepad.Down(Gamepad.Button.South));
        Input.SetButton(Input.Fire, Keyboard.Down(Keyboard.Key.Enter) || Gamepad.Down(Gamepad.Button.West)
            || Gamepad.Read(Gamepad.Axis.RightTrigger) > 0.5f);
        Kettle.InputSystem.Devices.Read();   // the Unity-style controls in use
    }

    /// <summary>Dead zone, rescaled so just past it reads near 0 and full tilt reads 1.</summary>
    static float Stick(float v)
    {
        float a = MathF.Abs(v);
        if (a < DeadZone) return 0;
        return MathF.Sign(v) * Math.Min(1, (a - DeadZone) / (1 - DeadZone));
    }
}
