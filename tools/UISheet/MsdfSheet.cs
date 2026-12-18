using System;
using System.Diagnostics;
using System.Numerics;
using Kettle.Render;
using Kettle.UI;
using SDL;

namespace Kettle.UISheet
{
    /// <summary>Large distance-field text: the multi-channel field (sharp corners) against the true-distance channel
    /// alone (what a single-channel SDF gives: corners rounded), an outline and a glow at large size, the raw cells,
    /// and the generation time per glyph.</summary>
    static class MsdfSheet
    {
        const string Big = "AWMg&@";

        public static unsafe void Run(SheetContext ctx, string path)
        {
            const string Latin = "!\"#$%&'()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_`abcdefghijklmnopqrstuvwxyz{|}~";
            const string Japanese = "吟遊詩人たちは北への道を歌で探す日本語の文章も英語と混ぜて表示できます十字路の宿消えゆく灯り";
            var jpFont = ctx.Text.DefaultFamily.Fonts.Length > 1 ? ctx.Text.DefaultFamily.Fonts[1] : ctx.Text.DefaultFamily.Primary;
            var lat = Bench(ctx.Text.Atlas, ctx.Text.DefaultFamily.Primary, Latin);
            var jp = Bench(ctx.Text.Atlas, jpFont, Japanese);
#if DEBUG
            const string build = "Debug build";
#else
            const string build = "Release build";
#endif
            string bench = $"generation per glyph at {GlyphAtlas.SdfBaseSize:0} px + {GlyphAtlas.SdfPadding} px padding ({build}, fastest of 15): " +
                $"Latin ({lat.n}) {lat.mean:0.000} ms mean, {lat.max:0.000} max; Japanese ({jp.n}) {jp.mean:0.000} mean, {jp.max:0.000} max. " +
                $"stb_truetype's single-channel SDF it replaces: {lat.stb:0.000} / {jp.stb:0.000} ms mean";
            Console.WriteLine("msdf: " + bench);
            Log.Info("UISheet msdf: " + bench);

            // raw cells of two glyphs (RGB = the three channels, then A = true distance as grey)
            var font = ctx.Text.DefaultFamily.Primary;
            var atlas = ctx.Text.Atlas;
            int sM = atlas.Msdf(font, font.GlyphIndex('M')), sAmp = atlas.Msdf(font, font.GlyphIndex('&'));
            var gM = atlas[sM]; var gA = atlas[sAmp];
            int cw = gM.W + gA.W, ch = Math.Max(gM.H, gA.H);
            var raw = new byte[cw * 2 * ch * 4];
            void Copy(AtlasGlyph g, int dx, bool alpha)
            {
                for (int y = 0; y < g.H; y++)
                    for (int x = 0; x < g.W; x++)
                    {
                        int s = ((g.Y + y) * atlas.Size + g.X + x) * 4, d = (y * cw * 2 + dx + x) * 4;
                        if (alpha) { raw[d] = raw[d + 1] = raw[d + 2] = atlas.Pixels[s + 3]; }
                        else { raw[d] = atlas.Pixels[s]; raw[d + 1] = atlas.Pixels[s + 1]; raw[d + 2] = atlas.Pixels[s + 2]; }
                        raw[d + 3] = 255;
                    }
            }
            Copy(gM, 0, false); Copy(gA, gM.W, false); Copy(gM, cw, true); Copy(gA, cw + gM.W, true);
            using var cells = GpuTexture.Create(ctx.Gpu, SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D, SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM, cw * 2, ch, 1, 1, SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER);
            cells.Upload(raw);

            ctx.Frame(c => Draw(c, ctx.Text, cells, cw * 2, ch, bench), path, UiColor.Hex("#1b1f2a"));
            ctx.Text.TrueDistanceOnly = false;
            UiSheetStats.Print("msdf", ctx);
            Console.WriteLine($"msdf: atlas made {atlas.MsdfGlyphs} distance-field glyphs in {atlas.MsdfMilliseconds:0.0} ms (max {atlas.MsdfMaxMilliseconds:0.000} ms), " +
                $"{atlas.MsdfCorrectedTexels} texels clash-corrected");
        }

        // per glyph the fastest of 15 (the generator's own time, not the machine's other work); the same for
        // stb_truetype's single-channel SDF (what the atlas used before)
        static (double mean, double max, int n, double stb) Bench(GlyphAtlas atlas, UiFont font, string chars)
        {
            double total = 0, max = 0, stb = 0; int n = 0;
            float scale = font.ScaleFor(GlyphAtlas.SdfBaseSize);
            foreach (var ch in chars)
            {
                int gi = font.GlyphIndex(ch);
                if (gi == 0) continue;
                double t = atlas.TimeMsdf(font, gi, 15);
                total += t; max = Math.Max(max, t); n++;
                double best = double.MaxValue;
                for (int i = 0; i < 15; i++)
                {
                    long t0 = Stopwatch.GetTimestamp();
                    font.Sdf(gi, scale, GlyphAtlas.SdfPadding, 128, 16, out _, out _, out _, out _);
                    best = Math.Min(best, Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
                }
                stb += best;
            }
            return (total / Math.Max(1, n), max, n, stb / Math.Max(1, n));
        }

        static void Draw(UiCanvas c, UiTextEngine text, GpuTexture cells, int cw, int ch, string bench)
        {
            var label = new UiTextStyle { Size = 14, Color = UiColor.Hex("#8f9bb3") };
            var big = new UiTextStyle { Size = 200, Color = UiColor.Hex("#eef2f8"), Wrap = false };
            float y = 8;
            c.Text("multi-channel (median of RGB): corners stay sharp at 200 px from a 48 px cell", 20, y, label);
            text.TrueDistanceOnly = false;
            c.Text(Big, 20, y + 10, big);
            y += 280;
            c.Text("single-channel (the true-distance channel alone, as the old SDF): corners rounded", 20, y, label);
            text.TrueDistanceOnly = true;
            c.Text(Big, 20, y + 10, big);
            text.TrueDistanceOnly = false;
            y += 285;

            c.Text("outline 4 px (outer edge from the true distance), glow, 120 px; Japanese 96 px", 20, y, label);
            y += 16;
            c.Text("Kettle", 20, y, new UiTextStyle { Size = 120, Color = UiColor.Hex("#ffd166"), OutlineWidth = 4, OutlineColor = UiColor.Hex("#3b1d00"), Wrap = false });
            c.Text("Glow", 420, y, new UiTextStyle { Size = 120, Color = UiColor.Hex("#e0f7ff"), ShadowColor = UiColor.Hex("#5ac8fa"), ShadowOffset = Vector2.Zero, ShadowBlur = 10, Wrap = false });
            c.Text("吟遊詩人", 720, y + 10, new UiTextStyle { Size = 96, Color = UiColor.White, Wrap = false });
            y += 175;

            float scale = 4;
            float w = cw * scale, h = ch * scale;
            if (h > 1000 - y - 30) { scale = (1000 - y - 30) / ch; w = cw * scale; h = ch * scale; }
            c.Text($"raw cells of M and & ({GlyphAtlas.SdfBaseSize:0} px, {GlyphAtlas.SdfPadding} px padding), RGB then alpha (true distance), {scale:0.#}x", 20, y, label);
            y += 20;
            c.Image(cells, new UiRect(20, y, w, h), UiColor.White);

            // small sizes: exact-size raster (what plain text below 30 px uses), the multi-channel field, the true distance
            float sx = 20 + w + 30, sy = y - 20;
            c.Text("small sizes: raster / multi-channel field / true distance alone", sx, sy, label);
            sy += 22;
            foreach (var size in new[] { 9f, 11f, 13f, 16f, 20f })
            {
                var st = new UiTextStyle { Size = size, Color = UiColor.Hex("#eef2f8"), Wrap = false };
                var sdf = st.Clone(); sdf.ForceSdf = true;
                c.Text("AWMg&@ Quick", sx, sy, st);
                c.Text("AWMg&@ Quick", sx + 220, sy, sdf);
                text.TrueDistanceOnly = true;
                c.Text("AWMg&@ Quick", sx + 440, sy, sdf);
                text.TrueDistanceOnly = false;
                sy += size * 1.45f + 4;
            }
            c.Text(bench, sx, sy + 10, label, 1600 - sx - 20);
        }
    }
}
