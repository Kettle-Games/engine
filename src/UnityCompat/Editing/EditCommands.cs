using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Kettle.Compat.Loading;
using Kettle.Assets;
using Kettle.Serialization;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Kettle.Compat.Editing
{
    /// <summary>Editor commands, independent of any input or UI (a mouse, a controller, a script or a test calls them):
    /// set a serialized value on an asset or scene object, undo / redo, and save. Saving writes the file's YAML with only
    /// the changed values spliced in (objects inside prefab instances become m_Modifications entries), into the edit layer
    /// (AssetDatabase.EditRoot), never into the project itself.
    /// Paths: serialized field names joined with dots, list items as name[i] ("colors.sky", "loops[2].bars"); on a
    /// Transform m_LocalPosition / m_LocalRotation / m_LocalScale, on a GameObject m_Name / m_IsActive / m_Layer /
    /// m_TagString, on a Behaviour m_Enabled.</summary>
    public static class EditCommands
    {
        sealed class Change
        {
            public Object Target;
            public string Path;
            public object Old, New;
            // a custom step (terrain strokes): its own undo and redo
            public string Name;
            public Action UndoAction, RedoAction;
        }

        /// <summary>Something saved alongside the serialized changes (terrain strokes): counted in <see cref="DirtyCount"/>
        /// while it has unsaved changes, written by <see cref="SaveAll"/>.</summary>
        public interface ISaver
        {
            bool Dirty { get; }
            /// <summary>Writes the changes; returns the file written, or null.</summary>
            string Save();
        }
        public static readonly List<ISaver> Savers = new List<ISaver>();

        /// <summary>Adds an undo step for a change made outside the serialized fields (it has been done already).</summary>
        public static void Push(string label, Action undoAction, Action redoAction)
        {
            undo.Add(new Change { Name = label, UndoAction = undoAction, RedoAction = redoAction });
            redo.Clear();
        }

        static readonly List<Change> undo = new List<Change>(), redo = new List<Change>();
        static readonly Dictionary<Object, HashSet<string>> dirty = new Dictionary<Object, HashSet<string>>();
        public static int UndoCount => undo.Count;
        public static int RedoCount => redo.Count;
        /// <summary>Objects with changes not yet saved.</summary>
        public static int DirtyCount
        {
            get { int n = dirty.Count; for (int i = 0; i < Savers.Count; i++) if (Savers[i].Dirty) n++; return n; }
        }
        public static string UndoLabel => undo.Count > 0 ? Label(undo[^1]) : null;
        public static string RedoLabel => redo.Count > 0 ? Label(redo[^1]) : null;
        static string Label(Change c) => c.Name ?? $"{c.Target?.name}.{c.Path}";
        /// <summary>Raised after any change, undo or redo (target, path).</summary>
        public static event Action<Object, string> Changed;

        /// <summary>Sets the value at `path` ("jumpHeight", "colors.sky") from text ("3", "0.5,1,0", "true").</summary>
        public static bool Set(Object target, string path, string text)
        {
            if (!TryResolve(target, path, out var acc)) { Log.Warn($"edit: no serialized value '{path}' on {target?.GetType().Name}"); return false; }
            if (!TryParse(text, acc.Type, out var value)) { Log.Warn($"edit: can't read '{text}' as {acc.Type.Name} for {path}"); return false; }
            return Set(target, path, value);
        }

        /// <summary>Sets a value. With `merge`, a change to the same target and path as the last one updates that undo
        /// step instead of adding one (a slider or gizmo drag is one step).</summary>
        public static bool Set(Object target, string path, object value, bool merge = false)
        {
            if (!TryResolve(target, path, out var acc)) return false;
            var old = acc.Get();
            if (Equals(old, value)) return true;
            acc.Set(value);
            if (merge && undo.Count > 0 && undo[^1].Target == target && undo[^1].Path == path) undo[^1].New = value;
            else undo.Add(new Change { Target = target, Path = path, Old = old, New = value });
            redo.Clear();
            MarkDirty(target, path);
            LiveReload.CallOnValidate(target);
            Changed?.Invoke(target, path);
            return true;
        }

        /// <summary>Records a change already made (a gizmo drag writes live, then records once on release).</summary>
        public static void Record(Object target, string path, object old, object value)
        {
            if (Equals(old, value) || !TryResolve(target, path, out var acc)) return;
            acc.Set(value);
            undo.Add(new Change { Target = target, Path = path, Old = old, New = value });
            redo.Clear();
            MarkDirty(target, path);
            LiveReload.CallOnValidate(target);
            Changed?.Invoke(target, path);
        }

        public static object Get(Object target, string path) => TryResolve(target, path, out var acc) ? acc.Get() : null;
        public static Type TypeOf(Object target, string path) => TryResolve(target, path, out var acc) ? acc.Type : null;
        public static bool IsDirty(Object target) => target != null && dirty.ContainsKey(target);

        public static bool Undo() => Step(undo, redo, c => c.Old);
        public static bool Redo() => Step(redo, undo, c => c.New);
        static bool Step(List<Change> from, List<Change> to, Func<Change, object> pick)
        {
            if (from.Count == 0) return false;
            var c = from[^1]; from.RemoveAt(from.Count - 1);
            if (c.UndoAction != null)
            {
                try { (from == undo ? c.UndoAction : c.RedoAction)(); }
                catch (Exception e) { Log.Exception(e, "edit: " + c.Name); }
            }
            else if (c.Target && TryResolve(c.Target, c.Path, out var acc))
            {
                acc.Set(pick(c)); MarkDirty(c.Target, c.Path); LiveReload.CallOnValidate(c.Target);
                Changed?.Invoke(c.Target, c.Path);
            }
            to.Add(c);
            return true;
        }

        static void MarkDirty(Object o, string path)
        {
            if (!dirty.TryGetValue(o, out var set)) dirty[o] = set = new HashSet<string>(StringComparer.Ordinal);
            set.Add(path);
        }

        /// <summary>Whether a change to this object can be saved, and where it would go.</summary>
        public static string SaveTarget(Object o)
        {
            if (o == null) return null;
            if (AssetLoader.TryFindRef(o, out var guid, out _)) return AssetLoader.Db?.GetPath(guid);
            if (SceneSources.TryGet(o, out var s)) return s.InPrefabInstance ? s.ScenePath + " (prefab override)" : s.ScenePath;
            return null;
        }

        // ------------------------------------------------------------------ save

        sealed class Pending { public Object Obj; public long FileId; public SceneSource Scene; }

        /// <summary>Writes every changed file into the edit layer. Returns the files written.</summary>
        public static List<string> SaveAll()
        {
            var written = new List<string>();
            var byFile = new Dictionary<string, List<Pending>>(StringComparer.OrdinalIgnoreCase);
            var unsaved = new List<Object>();
            foreach (var o in dirty.Keys)
            {
                string assetPath; Pending p;
                if (AssetLoader.TryFindRef(o, out var guid, out var fileId)) { assetPath = AssetLoader.Db.GetPath(guid); p = new Pending { Obj = o, FileId = fileId }; }
                else if (SceneSources.TryGet(o, out var s)) { assetPath = s.ScenePath; p = new Pending { Obj = o, FileId = s.FileId, Scene = s }; }
                else { Log.Info($"edit: {o.name} ({o.GetType().Name}) was made at run time, so its changes aren't saved"); unsaved.Add(o); continue; }
                if (assetPath == null) continue;
                if (!byFile.TryGetValue(assetPath, out var l)) byFile[assetPath] = l = new List<Pending>();
                l.Add(p);
            }
            foreach (var o in unsaved) dirty.Remove(o);
            foreach (var kv in byFile)
            {
                try
                {
                    var path = SaveFile(kv.Key, kv.Value);
                    if (path != null) written.Add(path);
                }
                catch (Exception e) { Log.Exception(e, "edit: saving " + kv.Key); }
            }
            foreach (var sv in Savers)
            {
                if (!sv.Dirty) continue;
                try { var path = sv.Save(); if (path != null) written.Add(path); }
                catch (Exception e) { Log.Exception(e, "edit: saving " + sv.GetType().Name); }
            }
            return written;
        }

        static string SaveFile(string assetPath, List<Pending> objects)
        {
            var db = AssetLoader.Db;
            if (db.EditRoot == null) { Log.Warn("edit: no edit layer to save into"); return null; }
            if (!assetPath.StartsWith("Assets/", StringComparison.Ordinal)) { Log.NotYet($"saving package asset {assetPath}"); return null; }
            if (!db.TryGetGuid(assetPath, out var guid)) return null;
            // the current text: the edit layer's copy if there is one, else the project's file
            var file = UnityYamlFile.Load(db.GetFullPath(guid));
            var ed = new UnityYamlEditor(file);
            int n = 0;
            var mods = new Dictionary<long, StringBuilder>();
            foreach (var p in objects)
            {
                if (!dirty.TryGetValue(p.Obj, out var paths)) continue;
                if (p.Scene != null && p.Scene.InPrefabInstance) { n += SaveOverrides(file, ed, p, paths, mods); dirty.Remove(p.Obj); continue; }
                var doc = file[p.FileId];
                if (doc == null) { Log.Warn($"edit: {assetPath} has no document {p.FileId} for {p.Obj.name}"); continue; }
                foreach (var path in paths)
                {
                    if (!TryResolve(p.Obj, path, out var acc)) continue;
                    string yaml = Format(acc.Get());
                    if (yaml == null) { Log.NotYet($"saving a {acc.Type.Name} value ({path})"); continue; }
                    var keys = Split(path);
                    YamlNode node = doc.Root;
                    for (int i = 0; i < keys.Count && node != null; i++)
                    {
                        var (name, index) = keys[i];
                        var next = node[name];
                        if (next != null && index >= 0) next = next.IsSequence && index < next.Count ? next[index] : null;
                        if (next == null)
                        {
                            if (i == keys.Count - 1 && index < 0 && node.IsMapping) { ed.AddKey(node, name, yaml); n++; }
                            else Log.NotYet($"saving {path}: {name} isn't in {assetPath} yet (adding list items)");
                            node = null; break;
                        }
                        node = next;
                    }
                    if (node == null) continue;
                    if (node.IsScalar && !IsBlockText(yaml)) ed.SetRaw(node, yaml); else ed.ReplaceValue(node, yaml);
                    n++;
                }
                dirty.Remove(p.Obj);
            }
            foreach (var kv in mods)
            {
                var inst = file[kv.Key];
                var list = inst?.Root?["m_Modification"]?["m_Modifications"];
                if (list == null) { Log.Warn($"edit: prefab instance {kv.Key} in {assetPath} has no m_Modifications"); continue; }
                ed.AppendToSequence(list, kv.Value.ToString().TrimEnd('\n'));
            }
            if (n == 0) return null;
            string target = Path.Combine(db.EditRoot, assetPath);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            byte[] bytes = ed.ToBytes();
            UnityYaml.Parse(ed.ToText(), target, false);   // throws (and nothing is written) if the splice broke the YAML
            LiveReload.OwnWrite(assetPath);
            File.WriteAllBytes(target, bytes);
            db.MarkEdited(assetPath);
            AssetLoader.ForgetYaml(assetPath);
            Log.Info($"edit: saved {n} value{(n == 1 ? "" : "s")} of {assetPath} into the edit layer ({target})");
            return target;
        }

        static bool IsBlockText(string yaml) => yaml.Contains('\n');

        /// <summary>Changes to an object inside a prefab instance: set the matching m_Modifications values, collect new ones.</summary>
        static int SaveOverrides(UnityYamlFile file, UnityYamlEditor ed, Pending p, HashSet<string> paths, Dictionary<long, StringBuilder> add)
        {
            var s = p.Scene;
            var inst = file[s.InstanceDoc];
            var list = inst?.Root?["m_Modification"]?["m_Modifications"];
            if (list == null) { Log.Warn($"edit: no prefab instance {s.InstanceDoc} in {s.ScenePath}"); return 0; }
            int n = 0;
            var leaves = new List<(string path, string value)>();
            foreach (var path in paths)
            {
                if (!TryResolve(p.Obj, path, out var acc)) continue;
                leaves.Clear();
                if (!Leaves(ModPath(path), acc.Get(), leaves)) { Log.NotYet($"saving a {acc.Type.Name} override ({path})"); continue; }
                foreach (var (lp, lv) in leaves)
                {
                    YamlNode found = null;
                    for (int i = 0; i < list.Count && found == null; i++)
                    {
                        var m = list[i];
                        if (m.GetString("propertyPath", "") != lp) continue;
                        var t = ObjectRef.Parse(m["target"]);
                        if (t.FileId == s.SourceFileId && t.Guid == s.SourceGuid) found = m;
                    }
                    if (found != null)
                    {
                        var v = found["value"];
                        if (v != null && v.IsScalar) ed.SetRaw(v, lv); else if (v != null) ed.ReplaceValue(v, lv);
                    }
                    else
                    {
                        if (!add.TryGetValue(s.InstanceDoc, out var sb)) add[s.InstanceDoc] = sb = new StringBuilder();
                        sb.Append("- target: {fileID: ").Append(s.SourceFileId).Append(", guid: ").Append(s.SourceGuid).Append(", type: 3}\n")
                          .Append("  propertyPath: ").Append(lp).Append('\n')
                          .Append("  value: ").Append(lv).Append('\n')
                          .Append("  objectReference: {fileID: 0}\n");
                    }
                    n++;
                }
            }
            return n;
        }

        static string ModPath(string path)
        {
            var sb = new StringBuilder();
            foreach (var (name, index) in Split(path))
            {
                if (sb.Length > 0) sb.Append('.');
                sb.Append(name);
                if (index >= 0) sb.Append(".Array.data[").Append(index).Append(']');
            }
            return sb.ToString();
        }

        /// <summary>A value as prefab-override leaves (one per scalar: m_LocalPosition.x ...).</summary>
        static bool Leaves(string path, object v, List<(string, string)> dst)
        {
            switch (v)
            {
                case Vector2 a: dst.Add((path + ".x", F(a.x))); dst.Add((path + ".y", F(a.y))); return true;
                case Vector3 a: dst.Add((path + ".x", F(a.x))); dst.Add((path + ".y", F(a.y))); dst.Add((path + ".z", F(a.z))); return true;
                case Vector4 a: dst.Add((path + ".x", F(a.x))); dst.Add((path + ".y", F(a.y))); dst.Add((path + ".z", F(a.z))); dst.Add((path + ".w", F(a.w))); return true;
                case Quaternion a: dst.Add((path + ".x", F(a.x))); dst.Add((path + ".y", F(a.y))); dst.Add((path + ".z", F(a.z))); dst.Add((path + ".w", F(a.w))); return true;
                case Color a: dst.Add((path + ".r", F(a.r))); dst.Add((path + ".g", F(a.g))); dst.Add((path + ".b", F(a.b))); dst.Add((path + ".a", F(a.a))); return true;
                case string str: dst.Add((path, UnityYaml.FormatString(str, 6, "\n"))); return true;
            }
            var y = Format(v);
            if (y == null || y.StartsWith("{", StringComparison.Ordinal)) return false;
            dst.Add((path, y));
            return true;
        }
        static string F(float f) => UnityYaml.FormatFloat(f);

        // ------------------------------------------------------------------ paths

        sealed class Accessor
        {
            public Type Type;
            public Func<object> Get;
            public Action<object> Set;
        }

        static List<(string name, int index)> Split(string path)
        {
            var r = new List<(string, int)>();
            foreach (var seg in path.Split('.'))
            {
                int b = seg.IndexOf('[');
                if (b > 0 && seg.EndsWith("]", StringComparison.Ordinal) && int.TryParse(seg.AsSpan(b + 1, seg.Length - b - 2), NumberStyles.Integer, Inv, out int i))
                    r.Add((seg.Substring(0, b), i));
                else r.Add((seg, -1));
            }
            return r;
        }

        static bool TryResolve(Object target, string path, out Accessor acc)
        {
            acc = null;
            if (target == null || string.IsNullOrEmpty(path)) return false;
            if (Builtin(target, path, out acc)) return true;
            var steps = Split(path);
            var fields = new FieldInfo[steps.Count];
            object cur = target;
            Type type = null;
            for (int i = 0; i < steps.Count; i++)
            {
                if (cur == null) return false;
                var f = FindField(cur.GetType(), steps[i].name);
                if (f == null) return false;
                fields[i] = f;
                cur = f.GetValue(cur);
                type = f.FieldType;
                if (steps[i].index >= 0)
                {
                    if (cur is not IList list || steps[i].index >= list.Count) return false;
                    type = ElementType(type);
                    cur = list[steps[i].index];
                }
            }
            acc = new Accessor
            {
                Type = type,
                Get = () => Walk(target, steps, fields, steps.Count),
                Set = v => Write(target, steps, fields, v),
            };
            return true;
        }

        public static Type ElementType(Type t) => t.IsArray ? t.GetElementType() : t.IsGenericType ? t.GetGenericArguments()[0] : typeof(object);

        static object Walk(object root, List<(string name, int index)> steps, FieldInfo[] fields, int count)
        {
            object cur = root;
            for (int i = 0; i < count && cur != null; i++)
            {
                cur = fields[i].GetValue(cur);
                if (steps[i].index >= 0) cur = cur is IList l && steps[i].index < l.Count ? l[steps[i].index] : null;
            }
            return cur;
        }

        static void Write(object root, List<(string name, int index)> steps, FieldInfo[] fields, object value)
        {
            // walk down again (owners may be boxed copies of structs), then write back up through value types
            int n = steps.Count;
            var owners = new object[n];
            object cur = root;
            for (int i = 0; i < n; i++)
            {
                owners[i] = cur;
                cur = fields[i].GetValue(cur);
                if (steps[i].index >= 0 && i < n - 1) cur = ((IList)cur)[steps[i].index];
            }
            object v = value;
            for (int i = n - 1; i >= 0; i--)
            {
                if (steps[i].index >= 0)
                {
                    var list = (IList)fields[i].GetValue(owners[i]);
                    list[steps[i].index] = v;
                    return;   // lists and arrays are references: done
                }
                fields[i].SetValue(owners[i], v);
                v = owners[i];
                if (!v.GetType().IsValueType) return;
            }
        }

        static bool Builtin(Object target, string path, out Accessor acc)
        {
            acc = null;
            switch (target)
            {
                case Transform t:
                    switch (path)
                    {
                        case "m_LocalPosition": acc = new Accessor { Type = typeof(Vector3), Get = () => t.localPosition, Set = v => t.localPosition = (Vector3)v }; return true;
                        case "m_LocalRotation": acc = new Accessor { Type = typeof(Quaternion), Get = () => t.localRotation, Set = v => t.localRotation = (Quaternion)v }; return true;
                        case "m_LocalScale": acc = new Accessor { Type = typeof(Vector3), Get = () => t.localScale, Set = v => t.localScale = (Vector3)v }; return true;
                    }
                    break;
                case GameObject g:
                    switch (path)
                    {
                        case "m_Name": acc = new Accessor { Type = typeof(string), Get = () => g.name, Set = v => g.name = (string)v }; return true;
                        case "m_IsActive": acc = new Accessor { Type = typeof(bool), Get = () => g.activeSelf, Set = v => g.SetActive((bool)v) }; return true;
                        case "m_Layer": acc = new Accessor { Type = typeof(int), Get = () => g.layer, Set = v => g.layer = (int)v }; return true;
                        case "m_TagString": acc = new Accessor { Type = typeof(string), Get = () => g.tag, Set = v => g.tag = (string)v }; return true;
                    }
                    break;
                case Behaviour b when path == "m_Enabled":
                    acc = new Accessor { Type = typeof(bool), Get = () => b.enabled, Set = v => b.enabled = (bool)v }; return true;
            }
            return false;
        }

        public static FieldInfo FindField(Type t, string name)
        {
            for (var x = t; x != null && x != typeof(object); x = x.BaseType)
            {
                var f = x.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (f != null && (f.IsPublic || f.GetCustomAttribute<SerializeField>() != null) && !f.IsNotSerialized) return f;
            }
            return null;
        }

        // ---- values ----
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static bool TryParse(string s, Type t, out object v)
        {
            v = null;
            s = s?.Trim() ?? "";
            float[] F(int n)
            {
                var parts = s.Trim('(', ')', '{', '}').Split(',');
                if (parts.Length < n) return null;
                var r = new float[parts.Length];
                for (int i = 0; i < parts.Length; i++) if (!float.TryParse(parts[i].Trim(), NumberStyles.Float, Inv, out r[i])) return null;
                return r;
            }
            if (t == typeof(float)) { if (float.TryParse(s, NumberStyles.Float, Inv, out var f)) v = f; }
            else if (t == typeof(double)) { if (double.TryParse(s, NumberStyles.Float, Inv, out var d)) v = d; }
            else if (t == typeof(int)) { if (int.TryParse(s, NumberStyles.Integer, Inv, out var i)) v = i; }
            else if (t == typeof(bool)) { v = s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase); }
            else if (t == typeof(string)) v = s;
            else if (t.IsEnum) { if (int.TryParse(s, out var i)) v = Enum.ToObject(t, i); else if (Enum.TryParse(t, s, true, out var e)) v = e; }
            else if (t == typeof(Vector2)) { var a = F(2); if (a != null) v = new Vector2(a[0], a[1]); }
            else if (t == typeof(Vector3)) { var a = F(3); if (a != null) v = new Vector3(a[0], a[1], a[2]); }
            else if (t == typeof(Vector4)) { var a = F(4); if (a != null) v = new Vector4(a[0], a[1], a[2], a[3]); }
            else if (t == typeof(Quaternion)) { var a = F(3); if (a != null) v = a.Length >= 4 ? new Quaternion(a[0], a[1], a[2], a[3]) : Quaternion.Euler(a[0], a[1], a[2]); }
            else if (t == typeof(Color)) { var a = F(3); if (a != null) v = new Color(a[0], a[1], a[2], a.Length > 3 ? a[3] : 1f); }
            return v != null;
        }

        static string Format(object v) => v switch
        {
            float f => UnityYaml.FormatFloat(f),
            double d => UnityYaml.FormatDouble(d),
            int i => UnityYaml.FormatInt(i),
            long l => UnityYaml.FormatInt(l),
            uint u => UnityYaml.FormatInt(u),
            short s => UnityYaml.FormatInt(s),
            byte b => UnityYaml.FormatInt(b),
            bool b => UnityYaml.FormatBool(b),
            Enum e => UnityYaml.FormatInt(Convert.ToInt64(e, Inv)),
            string s => UnityYaml.FormatString(s, 2, "\n"),
            Vector2 a => $"{{x: {F(a.x)}, y: {F(a.y)}}}",
            Vector3 a => $"{{x: {F(a.x)}, y: {F(a.y)}, z: {F(a.z)}}}",
            Vector4 a => $"{{x: {F(a.x)}, y: {F(a.y)}, z: {F(a.z)}, w: {F(a.w)}}}",
            Quaternion a => $"{{x: {F(a.x)}, y: {F(a.y)}, z: {F(a.z)}, w: {F(a.w)}}}",
            Color c => $"{{r: {F(c.r)}, g: {F(c.g)}, b: {F(c.b)}, a: {F(c.a)}}}",
            Vector2Int a => $"{{x: {a.x}, y: {a.y}}}",
            Vector3Int a => $"{{x: {a.x}, y: {a.y}, z: {a.z}}}",
            _ => null,
        };
    }
}
