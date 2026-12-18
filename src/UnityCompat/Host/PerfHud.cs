using System;
using System.Numerics;
using Kettle.Input;
using Kettle.UI;

namespace Kettle.Compat
{
    /// <summary>F3 (or --perf-hud): frame time, draws, garbage and XR state in a glass panel, drawn with the native UI —
    /// its first in-game screen. Text is refreshed four times a second; the graph every frame (no per-frame garbage).</summary>
    public static class PerfHud
    {
        static bool open, installed;
        const int N = 180;
        static readonly float[] ms = new float[N];
        static int head;
        static float refresh;
        static string fpsText = "", detailText = "", xrText = "";
        static int lastGen0;
        static readonly Graph graph = new Graph();

        static readonly UiStyle panel = new UiStyle
        {
            Position = UiPosition.Anchored, Anchor = new Vector2(1, 0), Pivot = new Vector2(1, 0), Offset = new Vector2(-16, 56),
            Width = 300, Padding = new UiEdges(14, 10), Gap = 4, Radius = 14, Glass = true,
            Background = UiColor.Rgba(0.08f, 0.10f, 0.12f, 0.45f), BorderWidth = 1, BorderColor = UiColor.Rgba(1, 1, 1, 0.18f),
            ShadowColor = UiColor.Rgba(0, 0, 0, 0.35f), ShadowBlur = 18, ShadowOffset = new Vector2(0, 6), PointerTransparent = true,
        };
        static readonly UiStyle title = new UiStyle { Text = new UiTextStyle { Size = 13, Color = UiColor.Rgba(1, 1, 1, 0.6f) } };
        static readonly UiStyle big = new UiStyle { Text = new UiTextStyle { Size = 26, Color = UiColor.White } };
        static readonly UiStyle small = new UiStyle { Text = new UiTextStyle { Size = 13, Color = UiColor.Rgba(1, 1, 1, 0.85f), LineHeight = 1.25f } };
        static readonly UiStyle graphStyle = new UiStyle { Width = UiSize.Grow(), Height = 64, Radius = 6, Background = UiColor.Rgba(0, 0, 0, 0.25f) };

        public static void Install(EngineOptions o)
        {
            if (installed) return;
            installed = true;
            open = o != null && o.Extra.ContainsKey("perf-hud");
            HostSystems.AfterFrame += Tick;
            NativeUi.Draw += Draw;
        }

        static void Tick()
        {
            if (InputHub.Keys.Pressed[60] && !InputHub.GameKeyboardBlocked) open = !open;   // F3
            float dt = UnityEngine.Time.unscaledDeltaTime * 1000f;
            ms[head] = dt; head = (head + 1) % N;
            refresh -= dt / 1000f;
            if (!open || refresh > 0) return;
            refresh = 0.25f;
            float sum = 0, worst = 0;
            for (int i = 0; i < N; i++) { sum += ms[i]; worst = Math.Max(worst, ms[i]); }
            float avg = sum / N;
            int gen0 = GC.CollectionCount(0);
            var r = RenderBridge.Instance?.Renderer;
            fpsText = $"{1000f / Math.Max(0.01f, avg):0} fps  ·  {avg:0.0} ms";
            detailText = $"worst {worst:0.0} ms over 3 s\n{r?.DrawCallsLastFrame ?? 0} draws, {r?.ShadowDrawsLastFrame ?? 0} shadow draws\n{gen0 - lastGen0} GCs in the last ¼ s";
            lastGen0 = gen0;
            var xr = HostSystems.Gpu?.Xr;
            xrText = xr == null ? "" : $"XR: {xr.SystemName} · {xr.State} · {xr.EyeWidth}×{xr.EyeHeight} per eye · {xr.FramesSubmitted} frames";
        }

        static void Draw(Ui ui)
        {
            if (!open) return;
            ui.Begin("perf-hud", panel);
            ui.Label("title", "KETTLE · PERFORMANCE (F3)", title);
            ui.Label("fps", fpsText, big);
            ui.Custom("graph", -1, graphStyle, graph);
            ui.Label("detail", detailText, small);
            if (xrText.Length > 0) ui.Label("xr", xrText, small);
            ui.End();
        }

        sealed class Graph : IUiDrawable
        {
            readonly Vector2[] pts = new Vector2[N];
            public void Draw(UiCanvas c, in UiDrawContext ctx)
            {
                var r = ctx.Rect;
                const float top = 50f;   // ms at the top of the graph
                float y60 = r.Bottom - r.H * (16.67f / top), y90 = r.Bottom - r.H * (11.11f / top);
                c.Line(r.X + 4, y60, r.Right - 4, y60, 1, UiColor.Rgba(1, 0.8f, 0.3f, 0.5f), UiCap.Butt);
                c.Line(r.X + 4, y90, r.Right - 4, y90, 1, UiColor.Rgba(0.4f, 0.9f, 0.6f, 0.5f), UiCap.Butt);
                for (int i = 0; i < N; i++)
                {
                    float v = ms[(head + i) % N];
                    pts[i] = new Vector2(r.X + 4 + (r.W - 8) * i / (N - 1), r.Bottom - 3 - (r.H - 6) * Math.Min(1f, v / top));
                }
                c.Polyline(pts, 1.5f, UiColor.Rgba(0.55f, 0.8f, 1f, 1f));
            }
        }
    }
}
