#nullable disable
using System;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Kettle.GameUI
{
    /// <summary>A colour as authored: sRGB, straight alpha, 8 bits per channel (R in the low byte).
    /// The renderer converts to linear and blends in linear on an sRGB target.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public readonly struct UiColor : IEquatable<UiColor>
    {
        public readonly uint Packed;
        public UiColor(uint packedRgbaLowR) { Packed = packedRgbaLowR; }
        public UiColor(byte r, byte g, byte b, byte a = 255) { Packed = r | (uint)g << 8 | (uint)b << 16 | (uint)a << 24; }
        public static UiColor Rgba(float r, float g, float b, float a = 1f) => new UiColor(B(r), B(g), B(b), B(a));
        static byte B(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);

        public byte R => (byte)Packed;
        public byte G => (byte)(Packed >> 8);
        public byte Bl => (byte)(Packed >> 16);
        public byte A => (byte)(Packed >> 24);
        public float Alpha => A / 255f;

        /// <summary>#RGB, #RGBA, #RRGGBB or #RRGGBBAA.</summary>
        public static UiColor Hex(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return default;
            var s = hex.AsSpan().TrimStart('#');
            if (s.Length == 3 || s.Length == 4)
            {
                Span<char> e = stackalloc char[8];
                for (int i = 0; i < s.Length; i++) { e[i * 2] = s[i]; e[i * 2 + 1] = s[i]; }
                if (s.Length == 3) { e[6] = 'f'; e[7] = 'f'; }
                s = new string(e);
            }
            uint v = uint.Parse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (s.Length == 6) v = v << 8 | 0xFF;
            return new UiColor((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
        }

        public string ToHex() => $"#{R:x2}{G:x2}{Bl:x2}{A:x2}";
        public UiColor WithAlpha(float a) => new UiColor(R, G, Bl, B(a));
        public UiColor MulAlpha(float a) => a >= 1f ? this : new UiColor(R, G, Bl, (byte)MathF.Round(A * Math.Clamp(a, 0f, 1f)));
        public Vector4 ToVector() => new Vector4(R / 255f, G / 255f, Bl / 255f, A / 255f);
        public static UiColor FromVector(Vector4 v) => Rgba(v.X, v.Y, v.Z, v.W);
        public static UiColor Lerp(UiColor a, UiColor b, float t) => FromVector(Vector4.Lerp(a.ToVector(), b.ToVector(), t));

        public static readonly UiColor Transparent = default;
        public static readonly UiColor White = new UiColor(255, 255, 255);
        public static readonly UiColor Black = new UiColor(0, 0, 0);
        public bool IsVisible => A != 0;
        public bool Equals(UiColor o) => Packed == o.Packed;
        public override bool Equals(object obj) => obj is UiColor o && o.Packed == Packed;
        public override int GetHashCode() => (int)Packed;
        public static bool operator ==(UiColor a, UiColor b) => a.Packed == b.Packed;
        public static bool operator !=(UiColor a, UiColor b) => a.Packed != b.Packed;
        public override string ToString() => ToHex();
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UiRect : IEquatable<UiRect>
    {
        public float X, Y, W, H;
        public UiRect(float x, float y, float w, float h) { X = x; Y = y; W = w; H = h; }
        public float Right => X + W;
        public float Bottom => Y + H;
        public float CenterX => X + W * 0.5f;
        public float CenterY => Y + H * 0.5f;
        public Vector2 Center => new Vector2(X + W * 0.5f, Y + H * 0.5f);
        public bool Contains(float px, float py) => px >= X && py >= Y && px < X + W && py < Y + H;
        public UiRect Inset(float d) => new UiRect(X + d, Y + d, W - 2 * d, H - 2 * d);
        public UiRect Inset(float l, float t, float r, float b) => new UiRect(X + l, Y + t, W - l - r, H - t - b);
        public UiRect Offset(float dx, float dy) => new UiRect(X + dx, Y + dy, W, H);
        public static UiRect Intersect(in UiRect a, in UiRect b)
        {
            float x0 = MathF.Max(a.X, b.X), y0 = MathF.Max(a.Y, b.Y), x1 = MathF.Min(a.Right, b.Right), y1 = MathF.Min(a.Bottom, b.Bottom);
            return new UiRect(x0, y0, MathF.Max(0, x1 - x0), MathF.Max(0, y1 - y0));
        }
        public bool Equals(UiRect o) => X == o.X && Y == o.Y && W == o.W && H == o.H;
        public override bool Equals(object obj) => obj is UiRect o && Equals(o);
        public override int GetHashCode() => HashCode.Combine(X, Y, W, H);
        public override string ToString() => $"({X:0.#},{Y:0.#} {W:0.#}x{H:0.#})";
    }

    /// <summary>Per-corner radii: top-left, top-right, bottom-right, bottom-left.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct UiCorners : IEquatable<UiCorners>
    {
        public float TL, TR, BR, BL;
        public UiCorners(float all) { TL = TR = BR = BL = all; }
        public UiCorners(float tl, float tr, float br, float bl) { TL = tl; TR = tr; BR = br; BL = bl; }
        public static implicit operator UiCorners(float all) => new UiCorners(all);
        public bool IsZero => TL == 0 && TR == 0 && BR == 0 && BL == 0;
        public UiCorners Scaled(float s) => new UiCorners(TL * s, TR * s, BR * s, BL * s);
        public bool Equals(UiCorners o) => TL == o.TL && TR == o.TR && BR == o.BR && BL == o.BL;
        public override bool Equals(object obj) => obj is UiCorners o && Equals(o);
        public override int GetHashCode() => HashCode.Combine(TL, TR, BR, BL);
    }

    /// <summary>Left, top, right, bottom (padding, feathers).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct UiEdges : IEquatable<UiEdges>
    {
        public float L, T, R, B;
        public UiEdges(float all) { L = T = R = B = all; }
        public UiEdges(float x, float y) { L = R = x; T = B = y; }
        public UiEdges(float l, float t, float r, float b) { L = l; T = t; R = r; B = b; }
        public static implicit operator UiEdges(float all) => new UiEdges(all);
        public float Horizontal => L + R;
        public float Vertical => T + B;
        public bool Equals(UiEdges o) => L == o.L && T == o.T && R == o.R && B == o.B;
        public override bool Equals(object obj) => obj is UiEdges o && Equals(o);
        public override int GetHashCode() => HashCode.Combine(L, T, R, B);
    }

    public enum UiGradient : byte { None, Linear, Radial, Conic }

    /// <summary>How a shape is filled: a flat colour or a two-stop gradient. Gradient points are in canvas pixels
    /// (Linear: From→To; Radial: centre From, radius To.X; Conic: centre From, start angle To.X in degrees).</summary>
    public struct UiPaint
    {
        public UiColor Color0, Color1;
        public UiGradient Gradient;
        public Vector2 From, To;
        public static implicit operator UiPaint(UiColor c) => new UiPaint { Color0 = c, Color1 = c };
        public static UiPaint Linear(Vector2 from, UiColor c0, Vector2 to, UiColor c1) => new UiPaint { Color0 = c0, Color1 = c1, Gradient = UiGradient.Linear, From = from, To = to };
        public static UiPaint Radial(Vector2 centre, float radius, UiColor inner, UiColor outer) => new UiPaint { Color0 = inner, Color1 = outer, Gradient = UiGradient.Radial, From = centre, To = new Vector2(radius, 0) };
        public static UiPaint Conic(Vector2 centre, float startDegrees, UiColor c0, UiColor c1) => new UiPaint { Color0 = c0, Color1 = c1, Gradient = UiGradient.Conic, From = centre, To = new Vector2(startDegrees, 0) };
        public bool IsVisible => Color0.A != 0 || (Gradient != UiGradient.None && Color1.A != 0);
    }

    public enum UiCap : byte { Butt, Square, Round }

    /// <summary>Frosted glass: the scene behind is blurred (once per frame, only when glass is on screen) and
    /// shown through the shape with these adjustments.</summary>
    public struct UiGlass
    {
        public float Saturation;   // 1 = unchanged
        public float Brightness;   // multiplier, 1 = unchanged
        public float Grain;        // 0..~0.1 noise amplitude
        public float Refraction;   // edge bend, pixels
        public UiColor Tint;       // mixed over the blurred backdrop by its alpha
        public float Opacity;      // how much the pane covers what is behind it (0 = treated as 1)
        public static UiGlass Default => new UiGlass { Saturation = 1.4f, Brightness = 0.9f, Grain = 0.03f, Refraction = 6f, Tint = new UiColor(20, 24, 34, 90), Opacity = 1f };
    }

    /// <summary>A mesh vertex: canvas position, texture uv, colour (sRGB, straight alpha).</summary>
    public struct UiVertex
    {
        public Vector2 Position, Uv;
        public UiColor Color;
        public UiVertex(Vector2 position, Vector2 uv, UiColor color) { Position = position; Uv = uv; Color = color; }
    }

    /// <summary>Filtering and wrapping of an image or mesh texture (linear, clamped by default).</summary>
    public enum UiSampler : byte { LinearClamp = 0, LinearRepeat, LinearMirror, PointClamp, PointRepeat, PointMirror }

    /// <summary>How a mesh samples its texture.</summary>
    public enum UiMeshMode : byte
    {
        /// <summary>Texture × vertex colour; the texture's values are taken as they sample (sRGB formats decode in hardware).</summary>
        Texture,
        /// <summary>As Texture, for an sRGB image stored in a UNORM format.</summary>
        TextureDecodeSrgb,
        /// <summary>The texture's colour is premultiplied by its alpha.</summary>
        Premultiplied,
        /// <summary>A TextMeshPro distance-field atlas (alpha = distance) drawn with a <see cref="UiSdfStyle"/>.</summary>
        TmpSdf,
    }

    /// <summary>A TextMeshPro font material's distance-field look, in TMP's own units (see TextMeshPro's material
    /// documentation): weights and widths are in atlas-value units with the material's scale ratios already applied.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct UiSdfStyle
    {
        public UiColor Face, Outline, Underlay;
        public uint Flags;                       // 1 outline, 2 underlay
        public float GradientScale, Sharpness, WeightNormal, WeightBold;
        public float OutlineWidth, OutlineSoftness, UnderlayDilate, UnderlaySoftness;
        public Vector2 UnderlayOffset;           // atlas texels
        Vector2 pad;
        public const uint OutlineOn = 1, UnderlayOn = 2;
        public const int Size = 64;
    }
}
