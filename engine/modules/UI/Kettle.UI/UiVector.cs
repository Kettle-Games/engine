using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace Kettle.UI;

/// <summary>A small vector picture read from an SVG icon: polylines (curves and arcs flattened to 0.1 units) to stroke
/// or fill, in two layers: <c>currentColor</c> (tinted when drawn) and white (an edge drawn over it, as on the remote
/// cursor). Reads only what the shell's icons use: <c>&lt;path&gt;</c> (M L H V C S Q T A Z, either case),
/// <c>&lt;circle&gt;</c>, <c>&lt;rect&gt;</c> (with <c>rx</c>), and the attributes <c>fill</c>, <c>stroke</c>,
/// <c>stroke-width</c>, <c>stroke-dasharray</c> and <c>viewBox</c>; no transforms, groups or gradients. Made and
/// baked at load (never per frame): <see cref="UiFont"/> bakes it into its coverage atlas.</summary>
public sealed class UiVectorImage
{
    public readonly string Name;
    public readonly float Width, Height;
    public readonly List<Part> Parts = new();

    /// <summary>One element's outline: its polylines, whether it's filled and/or stroked, and in which layer.</summary>
    public sealed class Part
    {
        public readonly List<(Vector2[] points, bool closed)> Lines = new();
        public bool Fill, Stroke, White;
        /// <summary>The stroke width in the picture's units; <see cref="Scaled"/>: it follows the size rule.</summary>
        public float StrokeWidth;
        public bool Scaled;
        public float[] Dash;
    }

    /// <summary>True when something is in the white layer (drawn as a second sprite).</summary>
    public bool HasWhite => Parts.Exists(p => p.White);

    const float Tolerance = 0.1f;
    /// <summary>The stroke width the files are drawn at; such strokes follow the size rule (thicker when small).</summary>
    public const float BaseStroke = 1.8f;

    UiVectorImage(string name, float w, float h) { Name = name; Width = w; Height = h; }

    static readonly Regex Element = new(@"<(path|circle|rect|svg)\b([^>]*)>", RegexOptions.Compiled);
    static readonly Regex Attribute = new(@"([a-zA-Z\-:]+)\s*=\s*""([^""]*)""", RegexOptions.Compiled);

    public static UiVectorImage Parse(string name, string svg)
    {
        UiVectorImage img = null;
        string rootFill = "black", rootStroke = "none", rootWidth = "1", rootDash = null;
        foreach (Match m in Element.Matches(svg))
        {
            var a = new Dictionary<string, string>();
            foreach (Match at in Attribute.Matches(m.Groups[2].Value)) a[at.Groups[1].Value] = at.Groups[2].Value;
            string tag = m.Groups[1].Value;
            if (tag == "svg")
            {
                float w = 24, h = 24;
                if (a.TryGetValue("viewBox", out var vb))
                {
                    var n = Numbers(vb);
                    if (n.Count == 4) { w = n[2]; h = n[3]; }
                }
                else { if (a.TryGetValue("width", out var ws)) w = F(ws); if (a.TryGetValue("height", out var hs)) h = F(hs); }
                img = new UiVectorImage(name, w, h);
                rootFill = a.GetValueOrDefault("fill", rootFill);
                rootStroke = a.GetValueOrDefault("stroke", rootStroke);
                rootWidth = a.GetValueOrDefault("stroke-width", rootWidth);
                rootDash = a.GetValueOrDefault("stroke-dasharray", rootDash);
                continue;
            }
            if (img == null) throw new InvalidDataException(name + ": no <svg> before its shapes");
            string fill = a.GetValueOrDefault("fill", rootFill), stroke = a.GetValueOrDefault("stroke", rootStroke);
            string width = a.GetValueOrDefault("stroke-width", rootWidth), dash = a.GetValueOrDefault("stroke-dasharray", rootDash);
            var lines = new List<(Vector2[], bool)>();
            switch (tag)
            {
                case "path": PathLines(a.GetValueOrDefault("d", ""), lines); break;
                case "circle":
                    lines.Add((Ellipse(new(F(a.GetValueOrDefault("cx", "0")), F(a.GetValueOrDefault("cy", "0"))), F(a.GetValueOrDefault("r", "0"))), true));
                    break;
                case "rect":
                    lines.Add((RoundRect(F(a.GetValueOrDefault("x", "0")), F(a.GetValueOrDefault("y", "0")), F(a.GetValueOrDefault("width", "0")),
                                         F(a.GetValueOrDefault("height", "0")), F(a.GetValueOrDefault("rx", a.GetValueOrDefault("ry", "0")))), true));
                    break;
            }
            // a part per paint: the currentColor fill, then its stroke (white or currentColor)
            if (Painted(fill))
            {
                var p = new Part { Fill = true, White = IsWhite(fill) };
                p.Lines.AddRange(lines);
                img.Parts.Add(p);
            }
            if (Painted(stroke))
            {
                float sw = F(width);
                var p = new Part { Stroke = true, White = IsWhite(stroke), StrokeWidth = sw, Scaled = MathF.Abs(sw - BaseStroke) < 0.01f };
                if (dash != null && dash != "none") { var d = Numbers(dash); if (d.Count > 0 && d.Sum() > 0) p.Dash = d.ToArray(); }
                p.Lines.AddRange(lines);
                img.Parts.Add(p);
            }
        }
        if (img == null) throw new InvalidDataException(name + ": not an SVG");
        return img;
    }

    static bool Painted(string paint) => paint != null && paint != "none" && paint != "transparent";
    static bool IsWhite(string paint) => paint.Equals("#FFFFFF", StringComparison.OrdinalIgnoreCase) || paint.Equals("#FFF", StringComparison.OrdinalIgnoreCase)
                                          || paint.Equals("white", StringComparison.OrdinalIgnoreCase);

    static float F(string s) => float.Parse(s.Trim().TrimEnd('x', 'p'), NumberStyles.Float, CultureInfo.InvariantCulture);

    static readonly Regex Number = new(@"[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?", RegexOptions.Compiled);
    static List<float> Numbers(string s)
    {
        var l = new List<float>();
        foreach (Match m in Number.Matches(s)) l.Add(float.Parse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture));
        return l;
    }

    // ---- paths ----

    sealed class Reader
    {
        readonly string s; int i;
        public Reader(string d) { s = d; }
        void Skip() { while (i < s.Length && (char.IsWhiteSpace(s[i]) || s[i] == ',')) i++; }
        public bool AtNumber { get { Skip(); return i < s.Length && (char.IsDigit(s[i]) || s[i] is '-' or '+' or '.'); } }
        public char Command() { Skip(); return i < s.Length ? s[i++] : '\0'; }
        public float Num()
        {
            Skip();
            int start = i;
            if (i < s.Length && s[i] is '-' or '+') i++;
            bool dot = false;
            while (i < s.Length && (char.IsDigit(s[i]) || (s[i] == '.' && !dot))) { if (s[i] == '.') dot = true; i++; }
            if (i < s.Length && s[i] is 'e' or 'E') { i++; if (i < s.Length && s[i] is '-' or '+') i++; while (i < s.Length && char.IsDigit(s[i])) i++; }
            if (start == i) throw new InvalidDataException("bad path number at " + start + " in \"" + s + "\"");
            return float.Parse(s.AsSpan(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }
        /// <summary>An arc's flag: a single 0 or 1, which may run into the next number ("a2 2 0 011 1").</summary>
        public bool Flag() { Skip(); if (i >= s.Length || s[i] is not ('0' or '1')) throw new InvalidDataException("bad arc flag in \"" + s + "\""); return s[i++] == '1'; }
    }

    static void PathLines(string d, List<(Vector2[], bool)> lines)
    {
        var r = new Reader(d);
        var pts = new List<Vector2>();
        Vector2 cur = default, start = default, lastCtrl = default;
        char prev = ' ', cmd = ' ';
        void Flush(bool closed)
        {
            if (pts.Count > 1) lines.Add((pts.ToArray(), closed));
            pts.Clear();
        }
        while (true)
        {
            if (!r.AtNumber)
            {
                char c = r.Command();
                if (c == '\0') break;
                cmd = c;
                if (cmd is 'Z' or 'z')
                {
                    Flush(true);
                    cur = start;
                    prev = cmd;
                    continue;
                }
            }
            else if (cmd == ' ') throw new InvalidDataException("path starts with a number: \"" + d + "\"");
            bool rel = char.IsLower(cmd);
            Vector2 o = rel ? cur : Vector2.Zero;
            switch (char.ToUpperInvariant(cmd))
            {
                case 'M':
                    Flush(false);
                    cur = start = o + new Vector2(r.Num(), r.Num());
                    pts.Add(cur);
                    cmd = rel ? 'l' : 'L';   // more pairs after a move are lines
                    prev = 'M';
                    continue;
                case 'L': Line(o + new Vector2(r.Num(), r.Num())); break;
                case 'H': Line(new Vector2((rel ? cur.X : 0) + r.Num(), cur.Y)); break;
                case 'V': Line(new Vector2(cur.X, (rel ? cur.Y : 0) + r.Num())); break;
                case 'C':
                {
                    var c1 = o + new Vector2(r.Num(), r.Num()); var c2 = o + new Vector2(r.Num(), r.Num()); var e = o + new Vector2(r.Num(), r.Num());
                    Cubic(cur, c1, c2, e); lastCtrl = c2; cur = e; break;
                }
                case 'S':
                {
                    var c1 = char.ToUpperInvariant(prev) is 'C' or 'S' ? 2 * cur - lastCtrl : cur;
                    var c2 = o + new Vector2(r.Num(), r.Num()); var e = o + new Vector2(r.Num(), r.Num());
                    Cubic(cur, c1, c2, e); lastCtrl = c2; cur = e; break;
                }
                case 'Q':
                {
                    var q = o + new Vector2(r.Num(), r.Num()); var e = o + new Vector2(r.Num(), r.Num());
                    Cubic(cur, cur + 2f / 3 * (q - cur), e + 2f / 3 * (q - e), e); lastCtrl = q; cur = e; break;
                }
                case 'T':
                {
                    var q = char.ToUpperInvariant(prev) is 'Q' or 'T' ? 2 * cur - lastCtrl : cur;
                    var e = o + new Vector2(r.Num(), r.Num());
                    Cubic(cur, cur + 2f / 3 * (q - cur), e + 2f / 3 * (q - e), e); lastCtrl = q; cur = e; break;
                }
                case 'A':
                {
                    float rx = r.Num(), ry = r.Num(), rot = r.Num();
                    bool large = r.Flag(), sweep = r.Flag();
                    var e = o + new Vector2(r.Num(), r.Num());
                    Arc(cur, rx, ry, rot, large, sweep, e, pts);
                    cur = e; break;
                }
                default: throw new InvalidDataException($"path command '{cmd}' isn't read: \"{d}\"");
            }
            prev = cmd;
        }
        Flush(false);

        void Line(Vector2 e) { if (pts.Count == 0) pts.Add(cur); pts.Add(e); cur = e; }
        void Cubic(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3)
        {
            if (pts.Count == 0) pts.Add(p0);
            float len = Vector2.Distance(p0, p1) + Vector2.Distance(p1, p2) + Vector2.Distance(p2, p3);
            int n = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(len / Tolerance) * 0.8f), 2, 64);
            for (int k = 1; k <= n; k++)
            {
                float t = k / (float)n, u = 1 - t;
                pts.Add(u * u * u * p0 + 3 * u * u * t * p1 + 3 * u * t * t * p2 + t * t * t * p3);
            }
        }
    }

    /// <summary>An SVG elliptical arc (endpoint form, as in the SVG spec's implementation notes) as points after
    /// <paramref name="from"/>.</summary>
    static void Arc(Vector2 from, float rx, float ry, float rotDeg, bool large, bool sweep, Vector2 to, List<Vector2> pts)
    {
        if (pts.Count == 0) pts.Add(from);
        rx = MathF.Abs(rx); ry = MathF.Abs(ry);
        if (rx < 1e-5f || ry < 1e-5f || Vector2.DistanceSquared(from, to) < 1e-10f) { pts.Add(to); return; }
        float phi = rotDeg * MathF.PI / 180, cos = MathF.Cos(phi), sin = MathF.Sin(phi);
        var h = (from - to) / 2;
        float x1 = cos * h.X + sin * h.Y, y1 = -sin * h.X + cos * h.Y;
        float lambda = x1 * x1 / (rx * rx) + y1 * y1 / (ry * ry);
        if (lambda > 1) { float s = MathF.Sqrt(lambda); rx *= s; ry *= s; }
        float num = rx * rx * ry * ry - rx * rx * y1 * y1 - ry * ry * x1 * x1, den = rx * rx * y1 * y1 + ry * ry * x1 * x1;
        float k = MathF.Sqrt(MathF.Max(0, num / den)) * (large == sweep ? -1 : 1);
        float cx1 = k * rx * y1 / ry, cy1 = -k * ry * x1 / rx;
        var mid = (from + to) / 2;
        var c = new Vector2(cos * cx1 - sin * cy1 + mid.X, sin * cx1 + cos * cy1 + mid.Y);
        float a0 = MathF.Atan2((y1 - cy1) / ry, (x1 - cx1) / rx), a1 = MathF.Atan2((-y1 - cy1) / ry, (-x1 - cx1) / rx);
        float da = a1 - a0;
        if (sweep && da < 0) da += 2 * MathF.PI;
        if (!sweep && da > 0) da -= 2 * MathF.PI;
        int n = Math.Clamp((int)MathF.Ceiling(MathF.Abs(da) / ArcStep(MathF.Max(rx, ry))), 2, 128);
        for (int i = 1; i < n; i++)
        {
            float t = a0 + da * i / n;
            float ex = rx * MathF.Cos(t), ey = ry * MathF.Sin(t);
            pts.Add(new Vector2(cos * ex - sin * ey + c.X, sin * ex + cos * ey + c.Y));
        }
        pts.Add(to);
    }

    /// <summary>The angle step whose chord strays at most <see cref="Tolerance"/> from a circle of radius r.</summary>
    static float ArcStep(float r) => r <= Tolerance ? MathF.PI / 2 : 2 * MathF.Acos(1 - Tolerance / r);

    static Vector2[] Ellipse(Vector2 c, float r)
    {
        int n = Math.Clamp((int)MathF.Ceiling(2 * MathF.PI / ArcStep(r)), 8, 128);
        var p = new Vector2[n];
        for (int i = 0; i < n; i++) { float t = 2 * MathF.PI * i / n; p[i] = c + r * new Vector2(MathF.Cos(t), MathF.Sin(t)); }
        return p;
    }

    static Vector2[] RoundRect(float x, float y, float w, float h, float rx)
    {
        rx = MathF.Min(rx, MathF.Min(w, h) / 2);
        if (rx <= 0) return new[] { new Vector2(x, y), new(x + w, y), new(x + w, y + h), new(x, y + h) };
        var p = new List<Vector2>();
        int n = Math.Max(2, (int)MathF.Ceiling(MathF.PI / 2 / ArcStep(rx)));
        void Corner(float cx, float cy, float a0)
        {
            for (int i = 0; i <= n; i++) { float t = a0 + MathF.PI / 2 * i / n; p.Add(new(cx + rx * MathF.Cos(t), cy + rx * MathF.Sin(t))); }
        }
        Corner(x + w - rx, y + rx, -MathF.PI / 2);
        Corner(x + w - rx, y + h - rx, 0);
        Corner(x + rx, y + h - rx, MathF.PI / 2);
        Corner(x + rx, y + rx, MathF.PI);
        return p.ToArray();
    }

    // ---- baking ----

    const int Samples = 4;   // per pixel side: 16 coverage samples a pixel

    /// <summary>Bakes a layer (white or not) at <paramref name="px"/> pixels square into 8-bit coverage (rows top to
    /// bottom); <paramref name="strokeScale"/> multiplies the strokes that follow the size rule. The picture keeps its
    /// shape and is centred. Null when the layer is empty.</summary>
    public byte[] Bake(int px, bool white, float strokeScale)
    {
        if (!Parts.Exists(p => p.White == white)) return null;
        int g = px * Samples;
        var hit = new bool[g * g];
        float k = px * Samples / MathF.Max(Width, Height);          // picture units → samples
        var off = new Vector2((g - Width * k) / 2, (g - Height * k) / 2);
        foreach (var p in Parts)
        {
            if (p.White != white) continue;
            if (p.Fill) FillNonZero(p, hit, g, k, off);
            if (p.Stroke)
            {
                float hw = p.StrokeWidth * (p.Scaled ? strokeScale : 1) * k / 2;
                foreach (var (pts, closed) in p.Lines)
                    foreach (var (a, b) in Segments(pts, closed, p.Dash))
                        StrokeSegment(a * k + off, b * k + off, hw, hit, g);
            }
        }
        var cov = new byte[px * px];
        for (int y = 0; y < px; y++)
            for (int x = 0; x < px; x++)
            {
                int n = 0;
                for (int sy = 0; sy < Samples; sy++)
                    for (int sx = 0; sx < Samples; sx++)
                        if (hit[(y * Samples + sy) * g + x * Samples + sx]) n++;
                cov[y * px + x] = (byte)((n * 255 + Samples * Samples / 2) / (Samples * Samples));
            }
        return cov;
    }

    /// <summary>A polyline's segments, cut into dashes when it has a dash pattern (the pattern runs on across corners).</summary>
    static IEnumerable<(Vector2, Vector2)> Segments(Vector2[] pts, bool closed, float[] dash)
    {
        int n = closed ? pts.Length : pts.Length - 1;
        if (dash == null)
        {
            for (int i = 0; i < n; i++) yield return (pts[i], pts[(i + 1) % pts.Length]);
            // a lone point (a dot) still gets its round cap
            if (pts.Length == 1) yield return (pts[0], pts[0]);
            yield break;
        }
        int di = 0; float left = dash[0]; bool on = true;
        for (int i = 0; i < n; i++)
        {
            Vector2 a = pts[i], b = pts[(i + 1) % pts.Length];
            float len = Vector2.Distance(a, b), at = 0;
            while (len - at > 1e-5f)
            {
                float step = MathF.Min(left, len - at);
                var p0 = Vector2.Lerp(a, b, at / len); var p1 = Vector2.Lerp(a, b, (at + step) / len);
                if (on) yield return (p0, p1);
                at += step; left -= step;
                if (left <= 1e-5f) { di = (di + 1) % dash.Length; left = dash[di]; on = !on; }
            }
        }
    }

    static void StrokeSegment(Vector2 a, Vector2 b, float hw, bool[] hit, int g)
    {
        int x0 = Math.Max(0, (int)MathF.Floor(MathF.Min(a.X, b.X) - hw)), x1 = Math.Min(g - 1, (int)MathF.Ceiling(MathF.Max(a.X, b.X) + hw));
        int y0 = Math.Max(0, (int)MathF.Floor(MathF.Min(a.Y, b.Y) - hw)), y1 = Math.Min(g - 1, (int)MathF.Ceiling(MathF.Max(a.Y, b.Y) + hw));
        var d = b - a;
        float dd = Vector2.Dot(d, d), hw2 = hw * hw;
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                var p = new Vector2(x + 0.5f, y + 0.5f) - a;
                float t = dd > 0 ? Math.Clamp(Vector2.Dot(p, d) / dd, 0, 1) : 0;
                if ((p - t * d).LengthSquared() <= hw2) hit[y * g + x] = true;
            }
    }

    static void FillNonZero(Part p, bool[] hit, int g, float k, Vector2 off)
    {
        var xs = new List<(float x, int dir)>();
        for (int y = 0; y < g; y++)
        {
            float sy = y + 0.5f;
            xs.Clear();
            foreach (var (pts, _) in p.Lines)   // fills always close
                for (int i = 0; i < pts.Length; i++)
                {
                    var a = pts[i] * k + off; var b = pts[(i + 1) % pts.Length] * k + off;
                    if ((a.Y <= sy) == (b.Y <= sy)) continue;
                    float t = (sy - a.Y) / (b.Y - a.Y);
                    xs.Add((a.X + t * (b.X - a.X), b.Y > a.Y ? 1 : -1));
                }
            if (xs.Count == 0) continue;
            xs.Sort((u, v) => u.x.CompareTo(v.x));
            int wind = 0;
            for (int i = 0; i + 1 < xs.Count; i++)
            {
                wind += xs[i].dir;
                if (wind == 0) continue;
                int from = Math.Max(0, (int)MathF.Ceiling(xs[i].x - 0.5f)), to = Math.Min(g - 1, (int)MathF.Floor(xs[i + 1].x - 0.5f));
                for (int x = from; x <= to; x++) hit[y * g + x] = true;
            }
        }
    }
}

/// <summary>Vector pictures for <see cref="UiFont"/> to bake beside its glyphs, at each of <see cref="Points"/> (sizes
/// in points, times the UI scale in pixels). <see cref="StrokeScale"/> says how much thicker the size-rule strokes are
/// at a size (small icons need thicker strokes to stay crisp).</summary>
public sealed class UiSpriteSet
{
    public readonly UiVectorImage[] Images;
    public readonly float[] Points;
    public readonly Func<float, float> StrokeScale;

    public UiSpriteSet(UiVectorImage[] images, float[] points, Func<float, float> strokeScale = null)
    {
        Images = images; Points = points; StrokeScale = strokeScale ?? (_ => 1);
    }
}
