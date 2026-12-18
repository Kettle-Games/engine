using System.Numerics;
using Kettle.UI;

namespace Kettle.UISheet
{
    /// <summary>Text from 9 to 96 px (raster below ~30 px, distance field above), outline / shadow / glow, a wrapped
    /// paragraph with alignments, Japanese through the fallback chain, ellipsis.</summary>
    static class TextSheet
    {
        const string Pangram = "Bards sing: “Quick wafting zephyrs vex bold Jim” — AVA Ty fi 0123456789";
        const string Paragraph = "The bards gathered at the crossroads inn, trading verses until the lanterns burned low. Each song carried a piece of the map, and only together could they find the way north.";
        const string Japanese = "吟遊詩人たちは北への道を歌で探す。日本語の文章も、英語と混ぜて表示できます (Mixed text)。";

        public static unsafe void Run(SheetContext ctx, string path)
        {
            var bg = UiColor.Hex("#1b1f2a");
            // button-prompt icons, drawn by the UI itself into a texture, then used inline in rich text
            using var icons = Kettle.Render.GpuTexture.CreateTarget(ctx.Gpu, 256, 64, Kettle.Render.GpuDevice.BackbufferFormat, sampled: true, name: "UiIcons");
            var ic = new UiCanvas { TextEngine = ctx.Text };
            var cmd = ctx.Gpu.BeginFrame();
            ic.Begin(256, 64);
            var letter = new UiTextStyle { Size = 34, Color = UiColor.White, FontName = "Sans Bold", ForceSdf = true };
            string[] names = { "pad-a", "pad-b", "pad-x", "pad-y" }, letters = { "A", "B", "X", "Y" };
            UiColor[] cols = { UiColor.Hex("#3fb950"), UiColor.Hex("#f85149"), UiColor.Hex("#388bfd"), UiColor.Hex("#e3b341") };
            for (int i = 0; i < 4; i++)
            {
                float cx = i * 64 + 32;
                ic.Circle(cx, 32, 29, UiColor.Hex("#1b1f2a"), 4, cols[i]);
                var t = ctx.Text.Shape(letters[i], letter);
                ic.Text(t, cx - t.Width / 2, 32 - t.Height / 2, letter, cols[i]);
                ctx.Text.RegisterIcon(new UiIcon { Name = names[i], Texture = icons, Uv = new Vector4(i / 4f, 0, (i + 1) / 4f, 1), Premultiplied = true });
            }
            ctx.Renderer.Render(cmd, icons, ic, clear: true, clearColor: UiColor.Transparent);
            ctx.Gpu.EndFrame();
            ctx.Frame(Draw, path, bg);
            UiSheetStats.Print("text", ctx);
        }

        static void Draw(UiCanvas c)
        {
            var label = new UiTextStyle { Size = 12, Color = UiColor.Hex("#8f9bb3") };
            // sizes
            float y = 12;
            foreach (var size in new[] { 9f, 10f, 11f, 12f, 13f, 14f, 16f, 18f, 20f, 24f, 28f, 32f, 40f, 48f, 64f, 96f })
            {
                var st = new UiTextStyle { Size = size, Color = UiColor.Hex("#eef2f8"), Wrap = false };
                c.Text(size + "px", 12, y + size * 0.25f, label);
                c.Text(Pangram, 60, y, st, 960);
                y += size * 1.38f + 2;
            }

            // effects
            float x = 1040; y = 20;
            c.Text("outline, shadow, soft shadow, glow", x, y - 8, label);
            y += 10;
            c.Text("Outline 2px", x, y, new UiTextStyle { Size = 40, Color = UiColor.Hex("#ffd166"), OutlineWidth = 2, OutlineColor = UiColor.Hex("#3b1d00") });
            y += 56;
            c.Text("Outline thin 14px", x, y, new UiTextStyle { Size = 14, Color = UiColor.White, OutlineWidth = 1, OutlineColor = UiColor.Hex("#c2185b") });
            y += 26;
            c.Text("Hard shadow", x, y, new UiTextStyle { Size = 36, Color = UiColor.White, ShadowColor = UiColor.Hex("#000000c0"), ShadowOffset = new Vector2(2, 3) });
            y += 50;
            c.Text("Soft shadow", x, y, new UiTextStyle { Size = 36, Color = UiColor.White, ShadowColor = UiColor.Hex("#000000e0"), ShadowOffset = new Vector2(0, 4), ShadowBlur = 5 });
            y += 52;
            c.Text("Glow", x, y, new UiTextStyle { Size = 48, Color = UiColor.Hex("#e0f7ff"), ShadowColor = UiColor.Hex("#5ac8fa"), ShadowOffset = Vector2.Zero, ShadowBlur = 8 });
            y += 70;

            // paragraph: left / centre / right in boxes
            c.Text("wrapping at 250 px: left, centre, right", x, y - 4, label);
            y += 12;
            var box = UiColor.Hex("#ffffff14");
            foreach (var al in new[] { UiTextAlign.Left, UiTextAlign.Center })
            {
                var st = new UiTextStyle { Size = 14, Color = UiColor.Hex("#dfe6f0"), Align = al, LineHeight = 1.05f };
                var t = c.TextEngine.Shape(Paragraph, st, 250);
                c.RoundRect(new UiRect(x - 6, y - 4, 262, t.Height + 8), 6, box);
                c.Text(t, x, y, st);
                x += 275;
            }
            x = 1040; y += 150;
            {
                var st = new UiTextStyle { Size = 14, Color = UiColor.Hex("#dfe6f0"), Align = UiTextAlign.Right };
                var t = c.TextEngine.Shape(Paragraph, st, 250);
                c.RoundRect(new UiRect(x - 6, y - 4, 262, t.Height + 8), 6, box);
                c.Text(t, x, y, st);
            }
            // dark on light
            {
                float bx = x + 275;
                var st = new UiTextStyle { Size = 13, Color = UiColor.Hex("#1b1f2a") };
                var t = c.TextEngine.Shape(Paragraph, st, 250);
                c.RoundRect(new UiRect(bx - 6, y - 4, 262, t.Height + 8), 6, UiColor.Hex("#f4f1ea"));
                c.Text(t, bx, y, st);
            }
            y += 150;

            // Japanese
            c.Text("Japanese via the fallback chain (wrapping with kinsoku), 16 / 24 px", x, y - 4, label);
            y += 12;
            {
                var st = new UiTextStyle { Size = 16, Color = UiColor.White };
                var t = c.TextEngine.Shape(Japanese, st, 520);
                c.Text(t, x, y, st);
                y += t.Height + 6;
                var st2 = new UiTextStyle { Size = 24, Color = UiColor.Hex("#ffd166"), OutlineWidth = 1.5f, OutlineColor = UiColor.Hex("#40220a") };
                var t2 = c.TextEngine.Shape("吟遊詩人の物語", st2);
                c.Text(t2, x, y, st2);
                y += t2.Height + 14;
            }

            // rich text
            c.Text("rich text: colour spans, inline icons (wrap with the words)", x, y - 4, label);
            y += 12;
            {
                var st = new UiTextStyle { Size = 18, Color = UiColor.White, RichText = true };
                var t = c.TextEngine.Shape("Press <icon=pad-a> to sing, <icon=pad-b> to go back, <icon=pad-x> <icon=pad-y> to change verse. <color=#ffd166>Gold</color> earned: <color=#7bd88f>+120</color>", st, 520);
                c.Text(t, x, y, st);
                y += t.Height + 14;
            }

            // ellipsis
            c.Text("ellipsis: one line in 220 px; two lines max in 250 px", x, y - 4, label);
            y += 12;
            {
                var st = new UiTextStyle { Size = 16, Color = UiColor.White, Wrap = false };
                c.RoundRect(new UiRect(x - 4, y - 2, 228, 26), 5, box);
                c.Text("A very long quest title that doesn't fit", x, y, st, 220);
                var st2 = new UiTextStyle { Size = 14, Color = UiColor.White, MaxLines = 2 };
                var t = c.TextEngine.Shape(Paragraph, st2, 250);
                c.RoundRect(new UiRect(x + 240, y - 2, 258, t.Height + 4), 5, box);
                c.Text(t, x + 244, y, st2);
            }
        }
    }

    static class UiSheetStats
    {
        public static void Print(string name, SheetContext ctx) =>
            System.Console.WriteLine($"{name}: {ctx.Renderer.Instances} instances, {ctx.Renderer.DrawCalls} draws, {ctx.Renderer.RenderPasses} passes, atlas {ctx.Text.Atlas.GlyphCount} glyphs");
    }
}
