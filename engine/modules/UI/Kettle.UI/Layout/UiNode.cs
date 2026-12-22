#nullable disable
using System;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Kettle.GameUI
{
    internal enum UiKind : byte { Box, Text, Image, Button, Custom }

    /// <summary>The animated look of an element: colours (sRGB 0..1), scale, opacity, offset, border width.</summary>
    [InlineArray(Count)]
    internal struct UiVisual
    {
        public const int Count = 21;
        public const int Bg = 0, Border = 4, Text = 8, Shadow = 12, Scale = 16, Opacity = 17, OffX = 18, OffY = 19, BorderW = 20;
        float f;

        public static void SetColor(ref UiVisual v, int at, UiColor c) { var x = c.ToVector(); v[at] = x.X; v[at + 1] = x.Y; v[at + 2] = x.Z; v[at + 3] = x.W; }
        public static UiColor GetColor(in UiVisual v, int at) => UiColor.Rgba(v[at], v[at + 1], v[at + 2], v[at + 3]);
        public static bool Same(in UiVisual a, in UiVisual b)
        {
            for (int i = 0; i < Count; i++) if (MathF.Abs(a[i] - b[i]) > 1e-4f) return false;
            return true;
        }
    }

    /// <summary>A retained element, found by its ID each frame. Holds layout results, interaction and animation state.</summary>
    internal sealed class UiNode
    {
        public ulong Id;
        public string Name;     // the id string (debugging, inspector)
        public UiKind Kind;
        public UiStyle Style;
        public string Text;
        public GpuTexture Image;
        public Vector4 ImageUv;
        public IUiDrawable Drawable;
        public int Data;
        public bool Disabled;

        // tree, rebuilt as the frame is declared
        public UiNode Parent, FirstChild, LastChild, Next;
        public int ChildCount;
        public ulong ChildHash, PrevChildHash;
        public int SeenFrame, CreatedFrame;
        public int StyleHash;
        public bool Exiting;
        public float ExitTime;

        // layout (local = relative to the parent's top-left, before scrolling)
        public float W, H, X, Y;
        public float FitW, FitH, MinW, MinH;
        public int WrapLine;
        public UiShapedText Shaped;
        public float TextMaxWidth;
        public UiRect Rect;          // on screen (scrolled), from the last layout
        public UiRect ClipRect;      // the visible part (intersection with clipping ancestors)
        public bool Visible;

        // scrolling
        public float ScrollX, ScrollY, ScrollTargetX, ScrollTargetY, ContentW, ContentH;

        // interaction
        public bool Hovered, Pressed, Focused;
        public int ClickedFrame = -1;
        public int HoverPointers;

        // scopes
        public bool IsScope, Modal;
        public UiNode Scope;
        public ulong Remembered;
        public bool DefaultFocus;
        public ulong LinkUp, LinkDown, LinkLeft, LinkRight;

        // animation
        public UiVisual Current, Target, From, Velocity;
        public float TweenT;
        public bool HasVisual;

        public bool IsFocusable => !Disabled && (Kind == UiKind.Button || (Style != null && Style.Focusable));
        public bool IsInteractive => !Disabled && Style != null && !Style.PointerTransparent && (IsFocusable || Style.Scroll != UiScroll.None || Drawable is UiTextBuffer);
    }

    /// <summary>What a custom-drawn element gets.</summary>
    public readonly struct UiDrawContext
    {
        public readonly UiRect Rect, ParentRect;
        public readonly bool Focused, Hovered, Pressed;
        public readonly int Data;
        public readonly float Time;
        internal UiDrawContext(UiRect r, UiRect pr, bool f, bool h, bool p, int data, float time) { Rect = r; ParentRect = pr; Focused = f; Hovered = h; Pressed = p; Data = data; Time = time; }
    }

    /// <summary>Draws an element's content (called during the UI's draw, in tree order).</summary>
    public interface IUiDrawable
    {
        void Draw(UiCanvas canvas, in UiDrawContext ctx);
    }

    /// <summary>An element's state as seen this frame (from the input processed at BeginFrame against last frame's layout).</summary>
    public readonly struct UiState
    {
        public readonly bool Exists, Hovered, Pressed, Focused, Clicked;
        public readonly UiRect Rect;
        internal UiState(UiNode n, int frame)
        {
            Exists = n != null;
            if (n == null) { Hovered = Pressed = Focused = Clicked = false; Rect = default; return; }
            Hovered = n.Hovered; Pressed = n.Pressed; Focused = n.Focused; Clicked = n.ClickedFrame == frame; Rect = n.Rect;
        }
    }
}
