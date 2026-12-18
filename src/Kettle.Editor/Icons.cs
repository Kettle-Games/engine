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

        static void Poly(ImDrawListPtr dl, Vector2[] pts, uint col, float th, bool closed)
        {
            for (int i = 0; i < pts.Length; i++) dl.PathLineTo(pts[i]);
            dl.PathStroke(col, closed ? ImDrawFlags.Closed : ImDrawFlags.None, th);
        }
    }
}
