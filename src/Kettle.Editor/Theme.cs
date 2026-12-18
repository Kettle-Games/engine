using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using ImGuiNET;

namespace Kettle.Editor
{
    /// <summary>
    /// The editor's look as data (docs/EditorLook.md, "Themes are data"): colours, fonts, radii, spacing, glass and motion,
    /// read from a JSON file in <c>src/Kettle.Editor/Themes</c> (Frost, Solid Dark, Daylight, High Contrast). The file is
    /// watched: edit it while the editor runs and the look follows within half a second. Kettle's own look, the same over
    /// any game; nothing here comes from a game's styles.
    /// </summary>
    public sealed class Theme
    {
        public string Name = "Frost";
        public string File;
        public string[] UiFonts = { "segoeui.ttf" }, BoldFonts = { "segoeuib.ttf" }, MonoFonts = { "consola.ttf" }, IconFonts = { "SegoeIcons.ttf", "segmdl2.ttf" };
        public float FontSize = 14, MonoSize = 13;
        public Vector4 Text, TextDim, TextOnLight, Accent, Live, Agent, Waiting, Danger, AxisX, AxisY, AxisZ;
        public Vector4 Panel, PanelBright, PanelSolid, Popup, Control, ControlHover, ControlActive, Card, CardFolded, Separator, Highlight, Shadow;
        public bool Glass = true;
        public float BlurSpread = 2.6f, Saturate = 1.4f;
        public float PanelRadius = 16, ControlRadius = 9, PillRadius = 12, Spacing = 4, MotionMs = 150;

        /// <summary>The theme in use. Changes when a theme is picked or its file changes.</summary>
        public static Theme Current { get; private set; } = Fallback();
        /// <summary>Raised after <see cref="Current"/> changes (fonts may need rebuilding: <see cref="FontsChanged"/>).</summary>
        public static event Action Changed;
        /// <summary>Set when the new theme's fonts differ from the last applied; the backend rebuilds its atlas.</summary>
        public static bool FontsChanged;

        static DateTime loadedStamp; static float nextPoll;

        public static string Directory
        {
            get
            {
                var env = Environment.GetEnvironmentVariable("KETTLE_EDITOR_THEMES");
                if (!string.IsNullOrEmpty(env) && System.IO.Directory.Exists(env)) return env;
                // the source tree first (so edits to the shipped themes show live), then the copy beside the binaries
                for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
                {
                    var p = Path.Combine(d.FullName, "src", "Kettle.Editor", "Themes");
                    if (System.IO.Directory.Exists(p)) return p;
                }
                return Path.Combine(AppContext.BaseDirectory, "Themes");
            }
        }

        public static IEnumerable<string> Available()
        {
            var dir = Directory;
            if (!System.IO.Directory.Exists(dir)) yield break;
            foreach (var f in System.IO.Directory.GetFiles(dir, "*.json")) yield return Path.GetFileNameWithoutExtension(f);
        }

        /// <summary>Loads a theme by file name ("Frost", "SolidDark"…) and makes it current. False if it isn't there.</summary>
        public static bool Use(string name)
        {
            var path = Path.Combine(Directory, name.Replace(" ", "") + ".json");
            if (!System.IO.File.Exists(path)) { Log.Warn($"editor: no theme '{name}' in {Directory}"); return false; }
            try
            {
                var t = Parse(System.IO.File.ReadAllText(path));
                t.File = path;
                var old = Current;
                FontsChanged |= old.FontSize != t.FontSize || old.MonoSize != t.MonoSize || string.Join("|", old.UiFonts) != string.Join("|", t.UiFonts)
                    || string.Join("|", old.MonoFonts) != string.Join("|", t.MonoFonts);
                Current = t;
                loadedStamp = System.IO.File.GetLastWriteTimeUtc(path);
                Log.Info($"editor: theme '{t.Name}' ({path})");
                Changed?.Invoke();
                return true;
            }
            catch (Exception e) { Log.Warn($"editor: theme '{name}' not read: {e.Message}"); return false; }
        }

        /// <summary>Re-reads the current theme's file when it changed on disk (checked twice a second).</summary>
        public static void Poll(float now)
        {
            if (now < nextPoll || Current.File == null) return;
            nextPoll = now + 0.5f;
            try
            {
                var stamp = System.IO.File.GetLastWriteTimeUtc(Current.File);
                if (stamp != loadedStamp) Use(Path.GetFileNameWithoutExtension(Current.File));
            }
            catch (IOException) { }
        }

        static Theme Fallback()
        {
            var t = new Theme();
            t.Text = Hex("#FFFFFF"); t.TextDim = Hex("#FFFFFFB0"); t.TextOnLight = Hex("#1D2623");
            t.Accent = Hex("#E8894A"); t.Live = Hex("#6BD39A"); t.Agent = Hex("#6FA8FF"); t.Waiting = Hex("#F2B84B"); t.Danger = Hex("#FF7A70");
            t.AxisX = Hex("#FF9A92"); t.AxisY = Hex("#A6EBB4"); t.AxisZ = Hex("#A9CBFF");
            t.Panel = Hex("#141A186B"); t.PanelBright = Hex("#141A1899"); t.PanelSolid = Hex("#1B2220F2"); t.Popup = Hex("#1B2220EB");
            t.Control = Hex("#FFFFFF24"); t.ControlHover = Hex("#FFFFFF38"); t.ControlActive = Hex("#FFFFFFE6");
            t.Card = Hex("#FFFFFF1F"); t.CardFolded = Hex("#FFFFFF0F"); t.Separator = Hex("#FFFFFF26"); t.Highlight = Hex("#FFFFFF33"); t.Shadow = Hex("#00000029");
            return t;
        }

        static Theme Parse(string json)
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var r = doc.RootElement;
            var t = Fallback();
            if (r.TryGetProperty("name", out var n)) t.Name = n.GetString();
            if (r.TryGetProperty("fonts", out var f))
            {
                string[] L(string k, string[] d) => f.TryGetProperty(k, out var a) && a.ValueKind == JsonValueKind.Array ? Array.ConvertAll(a.EnumerateArray().ToArray(), x => x.GetString()) : d;
                t.UiFonts = L("ui", t.UiFonts); t.BoldFonts = L("bold", t.BoldFonts); t.MonoFonts = L("mono", t.MonoFonts); t.IconFonts = L("icons", t.IconFonts);
                if (f.TryGetProperty("size", out var s)) t.FontSize = s.GetSingle();
                if (f.TryGetProperty("monoSize", out var ms)) t.MonoSize = ms.GetSingle();
            }
            if (r.TryGetProperty("colors", out var c))
            {
                Vector4 C(string k, Vector4 d) => c.TryGetProperty(k, out var v) ? Hex(v.GetString()) : d;
                t.Text = C("text", t.Text); t.TextDim = C("textDim", t.TextDim); t.TextOnLight = C("textOnLight", t.TextOnLight);
                t.Accent = C("accent", t.Accent); t.Live = C("live", t.Live); t.Agent = C("agent", t.Agent); t.Waiting = C("waiting", t.Waiting); t.Danger = C("danger", t.Danger);
                t.AxisX = C("axisX", t.AxisX); t.AxisY = C("axisY", t.AxisY); t.AxisZ = C("axisZ", t.AxisZ);
                t.Panel = C("panel", t.Panel); t.PanelBright = C("panelBright", t.PanelBright); t.PanelSolid = C("panelSolid", t.PanelSolid); t.Popup = C("popup", t.Popup);
                t.Control = C("control", t.Control); t.ControlHover = C("controlHover", t.ControlHover); t.ControlActive = C("controlActive", t.ControlActive);
                t.Card = C("card", t.Card); t.CardFolded = C("cardFolded", t.CardFolded); t.Separator = C("separator", t.Separator);
                t.Highlight = C("highlight", t.Highlight); t.Shadow = C("shadow", t.Shadow);
            }
            if (r.TryGetProperty("glass", out var g))
            {
                if (g.TryGetProperty("on", out var on)) t.Glass = on.GetBoolean();
                if (g.TryGetProperty("blur", out var b)) t.BlurSpread = b.GetSingle();
                if (g.TryGetProperty("saturate", out var sa)) t.Saturate = sa.GetSingle();
            }
            if (r.TryGetProperty("radius", out var rad))
            {
                if (rad.TryGetProperty("panel", out var p)) t.PanelRadius = p.GetSingle();
                if (rad.TryGetProperty("control", out var cr)) t.ControlRadius = cr.GetSingle();
                if (rad.TryGetProperty("pill", out var pr)) t.PillRadius = pr.GetSingle();
            }
            if (r.TryGetProperty("spacing", out var sp)) t.Spacing = sp.GetSingle();
            if (r.TryGetProperty("motionMs", out var mo)) t.MotionMs = mo.GetSingle();
            return t;
        }

        /// <summary>"#RRGGBB" or "#RRGGBBAA" → ImGui's colour (0..1, sRGB as written).</summary>
        public static Vector4 Hex(string s)
        {
            s = s.TrimStart('#');
            uint v = uint.Parse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (s.Length == 6) v = (v << 8) | 0xFF;
            return new Vector4(((v >> 24) & 255) / 255f, ((v >> 16) & 255) / 255f, ((v >> 8) & 255) / 255f, (v & 255) / 255f);
        }

        /// <summary>A colour for a draw list, faded with the style's alpha (panels step back while dragging).</summary>
        public static uint U32(Vector4 c) => ImGui.GetColorU32(c);
        /// <summary>A colour for a draw list, never faded (marks in the world: the selection, handles, the readout).</summary>
        public static uint Solid(Vector4 c) => ImGui.ColorConvertFloat4ToU32(c);
        public static Vector4 WithAlpha(Vector4 c, float a) => new Vector4(c.X, c.Y, c.Z, c.W * a);

        /// <summary>Applies the colours and metrics to ImGui's style (scaled for the display).</summary>
        public unsafe void ApplyStyle(float scale)
        {
            var s = ImGui.GetStyle();
            var fresh = ImGuiNative.ImGuiStyle_ImGuiStyle();   // from the defaults each time (sizes are scaled once)
            *s.NativePtr = *fresh;
            ImGuiNative.ImGuiStyle_destroy(fresh);
            ImGui.StyleColorsDark();
            float u = Spacing;
            s.WindowRounding = PanelRadius; s.ChildRounding = ControlRadius; s.PopupRounding = ControlRadius + 2;
            s.FrameRounding = ControlRadius * 0.75f; s.GrabRounding = ControlRadius * 0.6f; s.TabRounding = ControlRadius * 0.6f; s.ScrollbarRounding = ControlRadius;
            s.WindowBorderSize = 0; s.ChildBorderSize = 0; s.PopupBorderSize = 0; s.FrameBorderSize = 0; s.TabBorderSize = 0;
            s.WindowPadding = new Vector2(4 * u, 4 * u); s.FramePadding = new Vector2(2 * u, 1.25f * u);
            s.ItemSpacing = new Vector2(2 * u, 2 * u); s.ItemInnerSpacing = new Vector2(1.5f * u, 1.5f * u);
            s.IndentSpacing = 4 * u; s.ScrollbarSize = 2.5f * u; s.GrabMinSize = 2.5f * u;
            s.WindowTitleAlign = new Vector2(0, 0.5f); s.SeparatorTextBorderSize = 1;
            s.DisabledAlpha = 0.5f;
            var c = s.Colors;
            var clear = Vector4.Zero;
            c[(int)ImGuiCol.Text] = Text;
            c[(int)ImGuiCol.TextDisabled] = TextDim;
            c[(int)ImGuiCol.WindowBg] = Glass ? clear : PanelSolid;
            c[(int)ImGuiCol.ChildBg] = clear;
            c[(int)ImGuiCol.PopupBg] = Popup;
            c[(int)ImGuiCol.Border] = Highlight; c[(int)ImGuiCol.BorderShadow] = clear;
            c[(int)ImGuiCol.FrameBg] = Control; c[(int)ImGuiCol.FrameBgHovered] = ControlHover; c[(int)ImGuiCol.FrameBgActive] = ControlHover;
            c[(int)ImGuiCol.TitleBg] = clear; c[(int)ImGuiCol.TitleBgActive] = clear; c[(int)ImGuiCol.TitleBgCollapsed] = clear;
            c[(int)ImGuiCol.MenuBarBg] = clear;
            c[(int)ImGuiCol.ScrollbarBg] = clear; c[(int)ImGuiCol.ScrollbarGrab] = Control; c[(int)ImGuiCol.ScrollbarGrabHovered] = ControlHover; c[(int)ImGuiCol.ScrollbarGrabActive] = ControlActive;
            c[(int)ImGuiCol.CheckMark] = Accent; c[(int)ImGuiCol.SliderGrab] = Text; c[(int)ImGuiCol.SliderGrabActive] = Accent;
            c[(int)ImGuiCol.Button] = Control; c[(int)ImGuiCol.ButtonHovered] = ControlHover; c[(int)ImGuiCol.ButtonActive] = WithAlpha(Accent, 0.7f);
            c[(int)ImGuiCol.Header] = Control; c[(int)ImGuiCol.HeaderHovered] = ControlHover; c[(int)ImGuiCol.HeaderActive] = WithAlpha(Accent, 0.55f);
            c[(int)ImGuiCol.Separator] = Separator; c[(int)ImGuiCol.SeparatorHovered] = ControlHover; c[(int)ImGuiCol.SeparatorActive] = Accent;
            c[(int)ImGuiCol.ResizeGrip] = clear; c[(int)ImGuiCol.ResizeGripHovered] = ControlHover; c[(int)ImGuiCol.ResizeGripActive] = Accent;
            c[(int)ImGuiCol.Tab] = clear; c[(int)ImGuiCol.TabHovered] = ControlHover; c[(int)ImGuiCol.TabSelected] = Control;
            c[(int)ImGuiCol.TabSelectedOverline] = Accent; c[(int)ImGuiCol.TabDimmed] = clear; c[(int)ImGuiCol.TabDimmedSelected] = Control;
            c[(int)ImGuiCol.PlotLines] = Text; c[(int)ImGuiCol.PlotHistogram] = Accent;
            c[(int)ImGuiCol.TableHeaderBg] = Control; c[(int)ImGuiCol.TableBorderStrong] = Separator; c[(int)ImGuiCol.TableBorderLight] = Separator;
            c[(int)ImGuiCol.TableRowBg] = clear; c[(int)ImGuiCol.TableRowBgAlt] = WithAlpha(Control, 0.5f);
            c[(int)ImGuiCol.TextSelectedBg] = WithAlpha(Accent, 0.35f);
            c[(int)ImGuiCol.DragDropTarget] = Accent; c[(int)ImGuiCol.NavCursor] = Accent;
            c[(int)ImGuiCol.ModalWindowDimBg] = new Vector4(0, 0, 0, 0.25f);
            s.ScaleAllSizes(scale);
        }
    }
}
