using System;
using System.IO;
using System.Numerics;
using Kettle.Render;
using Kettle.UI;
using SDL;
using StbImageSharp;

namespace Kettle.UISheet
{
    /// <summary>The test screen from docs/UI.md: glass panels over a colourful backdrop, a scrolling list with faded
    /// edges, text at several sizes and in Japanese, a circular clip, a radial wheel; driven by scripted input
    /// (pad-style Down presses move focus through the list and scroll it, a mouse pointer hovers a wheel wedge while a
    /// second pointer holds a button). Measures allocations of steady frames.</summary>
    static class TestScreen
    {
        static readonly (string name, string jp, string time)[] Songs =
        {
            ("The Crossroads Inn", "十字路の宿", "2:48"), ("Lanterns Burning Low", "消えゆく灯り", "3:12"), ("North Road Reel", "北の道のリール", "1:56"),
            ("Howling Mountains", "吠える山々", "4:05"), ("The Ferryman's Waltz", "渡し守のワルツ", "3:30"), ("Copper Canyon", "銅の峡谷", "2:21"),
            ("Mistfen Lullaby", "霧沼の子守唄", "3:44"), ("Song of the Gate", "門の歌", "2:09"), ("Old Castle Stones", "古城の石", "3:58"),
            ("A Map in Verses", "詩の地図", "2:37"), ("Weavers of Wind", "風を織る者", "3:03"), ("The Last Ember", "最後の残り火", "4:20"),
            ("Bright Water", "輝く水", "2:15"), ("Market Day Jig", "市の日のジグ", "1:48"), ("Under the Ash Tree", "トネリコの下で", "3:26"),
            ("Homeward", "帰り道", "2:59"),
        };
        static readonly string[] Numbers = new string[Songs.Length];
        static readonly string[] WedgeGlyphs = { "火", "水", "風", "土", "光", "闇", "歌", "剣" };

        public static unsafe void Run(SheetContext ctx, string path)
        {
            var gpu = ctx.Gpu;
            for (int i = 0; i < Numbers.Length; i++) Numbers[i] = (i + 1).ToString();
            string stylePath = Path.Combine(AppContext.BaseDirectory, "test-screen.styles.json");
            var sheet = UiStyleSheet.Load(stylePath);
            var map = LoadTexture(gpu, Path.Combine(Environment.GetEnvironmentVariable("BARDS_ROOT") ?? Environment.GetEnvironmentVariable("KETTLE_BARDS") ?? @"C:\Projects\bards", "Assets", "World", "Overworld Map.png"));
            var ui = new Ui(ctx.Text, ctx.Canvas);
            var screen = new Screen(sheet, map);
            var input = new UiInput();
            // UI_SCALE=1.25: the same screen laid out in 1280x800 units and drawn at 1.25x (high-DPI path)
            float scale = float.TryParse(Environment.GetEnvironmentVariable("UI_SCALE"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var sc) ? sc : 1f;

            const int ShotFrame = 175, Total = 420;
            long allocStart = 0; int measureFrom = 240, measureTo = 400;
            int drawCalls = 0, instances = 0, passes = 0, blur = 0;
            double uiMs = 0; int uiFrames = 0;
            var sw = new System.Diagnostics.Stopwatch();
            for (int f = 0; f < Total; f++)
            {
                Script(f, input, ui);
                if (f == measureFrom) { GC.Collect(); allocStart = GC.GetAllocatedBytesForCurrentThread(); }
                long a0 = GC.GetAllocatedBytesForCurrentThread();
                var cmd = gpu.BeginFrame();
                long a1 = GC.GetAllocatedBytesForCurrentThread();
                sw.Restart();
                ui.Scale = scale;
                ui.BeginFrame(gpu.Width / scale, gpu.Height / scale, 1f / 60f, input);
                screen.Build(ui);
                ui.EndFrame();
                sw.Stop();
                long a2 = GC.GetAllocatedBytesForCurrentThread();
                if (f >= measureFrom && f < measureTo) { uiMs += sw.Elapsed.TotalMilliseconds; uiFrames++; }
                ctx.Renderer.Render(cmd, gpu.Backbuffer, ui.Canvas, clear: true, clearColor: UiColor.Black);
                if (f == ShotFrame) { drawCalls = ctx.Renderer.DrawCalls; instances = ctx.Renderer.Instances; passes = ctx.Renderer.RenderPasses; blur = ctx.Renderer.BlurPasses; }
                long a3 = GC.GetAllocatedBytesForCurrentThread();
                gpu.EndFrame(f == ShotFrame ? path : null);
                long a4 = GC.GetAllocatedBytesForCurrentThread();
                if (f >= measureFrom && f < measureTo && a4 != a0 && Environment.GetEnvironmentVariable("UI_ALLOC") == "1") Console.WriteLine($"  frame {f}: begin {a1 - a0} ui {a2 - a1} render {a3 - a2} end {a4 - a3}");
                if (f == measureTo - 1)
                {
                    long bytes = GC.GetAllocatedBytesForCurrentThread() - allocStart;
                    Console.WriteLine($"test screen: {bytes} bytes allocated over {measureTo - measureFrom} frames after warm-up (focus moving and list scrolling)");
                    Log.Info($"UISheet test screen: {bytes} bytes allocated over {measureTo - measureFrom} steady frames");
                }
            }
            Console.WriteLine($"test screen: {instances} instances, {drawCalls} draw calls = {drawCalls - blur} UI draws + {blur} backdrop-blur passes ({passes} render passes), {ui.NodeCount} elements, " +
                $"layout ran {ui.LayoutRuns} of {Total} frames, UI build+layout+draw-record {uiMs / Math.Max(1, uiFrames):0.000} ms/frame, focused '{ui.FocusedName}'");
            map.Dispose();
        }

        /// <summary>Scripted input: a pad presses Down to walk the list, a mouse hovers the wheel, a finger holds Play.</summary>
        static void Script(int f, UiInput input, Ui ui)
        {
            input.ClearPointers();
            input.ClearButtons();
            input.NavDevice = true;
            // pad: Down eleven times (frames 30..134), each press 4 frames long
            for (int k = 0; k < 11; k++) if (f >= 30 + k * 10 && f < 34 + k * 10) input.Down = true;
            // mouse resting over the wheel's second wedge (hover shows; it can't take focus from the pad)
            input.AddPointer(0, 1060, 230, false);
            // a second pointer (touch) holding the Play button down (pressed look), released after the shot
            if (f >= 150 && f < 200) input.AddPointer(7, 1450, 916, true);
            // after the shot: keep walking the list up and down (focus changes, list scrolls) for the allocation check
            if (f >= 240) { int p = (f - 240) % 40; if (p < 3) input.Down = ((f - 240) / 40) % 2 == 0; else if (p >= 20 && p < 23) input.Up = true; }
        }

        static unsafe GpuTexture LoadTexture(GpuDevice gpu, string path)
        {
            using var fs = File.OpenRead(path);
            var img = ImageResult.FromStream(fs, ColorComponents.RedGreenBlueAlpha);
            var t = GpuTexture.Create(gpu, SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D, SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM_SRGB,
                img.Width, img.Height, 1, 1, SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER);
            t.Upload(img.Data);
            return t;
        }

        /// <summary>The screen, described each frame. Styles are looked up once.</summary>
        sealed class Screen
        {
            readonly GpuTexture map;
            readonly UiStyle badgeNum, backdrop, songbook, title, subtitle, list, row, badge, rowText, songName, songJp, duration,
                typePanel, s12, s16, s24, s40, japanese, body, buttons, button, primary, wheel, wedge, minimap, minimapImage, minimapLabel, marker, hud, hudText, hudDot;
            readonly WheelDrawer wheelBase = new WheelDrawer();
            readonly WedgeDrawer[] wedges = new WedgeDrawer[8];

            public Screen(UiStyleSheet s, GpuTexture map)
            {
                this.map = map;
                backdrop = s["backdrop"]; songbook = s["songbook"]; title = s["title"]; subtitle = s["subtitle"]; list = s["list"]; row = s["row"];
                badge = s["badge"]; badgeNum = s["badgeNum"]; rowText = s["rowText"]; songName = s["songName"]; songJp = s["songJp"]; duration = s["duration"];
                typePanel = s["typePanel"]; s12 = s["size12"]; s16 = s["size16"]; s24 = s["size24"]; s40 = s["size40"]; japanese = s["japanese"]; body = s["body"];
                buttons = s["buttons"]; button = s["button"]; primary = s["primary"]; wheel = s["wheel"]; wedge = s["wedge"];
                minimap = s["minimap"]; minimapImage = s["minimapImage"]; minimapLabel = s["minimapLabel"]; marker = s["marker"];
                hud = s["hud"]; hudText = s["hudText"]; hudDot = s["hudDot"];
                for (int i = 0; i < 8; i++) wedges[i] = new WedgeDrawer { Index = i, Glyph = WedgeGlyphs[i] };
                // wedge boxes sit on the ring, at each wedge's middle
                wedgeStyles = new UiStyle[8];
                for (int i = 0; i < 8; i++)
                {
                    var st = wedge.Clone();
                    float a = i * 45 * MathF.PI / 180f;
                    st.Anchor = new Vector2(0.5f + MathF.Sin(a) * WedgeDrawer.Mid / 360f, 0.5f - MathF.Cos(a) * WedgeDrawer.Mid / 360f);
                    wedgeStyles[i] = st;
                }
            }
            readonly UiStyle[] wedgeStyles;

            public void Build(Ui ui)
            {
                // the colourful world behind everything (cover-fit)
                ui.Image("backdrop", map, backdrop, new Vector4(0, 0.1875f, 1, 0.8125f));

                ui.Begin("songbook", songbook);
                    ui.Label("title", "Songbook", title);
                    ui.Label("subtitle", "16 songs collected · 集めた歌", subtitle);
                    ui.Begin("list", list);
                    for (int i = 0; i < Songs.Length; i++)
                    {
                        ui.BeginButton("song", i, row);
                            ui.Begin("badge", badge); ui.Label("n", Numbers[i], badgeNum); ui.End();
                            ui.Begin("text", rowText);
                                ui.Label("name", Songs[i].name, songName);
                                ui.Label("jp", Songs[i].jp, songJp);
                            ui.End();
                            ui.Label("time", Songs[i].time, duration);
                        ui.End();
                    }
                    ui.End();
                ui.End();

                ui.Begin("hud", hud);
                    ui.Begin("dot", hudDot); ui.End();
                    ui.Label("day", "Day 3 · 朝 Morning · 12 bards online", hudText);
                ui.End();

                ui.Begin("minimap", minimap);
                    ui.Image("map", map, minimapImage);
                    ui.Begin("marker", marker); ui.End();
                    ui.Label("label", "北の森 · Northern Woods", minimapLabel);
                ui.End();

                ui.BeginCustom("wheel", -1, wheel, wheelBase);
                for (int i = 0; i < 8; i++) ui.Custom("wedge", i, wedgeStyles[i], wedges[i]);
                ui.End();

                ui.Begin("type", typePanel);
                    ui.Label("t40", "Bards — 40 px", s40);
                    ui.Label("t24", "Twenty-four pixel heading", s24);
                    ui.Label("t16", "Sixteen pixels: the quick brown fox jumps over the lazy dog.", s16);
                    ui.Label("t12", "Twelve pixels — small print for hints, legends and the fine details of a quest log.", s12);
                    ui.Label("jp", "吟遊詩人たちは歌で北への道を探す。", japanese);
                    ui.Label("body", "Glass panes blur what is behind them once per frame; the list fades at its edges only where there is more to scroll; the map is clipped by an anti-aliased circle.", body);
                    ui.Begin("buttons", buttons);
                        ui.Button("options", "Options", button);
                        ui.Button("quit", "Quit", button);
                        ui.Button("play", "Play", primary);
                    ui.End();
                ui.End();
            }
        }

        // The wheel: a glass disc (the element's own style) with a ring; each wedge is a focusable child drawn by WedgeDrawer.
        sealed class WheelDrawer : IUiDrawable
        {
            static readonly UiTextStyle Centre = new UiTextStyle { Size = 15, Color = UiColor.Hex("#c3cee2"), Align = UiTextAlign.Center };
            public void Draw(UiCanvas c, in UiDrawContext ctx)
            {
                var r = ctx.Rect;
                c.Ring(r.CenterX, r.CenterY, 62, 1.5f, UiColor.Hex("#ffffff40"));
                var t = c.TextEngine.Shape("Instruments", Centre);
                c.Text(t, r.CenterX - t.Width / 2, r.CenterY - t.Height / 2, Centre);
            }
        }

        sealed class WedgeDrawer : IUiDrawable
        {
            public const float Inner = 74, Outer = 168, Mid = (Inner + Outer) / 2;
            public int Index;
            public string Glyph;
            static readonly UiTextStyle Label = new UiTextStyle { Size = 26, Color = UiColor.White };
            static readonly UiColor Normal = UiColor.Hex("#ffffff14"), Hot = UiColor.Hex("#ffd166"), Edge = UiColor.Hex("#ffffff30");
            public void Draw(UiCanvas c, in UiDrawContext ctx)
            {
                var p = ctx.ParentRect;
                float a0 = Index * 45 - 22.5f, a1 = a0 + 45;
                bool hot = ctx.Hovered || ctx.Focused;
                if (hot)
                {
                    c.Arc(p.CenterX, p.CenterY, Inner - 2, Outer + 6, a0, a1, UiColor.Hex("#ffd16655"), gap: 6, cornerRadius: 10, soft: 10);
                    c.Arc(p.CenterX, p.CenterY, Inner, Outer + 4, a0, a1, UiPaint.Radial(p.Center, Outer + 4, UiColor.Hex("#ffb347"), Hot), gap: 6, cornerRadius: 10);
                }
                else c.Arc(p.CenterX, p.CenterY, Inner, Outer, a0, a1, Normal, gap: 6, cornerRadius: 10, border: 1, borderColor: Edge);
                var t = c.TextEngine.Shape(Glyph, Label);
                var r = ctx.Rect;
                c.Text(t, r.CenterX - t.Width / 2, r.CenterY - t.Height / 2, Label, hot ? UiColor.Hex("#2a1a00") : UiColor.White);
            }
        }
    }
}
