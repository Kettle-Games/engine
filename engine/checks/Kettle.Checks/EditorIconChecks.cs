using System.Numerics;
using Kettle.Platform;
using Kettle.Shells;
using Kettle.UI;

namespace Kettle.Checks;

/// <summary>The icons (EditorSpec §5): every SVG in docs/editor-look/icons has an <see cref="Icon"/> and reads; baked
/// into the font's atlas at each size, they draw as one tinted quad with no allocation; a sheet of them all.</summary>
static partial class EditorChecks
{
    [Check("editor-icons", Order = 52)]
    static void IconSet()
    {
        // one enum entry per file, the same files as the spec's folder
        var files = Directory.GetFiles(Paths.Of("../docs/editor-look/icons"), "*.svg").Select(f => Path.GetFileNameWithoutExtension(f)).OrderBy(n => n).ToArray();
        var names = Enum.GetValues<Icon>().Skip(1).Select(Icons.FileName).OrderBy(n => n).ToArray();
        Expect.Equal(string.Join(",", files), string.Join(",", names), "one Icon per file in docs/editor-look/icons");
        foreach (var f in files)
            Expect.Equal(Svg(Paths.Of($"../docs/editor-look/icons/{f}.svg")), Svg(Paths.Of($"shells/Common/Kettle.Shell/Icons/{f}.svg")),
                         f + ".svg: the shell's copy matches the spec's");

        // line endings aside (a Windows checkout may give one copy CRLF)
        static string Svg(string path) => File.ReadAllText(path).Replace("\r\n", "\n").Trim();
        var images = Icons.Images;
        Expect.Equal(files.Length, images.Length, "every icon read");
        int Covered(byte[] cov) => cov?.Count(b => b > 127) ?? 0;
        foreach (var img in images)
        {
            var big = img.Bake(24, false, 1);
            Expect.That(Covered(big) > 12, img.Name + " draws something at 24 px");
            var small = img.Bake(12, false, Icons.StrokeScale(12));
            Expect.That(Covered(small) > 4, img.Name + " draws something at 12 px");
        }
        UiVectorImage Img(Icon i) => images[(int)i - 1];
        // the exceptions: play filled, theme half filled, colliders dashed, the remote cursor with a white edge
        byte At(byte[] cov, int px, float x, float y) => cov[(int)(y * px) * px + (int)(x * px)];
        var play = Img(Icon.Play).Bake(24, false, 1);
        Expect.That(At(play, 24, 0.45f, 0.5f) == 255, "play is filled inside");
        var theme = Img(Icon.Theme).Bake(24, false, 1);
        Expect.That(At(theme, 24, 0.6f, 0.5f) == 255 && At(theme, 24, 0.4f, 0.5f) == 0, "theme: the right half filled, the left open");
        Expect.That(Img(Icon.Colliders).Parts.Exists(p => p.Dash is { Length: 2 }), "colliders has its dashed rect");
        Expect.That(Img(Icon.CursorRemote).HasWhite && !Img(Icon.Play).HasWhite, "the remote cursor has a white edge layer");
        var arc = Img(Icon.History).Bake(24, false, 1);
        Expect.That(At(arc, 24, 0.5f, 0.5f - 8.5f / 24) > 100 && At(arc, 24, 0.5f, 0.5f + 8.5f / 24) > 100, "history's circle passes top and bottom");
        // the size rule thickens small strokes
        Expect.That(Covered(Img(Icon.Add).Bake(12, false, Icons.StrokeScale(12))) > Covered(Img(Icon.Add).Bake(12, false, 1)), "12 pt strokes are thicker");
        Expect.That(MathF.Abs((2.6f / 1.8f) - (Icons.StrokeScale(12))) < 1e-4f, "12 → 2.6");
        Expect.That(MathF.Abs((1) - (Icons.StrokeScale(18))) < 1e-4f, "18 → 1.8");

        // baked with the font: each at each size, at 1x and 2x
        foreach (float scale in new[] { 1f, 2f })
        {
            var font = UiFont.LoadSystem(scale: scale, sprites: Icons.Sprites);
            if (font == null) { Log.Warn("no font: icon atlas not checked"); return; }
            Expect.That(font.HasSprites, "the font baked the icons");
            for (int i = 0; i < images.Length; i++)
                foreach (float s in Icons.Sizes)
                {
                    var g = font.Sprite(i, 0, s);
                    Expect.That(MathF.Abs((MathF.Round(s * scale) / scale) - (g.W)) < 1e-4f, $"{images[i].Name} at {s} pt, {scale}x");
                }
            Expect.Equal(0f, font.Sprite((int)Icon.Play - 1, 1, 13).W, "no white layer where there's none");
            Expect.That(MathF.Abs((MathF.Round(13 * scale) / scale) - (font.Sprite((int)Icon.Play - 1, 0, 13.3f).W)) < 1e-4f, "an in-between size draws the nearest");
            Note.Add($"{scale}x atlas {font.AtlasSize} px");

            var c = new UiCanvas(font);
            void Frame()
            {
                c.Begin(800, 600);
                for (int i = 1; i <= images.Length; i++) Icons.Draw(c, (Icon)i, new Vector2(20 + i * 10, 40), 13 + i % 5, Color.white);
            }
            Frame();
            Expect.Equal(images.Length + 1, c.Quads, "a quad per icon (two for the remote cursor)");
            for (int i = 0; i < 5; i++) Frame();
            // a frame at a time, so a failure says which frames allocated and what else ran (Mac CI once: 1792 B)
            // Windows CI once: 6672 B in one frame of the 100 (frame 36), no JIT, exceptions or collections on the
            // thread: a one-off inside the runtime, not drawing. A per-frame allocation shows in every window, so a
            // window that allocated gets a second one, and only a second that allocates too fails.
            var perFrame = new long[100];
            string first = null;
            for (int window = 0; window < 2; window++)
            {
                long bytes = 0;
                AllocProbe.Reset();
                for (int i = 0; i < perFrame.Length; i++)
                {
                    AllocProbe.Start();
                    Frame();
                    bytes += perFrame[i] = AllocProbe.Stop();
                }
                if (bytes == 0) break;
                var which = new List<string>();
                for (int i = 0; i < perFrame.Length; i++) if (perFrame[i] != 0) which.Add($"frame {i}: {perFrame[i]} B");
                string said = $"{bytes} B over 100 frames ({string.Join(", ", which)}; {AllocProbe.Describe()})";
                if (first != null) throw new CheckFailed($"drawing icons allocates nothing: {first}, then again {said}");
                first = said;
                Note.Add($"{scale}x: a one-off {bytes} B in the first 100 frames, none in the next");
            }
        }
        Sheet(images);
    }

    /// <summary>docs/status/editor/icons.png: every icon at 24, 16 and 12 pt, twice size (pale on blue-grey; the remote cursor's edge white), from the
    /// same bake the atlas holds.</summary>
    static void Sheet(UiVectorImage[] images)
    {
        const int cols = 8, cellW = 124, cellH = 60, z = 2;
        int rows = (images.Length + cols - 1) / cols, w = cols * cellW, h = rows * cellH;
        var px = new byte[w * h * 4];
        for (int i = 0; i < px.Length; i += 4) { px[i] = 0x2B; px[i + 1] = 0x33; px[i + 2] = 0x40; px[i + 3] = 255; }
        void Put(byte[] cov, int n, int x0, int y0, (byte r, byte g, byte b) ink)
        {
            if (cov == null) return;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    int a = cov[y * n + x];
                    if (a == 0) continue;
                    int o = ((y0 + y) * w + x0 + x) * 4;
                    px[o] = (byte)((ink.r * a + px[o] * (255 - a)) / 255);
                    px[o + 1] = (byte)((ink.g * a + px[o + 1] * (255 - a)) / 255);
                    px[o + 2] = (byte)((ink.b * a + px[o + 2] * (255 - a)) / 255);
                }
        }
        for (int i = 0; i < images.Length; i++)
        {
            int cx = i % cols * cellW, cy = i / cols * cellH, x = cx + 6;
            foreach (int pt in new[] { 24, 16, 12 })
            {
                int n = pt * z, y = cy + (cellH - n) / 2;
                Put(images[i].Bake(n, false, Icons.StrokeScale(pt)), n, x, y, (0xDD, 0xE8, 0xFF));
                Put(images[i].Bake(n, true, Icons.StrokeScale(pt)), n, x, y, (255, 255, 255));
                x += n + 4;
            }
        }
        Directory.CreateDirectory(Paths.Of("docs/status/editor"));
        GpuDevice.WritePng(Paths.Of("docs/status/editor/icons.png"), px, w, h);
    }
}
