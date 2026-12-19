using Kettle.InputSystem;

namespace Kettle
{
    // Kettle-Games/core's InputGlyphs, on Kettle's input: what to show for an action in a button prompt. The control
    // it's bound to on a device of a family (by default the family in use, InputFamilies.Current), that control's
    // glyph (InputGlyphsSO) and its name for when there's no glyph. Read from the live binding, so rebinding changes
    // the prompt with no other work.
    //
    // Only connected devices have controls: a family with no device plugged in finds nothing (null / empty), except
    // through Sprite(family, path), which reads the table directly.
    public static class InputGlyphs
    {
        static InputGlyphsSO data;

        // the glyph table: Resources/InputGlyphs unless one is assigned here
        public static InputGlyphsSO Glyphs
        {
            get => data != null ? data : data = Resources.Load<InputGlyphsSO>("InputGlyphs");
            set => data = value;
        }

        // ---- the control

        public static InputControl Control(InputAction action) => Control(action, InputFamilies.Current);

        // the first of the action's controls on a connected device of the family, else null
        public static InputControl Control(InputAction action, InputFamily family)
        {
            if (action == null)
                return null;
            var controls = action.controls;
            for (int i = 0; i < controls.Count; i++)
                if (controls[i] != null && Connected(controls[i].device) && InputFamilies.Of(controls[i].device) == family)
                    return controls[i];
            return null;
        }

        public static InputControl Control(InputAction action, InputFamily family, InputFamily orElse) =>
            Control(action, family) ?? Control(action, orElse);

        public static InputControl Control(InputAction action, InputDevice device)
        {
            if (action == null || device == null)
                return null;
            var controls = action.controls;
            for (int i = 0; i < controls.Count; i++)
                if (controls[i] != null && controls[i].device == device)
                    return controls[i];
            return null;
        }

        // Kettle keeps its one pad's controls while it's unplugged, so "connected" is asked here
        static bool Connected(InputDevice device) => device is not Gamepad || Gamepad.current != null;

        // ---- the glyph

        public static Sprite Sprite(InputAction action) => Sprite(action, Control(action));

        public static Sprite Sprite(InputAction action, InputFamily family) => Sprite(action, Control(action, family));

        public static Sprite Sprite(InputAction action, InputFamily family, InputFamily orElse) =>
            Sprite(action, Control(action, family, orElse));

        public static Sprite Sprite(InputAction action, InputDevice device) => Sprite(action, Control(action, device));

        // the glyph for one of the action's controls: when the action is bound to more than one part of the same
        // control (all four d-pad directions, a stick's axes) the whole's glyph; otherwise the control's own, else its
        // parent's, else null
        public static Sprite Sprite(InputAction action, InputControl control)
        {
            if (control == null)
                return null;
            InputControl parent = control.parent;
            if (action != null && parent != null && parent != control.device)
            {
                var controls = action.controls;
                for (int i = 0; i < controls.Count; i++)
                    if (controls[i] != control && controls[i] != null && controls[i].parent == parent)
                    {
                        control = parent;
                        break;
                    }
            }
            return Sprite(control);
        }

        // the control's glyph in its device's family, else its parent's, else null
        public static Sprite Sprite(InputControl control)
        {
            if (control == null || Glyphs == null)
                return null;
            InputFamily family = InputFamilies.Of(control.device);
            for (; control != null && control != control.device; control = control.parent)
            {
                Sprite sprite = Glyphs.Find(family, PathOnDevice(control));
                if (sprite != null)
                    return sprite;
            }
            return null;
        }

        // the table's glyph for a control path on a device of that family ("buttonSouth", "dpad/up", "space")
        public static Sprite Sprite(InputFamily family, string controlPath) =>
            Glyphs != null ? Glyphs.Find(family, controlPath) : null;

        // ---- the name

        public static string Text(InputAction action) => Text(Control(action));

        public static string Text(InputAction action, InputFamily family) => Text(Control(action, family));

        public static string Text(InputAction action, InputFamily family, InputFamily orElse) =>
            Text(Control(action, family, orElse));

        public static string Text(InputAction action, InputDevice device) => Text(Control(action, device));

        // the device's own name for the control ("Cross" on a PlayStation pad, "Space"); a composite part reads as its
        // whole (the d-pad, not just its up); empty when nothing is bound
        public static string Text(InputControl control)
        {
            if (control == null)
                return string.Empty;
            if (control.parent != null && control.parent != control.device)
                control = control.parent;
            return control.displayName;
        }

        // "buttonSouth" from "/Gamepad/buttonSouth": the key InputGlyphsSO uses
        public static string PathOnDevice(InputControl control) => control.path.Substring(control.device.path.Length + 1);
    }
}
