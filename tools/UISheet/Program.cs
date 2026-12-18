using System;
using System.IO;
using Kettle;
using Kettle.Render;
using Kettle.UI;

// UISheet: renders Kettle UI's look-at-it sheets headless and writes PNGs.
//   dotnet run --project tools/UISheet -- [shapes|text|msdf|test|checks|all] [--out docs/status] [--window]
// shapes → ui-shapes.png, text → ui-text.png, msdf → ui-msdf.png (large distance-field text, generation time),
// test → ui-test-screen.png (+ allocation and draw-call figures),
// checks → layout / focus / input behaviour checks (PASS/FAIL lines; exit code 2 on failure)
namespace Kettle.UISheet
{
    public static unsafe class Program
    {
        public static int Main(string[] args)
        {
            string which = "all", outDir = "docs/status";
            bool window = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--out") outDir = args[++i];
                else if (args[i] == "--window") window = true;
                else if (!args[i].StartsWith("--")) which = args[i];
            }
            Log.Open("logs");
            try
            {
                using var gpu = new GpuDevice(!window, 1600, 1000, "Kettle UI sheets");
                using var uploads = new UploadRing(gpu);
                var text = new UiTextEngine(UiFontFamily.SystemSans(FindLiberation()));
                text.Add(UiFontFamily.SystemSans(FindLiberation(), bold: true));
                using var renderer = new UiRenderer(gpu, uploads, text);
                var canvas = new UiCanvas { TextEngine = text };
                var ctx = new SheetContext { Gpu = gpu, Uploads = uploads, Text = text, Renderer = renderer, Canvas = canvas };
                if (which == "all" || which == "shapes") ShapeSheet.Run(ctx, Path.Combine(outDir, "ui-shapes.png"));
                if (which == "all" || which == "text") TextSheet.Run(ctx, Path.Combine(outDir, "ui-text.png"));
                if (which == "all" || which == "msdf") MsdfSheet.Run(ctx, Path.Combine(outDir, "ui-msdf.png"));
                if (which == "all" || which == "test") TestScreen.Run(ctx, Path.Combine(outDir, "ui-test-screen.png"));
                if (which == "all" || which == "checks") { int failed = Checks.Run(text); if (failed > 0) return 2; }
                text.Dispose();
            }
            catch (Exception e)
            {
                Log.Exception(e, "UISheet");
                Console.Error.WriteLine(e);
                return 1;
            }
            return 0;
        }

        static string FindLiberation()
        {
            string p = Path.Combine(Environment.GetEnvironmentVariable("BARDS_ROOT") ?? Environment.GetEnvironmentVariable("KETTLE_BARDS") ?? @"C:\Projects\bards", "Assets", "TextMesh Pro", "Fonts", "LiberationSans.ttf");
            return File.Exists(p) ? p : null;
        }
    }

    public sealed class SheetContext
    {
        public GpuDevice Gpu;
        public UploadRing Uploads;
        public UiTextEngine Text;
        public UiRenderer Renderer;
        public UiCanvas Canvas;

        /// <summary>One frame: clear, draw the canvas, present (and capture when shot != null).</summary>
        public unsafe void Frame(Action<UiCanvas> draw, string shot, UiColor clear)
        {
            var cmd = Gpu.BeginFrame();
            Text.NewFrame();
            Canvas.Begin(Gpu.Width, Gpu.Height);
            draw(Canvas);
            Renderer.Render(cmd, Gpu.Backbuffer, Canvas, clear: true, clearColor: clear);
            Gpu.EndFrame(shot);
        }
    }
}
