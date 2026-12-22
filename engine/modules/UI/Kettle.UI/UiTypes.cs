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

/// <summary>The baked faces: the UI font at three sizes, then its bold at the normal and large sizes (titles,
/// headers: the spec's 600/700) and a monospaced face at the small size (values in chips).</summary>
public enum TextSize { Normal, Large, Small, Bold, LargeBold, Mono }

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

/// <summary>Colour pictures kept in tiles of one texture (the UI overlay's).</summary>
public interface IPictureAtlas
{
    int PictureSlots { get; }
    /// <summary>Puts a square RGBA8 picture (sRGB, the atlas's tile size) in a tile.</summary>
    void SetPicture(int slot, ReadOnlySpan<byte> rgba);
    /// <summary>The tile's texture coordinates over the atlas.</summary>
    Rect PictureUv(int slot);
    /// <summary>How many wide pictures (<see cref="WideWidth"/> × <see cref="WideHeight"/>, 16:9) the atlas holds
    /// beside its square tiles: for pictures shown big (the Changes panel's before and after), not for lists.</summary>
    int WideSlots => 0;
    const int WideWidth = 512, WideHeight = 288;
    /// <summary>Puts a <see cref="WideWidth"/> × <see cref="WideHeight"/> RGBA8 picture (sRGB) in a wide slot.</summary>
    void SetWidePicture(int slot, ReadOnlySpan<byte> rgba) { }
    /// <summary>The wide slot's texture coordinates over the atlas.</summary>
    Rect WidePictureUv(int slot) => default;
}

/// <summary>Gives the atlas tile holding the picture for a key (the editor's thumbnails: a file's path). Asking for one
/// that isn't made yet queues it; nothing is allocated when it is already there.</summary>
public interface IPictureSource
{
    bool TryGet(string key, out int slot);
    /// <summary>The wide slot holding the image file <paramref name="key"/> (a project-relative path), shown as it
    /// is, cover-cropped to 16:9; asking queues it. False until it is there.</summary>
    bool TryGetWide(string key, out int slot) { slot = -1; return false; }
    /// <summary>The file <paramref name="key"/> changed: its pictures are made again.</summary>
    void Changed(string key) { }
}
