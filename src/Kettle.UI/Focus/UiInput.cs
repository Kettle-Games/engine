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
        public void ClearButtons() { Up = Down = Left = Right = Submit = Cancel = Next = Previous = false; ScrollY = 0; Array.Clear(KeysDown); Ctrl = Shift = false; TextLength = 0; }

        // ---- for text fields (held states, like the directions; the field makes its own edges and repeat)
        /// <summary>Editing keys held now (arrows here are the real arrow keys, never WASD or a stick).</summary>
        public readonly bool[] KeysDown = new bool[(int)UiKey.Count];
        public bool Ctrl, Shift;
        /// <summary>Text typed this frame (UTF-16).</summary>
        public readonly char[] Text = new char[128];
        public int TextLength;
        public void AddText(ReadOnlySpan<char> s) { int n = Math.Min(s.Length, Text.Length - TextLength); s.Slice(0, n).CopyTo(Text.AsSpan(TextLength)); TextLength += n; }
        /// <summary>The system clipboard (the host sets these; the defaults keep a private one).</summary>
        public static Func<string> GetClipboard = () => clip;
        public static Action<string> SetClipboard = s => clip = s;
        static string clip = "";
    }

    /// <summary>The keys a text field understands.</summary>
    public enum UiKey : byte { Backspace, Delete, Left, Right, Home, End, Enter, Escape, Up, Down, A, C, V, X, Count }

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
            ReadTextKeys(input);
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

        /// <summary>Just the text-editing part: typed text, the editing keys, Ctrl and Shift (a host that feeds pointers
        /// itself, like the editor, calls this alone so WASD and Space don't navigate).</summary>
        public static void ReadTextKeys(UiInput input)
        {
            var k = InputHub.Keys.Down;
            var d = input.KeysDown;
            d[(int)UiKey.Backspace] = k[42]; d[(int)UiKey.Delete] = k[76];
            d[(int)UiKey.Left] = k[80]; d[(int)UiKey.Right] = k[79]; d[(int)UiKey.Up] = k[82]; d[(int)UiKey.Down] = k[81];
            d[(int)UiKey.Home] = k[74]; d[(int)UiKey.End] = k[77];
            d[(int)UiKey.Enter] = k[40] || k[88]; d[(int)UiKey.Escape] = k[41];
            d[(int)UiKey.A] = k[4]; d[(int)UiKey.C] = k[6]; d[(int)UiKey.V] = k[25]; d[(int)UiKey.X] = k[27];
            input.Ctrl = k[224] || k[228];
            input.Shift = k[225] || k[229];
            input.TextLength = 0;
            input.AddText(InputHub.Text.AsSpan(0, InputHub.TextLength));
        }
    }
}
