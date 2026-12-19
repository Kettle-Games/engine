using System;
using System.Collections.Generic;

namespace Kettle
{
    // Kettle-Games/core's InputGlyphsSO: the button prompt art, per device family (Resources/InputGlyphs). Each glyph
    // is keyed by the control's path on its device (buttonSouth, leftTrigger, dpad, leftStick, space, enter), the
    // physical control rather than what it does, so a rebound action finds its new button's glyph. A composite part
    // (dpad/up) falls back to its whole (dpad). Positions are the pad's own: a Switch pad's A is buttonEast.
    [CreateAssetMenu(fileName = "InputGlyphs", menuName = "Input Glyphs")]
    public class InputGlyphsSO : ScriptableObject
    {
        [Serializable]
        public class Glyph
        {
            public string Control;
            public Sprite Sprite;
        }

        [Serializable]
        public class Set
        {
            public InputFamily Family;
            public List<Glyph> Glyphs = new();
        }

        public List<Set> Sets = new();

        public Sprite Find(InputFamily family, string control)
        {
            foreach (Set set in Sets)
                if (set.Family == family)
                    foreach (Glyph glyph in set.Glyphs)
                        if (glyph.Sprite != null && string.Equals(glyph.Control, control, StringComparison.OrdinalIgnoreCase))
                            return glyph.Sprite;
            return null;
        }
    }
}
