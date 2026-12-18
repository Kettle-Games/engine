using System;
using System.Numerics;
using System.Text.Json.Serialization;

namespace Kettle.UI
{
    public enum UiDirection : byte { Column, Row }
    public enum UiAlign : byte { Start, Center, End, Stretch }
    public enum UiJustify : byte { Start, Center, End, SpaceBetween, SpaceAround, SpaceEvenly }
    public enum UiPosition : byte { Flow, Anchored }
    public enum UiSizeMode : byte { Fit, Fixed, Grow, Percent }
    public enum UiEase : byte { Linear, OutCubic, InOutCubic, OutBack, OutQuint }
    public enum UiScroll : byte { None, Vertical, Horizontal }

    /// <summary>A size along one axis: fit the content (default), a fixed number of pixels, grow into free space
    /// (by weight), or a fraction of the parent's inner size. JSON: "fit", 120, "grow", "grow 2", "50%".</summary>
    public struct UiSize : IEquatable<UiSize>
    {
        public UiSizeMode Mode;
        public float Value;
        public static UiSize Fit => default;
        public static UiSize Px(float v) => new UiSize { Mode = UiSizeMode.Fixed, Value = v };
        public static UiSize Grow(float weight = 1) => new UiSize { Mode = UiSizeMode.Grow, Value = weight };
        public static UiSize Percent(float fraction) => new UiSize { Mode = UiSizeMode.Percent, Value = fraction };
        public static implicit operator UiSize(float px) => Px(px);
        public bool Equals(UiSize o) => Mode == o.Mode && Value == o.Value;
        public override bool Equals(object obj) => obj is UiSize o && Equals(o);
        public override int GetHashCode() => HashCode.Combine(Mode, Value);
        public override string ToString() => Mode switch { UiSizeMode.Fixed => Value.ToString(), UiSizeMode.Grow => Value == 1 ? "grow" : "grow " + Value, UiSizeMode.Percent => Value * 100 + "%", _ => "fit" };
    }

    /// <summary>Overrides for a state (hover, focus, press, disabled) or the enter/exit end-points of a transition.
    /// Unset values keep the base style's.</summary>
    public sealed class UiStateStyle
    {
        public UiColor? Background, BorderColor, TextColor, ShadowColor;
        public float? BorderWidth, Scale, Opacity, OffsetX, OffsetY;
    }

    /// <summary>How style values move between states: a tween (duration + easing) or, with Spring, a damped spring.</summary>
    public struct UiTransition
    {
        public float Duration;
        public UiEase Ease;
        public bool Spring;
        public float Stiffness, Damping;
        public static UiTransition Default => new UiTransition { Duration = 0.12f, Ease = UiEase.OutCubic, Stiffness = 300, Damping = 24 };
    }

    /// <summary>Everything about how an element is laid out and looks, as plain data (JSON-loadable, editable live).
    /// Layout follows the flexbox model: Direction (row/column), Width/Height (fit, px, grow, %), Grow/Shrink, Gap,
    /// Padding, AlignItems/AlignSelf, Justify, Wrap; or Position = Anchored to a point of the parent (Anchor, 0..1)
    /// with the element's own Pivot and an Offset in pixels.</summary>
    public sealed class UiStyle
    {
        public string Name;
        // ---- layout
        public UiDirection Direction;
        public UiSize Width, Height;
        public float MinWidth, MaxWidth, MinHeight, MaxHeight;   // 0 = none (max)
        public float Shrink = 1;
        public UiEdges Padding;
        public float Gap;
        public UiAlign AlignItems;
        /// <summary>Overrides the parent's AlignItems for this element (null = inherit).</summary>
        public UiAlign? AlignSelf;
        public UiJustify Justify;
        public bool Wrap;
        public float WrapGap;
        public UiPosition Position;
        public Vector2 Anchor, Pivot, Offset;
        public UiScroll Scroll;

        // ---- looks
        public UiColor Background;
        public UiColor Background2;          // gradient end (with Gradient)
        public UiGradient Gradient;
        public float GradientAngle = 90;      // linear: degrees, 0 = up, 90 = left→right ... clockwise
        public UiCorners Radius;
        public float BorderWidth;
        public UiColor BorderColor;
        public UiColor ShadowColor;
        public Vector2 ShadowOffset;
        public float ShadowBlur, ShadowSpread;
        public float Opacity = 1;
        public bool Glass;
        public UiGlass GlassLook = UiGlass.Default;
        /// <summary>Clips children to this element's (rounded) shape.</summary>
        public bool Clip;
        /// <summary>Faded edges for the clip (scroll views fade only the edges that have more content).</summary>
        public UiEdges ClipFeather;
        public UiColor ImageTint = UiColor.White;
        public UiTextStyle Text;

        // ---- interaction and motion
        public bool Focusable;
        public UiStateStyle Hover, Focus, Press, Disabled;
        public UiStateStyle Enter, Exit;
        public UiTransition Transition = UiTransition.Default;
        /// <summary>Pointer events pass through (decorative elements over interactive ones).</summary>
        public bool PointerTransparent;

        public UiStyle Clone()
        {
            var s = (UiStyle)MemberwiseClone();
            s.hashFrame = -1;
            return s;
        }

        // layout hash, computed at most once per frame (styles are edited live, so it's recomputed rather than versioned)
        [JsonIgnore] internal int hashFrame = -1;
        /// <summary>Call after changing fields in place (the inspector): layout runs again next frame.</summary>
        public void Changed() => hashFrame = -1;
        [JsonIgnore] internal int hash;
        internal int LayoutHash(int frame, UiTextEngine text)
        {
            if (hashFrame == frame) return hash;
            hashFrame = frame;
            var h = new HashCode();
            h.Add(Direction); h.Add(Width); h.Add(Height); h.Add(MinWidth); h.Add(MaxWidth); h.Add(MinHeight); h.Add(MaxHeight);
            h.Add(Shrink); h.Add(Padding); h.Add(Gap); h.Add(AlignItems); h.Add(AlignSelf); h.Add(Justify); h.Add(Wrap); h.Add(WrapGap);
            h.Add(Position); h.Add(Anchor); h.Add(Pivot); h.Add(Offset); h.Add(Scroll); h.Add(BorderWidth);
            if (Text != null) { h.Add(Text.Size); h.Add(Text.LineHeight); h.Add(Text.LetterSpacing); h.Add(Text.Wrap); h.Add(Text.MaxLines); h.Add(Text.Font); h.Add(Text.FontName); }
            return hash = h.ToHashCode();
        }
    }
}
