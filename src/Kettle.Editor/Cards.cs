using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using ImGuiNET;
using Kettle.Compat;
using Kettle.Compat.Editing;
using Kettle.Compat.Loading;
using UnityEngine;
using Object = UnityEngine.Object;
using NV2 = System.Numerics.Vector2;
using NV4 = System.Numerics.Vector4;

namespace Kettle.Editor
{
    // The inspector as cards (docs/EditorLook.md, "Behaviour cards"): a header with the object's name, where it comes from
    // and how many there are; the transform as coloured value chips; each behaviour a card that folds to a one-line
    // summary, with an on/off switch, the profile it uses and how many share it, and a link to its script.
    public static partial class EditorApp
    {
        /// <summary>The right edge of the window's content, in window coordinates (for SameLine).</summary>
        static float ContentRight => ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;

        static readonly Dictionary<int, bool> cardOpen = new Dictionary<int, bool>();
        static bool transformDetail;

        // ------------------------------------------------------------------ card frame

        /// <summary>Starts a card: content goes on a channel above the background, which is drawn once its height is known.</summary>
        static void BeginCard(string id)
        {
            ImGui.PushID(id);
            var dl = ImGui.GetWindowDrawList();
            dl.ChannelsSplit(2);
            dl.ChannelsSetCurrent(1);
            ImGui.BeginGroup();
            ImGui.Dummy(new NV2(0, 2 * Scale));
            ImGui.Indent(10 * Scale);
        }

        static void EndCard(bool open)
        {
            var t = Theme.Current;
            ImGui.Unindent(10 * Scale);
            ImGui.Dummy(new NV2(0, 2 * Scale));
            ImGui.EndGroup();
            var dl = ImGui.GetWindowDrawList();
            var min = ImGui.GetItemRectMin(); var max = new NV2(ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X, ImGui.GetItemRectMax().Y);
            dl.ChannelsSetCurrent(0);
            var fill = open ? t.Card : t.CardFolded;
            // a theme with clear cards (Frost) separates them with a hairline instead of another layer of grey
            if (fill.W > 0.004f) dl.AddRectFilled(min, max, Theme.U32(fill), t.ControlRadius * 1.35f * Scale);
            else dl.AddLine(new NV2(min.X + 2 * Scale, max.Y + 3 * Scale), new NV2(max.X - 2 * Scale, max.Y + 3 * Scale), Theme.U32(t.Separator), Math.Max(1f, Scale));
            dl.ChannelsMerge();
            ImGui.PopID();
        }

        /// <summary>An on/off switch (a pill with a knob); true when flipped this frame.</summary>
        static bool Switch(string id, ref bool on)
        {
            var t = Theme.Current;
            float h = ImGui.GetTextLineHeight() * 1.05f, w = h * 1.8f;
            var p = ImGui.GetCursorScreenPos();
            p.Y += (ImGui.GetFrameHeight() - h) * 0.5f;
            bool clicked = ImGui.InvisibleButton(id, new NV2(w, ImGui.GetFrameHeight()));
            if (clicked) on = !on;
            var dl = ImGui.GetWindowDrawList();
            dl.AddRectFilled(p, p + new NV2(w, h), Theme.U32(on ? t.Live : t.Control), h * 0.5f);
            float k = on ? w - h * 0.5f : h * 0.5f;
            dl.AddCircleFilled(p + new NV2(k, h * 0.5f), h * 0.5f - 2 * Scale, Theme.U32(new NV4(1, 1, 1, ImGui.IsItemHovered() ? 1f : 0.92f)));
            return clicked;
        }

        /// <summary>A rounded chip of text; true when clicked.</summary>
        static bool TextChip(string text, string id, NV4? color = null)
        {
            var t = Theme.Current;
            var p = ImGui.GetCursorScreenPos();
            var size = ImGui.CalcTextSize(text) + new NV2(16, 6) * Scale;
            bool r = ImGui.InvisibleButton(id, size);
            var dl = ImGui.GetWindowDrawList();
            dl.AddRectFilled(p, p + size, Theme.U32(ImGui.IsItemHovered() ? t.ControlHover : t.Control), size.Y * 0.5f);
            dl.AddText(p + new NV2(8, 3) * Scale, Theme.U32(color ?? t.Text), text);
            return r;
        }

        // ------------------------------------------------------------------ header

        static GameObject countFor; static int countSame; static string countFrom;

        static void InspectorHeader(GameObject go)
        {
            var t = Theme.Current;
            // the name, large, editable in place
            ImGui.PushFont(ImGuiBackend.BigFont);
            ImGui.PushStyleColor(ImGuiCol.FrameBg, new NV4(0, 0, 0, 0));
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new NV2(0, 2 * Scale));
            string name = go.name;
            float right = ContentRight;
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - 84 * Scale);
            if (ImGui.InputText("##name", ref name, 256)) EditCommands.Set(go, "m_Name", name, merge: !ImGui.IsItemActivated());
            ImGui.PopStyleVar();
            ImGui.PopStyleColor();
            ImGui.PopFont();
            ImGui.SameLine(right - 76 * Scale);
            bool active = go.activeSelf;
            if (Switch("##active", ref active)) EditCommands.Set(go, "m_IsActive", active);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(active ? "On: click to turn it off" : "Off: click to turn it on");
            ImGui.SameLine(right - ImGui.GetFrameHeight());
            if (Frost.CloseButton("##closeinsp", ImGui.GetFrameHeight())) { Select(null); SelectedAsset = null; }
            // where it comes from, and how many there are
            if (countFor != go)
            {
                countFor = go; countSame = 0; countFrom = null;
                if (SceneSources.TryGet(go, out var src) && src.InPrefabInstance)
                {
                    var path = AssetLoader.Db?.GetPath(src.SourceGuid);
                    countFrom = path != null ? System.IO.Path.GetFileName(path) : "a prefab";
                    foreach (var o in Object.FindObjectsOfType<Transform>())
                        if (o && SceneSources.TryGet(o.gameObject, out var s2) && s2.SourceGuid == src.SourceGuid && s2.SourceFileId == src.SourceFileId) countSame++;
                }
            }
            var save = EditCommands.SaveTarget(go);
            // where it lives: its scene (scenes → objects → behaviours), its parent, where it comes from
            if (lineFor != go)
            {
                lineFor = go;
                var sc = go.scene.name;
                string where = sc == "DontDestroyOnLoad" ? "kept between scenes" : (string.IsNullOrEmpty(sc) ? "no scene" : sc + " scene");
                if (go.transform.parent != null) where += " › " + go.transform.parent.name;
                line = countFrom != null ? $"{where} · from {countFrom} · {countSame} in this scene" : save != null ? where : where + " · made at run time: changes aren't saved";
            }
            ImGui.PushStyleColor(ImGuiCol.Text, save == null ? t.Waiting : t.TextDim);
            ImGui.TextUnformatted(line);
            ImGui.PopStyleColor();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip($"Saves to {save ?? "nowhere"}\nLayer {LayerMask.LayerToName(go.layer)} · Tag {go.tag}");
            ImGui.Dummy(new NV2(0, 4 * Scale));
        }

        static GameObject lineFor; static string line;

        // ------------------------------------------------------------------ transform

        static void TransformCard(Transform tr)
        {
            var t = Theme.Current;
            BeginCard("transform");
            float chipsRight = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - 10 * Scale;   // where the value chips end
            ImGui.PushFont(ImGuiBackend.BoldFont); ImGui.TextUnformatted("Transform"); ImGui.PopFont();
            // every axis on demand: a small text button at the title's right, lined up with the chips' right edge
            {
                string more = transformDetail ? "less" : "every axis";
                ImGui.SameLine(chipsRight - ImGui.CalcTextSize(more).X);
                ImGui.PushStyleColor(ImGuiCol.Text, t.TextDim);
                if (ImGui.Selectable(more, false, ImGuiSelectableFlags.None, ImGui.CalcTextSize(more))) transformDetail = !transformDetail;
                ImGui.PopStyleColor();
            }
            var p = N(tr.localPosition);
            if (AxisChips("pos", ref p, 0.05f, "%.2f")) EditCommands.Set(tr, "m_LocalPosition", U(p), merge: !chipActivated);
            // turn and size: what one usually changes, the same chips with their names inside
            if (eulerFor != tr || !eulerActive) { eulerEdit = N(tr.localEulerAngles); eulerFor = tr; }
            float avail = ImGui.GetContentRegionAvail().X - 10 * Scale, sp = ImGui.GetStyle().ItemInnerSpacing.X;
            float w = (avail - sp * 2) / 3;
            float yaw = eulerEdit.Y;
            if (LabelledDrag("##yaw", "turn", t.TextDim, ref yaw, 0.5f, 0, 0, "%.0f°", w)) { eulerEdit.Y = yaw; EditCommands.Set(tr, "m_LocalRotation", Quaternion.Euler(U(eulerEdit)), merge: !ImGui.IsItemActivated()); }
            eulerActive = ImGui.IsItemActive();
            ImGui.SameLine(0, sp);
            var sc = tr.localScale;
            bool uniform = Mathf.Approximately(sc.x, sc.y) && Mathf.Approximately(sc.y, sc.z);
            if (uniform)
            {
                float u = sc.x;
                if (LabelledDrag("##size", "size", t.TextDim, ref u, 0.01f, 0.001f, 1000f, "%.2f", w)) EditCommands.Set(tr, "m_LocalScale", new Vector3(u, u, u), merge: !ImGui.IsItemActivated());
            }
            else { ImGui.SetNextItemWidth(w); ImGui.TextDisabled($"size {sc.x:0.##}, {sc.y:0.##}, {sc.z:0.##}"); }
            ImGui.SameLine(0, sp);
            int seg = SmallSegmented("axes", localAxes ? 0 : 1, "local", "world", w);
            if (seg == 0) localAxes = true; else if (seg == 1) localAxes = false;
            if (transformDetail)
            {
                var e = eulerEdit;
                ImGui.TextDisabled("rotation");
                if (AxisChips("rot", ref e, 0.5f, "%.1f°")) { eulerEdit = e; EditCommands.Set(tr, "m_LocalRotation", Quaternion.Euler(U(e)), merge: !chipActivated); }
                eulerActive |= ImGui.IsItemActive();
                var s = N(tr.localScale);
                ImGui.TextDisabled("scale");
                if (AxisChips("scl", ref s, 0.02f, "%.3f")) EditCommands.Set(tr, "m_LocalScale", U(s), merge: !chipActivated);
                ImGui.TextDisabled($"world {tr.position.x:0.##}, {tr.position.y:0.##}, {tr.position.z:0.##}");
            }
            EndCard(true);
        }

        static bool chipActivated;

        /// <summary>A drag value with a small name inside its left end (the axis letter, "turn", "size"); the number in
        /// the panel's text colour, so the colour is only a hint.</summary>
        static bool LabelledDrag(string id, string label, System.Numerics.Vector4 labelColor, ref float v, float speed, float min, float max, string fmt, float width)
        {
            var lw = ImGui.CalcTextSize(label).X;
            var pad = ImGui.GetStyle().FramePadding;
            ImGui.SetNextItemWidth(width);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new NV2(pad.X + lw + 6 * Scale, pad.Y));
            bool changed = ImGui.DragFloat(id, ref v, speed, min, max, fmt);
            ImGui.PopStyleVar();
            var r0 = ImGui.GetItemRectMin(); var r1 = ImGui.GetItemRectMax();
            ImGui.GetWindowDrawList().AddText(new NV2(r0.X + pad.X, r0.Y + (r1.Y - r0.Y - ImGui.GetTextLineHeight()) * 0.5f), Theme.U32(labelColor), label);
            return changed;
        }

        /// <summary>Three value chips, x / y / z, each with its axis letter in the axis colour; true while one changes.</summary>
        static bool AxisChips(string id, ref System.Numerics.Vector3 v, float speed, string fmt)
        {
            var t = Theme.Current;
            float avail = ImGui.GetContentRegionAvail().X - 10 * Scale, sp = ImGui.GetStyle().ItemInnerSpacing.X;
            float w = (avail - sp * 2) / 3;
            bool changed = false; chipActivated = false;
            for (int i = 0; i < 3; i++)
            {
                if (i > 0) ImGui.SameLine(0, sp);
                float c = i == 0 ? v.X : i == 1 ? v.Y : v.Z;
                var col = i == 0 ? t.AxisX : i == 1 ? t.AxisY : t.AxisZ;
                if (LabelledDrag(AxisIds[i] + id, AxisNames[i], col, ref c, speed, 0, 0, fmt, w))
                {
                    if (i == 0) v.X = c; else if (i == 1) v.Y = c; else v.Z = c;
                    changed = true; chipActivated |= ImGui.IsItemActivated();
                }
            }
            return changed;
        }
        static readonly string[] AxisIds = { "##x", "##y", "##z" }, AxisNames = { "x", "y", "z" };

        static readonly string[] segLabels = new string[2];

        /// <summary>Two choices in one control the height of a value chip (its rounding nested inside the track's);
        /// `width` 0 = as wide as the words.</summary>
        static int SmallSegmented(string id, int active, string a, string b, float width = 0)
        {
            var t = Theme.Current;
            int clicked = -1;
            segLabels[0] = a; segLabels[1] = b;
            var dl = ImGui.GetWindowDrawList();
            var start = ImGui.GetCursorScreenPos();
            float h = ImGui.GetFrameHeight(), inset = 2 * Scale, x = start.X + inset;
            float total = width > 0 ? width : ImGui.CalcTextSize(a).X + ImGui.CalcTextSize(b).X + 28 * Scale;
            float rad = ImGui.GetStyle().FrameRounding;
            dl.AddRectFilled(start, start + new NV2(total, h), Theme.U32(t.Control), rad);
            float half = (total - inset * 2) * 0.5f;
            for (int i = 0; i < 2; i++)
            {
                ImGui.SetCursorScreenPos(new NV2(x, start.Y));
                if (ImGui.InvisibleButton(i == 0 ? "##sa" + id : "##sb" + id, new NV2(half, h))) clicked = i;
                if (i == active) dl.AddRectFilled(new NV2(x, start.Y + inset), new NV2(x + half, start.Y + h - inset), Theme.U32(t.ControlActive), Math.Max(0, rad - inset));
                var ts = ImGui.CalcTextSize(segLabels[i]);
                dl.AddText(new NV2(x + (half - ts.X) * 0.5f, start.Y + (h - ts.Y) * 0.5f), Theme.U32(i == active ? t.TextOnLight : t.TextDim), segLabels[i]);
                x += half;
            }
            ImGui.SetCursorScreenPos(start); ImGui.Dummy(new NV2(total, h));
            return clicked == active ? -1 : clicked;
        }

        // ------------------------------------------------------------------ behaviour cards

        static void ComponentCard(GameObject go, Component c, int index)
        {
            var t = Theme.Current;
            var type = c.GetType();
            bool engine = type.Assembly == typeof(Object).Assembly;
            int key = c.GetInstanceID();
            if (!cardOpen.TryGetValue(key, out bool open)) open = false;
            if (expandComponent != null && type.Name == expandComponent) open = true;
            if (Filtering)
            {
                // filtering: only the behaviours with a matching value, unfolded (the folded state is kept for later)
                if (engine || !AnyFieldMatches(type)) return;
                BeginCard("c" + index);
                ImGui.PushFont(ImGuiBackend.BoldFont); ImGui.TextUnformatted(Nice(type.Name)); ImGui.PopFont();
                Fields(c, c, type, "", 0);
                EndCard(true);
                return;
            }
            BeginCard("c" + index);
            // header: chevron and name (click folds), the on/off switch at the right
            var hp = ImGui.GetCursorScreenPos();
            float headW = ImGui.GetContentRegionAvail().X - 52 * Scale;
            if (ImGui.InvisibleButton("##head", new NV2(headW, ImGui.GetFrameHeight()))) { open = !open; }
            bool hov = ImGui.IsItemHovered();
            if (ImGui.BeginPopupContextItem("comp"))
            {
                if (ImGui.MenuItem("Remove", null, false, Structure.Writable(c) || !SceneSources.TryGet(c, out _)))
                { if (Structure.RemoveComponent(c)) Status($"Removed {Nice(type.Name)} (Ctrl+Z brings it back)"); else Status(Structure.Refusal(go, true) ?? "Can't remove that"); }
                ImGui.EndPopup();
            }
            cardOpen[key] = open;
            var dl = ImGui.GetWindowDrawList();
            float fh = ImGui.GetFrameHeight();
            var chev = hp + new NV2(6 * Scale, fh * 0.5f);
            uint cc = Theme.U32(hov ? t.Text : t.TextDim);
            float r = 3.5f * Scale;
            if (open) { dl.AddLine(chev + new NV2(-r, -r * 0.5f), chev + new NV2(0, r * 0.5f), cc, 1.5f * Scale); dl.AddLine(chev + new NV2(0, r * 0.5f), chev + new NV2(r, -r * 0.5f), cc, 1.5f * Scale); }
            else { dl.AddLine(chev + new NV2(-r * 0.5f, -r), chev + new NV2(r * 0.5f, 0), cc, 1.5f * Scale); dl.AddLine(chev + new NV2(r * 0.5f, 0), chev + new NV2(-r * 0.5f, r), cc, 1.5f * Scale); }
            ImGui.PushFont(ImGuiBackend.BoldFont);
            dl.AddText(hp + new NV2(18 * Scale, (fh - ImGui.GetTextLineHeight()) * 0.5f), Theme.U32(t.Text), Nice(type.Name));
            ImGui.PopFont();
            if (c is Behaviour b)
            {
                ImGui.SameLine(ContentRight - 50 * Scale);
                bool en = b.enabled;
                if (Switch("##en", ref en)) EditCommands.Set(b, "m_Enabled", en);
            }
            if (!open)
            {
                // folded: one line that says what it is set to
                string sum = Summary(c, engine);
                if (sum.Length > 0)
                {
                    ImGui.PushStyleColor(ImGuiCol.Text, t.TextDim);
                    ImGui.PushTextWrapPos(ContentRight - 12 * Scale);
                    ImGui.TextUnformatted(sum);
                    ImGui.PopTextWrapPos();
                    ImGui.PopStyleColor();
                }
            }
            else
            {
                if (!engine) { RoleLine(type); Fields(c, c, type, "", 0); }
                else EngineComponent(c);
            }
            if (!engine) LinkChips(c, type, open);
            EndCard(open);
        }

        // ------------------------------------------------------------------ summaries

        static readonly StringBuilder sumSb = new StringBuilder();

        /// <summary>The first few values of a behaviour in one line ("Interact · Horse Profile · id 0").</summary>
        static string Summary(Component c, bool engine)
        {
            sumSb.Clear();
            switch (c)
            {
                case Light l: return $"{l.type} · intensity {l.intensity:0.##} · range {l.range:0.#}";
                case Camera cam: return $"FOV {cam.fieldOfView:0} · {cam.nearClipPlane:0.##}–{cam.farClipPlane:0} m";
                case Renderer rr: return $"{(rr.enabled ? "drawn" : "hidden")} · {rr.sharedMaterials.Length} material{(rr.sharedMaterials.Length == 1 ? "" : "s")}";
                case MeshFilter mf: return mf.sharedMesh ? $"{mf.sharedMesh.name} · {mf.sharedMesh.vertexCount} vertices" : "no mesh";
                case Rigidbody rb: return $"{(rb.isKinematic ? "kinematic" : "dynamic")} · {rb.mass:0.##} kg";
                case BoxCollider bc: return $"box {bc.size.x:0.##} × {bc.size.y:0.##} × {bc.size.z:0.##}{(bc.isTrigger ? " · trigger" : "")}";
                case SphereCollider sc: return $"sphere r {sc.radius:0.##}{(sc.isTrigger ? " · trigger" : "")}";
                case CapsuleCollider cc: return $"capsule r {cc.radius:0.##} h {cc.height:0.##}{(cc.isTrigger ? " · trigger" : "")}";
                case AudioSource a: return a.clip ? $"{a.clip.name} · volume {a.volume:0.##}{(a.loop ? " · loops" : "")}" : "no clip";
            }
            if (engine) return "";
            var fields = SerializedFieldsOf(c.GetType());
            int n = 0;
            foreach (var f in fields)
            {
                if (n >= 3) break;
                object v;
                try { v = f.GetValue(c); } catch { continue; }
                string s = ShortValue(f, v);
                if (s == null) continue;
                if (n > 0) sumSb.Append(" · ");
                sumSb.Append(s);
                n++;
            }
            return sumSb.ToString();
        }

        static string ShortValue(FieldInfo f, object v)
        {
            string name = Nice(f.Name).ToLowerInvariant();
            switch (v)
            {
                case null: return null;
                case bool b: return b ? name : null;
                case float x: return $"{name} {x:0.##}";
                case double d: return $"{name} {d:0.##}";
                case int i: return $"{name} {i}";
                case string s: return s.Length == 0 ? null : s.Length > 18 ? s.Substring(0, 17) + "…" : s;
                case Enum e: return $"{name} {Nice(e.ToString()).ToLowerInvariant()}";
                case Object o: return o ? o.name : null;
                case Vector3 v3: return $"{name} {v3.x:0.#}, {v3.y:0.#}, {v3.z:0.#}";
                case Color col: return null;
                case IList l: return l.Count > 0 ? $"{l.Count} {name}" : null;
                default: return null;
            }
        }

        static readonly Dictionary<Type, List<FieldInfo>> serializedFields = new Dictionary<Type, List<FieldInfo>>();

        static List<FieldInfo> SerializedFieldsOf(Type t)
        {
            if (serializedFields.TryGetValue(t, out var l)) return l;
            l = new List<FieldInfo>();
            var chain = new List<Type>();
            for (var x = t; x != null && x != typeof(MonoBehaviour) && x != typeof(Behaviour) && x != typeof(Component); x = x.BaseType) chain.Insert(0, x);
            foreach (var x in chain)
                foreach (var f in x.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (f.IsNotSerialized || f.IsInitOnly) continue;
                    if (!f.IsPublic && f.GetCustomAttribute<SerializeField>() == null) continue;
                    if (f.GetCustomAttribute<HideInInspector>() != null) continue;
                    l.Add(f);
                }
            serializedFields[t] = l;
            return l;
        }

        // ------------------------------------------------------------------ profile and script links

        static readonly Dictionary<Object, int> shareCount = new Dictionary<Object, int>();
        static int shareFrame = -1000;

        /// <summary>The profile it uses (a ScriptableObject field) and how many share it; a link to the script.</summary>
        static void LinkChips(Component c, Type type, bool open)
        {
            var t = Theme.Current;
            Object profile = null;
            foreach (var f in SerializedFieldsOf(type))
                if (typeof(ScriptableObject).IsAssignableFrom(f.FieldType) && f.GetValue(c) is Object o && o) { profile = o; break; }
            if (profile != null)
            {
                int shared = SharedBy(profile, type);
                string label = shared > 1 ? $"Profile: {profile.name} · shared by {shared}" : $"Profile: {profile.name}";
                if (TextChip(label, "##profile")) Inspect(profile);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(shared > 1 ? $"{shared} behaviours use this profile: changing it changes them all" : "Open the profile");
                ImGui.SameLine();
            }
            if (TextChip("Open script", "##script")) OpenScript(type);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(ScriptPath(type) ?? "No script file found");
        }

        static int SharedBy(Object profile, Type type)
        {
            if (Time.frameCount - shareFrame > 120) { shareCount.Clear(); shareFrame = Time.frameCount; }
            if (shareCount.TryGetValue(profile, out int n)) return n;
            n = 0;
            foreach (var other in Object.FindObjectsOfType(type))
                foreach (var f in SerializedFieldsOf(type))
                    if (typeof(ScriptableObject).IsAssignableFrom(f.FieldType) && ReferenceEquals(f.GetValue(other), profile)) { n++; break; }
            shareCount[profile] = n;
            return n;
        }

        static string ScriptPath(Type type)
        {
            var db = AssetLoader.Db;
            var g = ScriptTypes.GuidOf(type);
            return g != null ? db?.GetFullPath(g) : null;
        }

        static void OpenScript(Type type)
        {
            var path = ScriptPath(type);
            if (path == null) { Status($"No script file for {type.Name}"); return; }
            Log.Info($"editor: open script {path}");
            if (options.Headless) { Status($"Script: {path}"); return; }
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); Status($"Opened {System.IO.Path.GetFileName(path)}"); }
            catch (Exception e) { Status($"Couldn't open {System.IO.Path.GetFileName(path)}: {e.Message}"); }
        }
    }
}
