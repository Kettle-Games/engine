using System;
using System.Numerics;
using Kettle.UI;

namespace Kettle.UISheet
{
    /// <summary>Every shape at several sizes, tiny to huge: rounded rects, circles, rings, arcs, lines, borders,
    /// gradients, shadows, and shape clips (incl. nested and faded).</summary>
    static class ShapeSheet
    {
        static readonly UiColor Bg = UiColor.Hex("#1b1f2a");
        static readonly UiColor Label = UiColor.Hex("#8f9bb3");
        static readonly UiColor A = UiColor.Hex("#ff7a59"), B = UiColor.Hex("#5ac8fa"), C = UiColor.Hex("#ffd166"), D = UiColor.Hex("#7bd88f"), E = UiColor.Hex("#c792ea");

        public static unsafe void Run(SheetContext ctx, string path)
        {
            var label = new UiTextStyle { Size = 13, Color = Label };
            var gpu = ctx.Gpu;
            // a canvas rendered into its own texture: the path for world-space / VR panels (the texture goes on a quad)
            using var panel = Kettle.Render.GpuTexture.CreateTarget(gpu, 320, 120, Kettle.Render.GpuDevice.BackbufferFormat, sampled: true, name: "UiPanel");
            var pc = new UiCanvas { TextEngine = ctx.Text };
            var cmd = gpu.BeginFrame();
            ctx.Text.NewFrame();
            pc.Begin(320, 120);
            pc.RoundRect(new UiRect(4, 4, 312, 112), 18, UiColor.Hex("#16324ae0"), 2, B);
            pc.Circle(60, 60, 34, UiPaint.Conic(new Vector2(60, 60), 0, A, C));
            pc.Text("Offscreen panel", 110, 30, new UiTextStyle { Size = 22, Color = UiColor.White });
            pc.Text("rendered once, drawn as a texture", 110, 62, new UiTextStyle { Size = 13, Color = Label });
            ctx.Renderer.Render(cmd, panel, pc, clear: true, clearColor: UiColor.Transparent);
            ctx.Canvas.Begin(gpu.Width, gpu.Height);
            Draw(ctx.Canvas, label);
            ctx.Canvas.Text("offscreen canvas (the world-space panel path), drawn back at 1x and 0.5x", 20, 878, label);
            ctx.Canvas.Image(panel, new UiRect(20, 900, 320, 120 * 0.8f), UiColor.White, 0, new Vector4(0, 0, 1, 0.8f), premultiplied: true);
            ctx.Canvas.Image(panel, new UiRect(360, 900, 160, 60), UiColor.White, premultiplied: true);
            ctx.Renderer.Render(cmd, gpu.Backbuffer, ctx.Canvas, clear: true, clearColor: Bg);
            gpu.EndFrame(path);
            UiSheetStats.Print("shapes", ctx);
        }

        static void Draw(UiCanvas c, UiTextStyle label)
        {
            // faint pixel grid to judge edges against
            for (int gx = 0; gx < 1600; gx += 40) c.Line(gx + 0.5f, 0, gx + 0.5f, 1000, 1, UiColor.Hex("#ffffff0a"), UiCap.Butt);
            for (int gy = 0; gy < 1000; gy += 40) c.Line(0, gy + 0.5f, 1600, gy + 0.5f, 1, UiColor.Hex("#ffffff0a"), UiCap.Butt);

            // --- row 1: rounded rectangles, tiny → huge, per-corner radii, borders
            float y0 = 30;
            c.Text("rounded rectangles (2 px → 300 px), per-corner radii, inside borders", 20, 8, label);
            float x = 20;
            foreach (var (w, h, r) in new[] { (2f, 2f, 1f), (4f, 4f, 1f), (8f, 6f, 2f), (16f, 12f, 4f), (40f, 30f, 8f), (90f, 60f, 16f) })
            {
                c.RoundRect(new UiRect(x, y0 + 60 - h / 2, w, h), r, A);
                x += w + 14;
            }
            c.RoundRect(new UiRect(x, y0, 300, 120), new UiCorners(0, 40, 8, 60), UiPaint.Linear(new Vector2(x, y0), B, new Vector2(x + 300, y0 + 120), E));
            x += 320;
            c.RoundRect(new UiRect(x, y0, 120, 120), 24, UiColor.Hex("#2a3142"), 1, C);
            c.RoundRect(new UiRect(x + 135, y0, 120, 120), 24, UiColor.Hex("#2a3142"), 4, D);
            c.RoundRect(new UiRect(x + 270, y0, 120, 120), 60, UiColor.Transparent, 10, A);
            c.RoundRect(new UiRect(x + 405, y0 + 30, 60, 60), 6, C, 0, default, soft: 12);   // soft edge (glow)

            // --- row 2: circles and rings
            y0 = 200;
            c.Text("circles r 0.75 → 70, rings 0.5 / 1 / 2 / 6 / 14 px", 20, y0 - 22, label);
            x = 20;
            foreach (var r in new[] { 0.75f, 1.5f, 3f, 6f, 12f, 30f, 70f })
            {
                c.Circle(x + r, y0 + 70, r, B);
                x += 2 * r + 14;
            }
            x += 10;
            foreach (var t in new[] { 0.5f, 1f, 2f, 6f, 14f })
            {
                c.Ring(x + 50, y0 + 70, 50, t, D);
                x += 114;
            }
            c.Circle(x + 70, y0 + 70, 70, UiPaint.Radial(new Vector2(x + 50, y0 + 50), 90, UiColor.Hex("#fff3b0"), UiColor.Hex("#ff5d73")), 3, UiColor.White);

            // --- row 3: arcs / wedges / wheel
            y0 = 380;
            c.Text("arcs: 8-wedge wheel (gap + rounded corners), pie, progress ring, conic gradient, tiny wheel", 20, y0 - 22, label);
            float cx = 110, cy = y0 + 100;
            for (int i = 0; i < 8; i++)
            {
                var col = i == 2 ? C : UiColor.Hex("#3a4560");
                c.Arc(cx, cy, 40, 95, i * 45 - 22.5f, i * 45 + 22.5f, col, gap: 6, cornerRadius: 6, border: i == 2 ? 0 : 1.5f, borderColor: UiColor.Hex("#7c8db5"));
            }
            c.Circle(cx, cy, 30, UiColor.Hex("#2a3142"), 2, B);
            cx = 330;
            c.Arc(cx, cy, 0, 95, 30, 140, A);
            c.Arc(cx, cy, 0, 95, 150, 390, UiColor.Hex("#3a4560"), gap: 4);
            cx = 540;
            c.Ring(cx, cy, 90, 12, UiColor.Hex("#2a3142"));
            c.Arc(cx, cy, 78, 90, 0, 250, UiPaint.Conic(new Vector2(cx, cy), 0, B, E), cornerRadius: 6);
            c.Text("69%", cx - 18, cy - 12, new UiTextStyle { Size = 22, Color = UiColor.White });
            cx = 760;
            c.Arc(cx, cy, 50, 95, 0, 360, UiPaint.Conic(new Vector2(cx, cy), 0, UiColor.Hex("#ff5d73"), UiColor.Hex("#5ac8fa")));
            cx = 900;
            for (int i = 0; i < 6; i++) c.Arc(cx, cy, 6, 16, i * 60, i * 60 + 60, i % 2 == 0 ? D : E, gap: 1.5f);
            cx = 960;
            for (int i = 0; i < 12; i++) c.Arc(cx + 120, cy, 60, 100, i * 30, i * 30 + 30, UiColor.Rgba(0.3f + i * 0.05f, 0.5f, 1 - i * 0.06f), gap: 3, cornerRadius: 3);

            // --- row 4: lines
            y0 = 600;
            c.Text("lines 0.3 → 16 px: butt, square, round caps; polyline; thin diagonals", 20, y0 - 22, label);
            x = 20;
            foreach (var t in new[] { 0.3f, 1f, 2f, 4f, 8f, 16f })
            {
                c.Line(x, y0 + 10, x + 140, y0 + 10 + t * 2, t, UiColor.White, UiCap.Butt);
                c.Line(x, y0 + 50, x + 140, y0 + 50, t, C, UiCap.Square);
                c.Line(x, y0 + 90, x + 140, y0 + 90 - t * 2, t, A, UiCap.Round);
                x += 170;
            }
            Span<Vector2> zig = stackalloc Vector2[9];
            for (int i = 0; i < 9; i++) zig[i] = new Vector2(1040 + i * 30, y0 + 20 + (i % 2) * 60);
            c.Polyline(zig, 5, UiPaint.Linear(new Vector2(1040, 0), B, new Vector2(1280, 0), E));
            for (int i = 0; i < 24; i++)
            {
                float a = i * MathF.PI / 24;
                c.Line(1400, y0 + 50, 1400 + MathF.Cos(a) * 80, y0 + 50 - MathF.Sin(a) * 80, 1, UiColor.Hex("#e0e6f0"));
            }

            // --- row 5: shadows and gradients
            y0 = 760;
            c.Text("soft shadows (blur 2 / 8 / 24, coloured), gradients: linear, radial, conic", 20, y0 - 22, label);
            x = 30;
            foreach (var b in new[] { 2f, 8f, 24f })
            {
                c.Shadow(new UiRect(x, y0 + 10, 130, 90), 14, b, UiColor.Hex("#000000b0"), 0, b * 0.5f);
                c.RoundRect(new UiRect(x, y0 + 10, 130, 90), 14, UiColor.Hex("#e8ecf4"));
                x += 180;
            }
            c.Shadow(new UiRect(x, y0 + 10, 130, 90), 45, 18, UiColor.Hex("#5ac8fac0"), 0, 0, 4);
            c.RoundRect(new UiRect(x, y0 + 10, 130, 90), 45, UiColor.Hex("#16324a"), 2, B);
            x += 190;
            c.RoundRect(new UiRect(x, y0, 160, 110), 12, UiPaint.Linear(new Vector2(x, y0), UiColor.Hex("#000000"), new Vector2(x + 160, y0), UiColor.Hex("#ffffff")));
            x += 180;
            c.RoundRect(new UiRect(x, y0, 160, 110), 12, UiPaint.Radial(new Vector2(x + 80, y0 + 55), 90, UiColor.Hex("#ffd166"), UiColor.Hex("#7a1fa2")));
            x += 180;
            c.Circle(x + 55, y0 + 55, 55, UiPaint.Conic(new Vector2(x + 55, y0 + 55), 0, UiColor.Hex("#ff0000"), UiColor.Hex("#0000ff")));

            // --- clips (right column)
            float px = 1320, py = 760;
            c.Text("clips: circle, nested, faded list", 1250, 740, label);
            c.PushClipCircle(px, py + 60, 60);
            for (int i = 0; i < 12; i++) c.Rect(new UiRect(px - 60 + i * 10, py, 5, 120), i % 2 == 0 ? A : C);
            c.PushClip(new UiRect(px - 30, py + 20, 90, 50), 14);
            c.Rect(new UiRect(px - 60, py, 120, 120), UiColor.Hex("#5ac8facc"));
            c.PopClip();
            c.PopClip();
            float lx = 1420, ly = 765;
            c.RoundRect(new UiRect(lx, ly, 150, 130), 10, UiColor.Hex("#262c3a"));
            c.PushClip(new UiRect(lx, ly, 150, 130), 10, new UiEdges(0, 24, 0, 24));
            for (int i = 0; i < 7; i++)
            {
                c.RoundRect(new UiRect(lx + 8, ly - 12 + i * 26, 134, 22), 6, i == 3 ? B : UiColor.Hex("#3a4560"));
                c.Text("Item " + (i + 1), lx + 16, ly - 10 + i * 26, new UiTextStyle { Size = 13, Color = UiColor.White });
            }
            c.PopClip();
        }
    }
}
