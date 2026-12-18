using System;
using System.Numerics;
using ImGuiNET;

namespace Kettle.Editor
{
    public enum Icon { Select, Move, Rotate, Scale, Sculpt, Paint, Water, Mic, More, Eye, Script, Plus, Link }

    /// <summary>The editor's icons, drawn as lines and shapes (no icon font needed, any colour, any size). Centred on
    /// `c`, `r` is the half-size.</summary>
    public static class Icons
    {
        public static void Draw(ImDrawListPtr dl, Icon icon, Vector2 c, float r, uint col)
        {
            float th = Math.Max(1.2f, r * 0.14f);
            switch (icon)
            {
                case Icon.Select:
                {
                    // an arrow cursor
                    var p0 = c + new Vector2(-0.55f, -0.85f) * r;
                    var pts = new[] { p0, p0 + new Vector2(0, 1.6f) * r, p0 + new Vector2(0.42f, 1.22f) * r, p0 + new Vector2(0.72f, 1.78f) * r,
                        p0 + new Vector2(0.95f, 1.66f) * r, p0 + new Vector2(0.66f, 1.12f) * r, p0 + new Vector2(1.18f, 1.12f) * r };
                    Poly(dl, pts, col, th, true);
                    break;
                }
                case Icon.Move:
                {
                    // four arrows from the centre
                    for (int i = 0; i < 4; i++)
                    {
                        var d = i switch { 0 => new Vector2(1, 0), 1 => new Vector2(-1, 0), 2 => new Vector2(0, 1), _ => new Vector2(0, -1) };
                        var n = new Vector2(-d.Y, d.X);
                        dl.AddLine(c, c + d * r, col, th);
                        dl.AddLine(c + d * r, c + d * r * 0.62f + n * r * 0.3f, col, th);
                        dl.AddLine(c + d * r, c + d * r * 0.62f - n * r * 0.3f, col, th);
                    }
                    break;
                }
                case Icon.Rotate:
                {
                    dl.PathArcTo(c, r * 0.78f, -2.6f, 1.9f, 20);
                    dl.PathStroke(col, ImDrawFlags.None, th);
                    var e = c + new Vector2(MathF.Cos(1.9f), MathF.Sin(1.9f)) * r * 0.78f;
                    dl.AddTriangleFilled(e + new Vector2(-0.42f, -0.05f) * r, e + new Vector2(0.18f, -0.32f) * r, e + new Vector2(0.05f, 0.32f) * r, col);
                    break;
                }
                case Icon.Scale:
                {
                    var a = c - new Vector2(r * 0.85f); var b = c + new Vector2(r * 0.85f);
                    dl.AddRect(new Vector2(a.X, c.Y - r * 0.05f), new Vector2(c.X + r * 0.05f, b.Y), col, r * 0.12f, ImDrawFlags.None, th);
                    dl.AddLine(c + new Vector2(-0.1f, 0.1f) * r, new Vector2(b.X, a.Y), col, th);
                    dl.AddLine(new Vector2(b.X, a.Y), new Vector2(b.X - r * 0.55f, a.Y), col, th);
                    dl.AddLine(new Vector2(b.X, a.Y), new Vector2(b.X, a.Y + r * 0.55f), col, th);
                    break;
                }
                case Icon.Sculpt:
                {
                    // hills
                    var pts = new[] { c + new Vector2(-1f, 0.7f) * r, c + new Vector2(-0.35f, -0.45f) * r, c + new Vector2(0.05f, 0.15f) * r,
                        c + new Vector2(0.4f, -0.2f) * r, c + new Vector2(1f, 0.7f) * r };
                    Poly(dl, pts, col, th, true);
                    break;
                }
                case Icon.Paint:
                {
                    // a brush: handle and tip
                    dl.AddLine(c + new Vector2(0.85f, -0.85f) * r, c + new Vector2(-0.05f, 0.05f) * r, col, th * 1.3f);
                    dl.AddCircleFilled(c + new Vector2(-0.42f, 0.42f) * r, r * 0.38f, col);
                    break;
                }
                case Icon.Water:
                {
                    dl.PathArcTo(c + new Vector2(0, 0.25f) * r, r * 0.6f, 0.0f - 0.35f, MathF.PI + 0.35f, 14);
                    dl.PathLineTo(c + new Vector2(0, -0.95f) * r);
                    dl.PathStroke(col, ImDrawFlags.Closed, th);
                    break;
                }
                case Icon.Mic:
                {
                    dl.AddRect(c + new Vector2(-0.34f, -1f) * r, c + new Vector2(0.34f, 0.28f) * r, col, r * 0.34f, ImDrawFlags.None, th);
                    dl.PathArcTo(c + new Vector2(0, -0.1f) * r, r * 0.66f, 0.15f, MathF.PI - 0.15f, 12);
                    dl.PathStroke(col, ImDrawFlags.None, th);
                    dl.AddLine(c + new Vector2(0, 0.56f) * r, c + new Vector2(0, 0.95f) * r, col, th);
                    break;
                }
                case Icon.More:
                    for (int i = -1; i <= 1; i++) dl.AddCircleFilled(c + new Vector2(i * 0.6f * r, 0), r * 0.15f, col);
                    break;
                case Icon.Eye:
                    dl.PathArcTo(c + new Vector2(0, 0.9f) * r, r * 1.35f, -2.3f, -0.84f, 12);
                    dl.PathArcTo(c + new Vector2(0, -0.9f) * r, r * 1.35f, 0.84f, 2.3f, 12);
                    dl.PathStroke(col, ImDrawFlags.Closed, th);
                    dl.AddCircleFilled(c, r * 0.28f, col);
                    break;
                case Icon.Script:
                    dl.AddLine(c + new Vector2(-0.35f, -0.6f) * r, c + new Vector2(-0.9f, 0) * r, col, th);
                    dl.AddLine(c + new Vector2(-0.9f, 0) * r, c + new Vector2(-0.35f, 0.6f) * r, col, th);
                    dl.AddLine(c + new Vector2(0.35f, -0.6f) * r, c + new Vector2(0.9f, 0) * r, col, th);
                    dl.AddLine(c + new Vector2(0.9f, 0) * r, c + new Vector2(0.35f, 0.6f) * r, col, th);
                    break;
                case Icon.Plus:
                    dl.AddLine(c + new Vector2(-0.7f, 0) * r, c + new Vector2(0.7f, 0) * r, col, th);
                    dl.AddLine(c + new Vector2(0, -0.7f) * r, c + new Vector2(0, 0.7f) * r, col, th);
                    break;
                case Icon.Link:
                    dl.AddRect(c + new Vector2(-1f, -0.32f) * r, c + new Vector2(0.15f, 0.32f) * r, col, r * 0.32f, ImDrawFlags.None, th);
                    dl.AddRect(c + new Vector2(-0.15f, -0.32f) * r, c + new Vector2(1f, 0.32f) * r, col, r * 0.32f, ImDrawFlags.None, th);
                    break;
            }
        }

        /// <summary>The same icons on a Kettle.UI canvas (the editor's chrome).</summary>
        public static void Draw(Kettle.UI.UiCanvas cv, Icon icon, Vector2 c, float r, Kettle.UI.UiColor col)
        {
            float th = Math.Max(1.5f, r * 0.15f);
            void L(Vector2 a, Vector2 b, float w = 0) => cv.Line(a.X, a.Y, b.X, b.Y, w > 0 ? w : th, col);
            // ImGui's arcs: radians from +x, clockwise on screen; the canvas: degrees from up, clockwise
            void A(Vector2 at, float rad, float a0, float a1) => cv.ArcStroke(at.X, at.Y, rad, a0 * 180f / MathF.PI + 90f, a1 * 180f / MathF.PI + 90f, th, col);
            void Box(Vector2 a, Vector2 b, float round) => cv.RoundRect(new Kettle.UI.UiRect(a.X, a.Y, b.X - a.X, b.Y - a.Y), round, Kettle.UI.UiColor.Transparent, th, col);
            switch (icon)
            {
                case Icon.Select:
                {
                    var p0 = c + new Vector2(-0.55f, -0.85f) * r;
                    Span<Vector2> pts = stackalloc Vector2[] { p0, p0 + new Vector2(0, 1.6f) * r, p0 + new Vector2(0.42f, 1.22f) * r, p0 + new Vector2(0.72f, 1.78f) * r,
                        p0 + new Vector2(0.95f, 1.66f) * r, p0 + new Vector2(0.66f, 1.12f) * r, p0 + new Vector2(1.18f, 1.12f) * r };
                    cv.Polyline(pts, th, col, closed: true);
                    break;
                }
                case Icon.Move:
                    for (int i = 0; i < 4; i++)
                    {
                        var d = i switch { 0 => new Vector2(1, 0), 1 => new Vector2(-1, 0), 2 => new Vector2(0, 1), _ => new Vector2(0, -1) };
                        var n = new Vector2(-d.Y, d.X);
                        L(c, c + d * r);
                        L(c + d * r, c + d * r * 0.62f + n * r * 0.3f);
                        L(c + d * r, c + d * r * 0.62f - n * r * 0.3f);
                    }
                    break;
                case Icon.Rotate:
                {
                    // an open circle (the gap at the top right), its end an arrowhead along the way it turns
                    float R = r * 0.82f, end = 330f;
                    cv.ArcStroke(c.X, c.Y, R, 40f, end, th, col);
                    float t = end * MathF.PI / 180f;
                    var e = c + new Vector2(MathF.Sin(t), -MathF.Cos(t)) * R;
                    var tan = new Vector2(MathF.Cos(t), MathF.Sin(t));   // clockwise
                    var nrm = new Vector2(-tan.Y, tan.X);
                    L(e, e - tan * r * 0.45f + nrm * r * 0.38f); L(e, e - tan * r * 0.45f - nrm * r * 0.38f);
                    break;
                }
                case Icon.Scale:
                {
                    var a = c - new Vector2(r * 0.85f); var b = c + new Vector2(r * 0.85f);
                    Box(new Vector2(a.X, c.Y - r * 0.05f), new Vector2(c.X + r * 0.05f, b.Y), r * 0.12f);
                    L(c + new Vector2(-0.1f, 0.1f) * r, new Vector2(b.X, a.Y));
                    L(new Vector2(b.X, a.Y), new Vector2(b.X - r * 0.55f, a.Y));
                    L(new Vector2(b.X, a.Y), new Vector2(b.X, a.Y + r * 0.55f));
                    break;
                }
                case Icon.Sculpt:
                {
                    Span<Vector2> pts = stackalloc Vector2[] { c + new Vector2(-1f, 0.7f) * r, c + new Vector2(-0.35f, -0.45f) * r, c + new Vector2(0.05f, 0.15f) * r,
                        c + new Vector2(0.4f, -0.2f) * r, c + new Vector2(1f, 0.7f) * r };
                    cv.Polyline(pts, th, col, closed: true);
                    break;
                }
                case Icon.Paint:
                {
                    // a brush: the handle, then its tip drawn as an outline like the other icons
                    L(c + new Vector2(0.9f, -0.9f) * r, c + new Vector2(0.12f, -0.12f) * r);
                    Span<Vector2> tip = stackalloc Vector2[] { c + new Vector2(0.22f, -0.02f) * r, c + new Vector2(-0.02f, 0.22f) * r,
                        c + new Vector2(-0.3f, 0.62f) * r, c + new Vector2(-0.92f, 0.92f) * r, c + new Vector2(-0.62f, 0.3f) * r };
                    cv.Polyline(tip, th, col, closed: true);
                    break;
                }
                case Icon.Water:
                    A(c + new Vector2(0, 0.25f) * r, r * 0.6f, -0.35f, MathF.PI + 0.35f);
                    L(c + new Vector2(0, 0.25f) * r + new Vector2(MathF.Cos(-0.35f), MathF.Sin(-0.35f)) * r * 0.6f, c + new Vector2(0, -0.95f) * r);
                    L(c + new Vector2(0, 0.25f) * r + new Vector2(MathF.Cos(MathF.PI + 0.35f), MathF.Sin(MathF.PI + 0.35f)) * r * 0.6f, c + new Vector2(0, -0.95f) * r);
                    break;
                case Icon.Mic:
                    Box(c + new Vector2(-0.34f, -1f) * r, c + new Vector2(0.34f, 0.28f) * r, r * 0.34f);
                    A(c + new Vector2(0, -0.1f) * r, r * 0.66f, 0.15f, MathF.PI - 0.15f);
                    L(c + new Vector2(0, 0.56f) * r, c + new Vector2(0, 0.95f) * r);
                    break;
                case Icon.More:
                    for (int i = -1; i <= 1; i++) cv.Circle(c.X + i * 0.6f * r, c.Y, r * 0.15f, col);
                    break;
                case Icon.Eye:
                    A(c + new Vector2(0, 0.9f) * r, r * 1.35f, -2.3f, -0.84f);
                    A(c + new Vector2(0, -0.9f) * r, r * 1.35f, 0.84f, 2.3f);
                    cv.Circle(c.X, c.Y, r * 0.28f, col);
                    break;
                case Icon.Script:
                    L(c + new Vector2(-0.35f, -0.6f) * r, c + new Vector2(-0.9f, 0) * r); L(c + new Vector2(-0.9f, 0) * r, c + new Vector2(-0.35f, 0.6f) * r);
                    L(c + new Vector2(0.35f, -0.6f) * r, c + new Vector2(0.9f, 0) * r); L(c + new Vector2(0.9f, 0) * r, c + new Vector2(0.35f, 0.6f) * r);
                    break;
                case Icon.Plus:
                    L(c + new Vector2(-0.7f, 0) * r, c + new Vector2(0.7f, 0) * r); L(c + new Vector2(0, -0.7f) * r, c + new Vector2(0, 0.7f) * r);
                    break;
                case Icon.Link:
                    Box(c + new Vector2(-1f, -0.32f) * r, c + new Vector2(0.15f, 0.32f) * r, r * 0.32f);
                    Box(c + new Vector2(-0.15f, -0.32f) * r, c + new Vector2(1f, 0.32f) * r, r * 0.32f);
                    break;
            }
        }

        static void Poly(ImDrawListPtr dl, Vector2[] pts, uint col, float th, bool closed)
        {
            for (int i = 0; i < pts.Length; i++) dl.PathLineTo(pts[i]);
            dl.PathStroke(col, closed ? ImDrawFlags.Closed : ImDrawFlags.None, th);
        }
    }
}
