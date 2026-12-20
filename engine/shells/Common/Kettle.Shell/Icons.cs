using System.Numerics;
using Kettle.UI;

namespace Kettle.Shells;

using Rect = Kettle.UI.Rect;

/// <summary>The shell's icons, drawn as strokes on a 16-point grid (ours: no icon font, no pictures to load).</summary>
public enum Icon
{
    None, Layers, Search, Clock, ChevronDown, ChevronUp, ChevronLeft, ChevronRight, Play, Pencil, Pause, Restart,
    Select, Move, Rotate, Scale, Rect, Plus, Globe, Snap, Frame, Measure, Hierarchy, Inspector, Project, Pin, Link,
    Terrain, Brush, Water, Folder, Cube, Sphere, Plane, Light, Camera, Sound, Empty, Close,
    Kettle, PanelLeft, PanelRight, Library, Grid, List, Sliders, Code, Download, Image, Script, Console, Warn, Info,
    Colliders, Navmesh, Wireframe, Gizmos, Speed, Fov, Stop, Eye, PencilOff,
}

public static class Icons
{
    /// <summary>Draws <paramref name="icon"/> centred on <paramref name="at"/>, <paramref name="size"/> points across.</summary>
    public static void Draw(UiCanvas c, Icon icon, Vector2 at, float size, Color color)
    {
        var p = new Pen(c, at - new Vector2(size / 2), size / 16, color);
        switch (icon)
        {
            case Icon.Layers:
                p.Poly(2, 6, 8, 3, 14, 6, 8, 9, close: true);
                p.L(2, 9.5f, 8, 12.5f); p.L(8, 12.5f, 14, 9.5f);
                break;
            case Icon.Search: p.Circle(7, 7, 4.6f); p.L(10.4f, 10.4f, 14, 14); break;
            case Icon.Clock: p.Circle(8, 8, 6.2f); p.L(8, 8, 8, 4.6f); p.L(8, 8, 10.6f, 9.6f); break;
            case Icon.ChevronDown: p.L(4.5f, 6.2f, 8, 9.8f); p.L(8, 9.8f, 11.5f, 6.2f); break;
            case Icon.ChevronUp: p.L(4.5f, 9.8f, 8, 6.2f); p.L(8, 6.2f, 11.5f, 9.8f); break;
            case Icon.ChevronLeft: p.L(9.8f, 4.5f, 6.2f, 8); p.L(6.2f, 8, 9.8f, 11.5f); break;
            case Icon.ChevronRight: p.L(6.2f, 4.5f, 9.8f, 8); p.L(9.8f, 8, 6.2f, 11.5f); break;
            case Icon.Play: p.Fill(5, 3.5f, 12.5f, 8, 5, 12.5f); break;
            case Icon.Pencil:
                p.L(4.2f, 11.8f, 11, 5, 2.6f);
                p.Fill(2.8f, 13.2f, 3.4f, 10.6f, 5.4f, 12.6f);
                break;
            case Icon.Pause: p.L(5.8f, 3.8f, 5.8f, 12.2f, 2.2f); p.L(10.2f, 3.8f, 10.2f, 12.2f, 2.2f); break;
            case Icon.Stop: p.Fill(4, 4, 12, 4, 12, 12); p.Fill(4, 4, 12, 12, 4, 12); break;
            case Icon.Eye: p.Arc(8, 11.7f, 7.4f, -150, -30); p.Arc(8, 4.3f, 7.4f, 30, 150); p.Circle(8, 8, 2.1f); break;
            case Icon.PencilOff:
                // Live edit off: the pen, crossed (draw it on a cleared background: see PencilOffOn)
                p.L(4.2f, 11.8f, 11, 5, 2.4f);
                p.Fill(2.8f, 13.2f, 3.4f, 10.6f, 5.4f, 12.6f);
                p.L(3.5f, 3.5f, 12.5f, 12.5f, 1.5f);
                break;
            case Icon.Restart:
                p.Arc(8, 8, 5.4f, -100, 200);
                p.Fill(1.2f, 3.6f, 5.6f, 2.4f, 4.4f, 7);
                break;
            case Icon.Select:
                p.Poly(4, 2.5f, 4, 13, 6.8f, 10.4f, 8.8f, 14.2f, 10.6f, 13.4f, 8.6f, 9.6f, 12.4f, 9.6f, close: true);
                break;
            case Icon.Move:
                p.L(8, 2, 8, 14); p.L(2, 8, 14, 8);
                p.L(6.2f, 3.8f, 8, 2); p.L(8, 2, 9.8f, 3.8f);
                p.L(6.2f, 12.2f, 8, 14); p.L(8, 14, 9.8f, 12.2f);
                p.L(3.8f, 6.2f, 2, 8); p.L(2, 8, 3.8f, 9.8f);
                p.L(12.2f, 6.2f, 14, 8); p.L(14, 8, 12.2f, 9.8f);
                break;
            case Icon.Rotate:
                p.Arc(8, 8, 5.6f, -60, 250);
                p.Fill(10.2f, 0.9f, 13.9f, 4.4f, 9.4f, 5.6f);
                break;
            case Icon.Scale:
                p.Poly(2.5f, 7, 9, 7, 9, 13.5f, 2.5f, 13.5f, close: true);
                p.L(7.5f, 8.5f, 13.5f, 2.5f);
                p.L(9.5f, 2.5f, 13.5f, 2.5f); p.L(13.5f, 2.5f, 13.5f, 6.5f);
                break;
            case Icon.Rect:
                p.Poly(3, 3, 13, 3, 13, 13, 3, 13, close: true);
                p.Dot(3, 3); p.Dot(13, 3); p.Dot(13, 13); p.Dot(3, 13);
                break;
            case Icon.Plus: p.L(8, 3, 8, 13); p.L(3, 8, 13, 8); break;
            case Icon.Close: p.L(4, 4, 12, 12); p.L(12, 4, 4, 12); break;
            case Icon.Globe:
                p.Circle(8, 8, 6.2f);
                p.L(1.8f, 8, 14.2f, 8);
                p.Arc(8, 8, 6.2f, -90, 90, squash: 0.45f);
                p.Arc(8, 8, 6.2f, 90, 270, squash: 0.45f);
                break;
            case Icon.Snap:
                p.Arc(8, 7.5f, 4.6f, 0, 180);
                p.L(3.4f, 7.5f, 3.4f, 3); p.L(12.6f, 7.5f, 12.6f, 3);
                p.L(2, 4.6f, 4.8f, 4.6f); p.L(11.2f, 4.6f, 14, 4.6f);
                break;
            case Icon.Frame:
                p.L(2.5f, 5.5f, 2.5f, 2.5f); p.L(2.5f, 2.5f, 5.5f, 2.5f);
                p.L(10.5f, 2.5f, 13.5f, 2.5f); p.L(13.5f, 2.5f, 13.5f, 5.5f);
                p.L(13.5f, 10.5f, 13.5f, 13.5f); p.L(13.5f, 13.5f, 10.5f, 13.5f);
                p.L(5.5f, 13.5f, 2.5f, 13.5f); p.L(2.5f, 13.5f, 2.5f, 10.5f);
                p.Circle(8, 8, 2.2f);
                break;
            case Icon.Measure:
                p.Poly(1.8f, 11, 11, 1.8f, 14.2f, 5, 5, 14.2f, close: true);
                p.L(5, 7.8f, 6.6f, 9.4f); p.L(7.4f, 5.4f, 9, 7); p.L(9.8f, 3, 11.4f, 4.6f);
                break;
            case Icon.Hierarchy:
                p.L(2.5f, 4, 4, 4); p.L(6.5f, 4, 13.5f, 4);
                p.L(2.5f, 8, 4, 8); p.L(6.5f, 8, 13.5f, 8);
                p.L(4.5f, 12, 6, 12); p.L(8.5f, 12, 13.5f, 12);
                break;
            case Icon.Inspector:
                p.Poly(3, 2, 13, 2, 13, 14, 3, 14, close: true);
                p.L(5.5f, 5.5f, 10.5f, 5.5f); p.L(5.5f, 8.5f, 10.5f, 8.5f); p.L(5.5f, 11.5f, 8.5f, 11.5f);
                break;
            case Icon.Project:
            case Icon.Cube:
                p.Poly(8, 1.8f, 13.6f, 4.9f, 13.6f, 11.1f, 8, 14.2f, 2.4f, 11.1f, 2.4f, 4.9f, close: true);
                p.L(2.4f, 4.9f, 8, 8); p.L(8, 8, 13.6f, 4.9f); p.L(8, 8, 8, 14.2f);
                break;
            case Icon.Sphere: p.Circle(8, 8, 6); p.Arc(8, 8, 6, 0, 180, squash: 0.35f, sideways: true); break;
            case Icon.Plane: p.Poly(1.5f, 9, 8, 5, 14.5f, 9, 8, 13, close: true); break;
            case Icon.Light:
                p.Arc(8, 6.5f, 4.2f, 140, 400);
                p.L(5.6f, 9.8f, 5.6f, 11.5f); p.L(10.4f, 9.8f, 10.4f, 11.5f);
                p.L(5.6f, 11.5f, 10.4f, 11.5f); p.L(6.4f, 14, 9.6f, 14);
                break;
            case Icon.Camera:
                p.Poly(1.8f, 4.5f, 10.5f, 4.5f, 10.5f, 11.5f, 1.8f, 11.5f, close: true);
                p.Poly(10.5f, 7, 14.2f, 5, 14.2f, 11, 10.5f, 9, close: true);
                break;
            case Icon.Sound:
                p.Poly(2, 6, 5, 6, 9, 2.8f, 9, 13.2f, 5, 10, 2, 10, close: true);
                p.Arc(9, 8, 3, -50, 50); p.Arc(9, 8, 5.6f, -50, 50);
                break;
            case Icon.Empty:
                p.L(8, 2, 8, 14); p.L(2, 8, 14, 8);
                p.L(3.8f, 3.8f, 12.2f, 12.2f, 1); p.L(12.2f, 3.8f, 3.8f, 12.2f, 1);
                break;
            case Icon.Pin:
                p.Poly(5.5f, 2, 10.5f, 2, 10, 7, 12.5f, 9.5f, 3.5f, 9.5f, 6, 7, close: true);
                p.L(8, 9.5f, 8, 14.5f);
                break;
            case Icon.Link:
                p.Arc(5.6f, 10.4f, 3, 45, 315); p.Arc(10.4f, 5.6f, 3, 225, 495);
                p.L(6.2f, 9.8f, 9.8f, 6.2f);
                break;
            case Icon.Terrain: p.Poly(1.5f, 13, 6, 5, 9, 9.5f, 10.8f, 7, 14.5f, 13, close: true); break;
            case Icon.Brush:
                p.L(13.5f, 2.5f, 7, 9, 1.8f);
                p.Fill(7.6f, 8.4f, 3, 10, 5.2f, 13.6f);
                p.Fill(7.6f, 8.4f, 5.2f, 13.6f, 8.4f, 11.6f);
                break;
            case Icon.Water:
                p.Arc(4, 5.5f, 2, 180, 360); p.Arc(8, 5.5f, 2, 0, 180); p.Arc(12, 5.5f, 2, 180, 360);
                p.Arc(4, 10.5f, 2, 180, 360); p.Arc(8, 10.5f, 2, 0, 180); p.Arc(12, 10.5f, 2, 180, 360);
                break;
            case Icon.Kettle:
                // a kettle: the body, its lid knob, the handle over it and the spout
                p.Poly(3, 13.5f, 13, 13.5f, 12, 7, 4, 7, close: true);
                p.L(7, 5, 9, 5);
                p.Arc(8, 7, 3.6f, 180, 360);
                p.L(3.4f, 10, 1.2f, 7.4f);
                break;
            case Icon.PanelLeft:
                p.Poly(2, 3, 14, 3, 14, 13, 2, 13, close: true);
                p.L(6.5f, 3, 6.5f, 13);
                break;
            case Icon.PanelRight:
                p.Poly(2, 3, 14, 3, 14, 13, 2, 13, close: true);
                p.L(9.5f, 3, 9.5f, 13);
                break;
            case Icon.Library:
                // books on a shelf, the last one leaning
                p.L(2.5f, 3, 2.5f, 13.5f); p.L(5.5f, 3, 5.5f, 13.5f);
                p.L(2.5f, 3, 5.5f, 3);
                p.L(8, 3, 8, 13.5f);
                p.L(10, 3.6f, 13.6f, 13);
                break;
            case Icon.Grid:
                p.Poly(2.5f, 2.5f, 7, 2.5f, 7, 7, 2.5f, 7, close: true); p.Poly(9, 2.5f, 13.5f, 2.5f, 13.5f, 7, 9, 7, close: true);
                p.Poly(2.5f, 9, 7, 9, 7, 13.5f, 2.5f, 13.5f, close: true); p.Poly(9, 9, 13.5f, 9, 13.5f, 13.5f, 9, 13.5f, close: true);
                break;
            case Icon.List:
                p.L(2.5f, 4, 13.5f, 4); p.L(2.5f, 8, 13.5f, 8); p.L(2.5f, 12, 13.5f, 12);
                break;
            case Icon.Sliders:
                // three rails with their knobs
                p.L(2.5f, 4, 13.5f, 4); p.L(2.5f, 8, 13.5f, 8); p.L(2.5f, 12, 13.5f, 12);
                p.Circle(10, 4, 1.6f); p.Circle(5.5f, 8, 1.6f); p.Circle(9, 12, 1.6f);
                break;
            case Icon.Code:
                p.L(5.5f, 4.5f, 2, 8); p.L(2, 8, 5.5f, 11.5f);
                p.L(10.5f, 4.5f, 14, 8); p.L(14, 8, 10.5f, 11.5f);
                break;
            case Icon.Download:
                p.L(8, 2.5f, 8, 10); p.L(5, 7, 8, 10); p.L(8, 10, 11, 7);
                p.L(2.5f, 10.5f, 2.5f, 13.5f); p.L(2.5f, 13.5f, 13.5f, 13.5f); p.L(13.5f, 13.5f, 13.5f, 10.5f);
                break;
            case Icon.Image:
                p.Poly(2, 3, 14, 3, 14, 13, 2, 13, close: true);
                p.Circle(5.5f, 6.5f, 1.3f);
                p.L(2.5f, 12, 7, 8); p.L(7, 8, 10, 10.5f); p.L(9, 9.5f, 11, 7.5f); p.L(11, 7.5f, 13.5f, 10);
                break;
            case Icon.Script:
                // a page with a folded corner and lines
                p.Poly(3.5f, 2, 10, 2, 12.5f, 4.5f, 12.5f, 14, 3.5f, 14, close: true);
                p.L(6, 7, 10, 7); p.L(6, 9.5f, 10, 9.5f); p.L(6, 12, 8.5f, 12);
                break;
            case Icon.Console:
                // a window with a prompt: > and a line
                p.Poly(1.8f, 3, 14.2f, 3, 14.2f, 13, 1.8f, 13, close: true);
                p.L(4.5f, 6.2f, 7, 8.2f); p.L(7, 8.2f, 4.5f, 10.2f); p.L(8.5f, 10.4f, 11.5f, 10.4f);
                break;
            case Icon.Warn:
                p.Poly(8, 2.2f, 14.4f, 13.4f, 1.6f, 13.4f, close: true);
                p.L(8, 6.4f, 8, 9.4f); p.L(8, 11.2f, 8, 11.6f);
                break;
            case Icon.Info:
                p.Circle(8, 8, 6.2f);
                p.L(8, 7.4f, 8, 11.4f); p.L(8, 4.8f, 8, 5.2f);
                break;
            case Icon.Colliders:
                // a wire box
                p.Poly(2.5f, 5.5f, 9.5f, 5.5f, 9.5f, 13, 2.5f, 13, close: true);
                p.L(2.5f, 5.5f, 6, 2.5f); p.L(9.5f, 5.5f, 13.5f, 2.5f); p.L(9.5f, 13, 13.5f, 9.5f);
                p.L(6, 2.5f, 13.5f, 2.5f); p.L(13.5f, 2.5f, 13.5f, 9.5f);
                break;
            case Icon.Navmesh:
                // a floor of triangles
                p.Poly(1.5f, 12.5f, 5, 4.5f, 11, 4.5f, 14.5f, 12.5f, close: true);
                p.L(5, 4.5f, 8, 12.5f); p.L(8, 12.5f, 11, 4.5f); p.L(3.2f, 8.5f, 12.8f, 8.5f);
                break;
            case Icon.Wireframe:
                p.Poly(8, 2, 14, 13, 2, 13, close: true);
                p.L(8, 2, 8, 13); p.L(5, 7.5f, 11, 7.5f); p.L(5, 7.5f, 8, 13); p.L(11, 7.5f, 8, 13);
                break;
            case Icon.Gizmos:
                // three axes from a corner
                p.L(4, 12, 4, 3); p.L(4, 12, 13, 12); p.L(4, 12, 10, 7);
                p.Fill(4, 1.8f, 2.4f, 4.4f, 5.6f, 4.4f);
                p.Fill(14.2f, 12, 11.6f, 10.4f, 11.6f, 13.6f);
                break;
            case Icon.Speed:
                // a gauge
                p.Arc(8, 10, 6, 180, 360);
                p.L(8, 10, 11.5f, 6);
                p.L(2, 10, 14, 10);
                break;
            case Icon.Fov:
                // a camera's cone
                p.L(2, 8, 14, 3); p.L(2, 8, 14, 13);
                p.Arc(2, 8, 9, -27, 27);
                break;
            case Icon.Folder:
                p.Poly(1.8f, 3.5f, 6.2f, 3.5f, 7.8f, 5.2f, 14.2f, 5.2f, 14.2f, 12.8f, 1.8f, 12.8f, close: true);
                break;
        }
    }

    /// <summary>Strokes and fills on the 16-point grid, scaled and placed.</summary>
    readonly struct Pen
    {
        readonly UiCanvas c;
        readonly Vector2 o;
        readonly float s;
        readonly Color color;
        public Pen(UiCanvas canvas, Vector2 origin, float scale, Color col) { c = canvas; o = origin; s = scale; color = col; }

        Vector2 P(float x, float y) => o + new Vector2(x, y) * s;
        float W(float w) => MathF.Max(1, w * s);

        public void L(float x0, float y0, float x1, float y1, float width = 1.6f)
        {
            // a little past each end, so joined strokes meet without notches
            var a = P(x0, y0); var b = P(x1, y1);
            var d = b - a;
            float len = d.Length();
            if (len < 1e-3f) return;
            var ext = d / len * (W(width) * 0.35f);
            c.Line(a - ext, b + ext, color, W(width));
        }

        public void Poly(float x0, float y0, float x1, float y1, float x2, float y2, float x3 = float.NaN, float y3 = 0,
                         float x4 = float.NaN, float y4 = 0, float x5 = float.NaN, float y5 = 0, float x6 = float.NaN, float y6 = 0, bool close = false)
        {
            Span<Vector2> pts = stackalloc Vector2[7];
            int n = 0;
            pts[n++] = new(x0, y0); pts[n++] = new(x1, y1); pts[n++] = new(x2, y2);
            if (!float.IsNaN(x3)) pts[n++] = new(x3, y3);
            if (!float.IsNaN(x4)) pts[n++] = new(x4, y4);
            if (!float.IsNaN(x5)) pts[n++] = new(x5, y5);
            if (!float.IsNaN(x6)) pts[n++] = new(x6, y6);
            for (int i = 0; i + 1 < n; i++) L(pts[i].X, pts[i].Y, pts[i + 1].X, pts[i + 1].Y);
            if (close) L(pts[n - 1].X, pts[n - 1].Y, pts[0].X, pts[0].Y);
        }

        public void Fill(float x0, float y0, float x1, float y1, float x2, float y2)
        {
            var a = P(x0, y0); var b = P(x1, y1); var d = P(x2, y2);
            c.FillQuad(a, b, d, d, color);
        }

        public void Dot(float x, float y) { var r = W(1.4f); c.RoundFill(new Rect(P(x, y).X - r, P(x, y).Y - r, 2 * r, 2 * r), r, color); }

        public void Circle(float cx, float cy, float r) => Arc(cx, cy, r, 0, 360);

        /// <summary>An arc from <paramref name="from"/> to <paramref name="to"/> degrees (0 pointing right, turning
        /// clockwise on screen); <paramref name="squash"/> narrows it across (a globe's meridian), sideways narrows
        /// it top to bottom instead.</summary>
        Vector2 ArcAt(float cx, float cy, float r, float deg, float squash, bool sideways)
        {
            float a = deg * MathF.PI / 180;
            float x = MathF.Cos(a) * r, y = MathF.Sin(a) * r;
            if (sideways) y *= squash; else x *= squash;
            return P(cx + x, cy + y);
        }

        public void Arc(float cx, float cy, float r, float from, float to, float squash = 1, bool sideways = false)
        {
            int steps = Math.Max(4, (int)MathF.Ceiling(MathF.Abs(to - from) / 15));
            var w = W(1.6f);
            var prev = ArcAt(cx, cy, r, from, squash, sideways);
            for (int i = 1; i <= steps; i++)
            {
                var next = ArcAt(cx, cy, r, from + (to - from) * i / steps, squash, sideways);
                // each piece a touch long so the joins close
                var d = next - prev;
                float len = d.Length();
                var ext = len > 1e-3f ? d / len * (w * 0.3f) : Vector2.Zero;
                c.Line(prev - ext, next + ext, color, w);
                prev = next;
            }
        }
    }
}
