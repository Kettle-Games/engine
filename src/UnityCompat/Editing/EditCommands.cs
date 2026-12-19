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
            public FeedEntry Entry;
        }

        // ------------------------------------------------------------------ who, the feed, checkpoints (M12)

        /// <summary>Who is editing: "mouse" (the editor's panels and handles, the default), "vr", "script", "agent",
        /// "voice", "typed"… Set for a stretch of code with <c>using (EditCommands.As("agent")) { … }</c>.</summary>
        public static string Who { get; private set; } = "mouse";
        public readonly struct WhoScope : IDisposable
        {
            readonly string previous;
            internal WhoScope(string previous) { this.previous = previous; }
            public void Dispose() => Who = previous ?? "mouse";
        }
        public static WhoScope As(string who) { var s = new WhoScope(Who); Who = string.IsNullOrEmpty(who) ? "mouse" : who; return s; }

        /// <summary>One line of the change feed: an edit (kind "edit"), an undo / redo / revert of one, a checkpoint or a
        /// save; who made it, what it was, which file it goes to, and whether it has since been undone or reverted.</summary>
        public sealed class FeedEntry
        {
            public int Id;
            public string Kind, Who, Label, File, Old, New;
            /// <summary>For a value edit: what it changed and the field path (a value's history in the inspector).</summary>
            public Object Target;
            public string Path;
            public int Frame;
            public float Time;
            /// <summary>For undo / redo / revert entries: the edit acted on.</summary>
            public int Of;
            /// <summary>An edit that is currently undone, or was reverted.</summary>
            public bool Undone, Reverted;
            public override string ToString() => $"#{Id} {Kind} by {Who}: {Label}{(File != null ? " → " + File : "")}{(Undone ? " (undone)" : "")}{(Reverted ? " (reverted)" : "")}";
        }
        static readonly List<FeedEntry> feed = new List<FeedEntry>();
        static int nextId = 1;
        /// <summary>Everything that happened, oldest first.</summary>
        public static IReadOnlyList<FeedEntry> Feed => feed;
        public static event Action<FeedEntry> FeedAdded;

        static FeedEntry AddFeed(string kind, string label, Object target = null, object old = null, object @new = null, int of = 0)
        {
            var e = new FeedEntry
            {
                Id = nextId++, Kind = kind, Who = Who, Label = label, Frame = UnityEngine.Time.frameCount, Time = UnityEngine.Time.realtimeSinceStartup,
                File = target != null ? SaveTarget(target) : null, Old = Short(old), New = Short(@new), Of = of,
            };
            feed.Add(e);
            try { FeedAdded?.Invoke(e); } catch (Exception ex) { Log.Exception(ex, "edit: feed listener"); }
            return e;
        }

        static string Short(object v)
        {
            if (v == null) return null;
            string s = v switch { float f => f.ToString("0.###", CultureInfo.InvariantCulture), Vector3 p => $"{p.x:0.##}, {p.y:0.##}, {p.z:0.##}",
                Quaternion q => Math.Abs(q.eulerAngles.x) < 0.01f && Math.Abs(q.eulerAngles.z) < 0.01f ? $"turn {q.eulerAngles.y:0.#}°" : $"{q.eulerAngles.x:0.#}°, {q.eulerAngles.y:0.#}°, {q.eulerAngles.z:0.#}°", Object o => o ? o.name : "none", IList l => $"{l.Count} items", _ => v.ToString() };
            return s.Length > 60 ? s.Substring(0, 57) + "…" : s;
        }

        static void Added(Change c) { c.Entry = AddFeed("edit", Label(c), c.Target, c.Old, c.New); if (c.Path != null) { c.Entry.Target = c.Target; c.Entry.Path = c.Path; } }

        /// <summary>The edits made to one value, oldest first (the inspector's value history).</summary>
        public static void HistoryOf(Object target, string path, List<FeedEntry> into)
        {
            into.Clear();
            foreach (var e in feed) if (e.Kind == "edit" && ReferenceEquals(e.Target, target) && e.Path == path) into.Add(e);
        }

        /// <summary>Whether this value was edited (and the edit stands) since the start.</summary>
        public static bool EditedNow(Object target, string path)
        {
            for (int i = feed.Count - 1; i >= 0; i--)
            {
                var e = feed[i];
                if (e.Kind == "edit" && !e.Undone && !e.Reverted && ReferenceEquals(e.Target, target) && e.Path == path) return true;
            }
            return false;
        }

        /// <summary>The edit with this feed id, reverted on its own: later changes to other things stay. A value is set
        /// back to what it was before (refused when a later edit changed the same value: revert that one first); a
        /// custom step runs its own undo. The revert is itself a new step (undoable) and a feed entry.</summary>
        public static bool Revert(int id, out string why)
        {
            why = null;
            int at = undo.FindIndex(c => c.Entry != null && c.Entry.Id == id);
            if (at < 0) { why = redo.Exists(c => c.Entry?.Id == id) ? "it's undone already" : $"no edit #{id} in the history"; return false; }
            var c = undo[at];
            if (c.Entry.Reverted) { why = "reverted already"; return false; }
            if (at == undo.Count - 1) { Undo(); c.Entry.Reverted = true; return true; }
            if (c.UndoAction == null)
            {
                for (int i = at + 1; i < undo.Count; i++)
                    if (undo[i].Target == c.Target && undo[i].Path != null && (undo[i].Path == c.Path || undo[i].Path.StartsWith(c.Path + ".") || c.Path.StartsWith(undo[i].Path + ".")))
                    { why = $"#{undo[i].Entry?.Id} by {undo[i].Entry?.Who} changed the same value later"; return false; }
                if (!c.Target) { why = "its object is gone"; return false; }
                if (!TryResolve(c.Target, c.Path, out var acc)) { why = "its value can't be found"; return false; }
                var now = acc.Get();
                acc.Set(c.Old);
                var r = new Change { Target = c.Target, Path = c.Path, Old = now, New = c.Old };
                undo.Add(r); redo.Clear();
                r.Entry = AddFeed("revert", "revert " + Label(c), c.Target, now, c.Old, c.Entry.Id);
                MarkDirty(c.Target, c.Path, c.Old); LiveReload.CallOnValidate(c.Target); Changed?.Invoke(c.Target, c.Path);
            }
            else
            {
                try { c.UndoAction(); } catch (Exception e) { why = e.Message; Log.Exception(e, "edit: revert " + c.Name); return false; }
                var r = new Change { Name = "revert " + c.Name, UndoAction = c.RedoAction, RedoAction = c.UndoAction };
                undo.Add(r); redo.Clear();
                r.Entry = AddFeed("revert", r.Name, null, null, null, c.Entry.Id);
                Changed?.Invoke(null, "structure");
            }
            c.Entry.Reverted = true;
            return true;
        }

        /// <summary>A line in the feed that isn't an edit (a rollback, a job landing…).</summary>
        public static FeedEntry Note(string label, string detail = null) { var e = AddFeed("note", label); e.New = detail; return e; }

        /// <summary>A change made outside the editor's commands, into the same feed: a file changed on disk ("disk", or
        /// "git" right after a pull or checkout), a code reload ("hot reload"), a networked peer ("peer:name"). Kind
        /// "file", "code" or "peer"; `target` is what it changed when that's loaded (an asset), for the feed's click.</summary>
        public static FeedEntry Record(string kind, string who, string label, string file = null, Object target = null, string detail = null)
        {
            using (As(who))
            {
                var e = AddFeed(kind, label);
                e.File = file; e.Target = target; e.New = detail;
                return e;
            }
        }

        /// <summary>A named point in the undo history.</summary>
        public sealed class Checkpoint { public string Name; public int Position; public int FeedId; public int Frame; internal object Anchor; }
        static readonly List<Checkpoint> checkpoints = new List<Checkpoint>();
        public static IReadOnlyList<Checkpoint> Checkpoints => checkpoints;

        /// <summary>Marks the history as it is now with a name (a second checkpoint of the same name replaces the first).</summary>
        public static Checkpoint MarkCheckpoint(string name)
        {
            checkpoints.RemoveAll(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
            var e = AddFeed("checkpoint", name);
            var cp = new Checkpoint { Name = name, Position = undo.Count, FeedId = e.Id, Frame = e.Frame, Anchor = undo.Count > 0 ? undo[^1] : null };
            checkpoints.Add(cp);
            return cp;
        }

        public static Checkpoint FindCheckpoint(string name) => checkpoints.Find(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>Undoes (or redoes) to a checkpoint. False when the history no longer holds it (it was undone past and
        /// then replaced by new edits).</summary>
        public static bool GoToCheckpoint(string name, out string why)
        {
            why = null;
            var cp = FindCheckpoint(name);
            if (cp == null) { why = $"no checkpoint '{name}'"; return false; }
            var anchor = cp.Anchor as Change;
            bool reachable = anchor == null || undo.Contains(anchor) || redo.Contains(anchor);
            if (!reachable) { why = "the history since it was replaced"; return false; }
            if (anchor == null || undo.Contains(anchor)) while (undo.Count > 0 && undo[^1] != anchor) Undo();
            else while ((undo.Count == 0 || undo[^1] != anchor) && redo.Count > 0) Redo();
            AddFeed("goto", "back to " + cp.Name);
            return true;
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
            var c = new Change { Name = label, UndoAction = undoAction, RedoAction = redoAction };
            undo.Add(c);
            redo.Clear();
            Added(c);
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
        static string Label(Change c) => c.Name ?? $"{(c.Target is Component k && k ? (k is Transform ? k.gameObject.name : k.gameObject.name + " " + k.GetType().Name) : c.Target?.name)} · {NicePath(c.Path)}";

        /// <summary>A path as people say it: m_LocalPosition → position, m_IsActive → on/off.</summary>
        public static string NicePath(string path) => path switch
        {
            "m_LocalPosition" => "position", "m_LocalRotation" => "rotation", "m_LocalScale" => "size",
            "m_IsActive" => "on/off", "m_Name" => "name", "m_Enabled" => "on/off", null => "",
            _ => path.StartsWith("m_") ? path.Substring(2) : path,
        };
        /// <summary>Raised after any change, undo or redo (target, path).</summary>
        public static event Action<Object, string> Changed;
        internal static void RaiseChanged(Object o, string path) => Changed?.Invoke(o, path);
        /// <summary>Raised first thing in <see cref="SaveAll"/> (objects added or removed are written before field changes).</summary>
        public static event Action BeforeSave;
        /// <summary>A value as Unity YAML (lists and classes as block YAML), or null if it can't be written into `file`.</summary>
        public static string FormatValue(object v, Type t, string file) => FormatAny(v, t, file);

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
            if (merge && undo.Count > 0 && undo[^1].Target == target && undo[^1].Path == path) { undo[^1].New = value; if (undo[^1].Entry != null) undo[^1].Entry.New = Short(value); }
            else { var c = new Change { Target = target, Path = path, Old = old, New = value }; undo.Add(c); Added(c); }
            redo.Clear();
            MarkDirty(target, path, value);
            LiveReload.CallOnValidate(target);
            Changed?.Invoke(target, path);
            return true;
        }

        /// <summary>Records a change already made (a gizmo drag writes live, then records once on release).</summary>
        public static void Record(Object target, string path, object old, object value)
        {
            if (Equals(old, value) || !TryResolve(target, path, out var acc)) return;
            acc.Set(value);
            var c = new Change { Target = target, Path = path, Old = old, New = value };
            undo.Add(c); Added(c);
            redo.Clear();
            MarkDirty(target, path, value);
            LiveReload.CallOnValidate(target);
            Changed?.Invoke(target, path);
        }

        /// <summary>Adds an item to the list or array at `path` at `index` (a copy of the item before it, as Unity's "+"
        /// does, or a default one). One undo step; the whole list is saved.</summary>
        public static bool ListInsert(Object target, string path, int index)
        {
            if (!TryResolve(target, path, out var acc) || acc.Get() is not IList list && !acc.Type.IsArray && !IsList(acc.Type)) return false;
            var cur = acc.Get() as IList;
            var et = ElementType(acc.Type);
            int n = cur?.Count ?? 0;
            index = Math.Clamp(index, 0, n);
            var items = new List<object>();
            for (int i = 0; i < n; i++) items.Add(cur[i]);
            object item = n > 0 ? Clone(items[Math.Max(0, index - 1)], et) : DefaultOf(et);
            items.Insert(index, item);
            return Set(target, path, MakeList(acc.Type, et, items));
        }

        /// <summary>Removes the item at `index` from the list or array at `path`. One undo step; the whole list is saved.</summary>
        public static bool ListRemove(Object target, string path, int index)
        {
            if (!TryResolve(target, path, out var acc) || acc.Get() is not IList cur || index < 0 || index >= cur.Count) return false;
            var et = ElementType(acc.Type);
            var items = new List<object>();
            for (int i = 0; i < cur.Count; i++) if (i != index) items.Add(cur[i]);
            return Set(target, path, MakeList(acc.Type, et, items));
        }

        static bool IsList(Type t) => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>);

        static object MakeList(Type listType, Type et, List<object> items)
        {
            if (listType.IsArray)
            {
                var a = Array.CreateInstance(et, items.Count);
                for (int i = 0; i < items.Count; i++) a.SetValue(items[i], i);
                return a;
            }
            var l = (IList)Activator.CreateInstance(listType);
            foreach (var x in items) l.Add(x);
            return l;
        }

        static object DefaultOf(Type t)
        {
            if (t == typeof(string)) return "";
            if (t.IsValueType) return Activator.CreateInstance(t);
            if (typeof(Object).IsAssignableFrom(t)) return null;
            if (t.IsArray) return Array.CreateInstance(t.GetElementType(), 0);
            try { var o = Activator.CreateInstance(t, true); FillNulls(o); return o; } catch { return null; }
        }

        /// <summary>Unity never leaves a serialized class, list or string null: give new items the same.</summary>
        static void FillNulls(object o)
        {
            if (o == null) return;
            foreach (var f in SerializedFieldsOf(o.GetType()))
                if (f.GetValue(o) == null && !typeof(Object).IsAssignableFrom(f.FieldType)) f.SetValue(o, DefaultOf(f.FieldType));
        }

        /// <summary>A deep copy of a serialized value (lists and serializable classes copied, object references shared).</summary>
        static object Clone(object v, Type t)
        {
            if (v == null) return DefaultOf(t);
            var vt = v.GetType();
            if (vt.IsValueType || v is string || v is Object) return v;
            if (v is IList l)
            {
                var et = ElementType(vt);
                var items = new List<object>();
                foreach (var x in l) items.Add(Clone(x, et));
                return MakeList(vt, et, items);
            }
            object o;
            try { o = Activator.CreateInstance(vt, true); } catch { return v; }
            foreach (var f in SerializedFieldsOf(vt)) f.SetValue(o, Clone(f.GetValue(v), f.FieldType));
            return o;
        }

        /// <summary>The fields Unity serializes, base class first.</summary>
        public static List<FieldInfo> SerializedFieldsOf(Type t)
        {
            var chain = new List<Type>();
            for (var x = t; x != null && x != typeof(object) && x != typeof(MonoBehaviour) && x != typeof(ScriptableObject) && x != typeof(Behaviour) && x != typeof(Component) && x != typeof(Object); x = x.BaseType) chain.Add(x);
            var r = new List<FieldInfo>();
            for (int i = chain.Count - 1; i >= 0; i--)
                foreach (var f in chain[i].GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if ((f.IsPublic || f.GetCustomAttribute<SerializeField>() != null) && !f.IsNotSerialized && !f.IsInitOnly && !f.IsLiteral && SerializableType(f.FieldType)) r.Add(f);
            return r;
        }

        /// <summary>Whether Unity would serialize a field of this type.</summary>
        public static bool SerializableType(Type t)
        {
            if (t.IsPrimitive || t.IsEnum || t == typeof(string)) return true;
            if (typeof(Object).IsAssignableFrom(t)) return true;
            if (t.IsArray) return t.GetArrayRank() == 1 && SerializableType(t.GetElementType());
            if (IsList(t)) return SerializableType(t.GetGenericArguments()[0]);
            if (t.Namespace == "UnityEngine") return t.IsValueType || t == typeof(AnimationCurve) || t == typeof(Gradient);
            if (typeof(Delegate).IsAssignableFrom(t) || t.IsAbstract || t.IsInterface || t.IsGenericType) return false;
            return t.IsSerializable || t.GetCustomAttribute<SerializableAttribute>() != null;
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
                var v = pick(c);
                acc.Set(v); MarkDirty(c.Target, c.Path, v); LiveReload.CallOnValidate(c.Target);
                Changed?.Invoke(c.Target, c.Path);
            }
            to.Add(c);
            if (c.Entry != null) c.Entry.Undone = from == undo;
            AddFeed(from == undo ? "undo" : "redo", (from == undo ? "undo " : "redo ") + Label(c), c.Target, null, null, c.Entry?.Id ?? 0);
            return true;
        }

        static void MarkDirty(Object o, string path, object value)
        {
            if (!dirty.TryGetValue(o, out var set)) dirty[o] = set = new HashSet<string>(StringComparer.Ordinal);
            set.Add(path);
            SetAuthored(o, path, value);
        }

        // ------------------------------------------------------------------ authored and live (milestone A)
        //
        // A command writes the authored value (what the files hold, plus edits not yet saved) and the live value follows.
        // Game code writes only the live value. Save writes the authored values, so a script that moved, turned or
        // retuned something at run time never ends up in a file, even on a field the user also edited.

        static readonly Dictionary<Object, Dictionary<string, object>> authored = new Dictionary<Object, Dictionary<string, object>>();
        static readonly Dictionary<(Object, string), object> fileValues = new Dictionary<(Object, string), object>();
        static readonly object Unknown = new object();

        static void SetAuthored(Object o, string path, object value)
        {
            if (!authored.TryGetValue(o, out var map)) authored[o] = map = new Dictionary<string, object>(StringComparer.Ordinal);
            // an edit of a whole list or class stands for the values inside it
            List<string> inside = null;
            foreach (var k in map.Keys) if (k.StartsWith(path + ".", StringComparison.Ordinal) || k.StartsWith(path + "[", StringComparison.Ordinal)) (inside ??= new List<string>()).Add(k);
            if (inside != null) foreach (var k in inside) map.Remove(k);
            map[path] = Snapshot(value, value?.GetType());
        }

        /// <summary>A copy that game code can't change behind the editor's back (lists and classes are copied deep).</summary>
        static object Snapshot(object v, Type t) => v == null || t == null || t.IsValueType || v is string || v is Object ? v : Clone(v, t);

        /// <summary>The value an edit gave this field (still standing, saved or not), or false when it was never edited
        /// in this session (its authored value is then the file's: <see cref="TryGetAuthored"/>).</summary>
        public static bool TryGetEdited(Object target, string path, out object value)
        {
            value = null;
            if (target == null || !authored.TryGetValue(target, out var map)) return false;
            if (map.TryGetValue(path, out value)) { value = Snapshot(value, value?.GetType()); return true; }
            // a value inside an edited list or class
            foreach (var kv in map)
                if (path.StartsWith(kv.Key + ".", StringComparison.Ordinal) || path.StartsWith(kv.Key + "[", StringComparison.Ordinal))
                {
                    object cur = kv.Value;
                    string rest = path.Substring(kv.Key.Length);
                    if (rest.StartsWith("[", StringComparison.Ordinal))
                    {
                        int close = rest.IndexOf(']');
                        if (close < 0 || !int.TryParse(rest.AsSpan(1, close - 1), NumberStyles.Integer, Inv, out int i0)) return false;
                        cur = cur is IList l0 && i0 < l0.Count ? l0[i0] : null;
                        rest = rest.Substring(close + 1);
                    }
                    rest = rest.TrimStart('.');
                    if (rest.Length > 0)
                        foreach (var (name, index) in Split(rest))
                        {
                            if (cur == null) return false;
                            var f = FindField(cur.GetType(), name); if (f == null) return false;
                            cur = f.GetValue(cur);
                            if (index >= 0) cur = cur is IList l && index < l.Count ? l[index] : null;
                        }
                    value = Snapshot(cur, cur?.GetType());
                    return true;
                }
            return false;
        }

        /// <summary>The authored value of a field: what an edit set it to, else what its file says. False when neither is
        /// known (a field the file doesn't hold, an object made at run time, an object inside a prefab instance that was
        /// never edited, or a reference to another object in the same file).</summary>
        public static bool TryGetAuthored(Object target, string path, out object value)
        {
            if (TryGetEdited(target, path, out value)) return true;
            if (!TryResolve(target, path, out var acc)) return false;
            if (!fileValues.TryGetValue((target, path), out value))
            {
                value = ReadFileValue(target, path, acc.Type) ?? Unknown;
                fileValues[(target, path)] = value;
            }
            if (value == Unknown) { value = null; return false; }
            value = Snapshot(value, value?.GetType());
            return true;
        }

        /// <summary>Whether the live value differs from the authored one (false when the authored value isn't known).</summary>
        public static bool LiveDiffers(Object target, string path)
        {
            if (!TryGetAuthored(target, path, out var a) || !TryResolve(target, path, out var acc)) return false;
            return !SameValue(a, acc.Get(), acc.Type);
        }

        static bool SameValue(object a, object b, Type t)
        {
            if (Equals(a, b)) return true;
            if (a is Vector3 va && b is Vector3 vb) return (va - vb).sqrMagnitude < 1e-10f;
            if (a is Quaternion qa && b is Quaternion qb) return Mathf.Abs(Quaternion.Dot(qa, qb)) > 0.999999f;
            if (a is float fa && b is float fb) return Mathf.Abs(fa - fb) <= 1e-6f * Mathf.Max(1f, Mathf.Abs(fa));
            if (a is IList la && b is IList lb)
            {
                if (la.Count != lb.Count) return false;
                var et = ElementType(t);
                for (int i = 0; i < la.Count; i++) if (!SameValue(la[i], lb[i], et)) return false;
                return true;
            }
            if (a == null || b == null || a.GetType() != b.GetType() || a.GetType().IsValueType || a is Object || a is string) return false;
            foreach (var f in SerializedFieldsOf(a.GetType())) if (!SameValue(f.GetValue(a), f.GetValue(b), f.FieldType)) return false;
            return true;
        }

        /// <summary>Puts the live value back to the authored one. Not an edit (the authored value doesn't change, so
        /// there is nothing to undo or save); it goes into the feed.</summary>
        public static bool ResetToAuthored(Object target, string path, bool note = true)
        {
            if (!TryGetAuthored(target, path, out var a) || !TryResolve(target, path, out var acc)) return false;
            if (SameValue(a, acc.Get(), acc.Type)) return true;
            acc.Set(a);
            LiveReload.CallOnValidate(target);
            Changed?.Invoke(target, path);
            if (note) AddFeed("reset", "reset " + Label(new Change { Target = target, Path = path }) + " to authored", target, null, a);
            return true;
        }

        /// <summary>Puts back every value of a GameObject and its components whose authored value is known and differs
        /// from the live one (with `children`, the whole hierarchy under it). Returns how many values changed.</summary>
        public static int ResetObjectToAuthored(GameObject go, bool children = false)
        {
            if (go == null) return 0;
            int n = 0;
            var paths = new List<string>();
            foreach (var target in TargetsOf(go))
            {
                AuthoredPaths(target, paths);
                foreach (var path in paths) if (LiveDiffers(target, path) && ResetToAuthored(target, path, note: false)) n++;
            }
            if (children) foreach (Transform c in go.transform) n += ResetObjectToAuthored(c.gameObject, true);
            return n;
        }

        /// <summary>The values that differ from their authored ones on a GameObject and its components (path, target).</summary>
        public static void LiveDifferences(GameObject go, List<(Object target, string path)> into)
        {
            into.Clear();
            if (go == null) return;
            var paths = new List<string>();
            foreach (var target in TargetsOf(go))
            {
                AuthoredPaths(target, paths);
                foreach (var path in paths) if (LiveDiffers(target, path)) into.Add((target, path));
            }
        }

        static IEnumerable<Object> TargetsOf(GameObject go)
        {
            yield return go;
            foreach (var c in go.GetComponents<Component>()) if (c != null) yield return c;
        }

        /// <summary>The paths whose authored value can be known: the edited ones and the top-level keys of the object's
        /// document in its file that name a serialized value.</summary>
        static void AuthoredPaths(Object target, List<string> into)
        {
            into.Clear();
            if (authored.TryGetValue(target, out var map)) into.AddRange(map.Keys);
            var doc = FileDocument(target);
            if (doc?.Root == null || !doc.Root.IsMapping) return;
            foreach (var key in doc.Root.Keys)
                if (!into.Contains(key) && key != "m_GameObject" && key != "m_Script" && key != "m_Children" && key != "m_Father" && key != "m_Component"
                    && key != "m_PrefabInstance" && key != "m_PrefabAsset" && key != "m_CorrespondingSourceObject" && key != "m_ObjectHideFlags"
                    && TryResolve(target, key, out _))
                    into.Add(key);
        }

        static readonly Dictionary<string, UnityYamlFile> fileCache = new Dictionary<string, UnityYamlFile>(StringComparer.OrdinalIgnoreCase);

        static UnityYamlDocument FileDocument(Object target)
        {
            var db = AssetLoader.Db;
            if (db == null || target == null) return null;
            string assetPath; long fileId;
            if (AssetLoader.TryFindRef(target, out var guid, out fileId)) assetPath = db.GetPath(guid);
            else if (SceneSources.TryGet(target, out var s) && !s.InPrefabInstance) { assetPath = s.ScenePath; fileId = s.FileId; }
            else return null;
            if (assetPath == null || !db.TryGetGuid(assetPath, out var g)) return null;
            string full = db.GetFullPath(g);
            if (!fileCache.TryGetValue(full, out var file))
            {
                try { file = UnityYamlFile.Load(full); } catch (Exception) { file = null; }
                fileCache[full] = file;
            }
            return file?[fileId];
        }

        /// <summary>The value its file holds for this field (the edit layer's copy if there is one), or null when the file
        /// doesn't say or the type holds references (those resolve only while loading).</summary>
        static object ReadFileValue(Object target, string path, Type type)
        {
            if (HoldsReferences(type, 0)) return null;
            var doc = FileDocument(target);
            if (doc?.Root == null) return null;
            YamlNode node = doc.Root;
            foreach (var (name, index) in Split(path))
            {
                node = node[name];
                if (node != null && index >= 0) node = node.IsSequence && index < node.Count ? node[index] : null;
                if (node == null) return null;
            }
            try { return YamlValues.Convert(node, type, (r, t) => null); }
            catch (Exception) { return null; }
        }

        static bool HoldsReferences(Type t, int depth)
        {
            if (t == null || depth > 6) return true;
            if (typeof(Object).IsAssignableFrom(t)) return true;
            if (t.IsPrimitive || t.IsEnum || t == typeof(string)) return false;
            if (t.IsArray || IsList(t)) return HoldsReferences(ElementType(t), depth + 1);
            if (t.Namespace == "UnityEngine") return false;
            foreach (var f in SerializedFieldsOf(t)) if (HoldsReferences(f.FieldType, depth + 1)) return true;
            return false;
        }

        /// <summary>Forgets what was read from files (a file changed on disk, or a save rewrote it).</summary>
        public static void ForgetFileValues() { fileValues.Clear(); fileCache.Clear(); }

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
            try { BeforeSave?.Invoke(); } catch (Exception e) { Log.Exception(e, "edit: before save"); }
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
            if (written.Count > 0) ForgetFileValues();
            if (written.Count > 0) AddFeed("save", "saved " + string.Join(", ", written.ConvertAll(System.IO.Path.GetFileName)));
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
                    if (Covered(path, paths)) continue;   // a whole list or class above it is written instead
                    if (!TryResolve(p.Obj, path, out var acc)) continue;
                    // the authored value (what the command set), not whatever game code has done to it since
                    string yaml = FormatAny(TryGetEdited(p.Obj, path, out var av) ? av : acc.Get(), acc.Type, assetPath);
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
                    n++; continue;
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
            bytes = Kettle.Formats.KettleFiles.InFormatOf(db.GetFullPath(guid), ed.ToText(), bytes, assetPath);   // a Kettle file stays one
            LiveReload.OwnWrite(assetPath);
            File.WriteAllBytes(target, bytes);
            db.MarkEdited(assetPath);
            AssetLoader.ForgetYaml(assetPath);
            Log.Info($"edit: saved {n} value{(n == 1 ? "" : "s")} of {assetPath} into the edit layer ({target})");
            return target;
        }

        static bool IsBlockText(string yaml) => yaml.Contains('\n') || UnityYamlEditor.IsBlockYaml(yaml);

        static bool Covered(string path, HashSet<string> paths)
        {
            foreach (var q in paths)
                if (q.Length < path.Length && path.StartsWith(q, StringComparison.Ordinal) && (path[q.Length] == '[' || path[q.Length] == '.')) return true;
            return false;
        }

        // ---- whole values: object references, lists, serializable classes

        /// <summary>A value as Unity YAML (column 0; block for lists and classes), or null if it can't be written.
        /// `file` is the asset being saved: scene objects can only be referenced from their own scene.</summary>
        static string FormatAny(object v, Type t, string file)
        {
            if (typeof(Object).IsAssignableFrom(t) || v is Object) return FormatRef(v as Object, file);
            if (v is IList list && v is not string)
            {
                if (list.Count == 0) return "[]";
                var et = ElementType(t);
                var sb = new StringBuilder();
                foreach (var x in list)
                {
                    var y = FormatAny(x, et, file);
                    if (y == null) return null;
                    sb.Append("- ").Append(y.Replace("\n", "\n  ")).Append('\n');
                }
                return sb.ToString().TrimEnd('\n');
            }
            var flat = Format(v);
            if (flat != null) return flat;
            if (v == null || t.IsPrimitive || t.IsEnum) return null;
            var fields = SerializedFieldsOf(v.GetType());
            if (fields.Count == 0) return "{}";
            var o = new StringBuilder();
            foreach (var f in fields)
            {
                var y = FormatAny(f.GetValue(v), f.FieldType, file);
                if (y == null) return null;
                o.Append(f.Name).Append(':');
                if (UnityYamlEditor.IsBlockYaml(y) || y.Contains('\n'))
                    o.Append('\n').Append(y.StartsWith("- ", StringComparison.Ordinal) ? y : "  " + y.Replace("\n", "\n  "));
                else o.Append(' ').Append(y);
                o.Append('\n');
            }
            return o.ToString().TrimEnd('\n');
        }

        static readonly HashSet<string> YamlAssets = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".asset", ".mat", ".prefab", ".controller", ".anim", ".overrideController", ".physicMaterial", ".physicsMaterial", ".mixer",
          ".renderTexture", ".flare", ".fontsettings", ".mask", ".playable", ".spriteatlas", ".terrainlayer", ".signal", ".unity", ".lighting", ".cubemap" };

        /// <summary>An object reference: <c>{fileID: 0}</c>, an asset (<c>{fileID, guid, type}</c>), or an object of the same scene.</summary>
        static string FormatRef(Object o, string file)
        {
            if (!o) return "{fileID: 0}";
            if (AssetLoader.TryFindRef(o, out var guid, out var fileId))
            {
                var path = AssetLoader.Db?.GetPath(guid);
                bool builtin = string.Equals(guid, Kettle.Assets.BuiltinGuids.ExtraResources, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(guid, Kettle.Assets.BuiltinGuids.DefaultResources, StringComparison.OrdinalIgnoreCase);
                int type = builtin ? 0 : path != null && YamlAssets.Contains(Path.GetExtension(path)) ? 2 : 3;
                if (path != null && string.Equals(path, file, StringComparison.OrdinalIgnoreCase)) return $"{{fileID: {fileId}}}";
                return $"{{fileID: {fileId}, guid: {guid}, type: {type}}}";
            }
            if (SceneSources.TryGet(o, out var s))
            {
                if (!string.Equals(s.ScenePath, file, StringComparison.OrdinalIgnoreCase)) { Log.NotYet($"a reference from {file} to {o.name} in another scene (Unity can't either)"); return null; }
                if (s.InPrefabInstance) { Log.NotYet($"saving a reference to {o.name} inside a prefab instance"); return null; }
                return $"{{fileID: {s.FileId}}}";
            }
            Log.Info($"edit: {o.name} was made at run time, so a reference to it can't be saved");
            return null;
        }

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
                if (!Leaves(ModPath(path), TryGetEdited(p.Obj, path, out var av) ? av : acc.Get(), leaves)) { Log.NotYet($"saving a {acc.Type.Name} override ({path})"); continue; }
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
                    bool isRef = lv.StartsWith(RefMark, StringComparison.Ordinal);
                    string val = isRef ? "" : lv, objRef = isRef ? lv.Substring(RefMark.Length) : "{fileID: 0}";
                    if (found != null)
                    {
                        var v = found["value"];
                        if (v != null && v.IsScalar) ed.SetRaw(v, val); else if (v != null) ed.ReplaceValue(v, val);
                        var or = found["objectReference"];
                        if (or != null) ed.ReplaceValue(or, objRef);
                    }
                    else
                    {
                        if (!add.TryGetValue(s.InstanceDoc, out var sb)) add[s.InstanceDoc] = sb = new StringBuilder();
                        sb.Append("- target: {fileID: ").Append(s.SourceFileId).Append(", guid: ").Append(s.SourceGuid).Append(", type: 3}\n")
                          .Append("  propertyPath: ").Append(lp).Append('\n')
                          .Append("  value: ").Append(val).Append('\n')
                          .Append("  objectReference: ").Append(objRef).Append('\n');
                    }
                    n++;
                }
            }
            return n;
        }

        const string RefMark = "\u0001ref:";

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
                case IList list:
                    dst.Add((path + ".Array.size", UnityYaml.FormatInt(list.Count)));
                    for (int i = 0; i < list.Count; i++)
                        if (!Leaves(path + ".Array.data[" + i + "]", list[i], dst)) return false;
                    return true;
                case Object o:
                    var r = FormatRef(o, null);
                    if (r == null) return false;
                    dst.Add((path, RefMark + r)); return true;
                case null: dst.Add((path, RefMark + "{fileID: 0}")); return true;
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
                case Component comp when EngineProps.Find(comp.GetType(), path) is EngineProp ep:
                    acc = new Accessor { Type = ep.Type, Get = () => ep.Get(comp), Set = v => ep.Set(comp, v) }; return true;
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
            ushort us => UnityYaml.FormatInt(us),
            sbyte sb => UnityYaml.FormatInt(sb),
            ulong ul => ul.ToString(Inv),
            char ch => UnityYaml.FormatInt(ch),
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
