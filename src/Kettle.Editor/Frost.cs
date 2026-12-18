using System;
using System.Numerics;
using ImGuiNET;
using Kettle.Render;
using Kettle.UI;

namespace Kettle.Editor
{
    /// <summary>
    /// The editor's frosted glass (docs/EditorLook.md): once a frame, after the game has drawn, the frame is blurred with
    /// Kettle.UI's backdrop chain; every editor panel then shows that blur through its rounded shape, tinted by the theme,
    /// with a soft shadow and a thin light edge. Themes without glass get the same shapes, solid.
    /// </summary>
    public static unsafe class Frost
    {
        static UiRenderer blur;
        static IntPtr id;
        static bool on;

        /// <summary>Blurs the frame as it is now (call after the game has drawn, before the editor draws).</summary>
        public static void Prepare(GpuDevice gpu, UploadRing uploads, ImGuiBackend ui, bool desktop)
        {
            var t = Theme.Current;
            on = false;
            if (!t.Glass || !desktop) return;
            try
            {
                blur ??= new UiRenderer(gpu, uploads, null);
                blur.BlurOffset = t.BlurSpread;
                var tex = blur.BlurOf(gpu.Cmd, gpu.Backbuffer);
                if (id == IntPtr.Zero) id = ui.Register(tex); else ui.Update(id, tex);
                ui.SetLinear(id, t.Saturate);
                on = true;
            }
            catch (Exception e) { Log.Exception(e, "editor frost (panels stay solid)"); t.Glass = false; }
        }

        /// <summary>Whether last frame's blur is there to show (the first frame and VR draw solid panels).</summary>
        public static bool Available => on && id != IntPtr.Zero && Theme.Current.Glass;

        /// <summary>Draws a panel's background: shadow, frost (or solid), tint, edge. Draws outside the current clip.</summary>
        public static void Panel(ImDrawListPtr dl, Vector2 min, Vector2 max, float radius, Vector4? tint = null, bool shadow = true)
        {
            var t = Theme.Current;
            float s = EditorApp.Scale;
            dl.PushClipRectFullScreen();
            if (shadow && t.Shadow.W > 0)
            {
                // a soft drop shadow from a few widening layers (0 8px 30px in the mockups)
                const int layers = 6;
                for (int i = 0; i < layers; i++)
                {
                    float g = (i + 1) * 4f * s, a = t.Shadow.W * (1f - i / (float)layers) * 0.45f;
                    var off = new Vector2(0, 7f * s);
                    dl.AddRectFilled(min - new Vector2(g * 0.6f) + off, max + new Vector2(g * 0.6f) + off, Theme.U32(new Vector4(t.Shadow.X, t.Shadow.Y, t.Shadow.Z, a / layers * 2f)), radius + g * 0.6f);
                }
            }
            var fill = tint ?? t.Panel;
            if (Available)
            {
                var ds = ImGui.GetIO().DisplaySize;
                dl.AddImageRounded(id, min, max, min / ds, max / ds, Theme.U32(Vector4.One), radius);
                dl.AddRectFilled(min, max, Theme.U32(fill), radius);
            }
            else dl.AddRectFilled(min, max, Theme.U32(t.Glass ? Opaque(fill) : fill), radius);
            // the light edge: brighter along the top (inset 0 1px 0 rgba(255,255,255,.2))
            dl.AddRect(min, max, Theme.U32(Theme.WithAlpha(t.Highlight, 0.45f)), radius, ImDrawFlags.None, 1f);
            dl.AddLine(new Vector2(min.X + radius * 0.8f, min.Y + 0.5f), new Vector2(max.X - radius * 0.8f, min.Y + 0.5f), Theme.U32(t.Highlight), 1f);
            dl.PopClipRect();
        }

        /// <summary>Without the blur behind it a see-through tint would read as a hole: make it mostly opaque.</summary>
        static Vector4 Opaque(Vector4 c) => new Vector4(c.X, c.Y, c.Z, Math.Max(c.W, 0.88f));

        // ------------------------------------------------------------------ panels

        /// <summary>A frosted editor panel: an ImGui window without ImGui's title bar, its background drawn by
        /// <see cref="Panel"/>, its title in the bold face with a close button. End it with ImGui.End() as usual.</summary>
        /// <summary>The panel menu's button (⋯) was clicked in the last <see cref="BeginPanel"/>.</summary>
        public static bool MenuClicked;

        public static bool BeginPanel(string name, ref bool open, ImGuiWindowFlags flags = 0, string subtitle = null, bool titled = true, bool menu = false)
        {
            MenuClicked = false;
            bool visible = ImGui.Begin(name, ref open, flags | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoCollapse);
            if (!visible) return false;
            var dl = ImGui.GetWindowDrawList();
            var p = ImGui.GetWindowPos();
            Panel(dl, p, p + ImGui.GetWindowSize(), ImGui.GetStyle().WindowRounding);
            if (!titled) return true;   // the panel draws its own header (the inspector: the object's name)
            int hash = name.IndexOf("##", StringComparison.Ordinal);
            var title = hash >= 0 ? name.Substring(0, hash) : name;
            ImGui.PushFont(ImGuiBackend.BoldFont);
            ImGui.TextUnformatted(title);
            ImGui.PopFont();
            if (subtitle != null) { ImGui.SameLine(); ImGui.TextDisabled(subtitle); }
            // close: a small round button at the top right
            float bs = ImGui.GetFrameHeight();
            if (menu)
            {
                // the panel's menu (pin, dock, float): a quiet ⋯ beside the close button
                ImGui.SameLine(ImGui.GetWindowWidth() - ImGui.GetStyle().WindowPadding.X - bs * 2 - 4);
                var mp = ImGui.GetCursorScreenPos();
                if (ImGui.InvisibleButton("##menu" + name, new Vector2(bs, bs))) MenuClicked = true;
                bool hov = ImGui.IsItemHovered();
                if (hov) dl.AddCircleFilled(mp + new Vector2(bs * 0.5f), bs * 0.5f, Theme.U32(Theme.Current.ControlHover));
                Icons.Draw(dl, Icon.More, mp + new Vector2(bs * 0.5f), bs * 0.32f, Theme.U32(hov ? Theme.Current.Text : Theme.Current.TextDim));
                if (hov) ImGui.SetTooltip("Keep open, dock or float");
            }
            ImGui.SameLine(ImGui.GetWindowWidth() - ImGui.GetStyle().WindowPadding.X - bs);
            if (CloseButton("##close" + name, bs)) open = false;
            ImGui.Spacing();
            return true;
        }

        public static bool CloseButton(string id, float size)
        {
            var pos = ImGui.GetCursorScreenPos();
            bool pressed = ImGui.InvisibleButton(id, new Vector2(size, size));
            var dl = ImGui.GetWindowDrawList();
            var t = Theme.Current;
            var c = pos + new Vector2(size * 0.5f);
            if (ImGui.IsItemHovered()) dl.AddCircleFilled(c, size * 0.45f, Theme.U32(t.ControlHover));
            float r = size * 0.18f;
            uint col = Theme.U32(ImGui.IsItemHovered() ? t.Text : t.TextDim);
            dl.AddLine(c - new Vector2(r, r), c + new Vector2(r, r), col, 1.4f * EditorApp.Scale);
            dl.AddLine(c + new Vector2(-r, r), c + new Vector2(r, -r), col, 1.4f * EditorApp.Scale);
            return pressed;
        }
    }
}
