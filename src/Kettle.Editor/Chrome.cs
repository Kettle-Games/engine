using System;
using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;
using Kettle.Compat;
using Kettle.Compat.Editing;
using UnityEngine;
using Object = UnityEngine.Object;
using Vector2 = System.Numerics.Vector2;
using Vector4 = System.Numerics.Vector4;

namespace Kettle.Editor
{
    // Show only what's needed (docs/EditorLook.md): the top pill (Play/Edit, the live dot, the command bar, the menu), the
    // tool pill, the inspector sliding in on a selection, the hierarchy on demand from the left edge, key hints, toasts.
    public static partial class EditorApp
    {
        const ImGuiWindowFlags ChromeFlags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings
            | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoBringToFrontOnFocus;

        static float topPillBottom;
        static float inspT, hierT, terrT;      // slide-in, 0 = out, 1 = in
        static bool hierPeek;

        /// <summary>The game's own tools on the tool pill, after the engine's (a name, a one-letter glyph, whether it is
        /// the tool in use, and what picking it does).</summary>
        public static readonly List<(string name, string glyph, Func<bool> active, Action pick)> HostTools = new List<(string, string, Func<bool>, Action)>();

        static float Ease(float cur, bool target)
        {
            float ms = Theme.Current.MotionMs;
            float step = ms <= 0 ? 1f : Time.unscaledDeltaTime * 1000f / ms;
            return Mathf.Clamp01(cur + (target ? step : -step));
        }
        static float Smooth(float t) => t * t * (3 - 2 * t);

        // ------------------------------------------------------------------ hierarchy edge, key hints

        static void HierarchyEdge()
        {
            var io = ImGui.GetIO();
            var t = Theme.Current;
            float s = Scale;
            bool shown = showHierarchy || hierPeek;
            var dl = ImGui.GetBackgroundDrawList();
            float cy = io.DisplaySize.Y * 0.5f;
            // the hint bar on the left edge; hovering the edge peeks, clicking it pins
            if (!shown || hierT < 0.99f)
            {
                float a = 1f - hierT;
                var min = new Vector2(8 * s, cy - 45 * s); var max = new Vector2(14 * s, cy + 45 * s);
                dl.AddRectFilled(min, max, Theme.U32(Theme.WithAlpha(new Vector4(1, 1, 1, 0.45f), a)), 3 * s);
            }
            var m = io.MousePos;
            bool atEdge = m.X >= 0 && m.X < 22 * s && m.Y > cy - 120 * s && m.Y < cy + 120 * s && !flying && !orbiting && !panning && dragAxis < 0;
            if (atEdge && !io.WantCaptureMouse) { hierPeek = true; if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) showHierarchy = true; }
            else if (hierPeek && !hierHovered && m.X > 360 * s) hierPeek = false;
        }
        static bool hierHovered;

        static void KeyHints()
        {
            if (!freeCamera || flying || orbiting || panning || dragAxis >= 0) return;
            var io = ImGui.GetIO();
            var t = Theme.Current;
            float s = Scale;
            string hint = terrainMode ? "Left-drag paint · Shift lowers · [ ] size · Right-drag look · T done"
                : "Right-drag look · WASD fly · Alt-drag orbit · F frame · F1 play";
            var size = ImGui.CalcTextSize(hint);
            var pos = new Vector2(io.DisplaySize.X - size.X - 24 * s, io.DisplaySize.Y - size.Y - 26 * s);
            var dl = ImGui.GetBackgroundDrawList();
            dl.AddText(pos + new Vector2(0, 1) * s, Theme.U32(new Vector4(0, 0, 0, 0.45f)), hint);
            dl.AddText(pos, Theme.U32(Theme.WithAlpha(new Vector4(1, 1, 1, 1), 0.8f)), hint);
        }

        // ------------------------------------------------------------------ toasts

        struct Toast { public string Text, Shown; public float Born; public int Count; public System.Numerics.Vector4 Color; }
        static readonly List<Toast> toasts = new List<Toast>();
        const float ToastLife = 3f;

        /// <summary>A short note that fades (a change made, by whom): the newest at the bottom, the same note again
        /// refreshes the one shown.</summary>
        public static void Notify(string text) => Notify(text, Theme.Current.Accent);

        /// <summary>A toast with its source's colour (the activity feed's).</summary>
        public static void Notify(string text, System.Numerics.Vector4 color)
        {
            float now = Time.realtimeSinceStartup;
            if (toasts.Count > 0 && toasts[^1].Text == text) { var last = toasts[^1]; last.Born = now; last.Count++; last.Shown = $"{text}  ×{last.Count}"; toasts[^1] = last; return; }
            toasts.Add(new Toast { Text = text, Shown = text, Born = now, Count = 1, Color = color });
            if (toasts.Count > 5) toasts.RemoveAt(0);
        }

        static void OnChanged(Object o, string path)
        {
            // the activity feed toasts every change now (Activity.cs); structure changes have no feed line of their own
            if (!Open || path != "structure") return;
            Notify("Objects added or removed");
        }

        static string NicePath(string path) => path switch
        {
            "m_LocalPosition" => "position", "m_LocalRotation" => "rotation", "m_LocalScale" => "scale",
            "m_IsActive" => "on/off", "m_Name" => "name", "m_Enabled" => "on/off",
            _ => Nice(path),
        };
    }
}
