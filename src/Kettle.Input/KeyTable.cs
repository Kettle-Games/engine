using System;
using System.Collections.Generic;

namespace Kettle.Input
{
    /// <summary>The keyboard's keys: the control name (as in input paths, "space", "leftShift", "1"), an English
    /// display name and the SDL scancode. Entry i is the key with value i in UnityEngine.InputSystem.Key, so the
    /// compat layer indexes this table directly. Replays name keys by their control name.</summary>
    public static class KeyTable
    {
        public readonly struct Entry
        {
            public readonly string Name, Display;
            public readonly int Scancode;
            public Entry(string name, string display, int scancode) { Name = name; Display = display; Scancode = scancode; }
        }

        // SDL scancodes (USB HID usage ids), see SDL_scancode.h.
        public static readonly Entry[] Keys =
        {
            new Entry("none", "None", -1),
            new Entry("space", "Space", 44), new Entry("enter", "Enter", 40), new Entry("tab", "Tab", 43),
            new Entry("backquote", "`", 53), new Entry("quote", "'", 52), new Entry("semicolon", ";", 51),
            new Entry("comma", ",", 54), new Entry("period", ".", 55), new Entry("slash", "/", 56),
            new Entry("backslash", "\\", 49), new Entry("leftBracket", "[", 47), new Entry("rightBracket", "]", 48),
            new Entry("minus", "-", 45), new Entry("equals", "=", 46),
            new Entry("a", "A", 4), new Entry("b", "B", 5), new Entry("c", "C", 6), new Entry("d", "D", 7),
            new Entry("e", "E", 8), new Entry("f", "F", 9), new Entry("g", "G", 10), new Entry("h", "H", 11),
            new Entry("i", "I", 12), new Entry("j", "J", 13), new Entry("k", "K", 14), new Entry("l", "L", 15),
            new Entry("m", "M", 16), new Entry("n", "N", 17), new Entry("o", "O", 18), new Entry("p", "P", 19),
            new Entry("q", "Q", 20), new Entry("r", "R", 21), new Entry("s", "S", 22), new Entry("t", "T", 23),
            new Entry("u", "U", 24), new Entry("v", "V", 25), new Entry("w", "W", 26), new Entry("x", "X", 27),
            new Entry("y", "Y", 28), new Entry("z", "Z", 29),
            new Entry("1", "1", 30), new Entry("2", "2", 31), new Entry("3", "3", 32), new Entry("4", "4", 33),
            new Entry("5", "5", 34), new Entry("6", "6", 35), new Entry("7", "7", 36), new Entry("8", "8", 37),
            new Entry("9", "9", 38), new Entry("0", "0", 39),
            new Entry("leftShift", "Left Shift", 225), new Entry("rightShift", "Right Shift", 229),
            new Entry("leftAlt", "Left Alt", 226), new Entry("rightAlt", "Right Alt", 230),
            new Entry("leftCtrl", "Left Control", 224), new Entry("rightCtrl", "Right Control", 228),
            new Entry("leftMeta", "Left System", 227), new Entry("rightMeta", "Right System", 231),
            new Entry("contextMenu", "Context Menu", 101), new Entry("escape", "Escape", 41),
            new Entry("leftArrow", "Left Arrow", 80), new Entry("rightArrow", "Right Arrow", 79),
            new Entry("upArrow", "Up Arrow", 82), new Entry("downArrow", "Down Arrow", 81),
            new Entry("backspace", "Backspace", 42), new Entry("pageDown", "Page Down", 78), new Entry("pageUp", "Page Up", 75),
            new Entry("home", "Home", 74), new Entry("end", "End", 77), new Entry("insert", "Insert", 73),
            new Entry("delete", "Delete", 76), new Entry("capsLock", "Caps Lock", 57), new Entry("numLock", "Num Lock", 83),
            new Entry("printScreen", "Print Screen", 70), new Entry("scrollLock", "Scroll Lock", 71), new Entry("pause", "Pause", 72),
            new Entry("numpadEnter", "Numpad Enter", 88), new Entry("numpadDivide", "Numpad /", 84),
            new Entry("numpadMultiply", "Numpad *", 85), new Entry("numpadPlus", "Numpad +", 87),
            new Entry("numpadMinus", "Numpad -", 86), new Entry("numpadPeriod", "Numpad .", 99),
            new Entry("numpadEquals", "Numpad =", 103),
            new Entry("numpad0", "Numpad 0", 98), new Entry("numpad1", "Numpad 1", 89), new Entry("numpad2", "Numpad 2", 90),
            new Entry("numpad3", "Numpad 3", 91), new Entry("numpad4", "Numpad 4", 92), new Entry("numpad5", "Numpad 5", 93),
            new Entry("numpad6", "Numpad 6", 94), new Entry("numpad7", "Numpad 7", 95), new Entry("numpad8", "Numpad 8", 96),
            new Entry("numpad9", "Numpad 9", 97),
            new Entry("f1", "F1", 58), new Entry("f2", "F2", 59), new Entry("f3", "F3", 60), new Entry("f4", "F4", 61),
            new Entry("f5", "F5", 62), new Entry("f6", "F6", 63), new Entry("f7", "F7", 64), new Entry("f8", "F8", 65),
            new Entry("f9", "F9", 66), new Entry("f10", "F10", 67), new Entry("f11", "F11", 68), new Entry("f12", "F12", 69),
            new Entry("OEM1", "OEM1", 100), new Entry("OEM2", "OEM2", 50), new Entry("OEM3", "OEM3", -1),
            new Entry("OEM4", "OEM4", -1), new Entry("OEM5", "OEM5", -1),
        };

        static Dictionary<string, int> byName;
        static int[] byScancode;

        /// <summary>Index into <see cref="Keys"/> (= Unity Key value) of a key control name, case-insensitive; 0 if unknown.</summary>
        public static int IndexOf(string name)
        {
            if (byName == null)
            {
                var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int i = 1; i < Keys.Length; i++) d[Keys[i].Name] = i;
                byName = d;
            }
            return name != null && byName.TryGetValue(name, out int k) ? k : 0;
        }

        /// <summary>Index into <see cref="Keys"/> for an SDL scancode; 0 if the key isn't one Unity names.</summary>
        public static int IndexOfScancode(int scancode)
        {
            if (byScancode == null)
            {
                var a = new int[InputHub.KeyCount];
                for (int i = 1; i < Keys.Length; i++) if (Keys[i].Scancode >= 0) a[Keys[i].Scancode] = i;
                byScancode = a;
            }
            return (uint)scancode < (uint)byScancode.Length ? byScancode[scancode] : 0;
        }

        /// <summary>The scancode of a key name (a control name, or a raw "sc123"); -1 if unknown.</summary>
        public static int ScancodeOf(string name)
        {
            if (name != null && name.StartsWith("sc", StringComparison.Ordinal) && int.TryParse(name.AsSpan(2), out int raw)) return raw;
            int k = IndexOf(name);
            return k > 0 ? Keys[k].Scancode : -1;
        }

        /// <summary>The control name of a scancode (for recordings): the table's name, else "sc&lt;n&gt;".</summary>
        public static string NameOfScancode(int scancode)
        {
            int k = IndexOfScancode(scancode);
            return k > 0 ? Keys[k].Name : "sc" + scancode;
        }
    }
}
