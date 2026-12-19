using System.Numerics;
using System.Runtime.InteropServices;

namespace Kettle.UI;

/// <summary>A rectangle in pixels, from the top left.</summary>
public readonly record struct Rect(float X, float Y, float W, float H)
{
    public float Right => X + W;
    public float Bottom => Y + H;
    public Vector2 Center => new(X + W / 2, Y + H / 2);
    public bool Contains(Vector2 p) => p.X >= X && p.X < X + W && p.Y >= Y && p.Y < Y + H;
    public Rect Inset(float d) => new(X + d, Y + d, Math.Max(0, W - 2 * d), Math.Max(0, H - 2 * d));
    /// <summary>A slice off the top (h pixels) and what is left below it.</summary>
    public (Rect top, Rect rest) TakeTop(float h) => (new(X, Y, W, Math.Min(h, H)), new(X, Y + Math.Min(h, H), W, Math.Max(0, H - h)));
    public (Rect left, Rect rest) TakeLeft(float w) => (new(X, Y, Math.Min(w, W), H), new(X + Math.Min(w, W), Y, Math.Max(0, W - w), H));
    public (Rect bottom, Rect rest) TakeBottom(float h) => (new(X, Math.Max(Y, Bottom - h), W, Math.Min(h, H)), new(X, Y, W, Math.Max(0, H - h)));
    /// <summary>The rest after <see cref="TakeTop(float)"/> and a gap (the room between floating panels).</summary>
    public Rect Below(float h, float gap) => new(X, Y + Math.Min(h + gap, H), W, Math.Max(0, H - h - gap));
    public (Rect right, Rect rest) TakeRight(float w) => (new(Math.Max(X, Right - w), Y, Math.Min(w, W), H), new(X, Y, Math.Max(0, W - w), H));
}

public enum TextSize { Normal, Large }

[StructLayout(LayoutKind.Sequential)]
public struct UiVertex
{
    public Vector2 Position, Uv;
    public Vector4 Color;
    public const int Stride = 32;
}

/// <summary>A run of vertices drawn with one clip rectangle.</summary>
public struct UiBatch
{
    public int First, Count;
    public Rect Clip;
}
