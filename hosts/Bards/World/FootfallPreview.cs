using System;
using System.Reflection;
using ImGuiNET;
using Kettle.Editor;
using UnityEngine;
using NV2 = System.Numerics.Vector2;

namespace Bards.Host
{
    /// <summary>
    /// Bards' horse gaits drawn in the inspector (docs/EditorLook.md: values drawn as what they make, "footfalls"): a
    /// HorseProfile <c>…Footfalls</c> Vector4 is when each hoof (LF, RF, LH, RH) lands, as a share of the stride; it is
    /// drawn as four lanes across one stride with the beat quarters marked, fores copper, hinds pale, and hooves that land
    /// together joined.
    /// </summary>
    static class FootfallPreview
    {
        static readonly string[] Hooves = { "LF", "RF", "LH", "RH" };

        public static void Install()
        {
            EditorApp.ValuePreviews.Add((f => f.FieldType == typeof(Vector4) && f.Name.EndsWith("Footfalls", StringComparison.Ordinal), Draw));
        }

        static void Draw(FieldInfo f, object value)
        {
            var v = (Vector4)value;
            float s = EditorApp.Scale, w = ImGui.CalcItemWidth(), lane = 7 * s, h = lane * 4 + 6 * s;
            var p = new NV2(ImGui.GetItemRectMin().X, ImGui.GetCursorScreenPos().Y - 2 * s);   // under the value's boxes
            ImGui.SetCursorScreenPos(p);
            ImGui.Dummy(new NV2(w, h));
            var dl = ImGui.GetWindowDrawList();
            dl.AddRectFilled(p, p + new NV2(w, h), 0x30FFFFFFu, 4 * s);
            for (int q = 1; q < 4; q++) { float x = p.X + w * q / 4f; dl.AddLine(new NV2(x, p.Y + 2 * s), new NV2(x, p.Y + h - 2 * s), q == 2 ? 0x50FFFFFFu : 0x28FFFFFFu, 1f); }
            float pad = 6 * s;
            NV2 At(int i) => new NV2(p.X + pad + Mathf.Repeat(v[i], 1f) * (w - 2 * pad), p.Y + 3 * s + lane * (i + 0.5f));
            for (int i = 0; i < 4; i++)
                for (int j = i + 1; j < 4; j++)
                    if (Math.Abs(Mathf.Repeat(v[i], 1f) - Mathf.Repeat(v[j], 1f)) < 0.01f) dl.AddLine(At(i), At(j), 0x90FFFFFFu, 1.5f * s);
            for (int i = 0; i < 4; i++)
            {
                uint c = i < 2 ? 0xFF4F8AD9u : 0xFFD8E6F0u;   // ABGR: fores copper, hinds pale
                dl.AddCircleFilled(At(i), 3.2f * s, c);
                dl.AddText(ImGui.GetFont(), ImGui.GetFontSize() * 0.75f, new NV2(p.X + w + 6 * s, p.Y + 3 * s + lane * i - 1 * s), 0xB0FFFFFFu, Hooves[i]);
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(FormattableString.Invariant($"One stride, left to right: LF {v.x:0.###}, RF {v.y:0.###}, LH {v.z:0.###}, RH {v.w:0.###}"));
        }
    }
}
