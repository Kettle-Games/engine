using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using ImGuiNET;
using Kettle.Compat.Editing;
using UnityEngine;
using Object = UnityEngine.Object;
using NV2 = System.Numerics.Vector2;
using NV4 = System.Numerics.Vector4;

namespace Kettle.Editor
{
    // E7, the inspector's rules (docs/EditorLook.md, "The inspector shows the asset"): a dot beside a value that differs
    // from its default (grey) or was changed now (copper); sliders mark the default; each value keeps its history (who
    // changed it, from what, when, with one click to put it back; right-click a value or click its dot); a profile's
    // header says who uses it; curves, colour ramps and angles are drawn, not described. The default is the value the
    // class gives the field (its initialiser), read from an instance made once per type and never registered.
    public static partial class EditorApp
    {
        static readonly Dictionary<Type, object> defaultInstances = new Dictionary<Type, object>();
        static readonly List<EditCommands.FeedEntry> valueHist = new List<EditCommands.FeedEntry>();
        static Type ownerType;   // the type whose fields are being drawn (set by Fields)

        /// <summary>The game's own drawings of its values (a host adds them): when <c>match</c> says yes for a field, <c>draw</c>
        /// runs right after the field's widget with its value, and may draw under it.</summary>
        public static readonly List<(Func<FieldInfo, bool> match, Action<FieldInfo, object> draw)> ValuePreviews = new List<(Func<FieldInfo, bool>, Action<FieldInfo, object>)>();

        static void HostPreviews(FieldInfo f, object value)
        {
            if (f == null) return;
            foreach (var (match, draw) in ValuePreviews)
                if (match(f)) { try { draw(f, value); } catch (Exception e) { Log.Warn($"editor: value preview for {f.Name}: {e.Message}"); } }
        }

        static bool TryDefault(FieldInfo f, out object def)
        {
            def = null;
            var t = ownerType ?? f.ReflectedType;
            if (t == null) return false;
            if (!defaultInstances.TryGetValue(t, out var inst))
            {
                try { inst = t.IsAbstract || t.ContainsGenericParameters ? null : Activator.CreateInstance(t, nonPublic: true); }
                catch { inst = null; }   // no parameterless constructor, or one with side effects that failed: no defaults
                defaultInstances[t] = inst;
            }
            if (inst == null || !f.DeclaringType.IsInstanceOfType(inst)) return false;
            try { def = f.GetValue(inst); return true; } catch { return false; }
        }

        static bool ValueKind(Type t) => t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(Vector2) || t == typeof(Vector3) || t == typeof(Vector4) || t == typeof(Color);

        static bool Same(object a, object b) => (a, b) switch
        {
            (float x, float y) => Math.Abs(x - y) <= 1e-5f * Math.Max(1f, Math.Abs(x)),
            (double x, double y) => Math.Abs(x - y) <= 1e-9 * Math.Max(1.0, Math.Abs(x)),
            (Vector2 x, Vector2 y) => (x - y).sqrMagnitude < 1e-10f,
            (Vector3 x, Vector3 y) => (x - y).sqrMagnitude < 1e-10f,
            (Color x, Color y) => Math.Abs(x.r - y.r) + Math.Abs(x.g - y.g) + Math.Abs(x.b - y.b) + Math.Abs(x.a - y.a) < 1e-4f,
            (string x, string y) => (x ?? "") == (y ?? ""),
            _ => Equals(a, b),
        };

        static string ShowValue(object v) => v switch
        {
            float f => f.ToString("0.###", CultureInfo.InvariantCulture),
            double d => d.ToString("0.###", CultureInfo.InvariantCulture),
            bool b => b ? "on" : "off",
            string s => "\"" + s + "\"",
            Vector3 p => FormattableString.Invariant($"{p.x:0.##}, {p.y:0.##}, {p.z:0.##}"),
            Vector2 p => FormattableString.Invariant($"{p.x:0.##}, {p.y:0.##}"),
            Color c => FormattableString.Invariant($"rgba {c.r:0.##} {c.g:0.##} {c.b:0.##} {c.a:0.##}"),
            null => "none",
            _ => Convert.ToString(v, CultureInfo.InvariantCulture),
        };

        /// <summary>After a value's widget: its dot, the slider's default mark, the history popup.</summary>
        static void ValueRules(Object target, string path, string label, FieldInfo f, Type type, object value, NV2 rowStart, float frameW)
        {
            if (f == null || !ValueKind(type)) return;
            var th = Theme.Current;
            float s = Scale, fh = ImGui.GetFrameHeight();
            var rmin = ImGui.GetItemRectMin();
            bool rightClicked = ImGui.IsItemClicked(ImGuiMouseButton.Right);
            bool hasDef = TryDefault(f, out var def);
            bool offDefault = hasDef && !Same(def, value);
            EditCommands.HistoryOf(target, path, valueHist);
            bool editedNow = EditCommands.EditedNow(target, path);
            var dl = ImGui.GetWindowDrawList();

            // the default's mark on a slider (the designer's range)
            var range = f.GetCustomAttribute<RangeAttribute>();
            if (range != null && hasDef && def is IConvertible && !(def is string || def is bool) && range.max > range.min)
            {
                float u = (Convert.ToSingle(def, CultureInfo.InvariantCulture) - range.min) / (range.max - range.min);
                if (u >= 0 && u <= 1)
                {
                    float grab = ImGui.GetStyle().GrabMinSize, pad = ImGui.GetStyle().FramePadding.X * 0.5f;
                    float x = rmin.X + pad + grab * 0.5f + u * (frameW - 2 * pad - grab);
                    uint c = Theme.U32(Theme.WithAlpha(th.Text, 0.55f));
                    dl.AddTriangleFilled(new NV2(x - 3 * s, rmin.Y), new NV2(x + 3 * s, rmin.Y), new NV2(x, rmin.Y + 4 * s), c);
                    dl.AddTriangleFilled(new NV2(x - 3 * s, rmin.Y + fh), new NV2(x + 3 * s, rmin.Y + fh), new NV2(x, rmin.Y + fh - 4 * s), c);
                }
            }

            // the dot: copper = changed now (it stands), grey = differs from the default
            var dot = new NV2(rowStart.X - 3 * s, rmin.Y + fh * 0.5f);
            bool overDot = false;
            if (editedNow || offDefault)
            {
                dl.AddCircleFilled(dot, 3.2f * s, Theme.U32(editedNow ? th.Accent : Theme.WithAlpha(th.TextDim, 0.8f)));
                var m = ImGui.GetIO().MousePos;
                overDot = Math.Abs(m.X - dot.X) < 7 * s && Math.Abs(m.Y - dot.Y) < fh * 0.5f && ImGui.IsWindowHovered();
                if (overDot)
                {
                    ImGui.BeginTooltip();
                    if (editedNow && valueHist.Count > 0) { var last = valueHist[^1]; ImGui.TextUnformatted($"Changed by {last.Who} {Ago(last.Time)}: {last.Old} → {last.New}"); }
                    if (hasDef) ImGui.TextDisabled($"Default {ShowValue(def)}");
                    ImGui.TextDisabled("Click for its history");
                    ImGui.EndTooltip();
                }
            }
            if (rightClicked || (overDot && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) || forceHistoryOf == path) { forceHistoryOf = null; ImGui.OpenPopup("valuehist"); }
            ImGui.SetNextWindowPos(new NV2(rowStart.X - 24 * s, rmin.Y - 8 * s), ImGuiCond.Appearing, new NV2(1, 0));   // beside the value, outside the panel
            if (ImGui.BeginPopup("valuehist"))
            {
                ImGui.PushFont(ImGuiBackend.BoldFont); ImGui.TextUnformatted(label); ImGui.PopFont();
                ImGui.SameLine(); ImGui.TextDisabled("now " + ShowValue(value));
                if (hasDef)
                {
                    ImGui.TextDisabled("Default " + ShowValue(def));
                    if (offDefault) { ImGui.SameLine(); if (ImGui.SmallButton("Use the default")) { using (EditCommands.As("mouse")) EditCommands.Set(target, path, def); ImGui.CloseCurrentPopup(); } }
                }
                if (valueHist.Count > 0) ImGui.TextDisabled("When loaded " + valueHist[0].Old);
                ImGui.Separator();
                if (valueHist.Count == 0) ImGui.TextDisabled("No changes yet.");
                for (int i = valueHist.Count - 1; i >= 0; i--)
                {
                    var e = valueHist[i];
                    ImGui.PushID(e.Id);
                    WhoPill(e.Who);
                    ImGui.SameLine();
                    string line = $"{e.Old} → {e.New}";
                    if (e.Undone || e.Reverted) ImGui.TextDisabled(line + (e.Reverted ? "  (put back)" : "  (undone)"));
                    else ImGui.TextUnformatted(line);
                    ImGui.SameLine(); ImGui.TextDisabled($"{Ago(e.Time)} · #{e.Id}");
                    if (!e.Undone && !e.Reverted)
                    {
                        ImGui.SameLine();
                        if (ImGui.SmallButton("Put back"))
                            using (EditCommands.As("mouse"))
                                Status(EditCommands.Revert(e.Id, out var why) ? $"{label}: put back to {e.Old}" : $"Can't put back #{e.Id}: {why}");
                    }
                    ImGui.PopID();
                }
                ImGui.EndPopup();
            }
        }

        static string forceHistoryOf;   // scripts: a value's history shown open

        static void WhoPill(string who)
        {
            var c = WhoColor(who);
            var p = ImGui.GetCursorScreenPos();
            var ts = ImGui.CalcTextSize(who);
            float s = Scale, h = ImGui.GetTextLineHeight() + 2 * s;
            ImGui.GetWindowDrawList().AddRectFilled(p, p + new NV2(ts.X + 12 * s, h), Theme.U32(Theme.WithAlpha(c, 0.25f)), h * 0.5f);
            ImGui.GetWindowDrawList().AddText(p + new NV2(6 * s, s), Theme.U32(c), who);
            ImGui.Dummy(new NV2(ts.X + 12 * s, h));
        }

        // ------------------------------------------------------------------ drawn previews

        /// <summary>An angle drawn as a small arc beside its value (fields named …Angle, in degrees).</summary>
        static void AngleArc(FieldInfo f, object value)
        {
            if (f == null || !(value is float || value is int) || f.Name.IndexOf("angle", StringComparison.OrdinalIgnoreCase) < 0) return;
            float deg = Convert.ToSingle(value, CultureInfo.InvariantCulture);
            var th = Theme.Current;
            float s = Scale, r = ImGui.GetFrameHeight() * 0.38f;
            var rmax = ImGui.GetItemRectMax(); var rmin = ImGui.GetItemRectMin();
            var c = new NV2(rmax.X + 6 * s + r, (rmin.Y + rmax.Y) * 0.5f + r * 0.45f);
            var dl = ImGui.GetWindowDrawList();
            float a = Math.Clamp(deg, -360, 360) * MathF.PI / 180f;
            dl.AddLine(c, c + new NV2(r, 0), Theme.U32(Theme.WithAlpha(th.TextDim, 0.8f)), 1.2f * s);
            dl.PathLineTo(c);
            int n = Math.Max(2, (int)(Math.Abs(a) / 0.2f));
            for (int i = 0; i <= n; i++) { float t = -a * i / n; dl.PathLineTo(c + new NV2(MathF.Cos(t), MathF.Sin(t)) * r); }
            dl.PathFillConvex(Theme.U32(Theme.WithAlpha(th.Accent, 0.45f)));
            dl.AddLine(c, c + new NV2(MathF.Cos(-a), MathF.Sin(-a)) * r, Theme.U32(th.Accent), 1.5f * s);
        }

        /// <summary>A curve drawn in a box the width of the value column: the line, its keys, the value range.</summary>
        static void CurvePreview(string label, AnimationCurve curve)
        {
            var th = Theme.Current;
            float s = Scale, w = ImGui.CalcItemWidth(), h = 46 * s;
            var p = ImGui.GetCursorScreenPos();
            ImGui.Dummy(new NV2(w, h));
            ImGui.SameLine(); ImGui.TextUnformatted(label);
            var dl = ImGui.GetWindowDrawList();
            dl.AddRectFilled(p, p + new NV2(w, h), Theme.U32(th.Control), 4 * s);
            int n = curve?.length ?? 0;
            if (n == 0) { dl.AddText(p + new NV2(8 * s, h * 0.5f - 7 * s), Theme.U32(th.TextDim), "empty curve"); return; }
            float t0 = curve[0].time, t1 = curve[n - 1].time;
            if (t1 <= t0) t1 = t0 + 1;
            const int Samples = 48;
            Span<float> ys = stackalloc float[Samples + 1];
            float lo = float.MaxValue, hi = float.MinValue;
            for (int i = 0; i <= Samples; i++) { float y = curve.Evaluate(t0 + (t1 - t0) * i / Samples); ys[i] = y; lo = Math.Min(lo, y); hi = Math.Max(hi, y); }
            if (hi - lo < 1e-5f) { lo -= 0.5f; hi += 0.5f; }
            float pad = 5 * s;
            NV2 At(float u, float y) => new NV2(p.X + pad + u * (w - 2 * pad), p.Y + h - pad - (y - lo) / (hi - lo) * (h - 2 * pad));
            for (int i = 0; i < Samples; i++) dl.AddLine(At(i / (float)Samples, ys[i]), At((i + 1) / (float)Samples, ys[i + 1]), Theme.U32(th.Accent), 1.6f * s);
            for (int i = 0; i < n; i++) dl.AddCircleFilled(At((curve[i].time - t0) / (t1 - t0), curve[i].value), 2.5f * s, Theme.U32(th.Text));
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(FormattableString.Invariant($"{n} keys · time {t0:0.##} to {t1:0.##} · value {lo:0.##} to {hi:0.##}"));
        }

        /// <summary>A gradient drawn as its colour ramp (over a checker where it's see-through).</summary>
        static void GradientPreview(string label, Gradient g)
        {
            var th = Theme.Current;
            float s = Scale, w = ImGui.CalcItemWidth(), h = ImGui.GetFrameHeight();
            var p = ImGui.GetCursorScreenPos();
            ImGui.Dummy(new NV2(w, h));
            ImGui.SameLine(); ImGui.TextUnformatted(label);
            var dl = ImGui.GetWindowDrawList();
            float cell = h * 0.5f;
            for (float x = 0; x < w; x += cell)
                for (int r = 0; r < 2; r++)
                    dl.AddRectFilled(p + new NV2(x, r * cell), p + new NV2(Math.Min(x + cell, w), (r + 1) * cell), ((int)(x / cell) + r) % 2 == 0 ? 0xFF9A9A9Au : 0xFF6A6A6Au);
            if (g == null) return;
            const int Steps = 40;
            for (int i = 0; i < Steps; i++)
            {
                var a = g.Evaluate(i / (float)Steps); var b = g.Evaluate((i + 1) / (float)Steps);
                dl.AddRectFilledMultiColor(p + new NV2(w * i / Steps, 0), p + new NV2(w * (i + 1) / Steps, h), Col(a), Col(b), Col(b), Col(a));
            }
            dl.AddRect(p, p + new NV2(w, h), Theme.U32(Theme.WithAlpha(th.Text, 0.2f)), 3 * s);
            static uint Col(Color c) => ImGui.ColorConvertFloat4ToU32(new NV4(c.r, c.g, c.b, c.a));
        }

        // ------------------------------------------------------------------ profile header

        static readonly List<Component> profileUsers = new List<Component>();
        static Object profileUsersOf;
        static float profileUsersAt = -10;

        /// <summary>A profile's header: who uses it (each a chip that selects it), so changing it is never a surprise.</summary>
        static void ProfileUsers(Object profile)
        {
            if (profile is not ScriptableObject) return;
            if (profileUsersOf != profile || Time.realtimeSinceStartup - profileUsersAt > 2f)
            {
                profileUsersOf = profile; profileUsersAt = Time.realtimeSinceStartup;
                profileUsers.Clear();
                foreach (var o in Object.FindObjectsOfType(typeof(MonoBehaviour)))
                {
                    if (o is not MonoBehaviour mb || mb.GetType().Assembly == typeof(Object).Assembly) continue;
                    foreach (var f in SerializedFields(mb.GetType()))
                        if (f.FieldType.IsInstanceOfType(profile) && ReferenceEquals(f.GetValue(mb), profile)) { profileUsers.Add(mb); break; }
                }
            }
            if (profileUsers.Count == 0) { ImGui.TextDisabled("Not used by anything in the open scenes"); return; }
            ImGui.TextDisabled(profileUsers.Count == 1 ? "Used by" : $"Used by {profileUsers.Count}:");
            int shown = 0;
            foreach (var u in profileUsers)
            {
                if (!u) continue;
                if (++shown > 6) { ImGui.SameLine(); ImGui.TextDisabled($"+{profileUsers.Count - 6} more"); break; }
                ImGui.SameLine();
                if (ImGui.GetContentRegionAvail().X < ImGui.CalcTextSize(u.gameObject.name).X + 30 * Scale) ImGui.NewLine();
                ImGui.PushID(u.GetInstanceID());
                if (TextChip(u.gameObject.name, "##user")) Select(u.gameObject);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip($"{Nice(u.GetType().Name)} on {u.gameObject.name}: select it");
                ImGui.PopID();
            }
            if (profileUsers.Count > 1)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Theme.Current.Waiting);
                ImGui.TextWrapped($"Changing a value here changes all {profileUsers.Count}.");
                ImGui.PopStyleColor();
            }
        }
    }
}
