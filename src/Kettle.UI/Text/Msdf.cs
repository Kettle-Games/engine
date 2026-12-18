using System;
using System.Runtime.CompilerServices;
using StbTrueTypeSharp;

namespace Kettle.UI
{
    /// <summary>Multi-channel signed distance fields of glyph outlines (MTSDF: three pseudo-distance channels whose
    /// median keeps corners sharp, plus the true distance in alpha for soft effects), written for Kettle from the
    /// method in V. Chlumský's thesis "Shape Decomposition for Multi-channel Distance Fields" (2015): edges are split
    /// at corners and coloured so that the two edges meeting at a corner share exactly one channel; each channel
    /// stores the signed pseudo-distance to its nearest edge of that channel (the edge extended along its end
    /// tangents); the renderer takes the median of the three.
    /// Kettle's own parts: the sign of the true distance comes from a scanline fill (non-zero winding), edges inside
    /// the fill of overlapping contours are dropped, the colour channels are clamped to a short range with the fill's
    /// sign when no edge of that channel is near, and clashes are corrected by comparing the bilinearly interpolated
    /// median with the interpolated true distance where the latter's sign is certain (far enough from the edge that
    /// interpolation can't flip it); texels involved in a clash fall back to the true distance.
    /// One instance per atlas; scratch buffers grow and are reused (no allocation per glyph once warm).</summary>
    internal sealed unsafe class MsdfGenerator
    {
        /// <summary>Colour channel range in texels (each side of the edge): enough for anti-aliasing down to ~6 px text.</summary>
        public const float RangeRgb = 4f;
        /// <summary>True-distance (alpha) range in texels: outlines, soft shadows and glows read this.</summary>
        public const float RangeTrue = 8f;
        /// <summary>Corner angle threshold (radians), as suggested in the thesis: a turn sharper than this is a corner.</summary>
        public const double CornerAngle = 3.0;

        const byte Red = 1, Green = 2, Blue = 4, Cyan = Green | Blue, Magenta = Red | Blue, Yellow = Red | Green, White = 7;

        struct Edge
        {
            public double X0, Y0, X1, Y1, X2, Y2;   // start, control (quadratic only), end; texel space, y down
            public bool Quad;
            public byte Color;
            public bool Dropped;                    // not on the filled shape's boundary (overlapping contours)
            // bounding box (quadratic: of the control polygon, a superset of the curve)
            public double MinX, MinY, MaxX, MaxY;
            // precomputed
            public double Dx, Dy, InvLen2, Len;     // line: end - start
            public double Abx, Aby, Brx, Bry;       // quadratic: P1 - P0, P2 - 2 P1 + P0
            public double C3, C2a, C2b;             // quadratic: br.br, 3 ab.br, 2 ab.ab
        }

        Edge[] edges = new Edge[256];
        int edgeCount;
        int[] contourStart = new int[64];
        int contourCount;
        // per-texel scratch
        float[] r = Array.Empty<float>(), g = Array.Empty<float>(), b = Array.Empty<float>(), a = Array.Empty<float>();
        byte[] flags = Array.Empty<byte>();
        double[] crossX = new double[256];
        int[] crossW = new int[256], crossE = new int[256];
        int[] rowCross = new int[128];
        int rowCount;
        byte[] edgeHits = new byte[256];
        int[] active = new int[256], live = new int[256];
        double orient;   // +1: inside is where cross(tangent, p - edge) > 0

        /// <summary>Texels changed by clash correction (since construction).</summary>
        public long CorrectedTexels;

        /// <summary>Generates a glyph's field into <paramref name="dst"/> (RGBA8, row stride in bytes), cell w × h texels.
        /// The cell's texel (0,0) top-left corner is at (ox, oy) base pixels from the pen (y down). False if the glyph
        /// has no outline.</summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public bool Generate(UiFont font, int glyph, float scale, int ox, int oy, int w, int h, byte* dst, int stride)
        {
            if (!LoadShape(font, glyph, scale, ox, oy)) return false;
            ColourEdges();
            int n = w * h;
            if (r.Length < n) { r = new float[n * 2]; g = new float[n * 2]; b = new float[n * 2]; a = new float[n * 2]; flags = new byte[n * 2]; }
            FillRows(h);
            Compute(w, h);
            Correct(w, h);

            // encode: 0.5 = the edge, inside higher
            const float kRgb = 127.5f / RangeRgb, kA = 127.5f / RangeTrue;
            for (int y = 0; y < h; y++)
            {
                byte* row = dst + y * stride;
                int i = y * w;
                for (int x = 0; x < w; x++, i++)
                {
                    row[x * 4 + 0] = Encode(r[i] * kRgb);
                    row[x * 4 + 1] = Encode(g[i] * kRgb);
                    row[x * 4 + 2] = Encode(b[i] * kRgb);
                    row[x * 4 + 3] = Encode(a[i] * kA);
                }
            }
            return true;
        }

        static byte Encode(float v)
        {
            v = 127.5f + v;
            return v <= 0 ? (byte)0 : v >= 255 ? (byte)255 : (byte)(v + 0.5f);
        }

        // ------------------------------------------------------------------ shape

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        bool LoadShape(UiFont font, int glyph, float scale, int ox, int oy)
        {
            edgeCount = 0; contourCount = 0;
            StbTrueType.stbtt_vertex* v;
            int nv = StbTrueType.stbtt_GetGlyphShape(font.Info, glyph, &v);
            if (nv <= 0 || v == null) { if (v != null) StbTrueType.stbtt_FreeShape(font.Info, v); return false; }
            double sx = 0, sy = 0, cx = 0, cy = 0;
            bool open = false;
            for (int i = 0; i < nv; i++)
            {
                double x = v[i].x * scale - ox, y = -v[i].y * scale - oy;
                switch (v[i].type)
                {
                    case StbTrueType.STBTT_vmove:
                        if (open) CloseContour(cx, cy, sx, sy);
                        StartContour();
                        sx = cx = x; sy = cy = y; open = true;
                        break;
                    case StbTrueType.STBTT_vline:
                        AddLine(cx, cy, x, y); cx = x; cy = y;
                        break;
                    case StbTrueType.STBTT_vcurve:
                        AddQuad(cx, cy, v[i].cx * scale - ox, -v[i].cy * scale - oy, x, y); cx = x; cy = y;
                        break;
                    case StbTrueType.STBTT_vcubic:
                        AddCubic(cx, cy, v[i].cx * scale - ox, -v[i].cy * scale - oy, v[i].cx1 * scale - ox, -v[i].cy1 * scale - oy, x, y, 2);
                        cx = x; cy = y;
                        break;
                }
            }
            if (open) CloseContour(cx, cy, sx, sy);
            StbTrueType.stbtt_FreeShape(font.Info, v);
            EnsureContours(contourCount + 1);
            contourStart[contourCount] = edgeCount;
            // drop empty contours
            int k = 0;
            for (int c = 0; c < contourCount; c++)
                if (contourStart[c + 1] > contourStart[c]) contourStart[k++] = contourStart[c];
            contourCount = k;
            contourStart[contourCount] = edgeCount;
            if (edgeCount == 0) return false;
            // orientation: by the signed area of all contours (outer contours dominate)
            double area = 0;
            for (int e = 0; e < edgeCount; e++)
            {
                ref var ed = ref edges[e];
                area += ed.X0 * ed.Y2 - ed.X2 * ed.Y0;
                if (ed.Quad)   // the curve adds 2/3 of its control triangle
                    area += 2.0 / 3.0 * ((ed.X1 - ed.X0) * (ed.Y2 - ed.Y0) - (ed.X2 - ed.X0) * (ed.Y1 - ed.Y0));
            }
            orient = area >= 0 ? 1 : -1;
            for (int e = 0; e < edgeCount; e++) Prepare(ref edges[e]);
            return true;
        }

        void StartContour()
        {
            EnsureContours(contourCount + 2);
            contourStart[contourCount++] = edgeCount;
        }

        void EnsureContours(int n)
        {
            if (contourStart.Length < n) Array.Resize(ref contourStart, n * 2);
        }

        void CloseContour(double cx, double cy, double sx, double sy)
        {
            if (Math.Abs(cx - sx) > 1e-9 || Math.Abs(cy - sy) > 1e-9) AddLine(cx, cy, sx, sy);
        }

        ref Edge NewEdge()
        {
            if (edgeCount == edges.Length) Array.Resize(ref edges, edges.Length * 2);
            ref var e = ref edges[edgeCount++];
            e = default;
            return ref e;
        }

        void AddLine(double x0, double y0, double x1, double y1)
        {
            if (Math.Abs(x1 - x0) < 1e-9 && Math.Abs(y1 - y0) < 1e-9) return;
            ref var e = ref NewEdge();
            e.X0 = x0; e.Y0 = y0; e.X2 = x1; e.Y2 = y1; e.X1 = (x0 + x1) * 0.5; e.Y1 = (y0 + y1) * 0.5;
        }

        void AddQuad(double x0, double y0, double x1, double y1, double x2, double y2)
        {
            // (nearly) straight: a line (keeps the distance solver well conditioned)
            double ex = x2 - x0, ey = y2 - y0;
            double cross = (x1 - x0) * ey - (y1 - y0) * ex;
            double len2 = ex * ex + ey * ey;
            if (Math.Abs(cross) <= 1e-6 * Math.Max(len2, 1e-12))
            {
                double t = len2 > 0 ? ((x1 - x0) * ex + (y1 - y0) * ey) / len2 : 0.5;
                if (t >= 0 && t <= 1) { AddLine(x0, y0, x2, y2); return; }
                // the control point lies past an end: a folded line, keep the curve
            }
            if (len2 < 1e-18 && Math.Abs(x1 - x0) < 1e-9 && Math.Abs(y1 - y0) < 1e-9) return;
            ref var e = ref NewEdge();
            e.X0 = x0; e.Y0 = y0; e.X1 = x1; e.Y1 = y1; e.X2 = x2; e.Y2 = y2; e.Quad = true;
        }

        // cubic (CFF outlines): split in halves `depth` times, each part approximated by a quadratic
        void AddCubic(double x0, double y0, double x1, double y1, double x2, double y2, double x3, double y3, int depth)
        {
            if (depth == 0)
            {
                AddQuad(x0, y0, (3 * (x1 + x2) - x0 - x3) * 0.25, (3 * (y1 + y2) - y0 - y3) * 0.25, x3, y3);
                return;
            }
            double ax = (x0 + x1) * 0.5, ay = (y0 + y1) * 0.5, bx = (x1 + x2) * 0.5, by = (y1 + y2) * 0.5, cx = (x2 + x3) * 0.5, cy = (y2 + y3) * 0.5;
            double dx = (ax + bx) * 0.5, dy = (ay + by) * 0.5, ex = (bx + cx) * 0.5, ey = (by + cy) * 0.5;
            double mx = (dx + ex) * 0.5, my = (dy + ey) * 0.5;
            AddCubic(x0, y0, ax, ay, dx, dy, mx, my, depth - 1);
            AddCubic(mx, my, ex, ey, cx, cy, x3, y3, depth - 1);
        }

        static void Prepare(ref Edge e)
        {
            e.Dx = e.X2 - e.X0; e.Dy = e.Y2 - e.Y0;
            double l2 = e.Dx * e.Dx + e.Dy * e.Dy;
            e.Len = Math.Sqrt(l2);
            e.InvLen2 = l2 > 0 ? 1 / l2 : 0;
            e.MinX = Math.Min(e.X0, e.X2); e.MaxX = Math.Max(e.X0, e.X2);
            e.MinY = Math.Min(e.Y0, e.Y2); e.MaxY = Math.Max(e.Y0, e.Y2);
            if (e.Quad)
            {
                e.Abx = e.X1 - e.X0; e.Aby = e.Y1 - e.Y0;
                e.Brx = e.X2 - 2 * e.X1 + e.X0; e.Bry = e.Y2 - 2 * e.Y1 + e.Y0;
                e.C3 = e.Brx * e.Brx + e.Bry * e.Bry;
                e.C2a = 3 * (e.Abx * e.Brx + e.Aby * e.Bry);
                e.C2b = 2 * (e.Abx * e.Abx + e.Aby * e.Aby);
                e.MinX = Math.Min(e.MinX, e.X1); e.MaxX = Math.Max(e.MaxX, e.X1);
                e.MinY = Math.Min(e.MinY, e.Y1); e.MaxY = Math.Max(e.MaxY, e.Y1);
            }
        }

        // tangent directions at the start and end (not normalised)
        static void StartDir(in Edge e, out double x, out double y)
        {
            if (e.Quad) { x = e.X1 - e.X0; y = e.Y1 - e.Y0; if (x * x + y * y > 1e-18) return; }
            x = e.X2 - e.X0; y = e.Y2 - e.Y0;
        }

        static void EndDir(in Edge e, out double x, out double y)
        {
            if (e.Quad) { x = e.X2 - e.X1; y = e.Y2 - e.Y1; if (x * x + y * y > 1e-18) return; }
            x = e.X2 - e.X0; y = e.Y2 - e.Y0;
        }

        // ------------------------------------------------------------------ edge colouring

        // Simple colouring: corners where the direction turns by more than the threshold; edges between corners share a
        // colour, colours alternate at corners (two of cyan / magenta / yellow, which share one channel); a contour with
        // no corner is white (all channels: a plain distance field is exact for it); one corner (a teardrop) splits the
        // contour into three runs so the corner still sits between two different colours.
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void ColourEdges()
        {
            double crossThreshold = Math.Sin(CornerAngle);
            for (int c = 0; c < contourCount; c++)
            {
                int s = contourStart[c], n = contourStart[c + 1] - s;
                int corners = 0, firstCorner = -1;
                for (int i = 0; i < n; i++)
                    if (IsCorner(s, n, i, crossThreshold)) { if (corners == 0) firstCorner = i; corners++; }
                if (corners == 0)
                {
                    for (int i = 0; i < n; i++) edges[s + i].Color = White;
                }
                else if (corners == 1)
                {
                    if (n < 3)
                    {
                        SplitContourInThree(c);
                        s = contourStart[c]; n = contourStart[c + 1] - s;
                        firstCorner = 0;
                        for (int i = 0; i < n; i++) if (IsCorner(s, n, i, crossThreshold)) { firstCorner = i; break; }
                    }
                    for (int k = 0; k < n; k++)
                    {
                        int part = Math.Min(2, k * 3 / n);
                        edges[s + (firstCorner + k) % n].Color = part == 0 ? Magenta : part == 1 ? White : Yellow;
                    }
                }
                else
                {
                    byte first = Cyan, cur = Cyan;
                    int spline = 0;
                    for (int k = 0; k < n; k++)
                    {
                        int i = (firstCorner + k) % n;
                        if (k > 0 && IsCorner(s, n, i, crossThreshold))
                        {
                            spline++;
                            bool last = spline == corners - 1;
                            cur = Switch(cur, last ? first : (byte)0);
                        }
                        edges[s + i].Color = cur;
                    }
                }
            }
        }

        static byte Switch(byte from, byte banned)
        {
            if (Cyan != from && Cyan != banned) return Cyan;
            if (Magenta != from && Magenta != banned) return Magenta;
            return Yellow;
        }

        bool IsCorner(int s, int n, int i, double crossThreshold)
        {
            ref var prev = ref edges[s + (i + n - 1) % n];
            ref var cur = ref edges[s + i];
            EndDir(prev, out double ax, out double ay);
            StartDir(cur, out double bx, out double by);
            double la = Math.Sqrt(ax * ax + ay * ay), lb = Math.Sqrt(bx * bx + by * by);
            if (la <= 0 || lb <= 0) return false;
            ax /= la; ay /= la; bx /= lb; by /= lb;
            double dot = ax * bx + ay * by, cross = ax * by - ay * bx;
            return dot <= 0 || Math.Abs(cross) > crossThreshold;
        }

        // one-corner contours with fewer than three edges: split every edge in three
        void SplitContourInThree(int c)
        {
            int s = contourStart[c], n = contourStart[c + 1] - s;
            int add = n * 2;
            while (edgeCount + add > edges.Length) Array.Resize(ref edges, edges.Length * 2);
            // shift later contours up
            Array.Copy(edges, s + n, edges, s + n + add, edgeCount - (s + n));
            for (int k = c + 1; k <= contourCount; k++) contourStart[k] += add;
            edgeCount += add;
            // fill from the back so the originals aren't overwritten before they're split
            for (int i = n - 1; i >= 0; i--)
            {
                var e = edges[s + i];
                for (int part = 0; part < 3; part++)
                {
                    ref var d = ref edges[s + i * 3 + part];
                    d = SubEdge(e, part / 3.0, (part + 1) / 3.0);
                    Prepare(ref d);
                }
            }
        }

        static Edge SubEdge(in Edge e, double t0, double t1)
        {
            var d = default(Edge);
            d.Quad = e.Quad;
            Point(e, t0, out d.X0, out d.Y0);
            Point(e, t1, out d.X2, out d.Y2);
            if (e.Quad)
            {
                // control = B(t0) + (t1 - t0) * B'(t0) / 2
                double abx = e.X1 - e.X0, aby = e.Y1 - e.Y0, brx = e.X2 - 2 * e.X1 + e.X0, bry = e.Y2 - 2 * e.Y1 + e.Y0;
                d.X1 = d.X0 + (t1 - t0) * (abx + t0 * brx);
                d.Y1 = d.Y0 + (t1 - t0) * (aby + t0 * bry);
            }
            else { d.X1 = (d.X0 + d.X2) * 0.5; d.Y1 = (d.Y0 + d.Y2) * 0.5; }
            return d;
        }

        static void Point(in Edge e, double t, out double x, out double y)
        {
            if (!e.Quad) { x = e.X0 + (e.X2 - e.X0) * t; y = e.Y0 + (e.Y2 - e.Y0) * t; return; }
            double u = 1 - t;
            x = u * u * e.X0 + 2 * u * t * e.X1 + t * t * e.X2;
            y = u * u * e.Y0 + 2 * u * t * e.Y1 + t * t * e.Y2;
        }

        // ------------------------------------------------------------------ fill (non-zero winding)

        // Crossings of the horizontal line y with edge e (split into y-monotonic pieces; half-open in y so shared
        // vertices count once). Appends x and direction (+1 down, -1 up).
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        int Crossings(in Edge e, double y, int count)
        {
            if (y < e.MinY || y >= e.MaxY) return count;
            if (!e.Quad)
            {
                if (e.Y0 == e.Y2) return count;
                double lo = Math.Min(e.Y0, e.Y2), hi = Math.Max(e.Y0, e.Y2);
                if (y < lo || y >= hi) return count;
                double t = (y - e.Y0) / (e.Y2 - e.Y0);
                return AddCrossing(count, e.X0 + (e.X2 - e.X0) * t, e.Y2 > e.Y0 ? 1 : -1);
            }
            double qa = e.Y0 - 2 * e.Y1 + e.Y2, qb = 2 * (e.Y1 - e.Y0);
            double tExt = qa != 0 ? -qb / (2 * qa) : -1;
            if (tExt > 0 && tExt < 1)
            {
                Point(e, tExt, out _, out double yExt);
                count = PieceCrossing(e, y, 0, tExt, e.Y0, yExt, qa, qb, count);
                return PieceCrossing(e, y, tExt, 1, yExt, e.Y2, qa, qb, count);
            }
            return PieceCrossing(e, y, 0, 1, e.Y0, e.Y2, qa, qb, count);
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        int PieceCrossing(in Edge e, double y, double ta, double tb, double ya, double yb, double qa, double qb, int count)
        {
            if (ya == yb) return count;
            double lo = Math.Min(ya, yb), hi = Math.Max(ya, yb);
            if (y < lo || y >= hi) return count;
            double qc = e.Y0 - y, t;
            if (Math.Abs(qa) < 1e-12) t = -qc / qb;
            else
            {
                double disc = Math.Max(0, qb * qb - 4 * qa * qc), sq = Math.Sqrt(disc);
                double t1 = (-qb + sq) / (2 * qa), t2 = (-qb - sq) / (2 * qa);
                double m = (ta + tb) * 0.5, h = (tb - ta) * 0.5 + 1e-9;
                t = Math.Abs(t1 - m) <= h ? t1 : t2;
            }
            t = Math.Clamp(t, ta, tb);
            Point(e, t, out double x, out _);
            return AddCrossing(count, x, yb > ya ? 1 : -1);
        }

        int AddCrossing(int count, double x, int w)
        {
            if (count == crossX.Length) { Array.Resize(ref crossX, count * 2); Array.Resize(ref crossW, count * 2); Array.Resize(ref crossE, count * 2); }
            crossX[count] = x; crossW[count] = w;
            return count + 1;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        int Winding(double x, double y)
        {
            int n = rowCross[rowCount];   // scratch past the stored rows
            int start = n;
            for (int e = 0; e < edgeCount; e++) n = Crossings(edges[e], y, n);
            int w = 0;
            for (int i = start; i < n; i++) if (crossX[i] > x) w += crossW[i];
            return w;
        }

        // The fill crossings of every texel row (sorted by x, stored for Compute), and from them the edges inside the
        // fill of overlapping contours: an edge whose crossings all have fill on both sides isn't part of the outline.
        // Edges no row crosses are tested at their midpoint.
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void FillRows(int h)
        {
            if (rowCross.Length < h + 1) rowCross = new int[(h + 1) * 2];
            if (edgeHits.Length < edgeCount) edgeHits = new byte[edgeCount * 2];
            bool overlaps = contourCount > 1;
            if (overlaps) new Span<byte>(edgeHits, 0, edgeCount).Clear();
            int n = 0;
            rowCount = h;
            for (int y = 0; y < h; y++)
            {
                double py = y + 0.5;
                int start = n;
                rowCross[y] = start;
                for (int e = 0; e < edgeCount; e++)
                {
                    int before = n;
                    n = Crossings(edges[e], py, n);
                    for (int k = before; k < n; k++) crossE[k] = e;
                }
                for (int i = start + 1; i < n; i++)
                {
                    double cx = crossX[i]; int cw = crossW[i], ce = crossE[i]; int j = i - 1;
                    while (j >= start && crossX[j] > cx) { crossX[j + 1] = crossX[j]; crossW[j + 1] = crossW[j]; crossE[j + 1] = crossE[j]; j--; }
                    crossX[j + 1] = cx; crossW[j + 1] = cw; crossE[j + 1] = ce;
                }
                if (overlaps)
                {
                    int wind = 0;
                    for (int i = start; i < n; i++)
                    {
                        int after = wind + crossW[i];
                        edgeHits[crossE[i]] |= (byte)((wind == 0) != (after == 0) ? 1 : 2);   // 1: on the boundary, 2: inside
                        wind = after;
                    }
                }
            }
            rowCross[h] = n;
            if (!overlaps) return;
            for (int i = 0; i < edgeCount; i++)
            {
                ref var e = ref edges[i];
                if (edgeHits[i] == 2) { e.Dropped = true; continue; }
                if (edgeHits[i] != 0) continue;
                Point(e, 0.5, out double mx, out double my);
                double tx, ty;
                if (e.Quad) { tx = e.Abx + 0.5 * e.Brx; ty = e.Aby + 0.5 * e.Bry; } else { tx = e.Dx; ty = e.Dy; }
                double l = Math.Sqrt(tx * tx + ty * ty);
                if (l <= 0) continue;
                const double eps = 0.02;
                double nx = -ty / l * eps, ny = tx / l * eps;
                bool left = Winding(mx + nx, my + ny) != 0, right = Winding(mx - nx, my - ny) != 0;
                e.Dropped = left == right;
            }
        }

        // ------------------------------------------------------------------ distances

        struct Best
        {
            public double Dist, Ortho, Signed, T;
            public int Edge;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void Compute(int w, int h)
        {
            if (active.Length < edgeCount) { active = new int[edgeCount * 2]; live = new int[edgeCount * 2]; }
            int hintTrue = -1, hintR = -1, hintG = -1, hintB = -1;
            int rowHint = -1;
            for (int y = 0; y < h; y++)
            {
                double py = y + 0.5;
                // edges within range of this row, by their left end
                int na = 0;
                for (int e = 0; e < edgeCount; e++)
                {
                    ref var ed = ref edges[e];
                    if (ed.Dropped || py < ed.MinY - RangeTrue || py > ed.MaxY + RangeTrue) continue;
                    int j = na++;
                    while (j > 0 && edges[active[j - 1]].MinX > ed.MinX) { active[j] = active[j - 1]; j--; }
                    active[j] = e;
                }
                int next = 0, nl = 0;
                int ci = rowCross[y], cend = rowCross[y + 1], winding = 0;
                hintTrue = rowHint;
                for (int x = 0; x < w; x++)
                {
                    double px = x + 0.5;
                    while (ci < cend && crossX[ci] <= px) winding += crossW[ci++];
                    bool inside = winding != 0;
                    // edges whose range box reaches this texel
                    while (next < na && edges[active[next]].MinX - RangeTrue <= px) live[nl++] = active[next++];

                    Best br = default, bg = default, bb = default;
                    br.Dist = bg.Dist = bb.Dist = RangeRgb; br.Edge = bg.Edge = bb.Edge = -1;
                    double bestTrue = RangeTrue;
                    // the previous texel's nearest edges first: tight bounds early
                    // (out of range of a texel far from the outline: skipped)
                    const double Far2 = RangeTrue * RangeTrue;
                    if (hintTrue >= 0 && BoxDist2(edges[hintTrue], px, py) < Far2) Visit(hintTrue, px, py, ref br, ref bg, ref bb, ref bestTrue, out _);
                    if (hintR >= 0 && hintR != hintTrue && BoxDist2(edges[hintR], px, py) < Far2) Visit(hintR, px, py, ref br, ref bg, ref bb, ref bestTrue, out _);
                    if (hintG >= 0 && hintG != hintTrue && hintG != hintR && BoxDist2(edges[hintG], px, py) < Far2) Visit(hintG, px, py, ref br, ref bg, ref bb, ref bestTrue, out _);
                    if (hintB >= 0 && hintB != hintTrue && hintB != hintR && hintB != hintG && BoxDist2(edges[hintB], px, py) < Far2) Visit(hintB, px, py, ref br, ref bg, ref bb, ref bestTrue, out _);
                    int trueEdge = -1;
                    for (int k = 0; k < nl; k++)
                    {
                        int e = live[k];
                        ref var ed = ref edges[e];
                        if (ed.MaxX + RangeTrue < px) { live[k--] = live[--nl]; continue; }
                        if (e == hintTrue || e == hintR || e == hintG || e == hintB) continue;
                        // lower bound: distance to the bounding box
                        double lb2 = BoxDist2(ed, px, py);
                        if (lb2 >= bestTrue * bestTrue
                            && ((ed.Color & Red) == 0 || lb2 > br.Dist * br.Dist)
                            && ((ed.Color & Green) == 0 || lb2 > bg.Dist * bg.Dist)
                            && ((ed.Color & Blue) == 0 || lb2 > bb.Dist * bb.Dist)) continue;
                        Visit(e, px, py, ref br, ref bg, ref bb, ref bestTrue, out bool nearest);
                        if (nearest) trueEdge = e;
                    }
                    if (trueEdge >= 0) hintTrue = trueEdge;
                    if (x == 0) rowHint = hintTrue;
                    hintR = br.Edge; hintG = bg.Edge; hintB = bb.Edge;

                    int i = y * w + x;
                    float sign = inside ? 1 : -1;
                    a[i] = sign * (float)bestTrue;
                    r[i] = Channel(br, px, py, sign);
                    g[i] = Channel(bg, px, py, sign);
                    b[i] = Channel(bb, px, py, sign);
                }
            }
        }

        static double BoxDist2(in Edge ed, double px, double py)
        {
            double dx = Math.Max(Math.Max(ed.MinX - px, px - ed.MaxX), 0), dy = Math.Max(Math.Max(ed.MinY - py, py - ed.MaxY), 0);
            return dx * dx + dy * dy;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        float Channel(in Best best, double px, double py, float fillSign)
        {
            if (best.Edge < 0) return fillSign * RangeRgb;
            double d = orient * PseudoDistance(edges[best.Edge], px, py, best.Signed, best.T);
            return (float)Math.Clamp(d, -RangeRgb, RangeRgb);
        }

        // Distance from (px, py) to edge e, merged into the per-channel bests (nearest true distance; ties, as at a
        // shared vertex, go to the edge more perpendicular to the direction to the point). Returns whether it changed anything.
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        bool Visit(int e, double px, double py, ref Best br, ref Best bg, ref Best bb, ref double bestTrue, out bool nearest)
        {
            ref var ed = ref edges[e];
            Distance(ed, px, py, out double dist, out double signedDist, out double ortho, out double t);
            bool changed = false;
            nearest = false;
            if (dist < bestTrue) { bestTrue = dist; nearest = true; changed = true; }
            if ((ed.Color & Red) != 0) changed |= Merge(ref br, e, dist, ortho, signedDist, t);
            if ((ed.Color & Green) != 0) changed |= Merge(ref bg, e, dist, ortho, signedDist, t);
            if ((ed.Color & Blue) != 0) changed |= Merge(ref bb, e, dist, ortho, signedDist, t);
            return changed;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        static bool Merge(ref Best b, int e, double dist, double ortho, double signedDist, double t)
        {
            const double Tie = 1e-9;
            if (dist < b.Dist - Tie || (dist <= b.Dist + Tie && b.Edge >= 0 && ortho < b.Ortho) || (b.Edge < 0 && dist <= b.Dist))
            {
                b.Dist = dist; b.Ortho = ortho; b.Signed = signedDist; b.T = t; b.Edge = e;
                return true;
            }
            return false;
        }

        // Unsigned distance, distance signed by the side (cross(tangent, p - q) > 0 → +), how far from perpendicular
        // the direction to the point is (0 = perpendicular), and the parameter of the nearest point (lines: unclamped).
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        static void Distance(in Edge e, double px, double py, out double dist, out double signedDist, out double ortho, out double t)
        {
            if (!e.Quad)
            {
                double ax = px - e.X0, ay = py - e.Y0;
                t = (ax * e.Dx + ay * e.Dy) * e.InvLen2;
                double tc = t < 0 ? 0 : t > 1 ? 1 : t;
                double qx = ax - e.Dx * tc, qy = ay - e.Dy * tc;   // p - nearest point
                dist = Math.Sqrt(qx * qx + qy * qy);
                double cr = e.Dx * qy - e.Dy * qx;
                signedDist = cr >= 0 ? dist : -dist;
                ortho = dist > 0 && e.Len > 0 ? Math.Abs(e.Dx * qx + e.Dy * qy) / (dist * e.Len) : 0;
                return;
            }
            // nearest point on B(t) = P0 + 2t ab + t² br: (B - p) · B' = 0, a cubic in t
            double wx = e.X0 - px, wy = e.Y0 - py;   // P0 - p
            double c3 = e.C3, c2 = e.C2a, c1 = e.C2b + (wx * e.Brx + wy * e.Bry), c0 = wx * e.Abx + wy * e.Aby;
            int nr = SolveCubic(c3, c2, c1, c0, out double r0, out double r1, out double r2);
            // endpoints
            double bestT = 0, best2 = wx * wx + wy * wy;
            {
                double ex = e.X2 - px, ey = e.Y2 - py, d2 = ex * ex + ey * ey;
                if (d2 < best2) { best2 = d2; bestT = 1; }
            }
            for (int i = 0; i < nr; i++)
            {
                double tt = i == 0 ? r0 : i == 1 ? r1 : r2;
                if (!(tt > 0 && tt < 1)) continue;
                double vx = wx + tt * (2 * e.Abx + tt * e.Brx), vy = wy + tt * (2 * e.Aby + tt * e.Bry);
                double d2 = vx * vx + vy * vy;
                if (d2 < best2) { best2 = d2; bestT = tt; }
            }
            t = bestT;
            double ox = -(wx + t * (2 * e.Abx + t * e.Brx)), oy = -(wy + t * (2 * e.Aby + t * e.Bry));   // p - B(t)
            dist = Math.Sqrt(best2);
            double tx = e.Abx + t * e.Brx, ty = e.Aby + t * e.Bry;   // B'(t) / 2
            if (tx * tx + ty * ty < 1e-18) { tx = e.X2 - e.X0; ty = e.Y2 - e.Y0; }
            double crs = tx * oy - ty * ox;
            signedDist = crs >= 0 ? dist : -dist;
            double tl = Math.Sqrt(tx * tx + ty * ty);
            ortho = dist > 0 && tl > 0 ? Math.Abs(tx * ox + ty * oy) / (dist * tl) : 0;
        }

        // Beyond an end, the distance to the edge's tangent line there (the edge extended), when that's nearer:
        // what lets two channels meet in a sharp corner.
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        static double PseudoDistance(in Edge e, double px, double py, double signedDist, double t)
        {
            if (t <= 0)
            {
                StartDir(e, out double dx, out double dy);
                double l = Math.Sqrt(dx * dx + dy * dy);
                if (l > 0)
                {
                    dx /= l; dy /= l;
                    double ax = px - e.X0, ay = py - e.Y0;
                    if (ax * dx + ay * dy < 0)
                    {
                        double pd = dx * ay - dy * ax;
                        if (Math.Abs(pd) <= Math.Abs(signedDist)) return pd;
                    }
                }
            }
            else if (t >= 1)
            {
                EndDir(e, out double dx, out double dy);
                double l = Math.Sqrt(dx * dx + dy * dy);
                if (l > 0)
                {
                    dx /= l; dy /= l;
                    double ax = px - e.X2, ay = py - e.Y2;
                    if (ax * dx + ay * dy > 0)
                    {
                        double pd = dx * ay - dy * ax;
                        if (Math.Abs(pd) <= Math.Abs(signedDist)) return pd;
                    }
                }
            }
            return signedDist;
        }

        // Real roots of c3 t³ + c2 t² + c1 t + c0 (Cardano / trigonometric form).
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        static int SolveCubic(double c3, double c2, double c1, double c0, out double r0, out double r1, out double r2)
        {
            r0 = r1 = r2 = 0;
            double scale = Math.Max(Math.Max(Math.Abs(c2), Math.Abs(c1)), Math.Abs(c0));
            if (Math.Abs(c3) <= 1e-12 * scale || c3 == 0)
            {
                // quadratic
                if (Math.Abs(c2) <= 1e-12 * scale || c2 == 0)
                {
                    if (c1 == 0) return 0;
                    r0 = -c0 / c1; return 1;
                }
                double disc = c1 * c1 - 4 * c2 * c0;
                if (disc < 0) return 0;
                double sq = Math.Sqrt(disc);
                r0 = (-c1 + sq) / (2 * c2); r1 = (-c1 - sq) / (2 * c2);
                return 2;
            }
            double A = c2 / c3, B = c1 / c3, C = c0 / c3;
            double a3 = A / 3;
            double p = B - A * a3, q = 2 * a3 * a3 * a3 - a3 * B + C;   // t = u - A/3: u³ + p u + q = 0
            double half = q * 0.5, third = p / 3;
            double disc3 = half * half + third * third * third;
            if (disc3 > 0)
            {
                double sq = Math.Sqrt(disc3);
                double u = Cbrt(half < 0 ? -half + sq : -half - sq);   // the larger cube root (no cancellation)
                r0 = u - third / u - a3;                                // u v = -p/3
                return 1;
            }
            if (third >= 0) { r0 = -a3; return 1; }   // p = q = 0: triple root
            double rr = Math.Sqrt(-third);
            double phi = Math.Acos(Math.Clamp(-half / (rr * rr * rr), -1, 1));
            double m = 2 * rr;
            // cos(phi/3 + 2πk/3) from cos and sin of phi/3 (phi/3 in [0, π/3]: sin ≥ 0)
            double c = Math.Cos(phi / 3), sn = Math.Sqrt(Math.Max(0, 1 - c * c)) * 0.86602540378443865;
            r0 = m * c - a3;
            r1 = m * (-0.5 * c - sn) - a3;
            r2 = m * (-0.5 * c + sn) - a3;
            return 3;
        }

        // Cube root: an estimate from the exponent bits (a third of the biased exponent), then three Halley steps
        // (cubic convergence; within 1e-15 of Math.Cbrt, several times faster).
        static double Cbrt(double x)
        {
            if (x == 0) return 0;
            double ax = Math.Abs(x);
            double y = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(ax) / 3 + 0x2A9F7893782DA1CE);
            double y3 = y * y * y; y *= (y3 + 2 * ax) / (2 * y3 + ax);
            y3 = y * y * y; y *= (y3 + 2 * ax) / (2 * y3 + ax);
            y3 = y * y * y; y *= (y3 + 2 * ax) / (2 * y3 + ax);
            return x < 0 ? -y : y;
        }

        // ------------------------------------------------------------------ clash correction

        static float Median(float x, float y, float z) => Math.Max(Math.Min(x, y), Math.Min(Math.Max(x, y), z));

        // Bilinear interpolation of a 1-Lipschitz field is within ~0.75 texel of the field, so where the interpolated
        // true distance is further than this from the edge its sign is right; a median of the other sign there is an
        // artifact.
        const float Certain = 0.8f;

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void Correct(int w, int h)
        {
            int n = w * h;
            new Span<byte>(flags, 0, n).Clear();
            // 1. texels whose median disagrees with the fill
            for (int i = 0; i < n; i++)
            {
                float m = Median(r[i], g[i], b[i]);
                if ((m > 0) != (a[i] > 0) && Math.Abs(a[i]) > 1e-3f) flags[i] = 1;
            }
            ApplyFlags(n);
            // 2. clashes between neighbours: sample the bilinear interpolation between texels and in cell centres.
            // Texels whose three channels all have the sign of the true distance can't make a clash among themselves
            // (every interpolated channel keeps that sign): bit 2 marks the others.
            for (int i = 0; i < n; i++)
            {
                bool inside = a[i] > 0;
                if ((r[i] > 0) != inside || (g[i] > 0) != inside || (b[i] > 0) != inside) flags[i] = 2;
            }
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    bool right = x + 1 < w, down = y + 1 < h;
                    int fi = flags[i] & 2;
                    if (right && (fi | (flags[i + 1] & 2)) != 0 && PairClash(i, i + 1)) { flags[i] |= 1; flags[i + 1] |= 1; }
                    if (down && (fi | (flags[i + w] & 2)) != 0 && PairClash(i, i + w)) { flags[i] |= 1; flags[i + w] |= 1; }
                    if (right && down && (fi | ((flags[i + 1] | flags[i + w] | flags[i + w + 1]) & 2)) != 0 && CellClash(i, i + 1, i + w, i + w + 1))
                    { flags[i] |= 1; flags[i + 1] |= 1; flags[i + w] |= 1; flags[i + w + 1] |= 1; }
                }
            for (int i = 0; i < n; i++) flags[i] &= 1;
            ApplyFlags(n);
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void ApplyFlags(int n)
        {
            for (int i = 0; i < n; i++)
                if (flags[i] != 0)
                {
                    float d = Math.Clamp(a[i], -RangeRgb, RangeRgb);
                    if (r[i] != d || g[i] != d || b[i] != d) CorrectedTexels++;
                    r[i] = g[i] = b[i] = d;
                    flags[i] = 0;
                }
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        bool PairClash(int i, int j)
        {
            // equal channels on both sides interpolate to a plain distance: nothing to check
            if (r[i] == g[i] && g[i] == b[i] && r[j] == g[j] && g[j] == b[j]) return false;
            for (int k = 1; k <= 3; k++)
            {
                float t = k * 0.25f;
                float at = a[i] + (a[j] - a[i]) * t;
                if (Math.Abs(at) <= Certain) continue;
                float m = Median(r[i] + (r[j] - r[i]) * t, g[i] + (g[j] - g[i]) * t, b[i] + (b[j] - b[i]) * t);
                if ((m > 0) != (at > 0)) return true;
            }
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        bool CellClash(int i, int j, int k, int l)
        {
            float at = (a[i] + a[j] + a[k] + a[l]) * 0.25f;
            if (Math.Abs(at) <= Certain) return false;
            float m = Median((r[i] + r[j] + r[k] + r[l]) * 0.25f, (g[i] + g[j] + g[k] + g[l]) * 0.25f, (b[i] + b[j] + b[k] + b[l]) * 0.25f);
            return (m > 0) != (at > 0);
        }
    }
}
