using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Kettle.Compat.Loading;
using Kettle.Serialization;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Kettle.Compat.Editing
{
    /// <summary>Editor commands, independent of any input or UI (a mouse, a controller, a script or a test calls them):
    /// set a serialized field on an asset object, undo / redo, and save. Saving writes the asset's YAML with only the
    /// changed values spliced in, into the edit layer (AssetDatabase.EditRoot), never into the project itself.</summary>
    public static class EditCommands
    {
        sealed class Change
        {
            public Object Target;
            public string Path;
            public object Old, New;
        }

        static readonly List<Change> undo = new List<Change>(), redo = new List<Change>();
        static readonly Dictionary<Object, HashSet<string>> dirty = new Dictionary<Object, HashSet<string>>();
        public static int UndoCount => undo.Count;
        public static int RedoCount => redo.Count;

        /// <summary>Sets the serialized field at `path` ("jumpHeight", "colors.sky") from text ("3", "0.5,1,0", "true").</summary>
        public static bool Set(Object target, string path, string text)
        {
            if (!TryResolve(target, path, out var chain)) { Log.Warn($"edit: no serialized field '{path}' on {target?.GetType().Name}"); return false; }
            var ft = chain[^1].field.FieldType;
            if (!TryParse(text, ft, out var value)) { Log.Warn($"edit: can't read '{text}' as {ft.Name} for {path}"); return false; }
            return Set(target, path, value);
        }

        public static bool Set(Object target, string path, object value)
        {
            if (!TryResolve(target, path, out var chain)) return false;
            var old = Get(chain, target);
            Write(chain, target, value);
            undo.Add(new Change { Target = target, Path = path, Old = old, New = value });
            redo.Clear();
            MarkDirty(target, path);
            LiveReload.CallOnValidate(target);
            return true;
        }

        public static object Get(Object target, string path) => TryResolve(target, path, out var chain) ? Get(chain, target) : null;

        public static bool Undo() => Step(undo, redo, c => c.Old);
        public static bool Redo() => Step(redo, undo, c => c.New);
        static bool Step(List<Change> from, List<Change> to, Func<Change, object> pick)
        {
            if (from.Count == 0) return false;
            var c = from[^1]; from.RemoveAt(from.Count - 1);
            if (TryResolve(c.Target, c.Path, out var chain)) { Write(chain, c.Target, pick(c)); MarkDirty(c.Target, c.Path); LiveReload.CallOnValidate(c.Target); }
            to.Add(c);
            return true;
        }

        static void MarkDirty(Object o, string path)
        {
            if (!dirty.TryGetValue(o, out var set)) dirty[o] = set = new HashSet<string>(StringComparer.Ordinal);
            set.Add(path);
        }

        /// <summary>Writes every changed asset into the edit layer. Returns the files written.</summary>
        public static List<string> SaveAll()
        {
            var written = new List<string>();
            var byFile = new Dictionary<string, List<(Object, long)>>(StringComparer.OrdinalIgnoreCase);
            foreach (var o in dirty.Keys)
            {
                if (!AssetLoader.TryFindRef(o, out var guid, out var fileId)) { Log.NotYet($"saving {o.name} (not an asset object: scene objects save with M6's scene writer)"); continue; }
                if (!byFile.TryGetValue(guid, out var l)) byFile[guid] = l = new List<(Object, long)>();
                l.Add((o, fileId));
            }
            foreach (var kv in byFile)
            {
                var path = SaveFile(kv.Key, kv.Value);
                if (path != null) written.Add(path);
            }
            return written;
        }

        static string SaveFile(string guid, List<(Object obj, long fileId)> objects)
        {
            var db = AssetLoader.Db;
            string assetPath = db.GetPath(guid);
            if (db.EditRoot == null) { Log.Warn("edit: no edit layer to save into"); return null; }
            if (!assetPath.StartsWith("Assets/", StringComparison.Ordinal)) { Log.NotYet($"saving package asset {assetPath}"); return null; }
            // the current text: the edit layer's copy if there is one, else the project's file
            var file = UnityYamlFile.Load(db.GetFullPath(guid));
            var ed = new UnityYamlEditor(file);
            int n = 0;
            foreach (var (obj, fileId) in objects)
            {
                var doc = file[fileId];
                if (doc == null || !dirty.TryGetValue(obj, out var paths)) continue;
                foreach (var path in paths)
                {
                    if (!TryResolve(obj, path, out var chain)) continue;
                    string yaml = Format(Get(chain, obj));
                    if (yaml == null) { Log.NotYet($"saving a {chain[^1].field.FieldType.Name} field ({path})"); continue; }
                    var keys = path.Split('.');
                    YamlNode node = doc.Root;
                    for (int i = 0; i < keys.Length && node != null; i++)
                    {
                        var next = node[keys[i]];
                        if (next == null) { if (i == keys.Length - 1) { ed.AddKey(node, keys[i], yaml); n++; } node = null; break; }
                        node = next;
                    }
                    if (node == null) continue;
                    if (node.IsScalar) ed.SetRaw(node, yaml); else ed.ReplaceValue(node, yaml);
                    n++;
                }
                dirty.Remove(obj);
            }
            if (n == 0) return null;
            string target = Path.Combine(db.EditRoot, assetPath);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            File.WriteAllBytes(target, ed.ToBytes());
            db.MarkEdited(assetPath);
            AssetLoader.ForgetYaml(assetPath);
            Log.Info($"edit: saved {n} value{(n == 1 ? "" : "s")} of {assetPath} into the edit layer ({target})");
            return target;
        }

        // ---- fields ----
        static bool TryResolve(Object target, string path, out List<(object owner, FieldInfo field)> chain)
        {
            chain = new List<(object, FieldInfo)>();
            if (target == null || string.IsNullOrEmpty(path)) return false;
            object cur = target;
            foreach (var key in path.Split('.'))
            {
                if (cur == null) return false;
                var f = FindField(cur.GetType(), key);
                if (f == null) return false;
                chain.Add((cur, f));
                cur = f.GetValue(cur);
            }
            return true;
        }

        static FieldInfo FindField(Type t, string name)
        {
            for (var x = t; x != null && x != typeof(object); x = x.BaseType)
            {
                var f = x.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (f != null && (f.IsPublic || f.GetCustomAttribute<SerializeField>() != null) && !f.IsNotSerialized) return f;
            }
            return null;
        }

        static object Get(List<(object owner, FieldInfo field)> chain, Object target)
        {
            object cur = target;
            foreach (var (_, f) in chain) cur = f.GetValue(cur);
            return cur;
        }

        static void Write(List<(object owner, FieldInfo field)> chain, Object target, object value)
        {
            // walk down again (owners may be boxed copies of structs), then write back up through value types
            var owners = new object[chain.Count];
            object cur = target;
            for (int i = 0; i < chain.Count; i++) { owners[i] = cur; cur = chain[i].field.GetValue(cur); }
            object v = value;
            for (int i = chain.Count - 1; i >= 0; i--)
            {
                chain[i].field.SetValue(owners[i], v);
                v = owners[i];
                if (!v.GetType().IsValueType) break;
            }
        }

        // ---- values ----
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        static bool TryParse(string s, Type t, out object v)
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
            else if (t == typeof(Color)) { var a = F(3); if (a != null) v = new Color(a[0], a[1], a[2], a.Length > 3 ? a[3] : 1f); }
            return v != null;
        }

        static string Format(object v) => v switch
        {
            float f => UnityYaml.FormatFloat(f),
            double d => UnityYaml.FormatDouble(d),
            int i => UnityYaml.FormatInt(i),
            long l => UnityYaml.FormatInt(l),
            bool b => UnityYaml.FormatBool(b),
            Enum e => UnityYaml.FormatInt(Convert.ToInt64(e, Inv)),
            string s => UnityYaml.FormatString(s, 2, "\n"),
            Vector2 a => $"{{x: {UnityYaml.FormatFloat(a.x)}, y: {UnityYaml.FormatFloat(a.y)}}}",
            Vector3 a => $"{{x: {UnityYaml.FormatFloat(a.x)}, y: {UnityYaml.FormatFloat(a.y)}, z: {UnityYaml.FormatFloat(a.z)}}}",
            Vector4 a => $"{{x: {UnityYaml.FormatFloat(a.x)}, y: {UnityYaml.FormatFloat(a.y)}, z: {UnityYaml.FormatFloat(a.z)}, w: {UnityYaml.FormatFloat(a.w)}}}",
            Color c => $"{{r: {UnityYaml.FormatFloat(c.r)}, g: {UnityYaml.FormatFloat(c.g)}, b: {UnityYaml.FormatFloat(c.b)}, a: {UnityYaml.FormatFloat(c.a)}}}",
            _ => null,
        };
    }
}
