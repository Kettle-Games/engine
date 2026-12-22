#nullable disable
using System;

namespace Kettle.GameUI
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
        /// <summary>The system clipboard (by default the game's: <see cref="GUIUtility.systemCopyBuffer"/>, which the host connects).</summary>
        public static Func<string> GetClipboard = () => GUIUtility.systemCopyBuffer;
        public static Action<string> SetClipboard = s => GUIUtility.systemCopyBuffer = s;
    }

    /// <summary>The keys a text field understands.</summary>
    public enum UiKey : byte { Backspace, Delete, Left, Right, Home, End, Enter, Escape, Up, Down, A, C, V, X, Count }

}
