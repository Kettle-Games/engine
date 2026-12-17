using System;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace UnityEngine
{
    [Serializable]
    public struct Color : IEquatable<Color>, IFormattable
    {
        public float r, g, b, a;

        [MethodImpl(MethodImplOptions.AggressiveInlining)] public Color(float r, float g, float b, float a) { this.r = r; this.g = g; this.b = b; this.a = a; }
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public Color(float r, float g, float b) { this.r = r; this.g = g; this.b = b; a = 1.0F; }

        public override string ToString() => ToString(null, null);
        public string ToString(string format) => ToString(format, null);
        public string ToString(string format, IFormatProvider formatProvider)
        {
            if (string.IsNullOrEmpty(format)) format = "F3";
            if (formatProvider == null) formatProvider = CultureInfo.InvariantCulture;
            return string.Format(formatProvider, "RGBA({0}, {1}, {2}, {3})", r.ToString(format, formatProvider), g.ToString(format, formatProvider), b.ToString(format, formatProvider), a.ToString(format, formatProvider));
        }

        public override int GetHashCode() => ((Vector4)this).GetHashCode();
        public override bool Equals(object other) => other is Color c && Equals(c);
        public bool Equals(Color other) => r.Equals(other.r) && g.Equals(other.g) && b.Equals(other.b) && a.Equals(other.a);

        public static Color operator +(Color a, Color b) => new Color(a.r + b.r, a.g + b.g, a.b + b.b, a.a + b.a);
        public static Color operator -(Color a, Color b) => new Color(a.r - b.r, a.g - b.g, a.b - b.b, a.a - b.a);
        public static Color operator *(Color a, Color b) => new Color(a.r * b.r, a.g * b.g, a.b * b.b, a.a * b.a);
        public static Color operator *(Color a, float b) => new Color(a.r * b, a.g * b, a.b * b, a.a * b);
        public static Color operator *(float b, Color a) => new Color(a.r * b, a.g * b, a.b * b, a.a * b);
        public static Color operator /(Color a, float b) => new Color(a.r / b, a.g / b, a.b / b, a.a / b);
        public static bool operator ==(Color lhs, Color rhs) => (Vector4)lhs == (Vector4)rhs;
        public static bool operator !=(Color lhs, Color rhs) => !(lhs == rhs);

        public static Color Lerp(Color a, Color b, float t)
        {
            t = Mathf.Clamp01(t);
            return new Color(a.r + (b.r - a.r) * t, a.g + (b.g - a.g) * t, a.b + (b.b - a.b) * t, a.a + (b.a - a.a) * t);
        }
        public static Color LerpUnclamped(Color a, Color b, float t)
            => new Color(a.r + (b.r - a.r) * t, a.g + (b.g - a.g) * t, a.b + (b.b - a.b) * t, a.a + (b.a - a.a) * t);

        internal Color RGBMultiplied(float multiplier) => new Color(r * multiplier, g * multiplier, b * multiplier, a);
        internal Color AlphaMultiplied(float multiplier) => new Color(r, g, b, a * multiplier);
        internal Color RGBMultiplied(Color multiplier) => new Color(r * multiplier.r, g * multiplier.g, b * multiplier.b, a);

        public static Color red { get => new Color(1F, 0F, 0F, 1F); }
        public static Color green { get => new Color(0F, 1F, 0F, 1F); }
        public static Color blue { get => new Color(0F, 0F, 1F, 1F); }
        public static Color white { get => new Color(1F, 1F, 1F, 1F); }
        public static Color black { get => new Color(0F, 0F, 0F, 1F); }
        public static Color yellow { get => new Color(1F, 235F / 255F, 4F / 255F, 1F); }
        public static Color cyan { get => new Color(0F, 1F, 1F, 1F); }
        public static Color magenta { get => new Color(1F, 0F, 1F, 1F); }
        public static Color gray { get => new Color(.5F, .5F, .5F, 1F); }
        public static Color grey { get => new Color(.5F, .5F, .5F, 1F); }
        public static Color clear { get => new Color(0F, 0F, 0F, 0F); }

        public float grayscale { get => 0.299F * r + 0.587F * g + 0.114F * b; }
        public Color linear { get => new Color(Mathf.GammaToLinearSpace(r), Mathf.GammaToLinearSpace(g), Mathf.GammaToLinearSpace(b), a); }
        public Color gamma { get => new Color(Mathf.LinearToGammaSpace(r), Mathf.LinearToGammaSpace(g), Mathf.LinearToGammaSpace(b), a); }
        public float maxColorComponent { get => Mathf.Max(Mathf.Max(r, g), b); }

        public float this[int index]
        {
            get { switch (index) { case 0: return r; case 1: return g; case 2: return b; case 3: return a; default: throw new IndexOutOfRangeException("Invalid Color index(" + index + ")!"); } }
            set { switch (index) { case 0: r = value; break; case 1: g = value; break; case 2: b = value; break; case 3: a = value; break; default: throw new IndexOutOfRangeException("Invalid Color index(" + index + ")!"); } }
        }

        public static implicit operator Vector4(Color c) => new Vector4(c.r, c.g, c.b, c.a);
        public static implicit operator Color(Vector4 v) => new Color(v.x, v.y, v.z, v.w);

        public static void RGBToHSV(Color rgbColor, out float H, out float S, out float V)
        {
            float r = rgbColor.r, g = rgbColor.g, b = rgbColor.b;
            float max = Mathf.Max(r, Mathf.Max(g, b));
            float min = Mathf.Min(r, Mathf.Min(g, b));
            float delta = max - min;
            V = max;
            if (max <= 0f) { H = 0f; S = 0f; return; }
            S = delta / max;
            if (delta <= 0f) { H = 0f; return; }
            float h;
            if (r >= max) h = (g - b) / delta;
            else if (g >= max) h = 2f + (b - r) / delta;
            else h = 4f + (r - g) / delta;
            h /= 6f;
            if (h < 0f) h += 1f;
            H = h;
        }

        public static Color HSVToRGB(float H, float S, float V) => HSVToRGB(H, S, V, true);
        public static Color HSVToRGB(float H, float S, float V, bool hdr)
        {
            Color retval = white;
            if (S == 0f)
            {
                retval.r = V; retval.g = V; retval.b = V;
            }
            else if (V == 0f)
            {
                retval.r = 0f; retval.g = 0f; retval.b = 0f;
            }
            else
            {
                retval.r = 0f; retval.g = 0f; retval.b = 0f;
                float h = (H - MathF.Floor(H)) * 6f;
                int sector = (int)h;
                float f = h - sector;
                float p = V * (1f - S);
                float q = V * (1f - S * f);
                float t = V * (1f - S * (1f - f));
                switch (sector)
                {
                    case 0: retval.r = V; retval.g = t; retval.b = p; break;
                    case 1: retval.r = q; retval.g = V; retval.b = p; break;
                    case 2: retval.r = p; retval.g = V; retval.b = t; break;
                    case 3: retval.r = p; retval.g = q; retval.b = V; break;
                    case 4: retval.r = t; retval.g = p; retval.b = V; break;
                    default: retval.r = V; retval.g = p; retval.b = q; break;
                }
                if (!hdr)
                {
                    retval.r = Mathf.Clamp(retval.r, 0f, 1f);
                    retval.g = Mathf.Clamp(retval.g, 0f, 1f);
                    retval.b = Mathf.Clamp(retval.b, 0f, 1f);
                }
            }
            return retval;
        }
    }

    [Serializable]
    public struct Color32 : IEquatable<Color32>, IFormattable
    {
        public byte r, g, b, a;

        [MethodImpl(MethodImplOptions.AggressiveInlining)] public Color32(byte r, byte g, byte b, byte a) { this.r = r; this.g = g; this.b = b; this.a = a; }

        public static implicit operator Color32(Color c)
            => new Color32((byte)Mathf.RoundToInt(Mathf.Clamp01(c.r) * 255f), (byte)Mathf.RoundToInt(Mathf.Clamp01(c.g) * 255f),
                           (byte)Mathf.RoundToInt(Mathf.Clamp01(c.b) * 255f), (byte)Mathf.RoundToInt(Mathf.Clamp01(c.a) * 255f));
        public static implicit operator Color(Color32 c)
            => new Color(c.r / 255f, c.g / 255f, c.b / 255f, c.a / 255f);

        public static Color32 Lerp(Color32 a, Color32 b, float t)
        {
            t = Mathf.Clamp01(t);
            return new Color32((byte)(a.r + (b.r - a.r) * t), (byte)(a.g + (b.g - a.g) * t), (byte)(a.b + (b.b - a.b) * t), (byte)(a.a + (b.a - a.a) * t));
        }
        public static Color32 LerpUnclamped(Color32 a, Color32 b, float t)
            => new Color32((byte)(a.r + (b.r - a.r) * t), (byte)(a.g + (b.g - a.g) * t), (byte)(a.b + (b.b - a.b) * t), (byte)(a.a + (b.a - a.a) * t));

        public static bool operator ==(Color32 lhs, Color32 rhs) => lhs.r == rhs.r && lhs.g == rhs.g && lhs.b == rhs.b && lhs.a == rhs.a;
        public static bool operator !=(Color32 lhs, Color32 rhs) => !(lhs == rhs);
        public bool Equals(Color32 other) => this == other;
        public override bool Equals(object obj) => obj is Color32 c && this == c;
        public override int GetHashCode() => r | (g << 8) | (b << 16) | (a << 24);

        public byte this[int index]
        {
            get { switch (index) { case 0: return r; case 1: return g; case 2: return b; case 3: return a; default: throw new IndexOutOfRangeException("Invalid Color32 index(" + index + ")!"); } }
            set { switch (index) { case 0: r = value; break; case 1: g = value; break; case 2: b = value; break; case 3: a = value; break; default: throw new IndexOutOfRangeException("Invalid Color32 index(" + index + ")!"); } }
        }

        public override string ToString() => ToString(null, null);
        public string ToString(string format) => ToString(format, null);
        public string ToString(string format, IFormatProvider formatProvider)
        {
            if (string.IsNullOrEmpty(format)) format = "D";
            if (formatProvider == null) formatProvider = CultureInfo.InvariantCulture;
            return string.Format(formatProvider, "RGBA({0}, {1}, {2}, {3})", r.ToString(format, formatProvider), g.ToString(format, formatProvider), b.ToString(format, formatProvider), a.ToString(format, formatProvider));
        }
    }

    public static class ColorUtility
    {
        public static bool TryParseHtmlString(string htmlString, out Color color)
        {
            color = Color.black;
            if (string.IsNullOrEmpty(htmlString)) return false;
            string s = htmlString.Trim();
            if (s.Length == 0) return false;
            if (s[0] != '#')
            {
                return TryNamed(s.ToLowerInvariant(), out color);
            }
            int n = s.Length - 1;
            if (n != 3 && n != 4 && n != 6 && n != 8) return false;
            int r, g, b, a = 255;
            if (n == 3 || n == 4)
            {
                if (!Hex(s[1], out r) || !Hex(s[2], out g) || !Hex(s[3], out b)) return false;
                r = r * 17; g = g * 17; b = b * 17;
                if (n == 4) { if (!Hex(s[4], out a)) return false; a *= 17; }
            }
            else
            {
                if (!Hex2(s, 1, out r) || !Hex2(s, 3, out g) || !Hex2(s, 5, out b)) return false;
                if (n == 8 && !Hex2(s, 7, out a)) return false;
            }
            color = new Color(r / 255f, g / 255f, b / 255f, a / 255f);
            return true;
        }

        static bool Hex(char c, out int v)
        {
            if (c >= '0' && c <= '9') { v = c - '0'; return true; }
            if (c >= 'a' && c <= 'f') { v = c - 'a' + 10; return true; }
            if (c >= 'A' && c <= 'F') { v = c - 'A' + 10; return true; }
            v = 0; return false;
        }
        static bool Hex2(string s, int i, out int v)
        {
            v = 0;
            if (!Hex(s[i], out int hi) || !Hex(s[i + 1], out int lo)) return false;
            v = hi * 16 + lo; return true;
        }
        static bool TryNamed(string name, out Color c)
        {
            switch (name)
            {
                case "red": c = Color.red; return true;
                case "cyan": case "aqua": c = Color.cyan; return true;
                case "blue": c = Color.blue; return true;
                case "darkblue": c = new Color32(0, 0, 160, 255); return true;
                case "lightblue": c = new Color32(173, 216, 230, 255); return true;
                case "purple": c = new Color32(128, 0, 128, 255); return true;
                case "yellow": c = new Color(1f, 1f, 0f, 1f); return true;
                case "lime": c = Color.green; return true;
                case "fuchsia": case "magenta": c = Color.magenta; return true;
                case "white": c = Color.white; return true;
                case "silver": c = new Color32(192, 192, 192, 255); return true;
                case "grey": case "gray": c = new Color32(128, 128, 128, 255); return true;
                case "black": c = Color.black; return true;
                case "orange": c = new Color32(255, 165, 0, 255); return true;
                case "brown": c = new Color32(165, 42, 42, 255); return true;
                case "maroon": c = new Color32(128, 0, 0, 255); return true;
                case "green": c = new Color32(0, 128, 0, 255); return true;
                case "olive": c = new Color32(128, 128, 0, 255); return true;
                case "navy": c = new Color32(0, 0, 128, 255); return true;
                case "teal": c = new Color32(0, 128, 128, 255); return true;
                case "darkred": c = new Color32(139, 0, 0, 255); return true;
                case "pink": c = new Color32(255, 192, 203, 255); return true;
                case "transparent": case "clear": c = Color.clear; return true;
                default: c = Color.black; return false;
            }
        }

        static int B(float f) => Mathf.Clamp(Mathf.RoundToInt(f * 255f), 0, 255);
        const string HexDigits = "0123456789ABCDEF";
        public static string ToHtmlStringRGB(Color color)
        {
            Span<char> buf = stackalloc char[6];
            Put(buf, 0, B(color.r)); Put(buf, 2, B(color.g)); Put(buf, 4, B(color.b));
            return new string(buf);
        }
        public static string ToHtmlStringRGBA(Color color)
        {
            Span<char> buf = stackalloc char[8];
            Put(buf, 0, B(color.r)); Put(buf, 2, B(color.g)); Put(buf, 4, B(color.b)); Put(buf, 6, B(color.a));
            return new string(buf);
        }
        static void Put(Span<char> buf, int i, int v) { buf[i] = HexDigits[v >> 4]; buf[i + 1] = HexDigits[v & 15]; }
    }
}
