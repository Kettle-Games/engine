using System;
using Kettle.Input;

namespace Kettle.UI
{
    /// <summary>One pointer: the mouse, a finger, a VR hand's ray hit. Coordinates are canvas pixels.</summary>
    public struct UiPointer
    {
        public int Id;
        public float X, Y;
        public bool Down;
        /// <summary>Wheel notches this frame (+Y = away from the user = scroll up).</summary>
        public float ScrollX, ScrollY;
    }

    /// <summary>This frame's input for the UI, as plain data. The host fills it (from Kettle.Input's InputHub with
    /// <see cref="UiInputFromHub"/>, from a replay, from a test script). Directions and buttons are *held* states;
    /// the UI makes its own edges and key repeat.</summary>
    public sealed class UiInput
    {
        public const int MaxPointers = 8;
        public readonly UiPointer[] Pointers = new UiPointer[MaxPointers];
        public int PointerCount;
        public bool Up, Down, Left, Right;
        public bool Submit, Cancel;
        /// <summary>Next / previous focusable in tree order (Tab / Shift+Tab, shoulder buttons).</summary>
        public bool Next, Previous;
        /// <summary>Analogue scroll for the focused scroll view (right stick), px per second.</summary>
        public float ScrollY;
        /// <summary>True when a pad or the keyboard was the last device used (pointer hover then doesn't steal focus).</summary>
        public bool NavDevice;

        public void ClearPointers() => PointerCount = 0;
        public void AddPointer(int id, float x, float y, bool down, float scrollY = 0)
        {
            if (PointerCount >= MaxPointers) return;
            Pointers[PointerCount++] = new UiPointer { Id = id, X = x, Y = y, Down = down, ScrollY = scrollY };
        }
        public void ClearButtons() { Up = Down = Left = Right = Submit = Cancel = Next = Previous = false; ScrollY = 0; }
    }

    /// <summary>Maps Kettle.Input's InputHub (mouse, keyboard, every gamepad) into a <see cref="UiInput"/>.
    /// Call once per frame after the hub's EndFrame. The canvas may be scaled relative to the window.</summary>
    public static class UiInputFromHub
    {
        const float Stick = 0.55f;
        static float lastMouseX = float.NaN, lastMouseY;

        public static void Read(UiInput input, float canvasPerWindowPixel = 1f)
        {
            input.ClearPointers();
            input.ClearButtons();
            var keys = InputHub.Keys.Down;
            var mb = InputHub.MouseButtons.Down;
            float mx = InputHub.MouseX * canvasPerWindowPixel, my = InputHub.MouseY * canvasPerWindowPixel;
            if (!InputHub.CursorLocked)
                input.AddPointer(0, mx, my, mb[(int)MouseButton.Left], InputHub.ScrollY);
            // keyboard: arrows / WASD, Enter / Space, Escape / Backspace, Tab
            const int A = 4, D = 7, S = 22, W = 26, Enter = 40, Esc = 41, Back = 42, Tab = 43, Space = 44, Right = 79, Left = 80, Down = 81, Up = 82, KpEnter = 88, LShift = 225, RShift = 229;
            input.Up = keys[Up] || keys[W];
            input.Down = keys[Down] || keys[S];
            input.Left = keys[Left] || keys[A];
            input.Right = keys[Right] || keys[D];
            input.Submit = keys[Enter] || keys[KpEnter] || keys[Space];
            input.Cancel = keys[Esc] || keys[Back];
            bool shift = keys[LShift] || keys[RShift];
            input.Next = keys[Tab] && !shift;
            input.Previous = keys[Tab] && shift;
            bool keyUsed = InputHub.Keys.AnyPressed;
            bool padUsed = false;
            foreach (var pad in InputHub.Gamepads)
            {
                if (!pad.Connected) continue;
                var b = pad.Buttons.Down;
                float lx = pad.Axes[(int)PadAxis.LeftX], ly = pad.Axes[(int)PadAxis.LeftY];
                input.Up |= b[(int)PadButton.DpadUp] || ly < -Stick;
                input.Down |= b[(int)PadButton.DpadDown] || ly > Stick;
                input.Left |= b[(int)PadButton.DpadLeft] || lx < -Stick;
                input.Right |= b[(int)PadButton.DpadRight] || lx > Stick;
                // Submit / Cancel by label: Nintendo pads have A on the east button
                input.Submit |= b[(int)(pad.NintendoLayout ? PadButton.East : PadButton.South)];
                input.Cancel |= b[(int)(pad.NintendoLayout ? PadButton.South : PadButton.East)];
                input.Next |= b[(int)PadButton.RightShoulder];
                input.Previous |= b[(int)PadButton.LeftShoulder];
                float ry = pad.Axes[(int)PadAxis.RightY];
                if (MathF.Abs(ry) > 0.2f) input.ScrollY -= ry * 900f;
                if (pad.Buttons.AnyPressed || MathF.Abs(lx) > Stick || MathF.Abs(ly) > Stick) padUsed = true;
            }
            bool mouseMoved = !float.IsNaN(lastMouseX) && (MathF.Abs(mx - lastMouseX) > 1f || MathF.Abs(my - lastMouseY) > 1f);
            lastMouseX = mx; lastMouseY = my;
            if (padUsed || keyUsed) input.NavDevice = true;
            else if (mouseMoved || InputHub.MouseButtons.AnyPressed) input.NavDevice = false;
            else input.NavDevice = navDevice;
            navDevice = input.NavDevice;
        }
        static bool navDevice;
    }
}
