using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using ImGuiNET;
using Kettle.Compat.Editing;
using UnityEngine;
using Object = UnityEngine.Object;
using NV2 = System.Numerics.Vector2;
using NV3 = System.Numerics.Vector3;
using NV4 = System.Numerics.Vector4;

namespace Kettle.Editor
{
    public static partial class EditorApp
    {
        static string expandComponent;
        static string fieldPath, forceOpenList, forcePick;
        static bool forceAddComponent;   // scripts: a list shown open, a reference field's picker shown
        // the filter (/ focuses it): only the fields whose names hold it, their cards unfolded; a value the command bar
        // opened is lit for a moment
        static string inspectorFilter = "";
        static string litField; static float litUntil;
        static bool focusFilter;
        static Object filterFor;
        static bool Filtering => inspectorFilter.Length > 0;
        static bool FilterMatch(string niceName) => niceName.Contains(inspectorFilter, StringComparison.OrdinalIgnoreCase);

        /// <summary>Whether any field of the type matches the filter (cards with none are left out while filtering).</summary>
        static bool AnyFieldMatches(Type t)
        {
            foreach (var f in SerializedFields(t)) if (FilterMatch(Nice(f.Name))) return true;
            return false;
        }

        static void FilterBox()
        {
            var cur = (Object)Selected ?? SelectedAsset;
            if (cur != filterFor) { filterFor = cur; if (litField == null || Time.realtimeSinceStartup > litUntil) inspectorFilter = ""; }
            var io = ImGui.GetIO();
            if (!io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Slash, false)) focusFilter = true;
            if (focusFilter) { ImGui.SetKeyboardFocusHere(); focusFilter = false; }
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##filter", "Filter values  ( / )", ref inspectorFilter, 64);
            if (ImGui.IsItemActive() && ImGui.IsKeyPressed(ImGuiKey.Escape)) inspectorFilter = "";
        }
        static readonly Dictionary<Type, FieldInfo[]> fieldCache = new Dictionary<Type, FieldInfo[]>();
        static readonly Dictionary<string, string> niceNames = new Dictionary<string, string>();
        static readonly List<Component> components = new List<Component>();
        static NV3 eulerEdit; static Transform eulerFor; static bool eulerActive;
        static readonly NV4 RoleWiring = new NV4(0.45f, 0.7f, 1f, 1f), RoleEngineering = new NV4(0.6f, 0.6f, 0.6f, 1f), RolePlacement = new NV4(0.5f, 0.9f, 0.5f, 1f);

        static void InspectorWindow()
        {
            // slides in from the right while something is selected (not while sculpting: the terrain's options sit there)
            inspT = Ease(inspT, (Selected || SelectedAsset) && !terrainMode);
            if (inspT <= 0) return;
            var io = ImGui.GetIO();
            float w = 350 * Scale, k = Smooth(inspT);
            ImGui.SetNextWindowPos(new NV2(io.DisplaySize.X - 20 * Scale - w + (1 - k) * (w + 40 * Scale), panelTop), ImGuiCond.Always);
            ImGui.SetNextWindowSize(new NV2(w, io.DisplaySize.Y - panelTop - 20 * Scale), ImGuiCond.Always);
            ImGui.PushStyleVar(ImGuiStyleVar.Alpha, ImGui.GetStyle().Alpha * k);
            bool open = true;
            bool vis = Frost.BeginPanel("Inspector", ref open, ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize, titled: !Selected);
            ImGui.PopStyleVar();
            if (!open) { Select(null); SelectedAsset = null; }
            if (!vis) { ImGui.End(); return; }
            ImGui.PushItemWidth(-w * 0.4f);
            if (Selected) GameObjectInspector(Selected);
            else if (SelectedAsset) AssetInspector(SelectedAsset);
            else
            {
                ImGui.TextDisabled("Nothing selected.");
                ImGui.TextWrapped("Click an object in the world or in the hierarchy. Assets (tuning profiles, tables) are in the hierarchy's Assets tab.");
            }
            ImGui.PopItemWidth();
            NewBehaviourPopup();
            ImGui.End();
        }

        static void SaveTargetLine(Object o)
        {
            var target = EditCommands.SaveTarget(o);
            if (target != null) { ImGui.TextDisabled("Saves to"); ImGui.SameLine(); ImGui.TextDisabled(target); }
            else ImGui.TextColored(new NV4(1f, 0.6f, 0.4f, 1f), "Made at run time: changes aren't saved");
        }

        static void GameObjectInspector(GameObject go)
        {
            InspectorHeader(go);
            FilterBox();
            if (!Filtering) TransformCard(go.transform);
            components.Clear();
            go.GetComponents(components);
            for (int i = 0; i < components.Count; i++)
            {
                var c = components[i];
                if (c == null || c is Transform) continue;
                ComponentCard(go, c, i);
            }
            ImGui.Spacing();
            AddComponentButton(go);
        }

        static string addFilter = "";
        static List<Type> addable;

        static void AddComponentButton(GameObject go)
        {
            var th = Theme.Current;
            // a white pill: the one bright control on the panel
            float w = ImGui.GetContentRegionAvail().X;
            ImGui.PushStyleColor(ImGuiCol.Button, th.ControlActive);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new NV4(1, 1, 1, 1));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, th.Accent);
            ImGui.PushStyleColor(ImGuiCol.Text, th.TextOnLight);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, ImGui.GetFrameHeight());
            ImGui.PushFont(ImGuiBackend.BoldFont);
            bool pressed = ImGui.Button("+  Add behaviour", new NV2(w, ImGui.GetFrameHeight() * 1.25f));
            ImGui.PopFont();
            ImGui.PopStyleVar();
            ImGui.PopStyleColor(4);
            if (pressed || forceAddComponent) { forceAddComponent = false; addFilter = ""; ImGui.OpenPopup("add"); }
            var bmin = ImGui.GetItemRectMin();
            ImGui.SetNextWindowPos(new NV2(bmin.X, bmin.Y - 8 * Scale), ImGuiCond.Appearing, new NV2(0, 1));
            ImGui.SetNextWindowSize(new NV2(w, 420 * Scale), ImGuiCond.Appearing);
            bool open = ImGui.BeginPopup("add");
            if (!open) return;
            if (addable == null)
            {
                addable = new List<Type>();
                foreach (var asm in Kettle.Compat.TypeCache.GameAssemblies)
                {
                    Type[] ts;
                    try { ts = asm.GetTypes(); } catch (ReflectionTypeLoadException e) { ts = Array.FindAll(e.Types, x => x != null); }
                    foreach (var t in ts)
                        if (typeof(MonoBehaviour).IsAssignableFrom(t) && !t.IsAbstract && !t.IsGenericTypeDefinition && Kettle.Compat.Loading.ScriptTypes.GuidOf(t) != null) addable.Add(t);
                }
                addable.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
                engineAddable.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            }
            if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##f", "Search behaviours", ref addFilter, 64);
            ImGui.BeginChild("types", new NV2(0, -ImGui.GetFrameHeightWithSpacing() - 4 * Scale));
            AddGroup(go, "This game", addable);
            AddGroup(go, "Engine", engineAddable);
            ImGui.EndChild();
            ImGui.Separator();
            if (ImGui.Selectable("New behaviour…")) { newBehaviourName = addFilter.Length > 0 ? addFilter : "NewBehaviour"; ImGui.CloseCurrentPopup(); ImGui.OpenPopup("newbehaviour"); newBehaviourOpen = true; }
            ImGui.EndPopup();
        }

        static readonly List<Type> engineAddable = new List<Type> { typeof(Light), typeof(Camera), typeof(MeshFilter), typeof(MeshRenderer), typeof(BoxCollider), typeof(SphereCollider), typeof(CapsuleCollider), typeof(MeshCollider), typeof(Rigidbody), typeof(AudioSource) };
        static string newBehaviourName = "NewBehaviour";
        static bool newBehaviourOpen;

        static void AddGroup(GameObject go, string title, List<Type> types)
        {
            bool header = false;
            foreach (var t in types)
            {
                string n = Nice(t.Name);
                if (addFilter.Length > 0 && !n.Contains(addFilter, StringComparison.OrdinalIgnoreCase) && !t.Name.Contains(addFilter, StringComparison.OrdinalIgnoreCase)) continue;
                if (!header) { header = true; ImGui.Spacing(); ImGui.TextDisabled(title); }
                if (ImGui.Selectable(n))
                {
                    var c = Structure.AddComponent(go, t);
                    Status(c ? $"Added {n}" : Structure.Refusal(go, true) ?? $"Can't add {n}");
                    if (c) cardOpen[c.GetInstanceID()] = true;
                    ImGui.CloseCurrentPopup();
                }
                if (ImGui.IsItemHovered() && t.Namespace != null) ImGui.SetTooltip(t.FullName);
            }
        }

        /// <summary>"New behaviour…": a name, then a C# file from a template in the edit layer's scripts.</summary>
        static void NewBehaviourPopup()
        {
            if (newBehaviourOpen) { ImGui.OpenPopup("newbehaviour"); newBehaviourOpen = false; }
            ImGui.SetNextWindowSize(new NV2(360 * Scale, 0));
            if (!ImGui.BeginPopupModal("newbehaviour", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.AlwaysAutoResize)) return;
            ImGui.PushFont(ImGuiBackend.BoldFont); ImGui.TextUnformatted("New behaviour"); ImGui.PopFont();
            ImGui.TextDisabled("A C# script from a template, in the edit layer's Scripts folder.");
            if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
            ImGui.SetNextItemWidth(-1);
            bool enter = ImGui.InputText("##nbname", ref newBehaviourName, 64, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.CharsNoBlank);
            string cls = NewScripts.ClassName(newBehaviourName);
            ImGui.TextDisabled(cls != null ? $"class {cls} : MonoBehaviour" : "Letters and digits, starting with a letter");
            ImGui.BeginDisabled(cls == null);
            if (ImGui.Button("Create", new NV2(120 * Scale, 0)) || (enter && cls != null))
            {
                var r = NewScripts.Create(cls, Selected);
                Status(r);
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndDisabled();
            ImGui.SameLine();
            if (ImGui.Button("Cancel", new NV2(120 * Scale, 0)) || ImGui.IsKeyPressed(ImGuiKey.Escape)) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        static void AssetInspector(Object a)
        {
            ImGui.TextUnformatted(a.name);
            ImGui.TextDisabled(Nice(a.GetType().Name));
            SaveTargetLine(a);
            ProfileUsers(a);
            ImGui.Separator();
            FilterBox();
            RoleLine(a.GetType());
            Fields(a, a, a.GetType(), "", 0);
        }

        static void RoleLine(Type t)
        {
            foreach (var at in t.GetCustomAttributes(false))
            {
                var n = at.GetType().Name;
                if (n == "WiringAttribute" || n == "EngineeringAttribute" || n == "PlacementAttribute")
                    ImGui.TextColored(RoleColor(n), $"[{n.Replace("Attribute", "")}] every field");
            }
        }

        static void EngineComponent(Component c)
        {
            switch (c)
            {
                case Renderer r:
                    ImGui.TextDisabled($"{(r.enabled ? "Drawn" : "Hidden")}, {r.sharedMaterials.Length} material(s)");
                    foreach (var m in r.sharedMaterials) if (m) { ImGui.Bullet(); ImGui.SameLine(); ObjectButton(m.name + " (" + (m.shader ? m.shader.name : "?") + ")", m); }
                    break;
                case MeshFilter mf: ImGui.TextDisabled(mf.sharedMesh ? $"{mf.sharedMesh.name}: {mf.sharedMesh.vertexCount} vertices" : "No mesh"); break;
                case Light l: ImGui.TextDisabled($"{l.type} light, intensity {l.intensity:0.##}, range {l.range:0.#}"); break;
                case Camera cam: ImGui.TextDisabled($"FOV {cam.fieldOfView:0.#}, clip {cam.nearClipPlane:0.##}..{cam.farClipPlane:0}"); break;
                case Collider col: ImGui.TextDisabled($"{(col.isTrigger ? "Trigger" : "Solid")}, bounds {col.bounds.size}"); break;
                case Rigidbody rb: ImGui.TextDisabled($"Mass {rb.mass:0.##}{(rb.isKinematic ? ", kinematic" : "")}"); break;
                default: ImGui.TextDisabled("Engine component"); break;
            }
            var props = EngineProps.For(c.GetType());
            if (props.Count == 0) { ImGui.TextDisabled("(nothing editable on this one yet)"); return; }
            foreach (var p in props)
            {
                if (p.Header != null) { ImGui.Spacing(); ImGui.TextColored(new NV4(0.8f, 0.85f, 0.95f, 1f), p.Header); }
                ImGui.PushID(p.Path);
                object v = p.Get(c);
                if (p.Type == typeof(float) && !float.IsNaN(p.Min))
                {
                    float x = (float)v;
                    bool ch = !float.IsNaN(p.Max) ? ImGui.SliderFloat(p.Label, ref x, p.Min, p.Max) : ImGui.DragFloat(p.Label, ref x, Math.Max(0.001f, Math.Abs(x) * 0.01f), p.Min, float.MaxValue, "%.3f");
                    if (ch) EditCommands.Set(c, p.Path, Math.Max(p.Min, x), merge: !ImGui.IsItemActivated());
                }
                else if (p.Type == typeof(int) && !float.IsNaN(p.Max))
                {
                    int x = (int)v;
                    if (ImGui.SliderInt(p.Label, ref x, (int)p.Min, (int)p.Max)) EditCommands.Set(c, p.Path, x, merge: !ImGui.IsItemActivated());
                }
                else Field(c, p.Path, p.Label, p.Type, v, null, 0);
                ImGui.PopID();
            }
        }

        // ------------------------------------------------------------------ fields

        static FieldInfo[] SerializedFields(Type t)
        {
            if (fieldCache.TryGetValue(t, out var fs)) return fs;
            var chain = new List<Type>();
            for (var x = t; x != null && x != typeof(object) && x != typeof(MonoBehaviour) && x != typeof(ScriptableObject) && x != typeof(Behaviour) && x != typeof(Component) && x != typeof(Object); x = x.BaseType) chain.Add(x);
            chain.Reverse();
            var list = new List<FieldInfo>();
            foreach (var x in chain)
                foreach (var f in x.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (f.IsInitOnly || f.IsNotSerialized || f.IsLiteral) continue;
                    if (!f.IsPublic && f.GetCustomAttribute<SerializeField>() == null) continue;
                    if (f.GetCustomAttribute<HideInInspector>() != null) continue;
                    if (!Serializable(f.FieldType)) continue;
                    list.Add(f);
                }
            return fieldCache[t] = list.ToArray();
        }

        static bool Serializable(Type t)
        {
            if (t.IsPrimitive || t.IsEnum || t == typeof(string)) return true;
            if (typeof(Object).IsAssignableFrom(t)) return true;
            if (t.IsArray) return t.GetArrayRank() == 1 && Serializable(t.GetElementType());
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>)) return Serializable(t.GetGenericArguments()[0]);
            if (t.Namespace == "UnityEngine") return t.IsValueType || t == typeof(AnimationCurve) || t == typeof(Gradient);
            if (typeof(Delegate).IsAssignableFrom(t) || t.IsAbstract || t.IsInterface || t.IsGenericType) return false;
            return t.IsSerializable || t.GetCustomAttribute<SerializableAttribute>() != null;
        }

        static void Fields(Object target, object owner, Type type, string prefix, int depth)
        {
            if (owner == null || depth > 8) return;
            var outer = ownerType;
            ownerType = type;
            try { FieldsOf(target, owner, type, prefix, depth); }
            finally { ownerType = outer; }
        }

        static void FieldsOf(Object target, object owner, Type type, string prefix, int depth)
        {
            foreach (var f in SerializedFields(type))
            {
                if (Filtering && depth == 0 && !FilterMatch(Nice(f.Name))) continue;
                if (!Filtering) foreach (var h in f.GetCustomAttributes<HeaderAttribute>()) { ImGui.Spacing(); ImGui.TextColored(new NV4(0.8f, 0.85f, 0.95f, 1f), h.header); }
                ImGui.PushID(f.Name);
                Field(target, prefix + f.Name, Nice(f.Name), f.FieldType, f.GetValue(owner), f, depth);
                ImGui.PopID();
            }
        }

        static void Field(Object target, string path, string label, Type type, object value, FieldInfo f, int depth)
        {
            if (litField == path && Time.realtimeSinceStartup < litUntil)
            {
                // the value the command bar went to, lit and fading
                var lp = ImGui.GetCursorScreenPos();
                float a = Math.Clamp((litUntil - Time.realtimeSinceStartup) / 1f, 0f, 1f);
                ImGui.GetWindowDrawList().AddRectFilled(lp - new NV2(4 * Scale, 2 * Scale), lp + new NV2(ImGui.GetContentRegionAvail().X + 4 * Scale, ImGui.GetFrameHeight() + 2 * Scale),
                    Theme.U32(Theme.WithAlpha(Theme.Current.Accent, 0.35f * a)), 4 * Scale);
            }
            Role(f);
            if ((value is IList || type.IsArray || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))) && type != typeof(string))
            {
                var list = value as IList;
                int count = list?.Count ?? 0;
                var et = EditCommands.ElementType(type);
                if (forceOpenList == path) ImGui.SetNextItemOpen(true);
                bool open = ImGui.TreeNodeEx($"{label}##l", ImGuiTreeNodeFlags.AllowOverlap, $"{label}  ({count})");
                // + on the header adds an item at the end (a copy of the last, as Unity does)
                ImGui.SameLine(ImGui.GetContentRegionAvail().X + ImGui.GetCursorPosX() - 24 * Scale);
                if (ImGui.SmallButton("+##add")) { EditCommands.ListInsert(target, path, count); Status($"{label}: added item {count}"); }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Add an item (a copy of the last)");
                if (open)
                {
                    int n = Math.Min(count, 200), remove = -1, insert = -1;
                    for (int i = 0; i < n; i++)
                    {
                        ImGui.PushID(i);
                        ImGui.PushStyleColor(ImGuiCol.Button, new NV4(1, 1, 1, 0.06f));
                        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new NV4(0.85f, 0.3f, 0.25f, 0.8f));
                        if (ImGui.SmallButton("x")) remove = i;
                        ImGui.PopStyleColor(2);
                        if (ImGui.IsItemHovered()) ImGui.SetTooltip($"Remove item {i}");
                        if (ImGui.BeginPopupContextItem("item"))
                        {
                            if (ImGui.MenuItem("Insert above")) insert = i;
                            if (ImGui.MenuItem("Duplicate")) insert = i + 1;
                            if (ImGui.MenuItem("Remove")) remove = i;
                            ImGui.EndPopup();
                        }
                        ImGui.SameLine();
                        ImGui.BeginGroup();
                        Field(target, $"{path}[{i}]", $"{i}", et, list[i], null, depth + 1);
                        ImGui.EndGroup();
                        ImGui.PopID();
                    }
                    if (count > n) ImGui.TextDisabled($"... {count - n} more");
                    ImGui.TreePop();
                    if (remove >= 0) { EditCommands.ListRemove(target, path, remove); Status($"{label}: removed item {remove}"); }
                    else if (insert >= 0) EditCommands.ListInsert(target, path, insert);
                }
                return;
            }
            if (IsNested(type))
            {
                if (value == null) { ImGui.TextDisabled($"{label}: none"); return; }
                if (ImGui.TreeNodeEx(label + "##n", 0, label))
                {
                    Fields(target, value, type, path + ".", depth + 1);
                    ImGui.TreePop();
                }
                return;
            }
            fieldPath = path;
            var rowStart = ImGui.GetCursorScreenPos();
            float frameW = ImGui.CalcItemWidth();
            bool changed = Leaf(label, type, value, f, out var nv);
            bool activated = ImGui.IsItemActivated();
            ValueRules(target, path, label, f, type, value, rowStart, frameW);
            AngleArc(f, value);
            HostPreviews(f, value);
            if (changed) EditCommands.Set(target, path, nv, merge: !activated);
            if (f != null && ImGui.IsItemHovered() && f.GetCustomAttribute<TooltipAttribute>() is TooltipAttribute tip)
            { ImGui.BeginTooltip(); ImGui.PushTextWrapPos(400 * Scale); ImGui.TextUnformatted(tip.tooltip); ImGui.PopTextWrapPos(); ImGui.EndTooltip(); }
        }

        static bool IsNested(Type t) => !t.IsPrimitive && !t.IsEnum && t != typeof(string) && !typeof(Object).IsAssignableFrom(t)
            && t.Namespace != "UnityEngine" && (t.IsSerializable || t.GetCustomAttribute<SerializableAttribute>() != null);

        static void Role(FieldInfo f)
        {
            string role = null;
            if (f != null)
                foreach (var a in f.GetCustomAttributes(false))
                {
                    var n = a.GetType().Name;
                    if (n == "WiringAttribute" || n == "EngineeringAttribute" || n == "PlacementAttribute") role = n;
                }
            if (role == null) { ImGui.Dummy(new NV2(10 * Scale, 1)); ImGui.SameLine(); return; }
            ImGui.TextColored(RoleColor(role), role.Substring(0, 1));
            if (ImGui.IsItemHovered()) { ImGui.BeginTooltip(); ImGui.TextUnformatted(role.Replace("Attribute", "") + RoleHelp(role)); ImGui.EndTooltip(); }
            ImGui.SameLine();
        }
        static NV4 RoleColor(string role) => role.StartsWith("Wiring") ? RoleWiring : role.StartsWith("Placement") ? RolePlacement : RoleEngineering;
        static string RoleHelp(string role) => role.StartsWith("Wiring") ? ": a connection, not a design value" : role.StartsWith("Placement") ? ": a value for this one placed object" : ": an engineering constant or runtime state";

        static bool Leaf(string label, Type t, object v, FieldInfo f, out object nv)
        {
            nv = null;
            var range = f?.GetCustomAttribute<RangeAttribute>();
            var min = f?.GetCustomAttribute<MinAttribute>();
            if (t == typeof(bool)) { bool b = v is bool x && x; if (ImGui.Checkbox(label, ref b)) { nv = b; return true; } return false; }
            if (t == typeof(float) || t == typeof(double))
            {
                float x = Convert.ToSingle(v);
                bool ch = range != null ? ImGui.SliderFloat(label, ref x, range.min, range.max) : ImGui.DragFloat(label, ref x, Math.Max(0.001f, Math.Abs(x) * 0.01f), min?.min ?? float.MinValue, float.MaxValue, "%.3f");
                if (ch) { if (min != null) x = Math.Max(min.min, x); nv = t == typeof(double) ? (object)(double)x : x; }
                return ch;
            }
            if (t == typeof(int) || t == typeof(long) || t == typeof(uint) || t == typeof(short) || t == typeof(ushort) || t == typeof(byte) || t == typeof(sbyte))
            {
                int x = Convert.ToInt32(v);
                bool ch = range != null ? ImGui.SliderInt(label, ref x, (int)range.min, (int)range.max) : ImGui.DragInt(label, ref x, 0.2f, min != null ? (int)min.min : int.MinValue, int.MaxValue);
                if (ch) nv = Convert.ChangeType(x, t);
                return ch;
            }
            if (t == typeof(string))
            {
                string s = (string)v ?? "";
                bool ch = f?.GetCustomAttribute<TextAreaAttribute>() != null
                    ? ImGui.InputTextMultiline(label, ref s, 4096, new NV2(-190 * Scale, ImGui.GetTextLineHeight() * 4))
                    : ImGui.InputText(label, ref s, 1024);
                if (ch) nv = s;
                return ch;
            }
            if (t.IsEnum) return EnumCombo(label, t, v, out nv);
            if (t == typeof(Vector2)) { var x = (Vector2)v; var n = new NV2(x.x, x.y); if (ImGui.DragFloat2(label, ref n, 0.02f)) { nv = new Vector2(n.X, n.Y); return true; } return false; }
            if (t == typeof(Vector3)) { var n = N((Vector3)v); if (ImGui.DragFloat3(label, ref n, 0.02f)) { nv = U(n); return true; } return false; }
            if (t == typeof(Vector4)) { var x = (Vector4)v; var n = new NV4(x.x, x.y, x.z, x.w); if (ImGui.DragFloat4(label, ref n, 0.02f)) { nv = new Vector4(n.X, n.Y, n.Z, n.W); return true; } return false; }
            if (t == typeof(Vector2Int)) { var x = (Vector2Int)v; var a = new[] { x.x, x.y }; if (ImGui.DragInt2(label, ref a[0], 0.2f)) { nv = new Vector2Int(a[0], a[1]); return true; } return false; }
            if (t == typeof(Vector3Int)) { var x = (Vector3Int)v; var a = new[] { x.x, x.y, x.z }; if (ImGui.DragInt3(label, ref a[0], 0.2f)) { nv = new Vector3Int(a[0], a[1], a[2]); return true; } return false; }
            if (t == typeof(Quaternion)) { var e = N(((Quaternion)v).eulerAngles); if (ImGui.DragFloat3(label, ref e, 0.5f)) { nv = Quaternion.Euler(U(e)); return true; } return false; }
            if (t == typeof(Color)) { var c = (Color)v; var n = new NV4(c.r, c.g, c.b, c.a); if (ImGui.ColorEdit4(label, ref n, ImGuiColorEditFlags.Float | ImGuiColorEditFlags.AlphaPreviewHalf)) { nv = new Color(n.X, n.Y, n.Z, n.W); return true; } return false; }
            if (t == typeof(Color32)) { var c = (Color32)v; var n = new NV4(c.r / 255f, c.g / 255f, c.b / 255f, c.a / 255f); if (ImGui.ColorEdit4(label, ref n)) { nv = (Color32)new Color(n.X, n.Y, n.Z, n.W); return true; } return false; }
            if (typeof(Object).IsAssignableFrom(t)) return ObjectField(label, t, v as Object, out nv);
            if (t == typeof(LayerMask)) { ImGui.TextDisabled($"{label}: {MaskNames((LayerMask)v)}"); return false; }
            if (t == typeof(AnimationCurve)) { CurvePreview(label, v as AnimationCurve); return false; }
            if (t == typeof(Gradient)) { GradientPreview(label, v as Gradient); return false; }
            ImGui.TextDisabled($"{label}: {t.Name}");
            return false;
        }

        static void ObjectButton(string text, Object o)
        {
            ImGui.BeginDisabled(!o);
            if (ImGui.Button(text))
            {
                if (o is GameObject g) Select(g);
                else if (o is Component c) Select(c.gameObject);
                else Inspect(o);
            }
            ImGui.EndDisabled();
        }

        static string MaskNames(LayerMask m)
        {
            int v = m.value;
            if (v == 0) return "Nothing";
            if (v == -1) return "Everything";
            var sb = new StringBuilder();
            for (int i = 0; i < 32; i++) if ((v & (1 << i)) != 0) { if (sb.Length > 0) sb.Append(", "); sb.Append(LayerMask.LayerToName(i) is string n && n.Length > 0 ? n : i.ToString()); }
            return sb.ToString();
        }

        static bool EnumCombo(string label, Type t, object v, out object nv)
        {
            nv = null;
            bool flags = t.GetCustomAttribute<FlagsAttribute>() != null;
            string cur = v?.ToString() ?? "";
            bool changed = false;
            if (ImGui.BeginCombo(label, cur))
            {
                long curBits = Convert.ToInt64(v);
                foreach (var val in Enum.GetValues(t))
                {
                    long bits = Convert.ToInt64(val);
                    bool sel = flags ? bits != 0 && (curBits & bits) == bits : bits == curBits;
                    if (ImGui.Selectable(val.ToString(), sel))
                    {
                        nv = flags ? Enum.ToObject(t, sel ? curBits & ~bits : curBits | bits) : val;
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }
            return changed;
        }

        /// <summary>"jumpHeight" → "Jump Height", "m_Speed" → "Speed", "_rigidbody" → "Rigidbody" (Unity's inspector names).</summary>
        static string Nice(string n)
        {
            if (niceNames.TryGetValue(n, out var s)) return s;
            var src = n.StartsWith("m_", StringComparison.Ordinal) ? n.Substring(2) : n.TrimStart('_');
            var sb = new StringBuilder();
            for (int i = 0; i < src.Length; i++)
            {
                char c = src[i];
                if (i == 0) { sb.Append(char.ToUpperInvariant(c)); continue; }
                bool split = char.IsUpper(c) && (!char.IsUpper(src[i - 1]) || (i + 1 < src.Length && char.IsLower(src[i + 1])));
                split |= char.IsDigit(c) && !char.IsDigit(src[i - 1]);
                if (split) sb.Append(' ');
                sb.Append(c);
            }
            return niceNames[n] = sb.ToString();
        }

        static NV3 N(Vector3 v) => new NV3(v.x, v.y, v.z);
        static Vector3 U(NV3 v) => new Vector3(v.X, v.Y, v.Z);
    }
}
