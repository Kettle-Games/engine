using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using ImGuiNET;
using Kettle.Compat.Editing;
using Kettle.Compat.Loading;
using UnityEngine;
using Object = UnityEngine.Object;
using NV2 = System.Numerics.Vector2;
using NV4 = System.Numerics.Vector4;

namespace Kettle.Editor
{
    /// <summary>
    /// Object reference fields: the reference as a button (click selects it), a picker (scene objects, loaded assets and
    /// the project's files of the field's type, searchable, "None" first), and drop targets for objects dragged from the
    /// hierarchy or the Assets tab.
    /// </summary>
    public static partial class EditorApp
    {
        internal const string DragPayload = "KETTLE_OBJECT";
        internal static Object dragged;

        static Type pickerType;
        static string pickerFilter = "";
        static int pickerFrame = -1000;
        static readonly List<Object> pickerObjects = new List<Object>();
        static readonly List<string> pickerFiles = new List<string>();
        static readonly Dictionary<string, string> scriptOfAsset = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static readonly Regex scriptGuid = new Regex(@"m_Script: \{fileID: \d+, guid: ([0-9a-f]{32})", RegexOptions.Compiled);
        static Object pickedValue; static bool picked;

        /// <summary>Starts dragging an object (from a hierarchy or asset row) onto reference fields.</summary>
        internal static void DragSource(Object o)
        {
            if (!o || !ImGui.BeginDragDropSource()) return;
            dragged = o;
            unsafe { int id = o.GetInstanceID(); ImGui.SetDragDropPayload(DragPayload, (IntPtr)(&id), sizeof(int)); }
            ImGui.TextUnformatted($"{o.name}  ({o.GetType().Name})");
            ImGui.EndDragDropSource();
        }

        static bool ObjectField(string label, Type t, Object o, out object nv)
        {
            nv = null;
            bool changed = false;
            ImGui.PushID(label);
            float pickW = ImGui.GetFrameHeight();
            float w = Math.Max(60 * Scale, ImGui.CalcItemWidth() - pickW - ImGui.GetStyle().ItemInnerSpacing.X);
            ImGui.PushStyleVar(ImGuiStyleVar.ButtonTextAlign, new NV2(0, 0.5f));
            if (!o) ImGui.PushStyleColor(ImGuiCol.Text, new NV4(0.6f, 0.6f, 0.6f, 1f));
            if (ImGui.Button(o ? $"{o.name}  ({Nice(o.GetType().Name)})" : $"None ({Nice(t.Name)})", new NV2(w, 0)) && o)
            {
                if (o is GameObject g) Select(g);
                else if (o is Component c) Select(c.gameObject);
                else Inspect(o);
            }
            if (!o) ImGui.PopStyleColor();
            ImGui.PopStyleVar();
            if (ImGui.IsItemHovered() && o) ImGui.SetTooltip(EditCommands.SaveTarget(o) ?? "made at run time");
            // drop an object from the hierarchy or the Assets tab
            if (ImGui.BeginDragDropTarget())
            {
                var cand = Fit(dragged, t);
                if (cand)
                {
                    var payload = ImGui.AcceptDragDropPayload(DragPayload);
                    unsafe { if (payload.NativePtr != null) { nv = cand; changed = true; } }
                }
                ImGui.EndDragDropTarget();
            }
            ImGui.SameLine(0, ImGui.GetStyle().ItemInnerSpacing.X);
            if (ImGui.Button("o", new NV2(pickW, 0)) || (forcePick != null && forcePick == fieldPath)) { forcePick = null; OpenPicker(t); ImGui.OpenPopup("pick"); }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip($"Pick a {Nice(t.Name)}");
            var below = new NV2(ImGui.GetItemRectMax().X, ImGui.GetItemRectMax().Y);
            if (Picker(t, o, below)) { nv = pickedValue; changed = true; }
            ImGui.SameLine(0, ImGui.GetStyle().ItemInnerSpacing.X);
            ImGui.TextUnformatted(label);
            ImGui.PopID();
            return changed && !ReferenceEquals(nv, o);
        }

        /// <summary>What a dropped object gives a field of type t: itself, its GameObject, or its component of that type.</summary>
        static Object Fit(Object o, Type t)
        {
            if (!o) return null;
            if (t.IsInstanceOfType(o)) return o;
            if (o is Component c && t == typeof(GameObject)) return c.gameObject;
            if (o is GameObject g && typeof(Component).IsAssignableFrom(t)) return g.GetComponent(t);
            return null;
        }

        static void OpenPicker(Type t)
        {
            pickerType = t; pickerFilter = ""; pickerFrame = -1000;
        }

        static bool Picker(Type t, Object current, NV2 anchor)
        {
            // under the field, right-aligned to the picker button, kept on screen
            var size = new NV2(380 * Scale, 420 * Scale);
            var ds = ImGui.GetIO().DisplaySize;
            var at = new NV2(Math.Clamp(anchor.X - size.X, 0, Math.Max(0, ds.X - size.X)), Math.Clamp(anchor.Y + 2, 0, Math.Max(0, ds.Y - size.Y)));
            ImGui.SetNextWindowPos(at, ImGuiCond.Appearing);
            ImGui.SetNextWindowSize(size, ImGuiCond.Appearing);
            ImGui.PushStyleColor(ImGuiCol.PopupBg, new NV4(0.10f, 0.11f, 0.13f, 1f));
            bool open = ImGui.BeginPopup("pick");
            ImGui.PopStyleColor();
            if (!open) return false;
            bool result = false;
            if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##filter", $"Search {Nice(t.Name)}", ref pickerFilter, 128);
            if (pickerType != t || Time.frameCount - pickerFrame > 120) Gather(t);
            ImGui.BeginChild("list");
            if (ImGui.Selectable("None", !current)) { pickedValue = null; result = true; ImGui.CloseCurrentPopup(); }
            string lastHead = null;
            int shown = 0;
            foreach (var x in pickerObjects)
            {
                if (!x || !Match(x.name)) continue;
                bool asset = AssetLoader.TryFindRef(x, out _, out _);
                string head = asset ? "Loaded assets" : "In the scene";
                if (head != lastHead) { ImGui.SeparatorText(head); lastHead = head; }
                if (++shown > 400) break;
                ImGui.PushID(x.GetInstanceID());
                string where = x is Component c ? c.gameObject.name : x is GameObject g && g.transform.parent ? g.transform.parent.name : null;
                if (ImGui.Selectable(where != null && where != x.name ? $"{x.name}   ({where})" : x.name, x == current)) { pickedValue = x; result = true; ImGui.CloseCurrentPopup(); }
                ImGui.PopID();
            }
            bool fileHead = false;
            foreach (var path in pickerFiles)
            {
                if (!Match(path)) continue;
                if (!fileHead) { ImGui.SeparatorText("In the project (loads on pick)"); fileHead = true; }
                if (++shown > 800) break;
                if (ImGui.Selectable(path))
                {
                    try { pickedValue = AssetLoader.LoadMain(path, t); } catch (Exception e) { Log.Exception(e, "editor: loading " + path); pickedValue = null; }
                    if (pickedValue && !t.IsInstanceOfType(pickedValue)) pickedValue = Fit(pickedValue, t);
                    if (pickedValue) { result = true; ImGui.CloseCurrentPopup(); }
                    else Status($"{path} has no {Nice(t.Name)}");
                }
            }
            ImGui.EndChild();
            ImGui.EndPopup();
            return result;
        }

        static bool Match(string s) => pickerFilter.Length == 0 || s.Contains(pickerFilter, StringComparison.OrdinalIgnoreCase);

        /// <summary>Candidates for a field of type t: scene objects, loaded assets, then unloaded project files that hold one.</summary>
        static void Gather(Type t)
        {
            pickerType = t; pickerFrame = Time.frameCount;
            pickerObjects.Clear(); pickerFiles.Clear();
            var seen = new HashSet<Object>();
            var loaded = new List<Object>();
            AssetLoader.LoadedAssets(loaded);
            var assets = new List<Object>();
            var loadedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in loaded)
            {
                if (!a || !AssetLoader.TryFindRef(a, out var guid, out _)) continue;
                if (AssetLoader.Db?.GetPath(guid) is string p) loadedPaths.Add(p);
                if (t.IsInstanceOfType(a) && seen.Add(a)) assets.Add(a);
            }
            if (typeof(Component).IsAssignableFrom(t) || t == typeof(GameObject) || t == typeof(Object))
            {
                foreach (var x in Object.FindObjectsByType(t == typeof(Object) ? typeof(GameObject) : t, FindObjectsInactive.Include, FindObjectsSortMode.None))
                    if (x && !AssetLoader.TryFindRef(x, out _, out _) && seen.Add(x)) pickerObjects.Add(x);
                pickerObjects.Sort((a, b) => string.Compare(a.name, b.name, StringComparison.OrdinalIgnoreCase));
            }
            assets.Sort((a, b) => string.Compare(a.name, b.name, StringComparison.OrdinalIgnoreCase));
            pickerObjects.AddRange(assets);

            var db = AssetLoader.Db;
            if (db == null) return;
            var exts = Extensions(t);
            bool scriptable = typeof(ScriptableObject).IsAssignableFrom(t) || t == typeof(Object);
            foreach (var path in db.AssetPaths)
            {
                if (!path.StartsWith("Assets/", StringComparison.Ordinal) || loadedPaths.Contains(path)) continue;
                string ext = Path.GetExtension(path);
                if (exts != null && Array.IndexOf(exts, ext.ToLowerInvariant()) >= 0) { pickerFiles.Add(path); continue; }
                if (scriptable && ext.Equals(".asset", StringComparison.OrdinalIgnoreCase))
                {
                    var st = ScriptTypes.Resolve(ScriptOf(path));
                    if (st != null && t.IsAssignableFrom(st)) pickerFiles.Add(path);
                }
            }
            pickerFiles.Sort(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>The m_Script guid of a ScriptableObject asset (read once from the file's head).</summary>
        static string ScriptOf(string assetPath)
        {
            if (scriptOfAsset.TryGetValue(assetPath, out var g)) return g;
            g = null;
            try
            {
                var full = AssetLoader.FullPathOf(assetPath);
                using var r = new StreamReader(full);
                var buf = new char[2048];
                int n = r.ReadBlock(buf, 0, buf.Length);
                var m = scriptGuid.Match(new string(buf, 0, n));
                if (m.Success) g = m.Groups[1].Value;
            }
            catch { }
            return scriptOfAsset[assetPath] = g;
        }

        static string[] Extensions(Type t)
        {
            if (t == typeof(GameObject)) return new[] { ".prefab", ".fbx", ".obj" };
            if (t == typeof(Material)) return new[] { ".mat" };
            if (t == typeof(Texture2D) || t == typeof(Texture) || t == typeof(Sprite)) return new[] { ".png", ".jpg", ".jpeg", ".tga", ".psd", ".exr", ".tif", ".tiff", ".bmp" };
            if (t == typeof(AudioClip)) return new[] { ".wav", ".ogg", ".mp3", ".aif", ".aiff" };
            if (t == typeof(Shader)) return new[] { ".shader" };
            if (t == typeof(TextAsset)) return new[] { ".txt", ".json", ".bytes", ".csv", ".xml", ".md" };
            if (t == typeof(PhysicsMaterial)) return new[] { ".physicMaterial", ".physicsmaterial" };
            return null;
        }
    }
}
