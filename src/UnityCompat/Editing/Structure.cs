using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Kettle.Assets;
using Kettle.Compat.Loading;
using Kettle.Serialization;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Kettle.Compat.Editing
{
    /// <summary>
    /// Adding and removing objects and components in the in-game editor, undoable, saved into the scene's YAML in the
    /// edit layer. While editing, a deleted object is only hidden (so undo brings it back as it was) and a removed
    /// component is destroyed with its values kept; Save works out what changed against the file: objects and components
    /// that are in the file but gone are removed from it, ones that are alive but not in it are written as new documents.
    /// Objects inside a prefab instance (other than its root) can't be added to or removed yet: Unity keeps those as
    /// prefab overrides.
    /// </summary>
    public static class Structure
    {
        static readonly Dictionary<GameObject, bool> hidden = new Dictionary<GameObject, bool>();   // value: activeSelf before
        static readonly List<GameObject> pendingObjects = new List<GameObject>();
        static readonly List<Component> pendingComponents = new List<Component>();
        static readonly Dictionary<Component, (string scene, long fileId, GameObject owner)> removedComponents = new Dictionary<Component, (string, long, GameObject)>();
        static readonly System.Random rng = new System.Random();
        sealed class Saver : EditCommands.ISaver
        {
            public bool Dirty => pendingObjects.Count > 0 || pendingComponents.Count > 0;
            public string Save() => null;   // done in BeforeSave, so field edits of new objects find them in the file
        }
        static bool installed;

        static void Install()
        {
            if (installed) return;
            installed = true;
            EditCommands.Savers.Add(new Saver());
            EditCommands.BeforeSave += SaveAll;
        }

        public static bool IsHidden(GameObject go) => go != null && hidden.ContainsKey(go);

        /// <summary>Why this object can't be added under or removed, or null.</summary>
        public static string Refusal(GameObject go, bool asParent)
        {
            if (go == null) return null;
            if (SceneSources.TryGet(go, out var s) && s.InPrefabInstance)
            {
                bool root = !(go.transform.parent && SceneSources.TryGet(go.transform.parent.gameObject, out var ps) && ps.InPrefabInstance && ps.InstanceDoc == s.InstanceDoc);
                if (asParent || !root) return $"{go.name} is inside a prefab instance; changing what a prefab holds isn't supported yet";
            }
            if (string.IsNullOrEmpty(AuthoredScene(go))) return $"{go.name} isn't in a scene file (made at run time)";
            return null;
        }

        // The scene file an object made in the editor belongs to. Live state can move it (a NetworkManager or any
        // DontDestroyOnLoad object leaves its scene when it wakes); the authored object stays where it was added.
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameObject, string> authoredIn = new System.Runtime.CompilerServices.ConditionalWeakTable<GameObject, string>();

        /// <summary>The scene file an object is authored in: its live scene's, else the file it was loaded from, else the scene
        /// it was made in by the editor (objects that moved themselves to DontDestroyOnLoad keep their authored scene).</summary>
        public static string AuthoredScene(GameObject go)
        {
            if (go == null) return null;
            if (SceneSources.TryGet(go, out var s) && !string.IsNullOrEmpty(s.ScenePath)) return s.ScenePath;
            if (authoredIn.TryGetValue(go, out var made)) return made;
            return string.IsNullOrEmpty(go.scene.path) ? null : go.scene.path;
        }

        // ------------------------------------------------------------------ operations (each one undo step)

        public static GameObject CreateEmpty(Transform parent, string name = "GameObject")
        {
            if (parent && Refusal(parent.gameObject, true) is string why) { Log.Warn("edit: " + why); return null; }
            Install();
            var go = new GameObject(name);
            if (parent) go.transform.SetParent(parent, false);
            MarkObject(go);
            EditCommands.Push($"create {name}", () => Hide(go), () => { Show(go); MarkObject(go); });
            Changed();
            return go;
        }

        public static GameObject Duplicate(GameObject src)
        {
            if (Refusal(src, false) is string why) { Log.Warn("edit: " + why); return null; }
            var parent = src.transform.parent;
            if (parent && Refusal(parent.gameObject, true) is string why2) { Log.Warn("edit: " + why2); return null; }
            Install();
            var go = Object.Instantiate(src, parent);
            go.name = NextName(src);
            go.transform.SetLocalPositionAndRotation(src.transform.localPosition, src.transform.localRotation);
            go.transform.localScale = src.transform.localScale;
            go.transform.SetSiblingIndex(src.transform.GetSiblingIndex() + 1);
            MarkObject(go);
            EditCommands.Push($"duplicate {src.name}", () => Hide(go), () => { Show(go); MarkObject(go); });
            Changed();
            return go;
        }

        public static bool Delete(GameObject go)
        {
            if (Refusal(go, false) is string why) { Log.Warn("edit: " + why); return false; }
            Install();
            Hide(go);
            MarkObject(go);
            EditCommands.Push($"delete {go.name}", () => Show(go), () => Hide(go));
            Changed();
            return true;
        }

        public static Component AddComponent(GameObject go, Type type)
        {
            if (Refusal(go, true) is string why) { Log.Warn("edit: " + why); return null; }
            Install();
            var c = go.AddComponent(type);
            if (c == null) return null;
            pendingComponents.Add(c);
            Component current = c;
            EditCommands.Push($"add {type.Name} to {go.name}", () => { if (current) Object.DestroyImmediate(current); },
                () => { current = go.AddComponent(type); pendingComponents.Add(current); Changed(); });
            Changed();
            return c;
        }

        public static bool RemoveComponent(Component c)
        {
            if (c == null || c is Transform) return false;
            var go = c.gameObject;
            if (Refusal(go, true) is string why) { Log.Warn("edit: " + why); return false; }
            Install();
            var type = c.GetType();
            var values = Capture(c);
            bool inFile = SceneSources.TryGet(c, out var src) && !src.InPrefabInstance;
            if (inFile) removedComponents[c] = (src.ScenePath, src.FileId, go);
            pendingComponents.Add(c);
            Component current = c;
            Object.DestroyImmediate(c);
            EditCommands.Push($"remove {type.Name} from {go.name}", () =>
            {
                // back with its values; it takes over the removed one's place in the file
                var back = go.AddComponent(type);
                Restore(back, values);
                if (inFile) { SceneSources.Own(back, src.ScenePath, src.FileId); removedComponents.Remove(current); }
                else pendingComponents.Add(back);
                current = back;
                Changed();
            }, () =>
            {
                if (!current) return;
                if (inFile) removedComponents[current] = (src.ScenePath, src.FileId, go);
                pendingComponents.Add(current);
                Object.DestroyImmediate(current);
                Changed();
            });
            Changed();
            return true;
        }

        static void Changed() => EditCommands.RaiseChanged(null, "structure");

        static void MarkObject(GameObject go)
        {
            if (!pendingObjects.Contains(go)) pendingObjects.Add(go);
            if (!string.IsNullOrEmpty(go.scene.path) && !authoredIn.TryGetValue(go, out _)) authoredIn.Add(go, go.scene.path);
        }

        static void Hide(GameObject go)
        {
            if (go == null || hidden.ContainsKey(go)) return;
            hidden[go] = go.activeSelf;
            go.SetActive(false);
            go.hideFlags |= HideFlags.HideInHierarchy;
            MarkObject(go);
            Changed();
        }

        static void Show(GameObject go)
        {
            if (go == null || !hidden.TryGetValue(go, out bool was)) return;
            hidden.Remove(go);
            go.hideFlags &= ~HideFlags.HideInHierarchy;
            go.SetActive(was);
            MarkObject(go);
            Changed();
        }

        static string NextName(GameObject src)
        {
            string name = src.name;
            int n = 1;
            int open = name.LastIndexOf(" (", StringComparison.Ordinal);
            if (open > 0 && name.EndsWith(")") && int.TryParse(name.AsSpan(open + 2, name.Length - open - 3), out int k)) { n = k + 1; name = name.Substring(0, open); }
            var parent = src.transform.parent;
            while (true)
            {
                string candidate = $"{name} ({n})";
                bool taken = false;
                if (parent) { for (int i = 0; i < parent.childCount && !taken; i++) taken = parent.GetChild(i).name == candidate; }
                else foreach (var r in src.scene.GetRootGameObjects()) if (r.name == candidate) { taken = true; break; }
                if (!taken) return candidate;
                n++;
            }
        }

        static List<(System.Reflection.FieldInfo f, object v)> Capture(Component c)
        {
            var l = new List<(System.Reflection.FieldInfo, object)>();
            foreach (var f in EditCommands.SerializedFieldsOf(c.GetType())) l.Add((f, f.GetValue(c)));
            foreach (var p in EngineProps.For(c.GetType())) l.Add((null, (p, p.Get(c))));
            return l;
        }

        static void Restore(Component c, List<(System.Reflection.FieldInfo f, object v)> values)
        {
            if (c == null) return;
            foreach (var (f, v) in values)
            {
                try
                {
                    if (f != null) f.SetValue(c, v);
                    else if (v is ValueTuple<EngineProp, object> pv) pv.Item1.Set(c, pv.Item2);
                }
                catch (Exception e) { Log.Warn($"edit: restoring {c.GetType().Name}: {e.Message}"); }
            }
        }

        // ------------------------------------------------------------------ save

        sealed class FileEdit
        {
            public string AssetPath;
            public UnityYamlFile File;
            public UnityYamlEditor Ed;
            public readonly HashSet<long> Removed = new HashSet<long>();
            public readonly HashSet<long> Used = new HashSet<long>();
            public readonly Dictionary<long, List<string>> Lists = new Dictionary<long, List<string>>();   // doc id → new sequence items (m_Children / m_Roots / m_Component)
            public readonly Dictionary<long, string> ListKey = new Dictionary<long, string>();
            public readonly List<(Object obj, long id)> Owned = new List<(Object, long)>();
            public int Count;
        }

        static readonly Dictionary<string, FileEdit> files = new Dictionary<string, FileEdit>(StringComparer.OrdinalIgnoreCase);

        static FileEdit For(string assetPath)
        {
            if (files.TryGetValue(assetPath, out var fe)) return fe;
            var db = AssetLoader.Db;
            if (db?.EditRoot == null || !db.TryGetGuid(assetPath, out var guid)) return null;
            var file = UnityYamlFile.Load(db.GetFullPath(guid));
            fe = new FileEdit { AssetPath = assetPath, File = file, Ed = new UnityYamlEditor(file) };
            foreach (var d in file.Documents) fe.Used.Add(d.FileId);
            return files[assetPath] = fe;
        }

        static long NewId(FileEdit fe)
        {
            while (true)
            {
                long id = (long)(rng.NextDouble() * 9.0e18) + 1000000;
                if (fe.Used.Add(id)) return id;
            }
        }

        /// <summary>The items of a sequence in a document (m_Children of a transform, m_Roots, m_Component), for editing.</summary>
        static List<string> List(FileEdit fe, long docId, string key)
        {
            if (fe.Lists.TryGetValue(docId, out var l)) return l;
            l = new List<string>();
            var doc = fe.File[docId];
            var seq = doc?.Root?[key];
            if (seq != null && seq.IsSequence)
                for (int i = 0; i < seq.Count; i++) l.Add(fe.File.Text.Substring(seq[i].Start, seq[i].End - seq[i].Start).Trim());
            fe.Lists[docId] = l; fe.ListKey[docId] = key;
            return l;
        }

        static long RefId(string item)
        {
            int i = item.IndexOf("fileID:", StringComparison.Ordinal);
            if (i < 0) return 0;
            i += 7;
            while (i < item.Length && item[i] == ' ') i++;
            int j = i;
            while (j < item.Length && (char.IsDigit(item[j]) || item[j] == '-')) j++;
            return long.TryParse(item.AsSpan(i, j - i), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;
        }

        static void SaveAll()
        {
            if (pendingObjects.Count == 0 && pendingComponents.Count == 0) return;
            files.Clear();
            try
            {
                // what's gone first (so a new object's list entry isn't filtered away), then what's new
                foreach (var go in pendingObjects)
                    if (go != null && hidden.ContainsKey(go) && SceneSources.TryGet(go, out var s)) RemoveObject(go, s);
                foreach (var kv in removedComponents) RemoveComponentDoc(kv.Value.scene, kv.Value.fileId, kv.Value.owner);
                foreach (var go in pendingObjects)
                    if (go != null && !hidden.ContainsKey(go) && !SceneSources.TryGet(go, out _) && !AncestorPending(go)) AddObject(go);
                foreach (var c in pendingComponents)
                    if (c && !SceneSources.TryGet(c, out _) && SceneSources.TryGet(c.gameObject, out var gs) && !gs.InPrefabInstance) AddComponentDoc(c, gs);
                foreach (var fe in files.Values) Write(fe);
                // forget what left the file; deleted objects stay hidden (undo after a save writes them back as new)
                foreach (var go in pendingObjects) if (go != null && hidden.ContainsKey(go)) ForgetTree(go);
                foreach (var kv in removedComponents) SceneSources.Forget(kv.Key);
                pendingObjects.Clear(); pendingComponents.Clear(); removedComponents.Clear();
            }
            catch (Exception e)
            {
                Log.Exception(e, "edit: saving added/removed objects (nothing written)");
                foreach (var fe in files.Values) foreach (var (o, _) in fe.Owned) SceneSources.Forget(o);
            }
            files.Clear();
        }

        static bool AncestorPending(GameObject go)
        {
            for (var t = go.transform.parent; t; t = t.parent)
                if (!SceneSources.TryGet(t.gameObject, out _)) return true;   // written with its new ancestor
            return false;
        }

        static void ForgetTree(GameObject go)
        {
            SceneSources.Forget(go);
            foreach (var c in go.GetComponents<Component>()) SceneSources.Forget(c);
            for (int i = 0; i < go.transform.childCount; i++) ForgetTree(go.transform.GetChild(i).gameObject);
        }

        static void Write(FileEdit fe)
        {
            // drop removed ids from every child/root list, then write the lists that changed
            foreach (var d in fe.File.Documents)
            {
                if (d.Root == null) continue;
                string key = d.ClassId == 1660057539 ? "m_Roots" : (d.ClassId == 4 || d.ClassId == 224) && !d.Stripped ? "m_Children" : null;
                if (key == null || fe.Removed.Count == 0) continue;
                var seq = d.Root[key];
                if (seq == null || !seq.IsSequence) continue;
                bool hit = false;
                for (int i = 0; i < seq.Count && !hit; i++) hit = fe.Removed.Contains(RefId(fe.File.Text.Substring(seq[i].Start, seq[i].End - seq[i].Start)));
                if (hit) List(fe, d.FileId, key).RemoveAll(x => fe.Removed.Contains(RefId(x)));
            }
            foreach (var kv in fe.Lists)
            {
                if (fe.Removed.Contains(kv.Key)) continue;
                var doc = fe.File[kv.Key];
                var seq = doc?.Root?[fe.ListKey[kv.Key]];
                if (seq == null) continue;
                string yaml = kv.Value.Count == 0 ? "[]" : "- " + string.Join("\n- ", kv.Value.ConvertAll(x => x.StartsWith("- ", StringComparison.Ordinal) ? x.Substring(2) : x));
                fe.Ed.ReplaceValue(seq, yaml);
            }
            foreach (var id in fe.Removed) fe.Ed.RemoveDocument(id);
            var db = AssetLoader.Db;
            string target = Path.Combine(db.EditRoot, fe.AssetPath);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            var text = fe.Ed.ToText();
            UnityYaml.Parse(text, target, false);   // throws (nothing written) if the YAML broke
            var bytes = Kettle.Formats.KettleFiles.InFormatOf(fe.File.Path ?? target, text, fe.Ed.ToBytes(), fe.AssetPath);   // a Kettle file stays one
            LiveReload.OwnWrite(fe.AssetPath);
            File.WriteAllBytes(target, bytes);
            db.MarkEdited(fe.AssetPath);
            AssetLoader.ForgetYaml(fe.AssetPath);
            Log.Info($"edit: saved {fe.Count} added/removed object{(fe.Count == 1 ? "" : "s")} in {fe.AssetPath} ({target})");
        }

        // ---- removing

        static void RemoveObject(GameObject go, SceneSource s)
        {
            var fe = For(s.ScenePath);
            if (fe == null) return;
            fe.Count++;
            if (s.InPrefabInstance) { RemoveInstance(fe, s.InstanceDoc); return; }
            RemoveTree(fe, go);
        }

        static void RemoveTree(FileEdit fe, GameObject go)
        {
            if (SceneSources.TryGet(go, out var s))
            {
                if (s.InPrefabInstance) { RemoveInstance(fe, s.InstanceDoc); return; }
                fe.Removed.Add(s.FileId);
            }
            foreach (var c in go.GetComponents<Component>()) if (SceneSources.TryGet(c, out var cs) && !cs.InPrefabInstance) fe.Removed.Add(cs.FileId);
            for (int i = 0; i < go.transform.childCount; i++) RemoveTree(fe, go.transform.GetChild(i).gameObject);
        }

        /// <summary>A prefab instance: its PrefabInstance document, its stripped documents, and what was added onto them.</summary>
        static void RemoveInstance(FileEdit fe, long instanceDoc)
        {
            if (!fe.Removed.Add(instanceDoc)) return;
            var stripped = new HashSet<long>();
            foreach (var d in fe.File.Documents)
                if (d.Stripped && d.Root != null && ObjectRef.Parse(d.Root["m_PrefabInstance"]).FileId == instanceDoc) { stripped.Add(d.FileId); fe.Removed.Add(d.FileId); }
            // components and children added onto the instance's objects, and nested instances parented under it
            bool more = true;
            while (more)
            {
                more = false;
                foreach (var d in fe.File.Documents)
                {
                    if (d.Root == null || fe.Removed.Contains(d.FileId)) continue;
                    long go = d.Root["m_GameObject"] != null ? ObjectRef.Parse(d.Root["m_GameObject"]).FileId : 0;
                    long father = d.Root["m_Father"] != null ? ObjectRef.Parse(d.Root["m_Father"]).FileId : 0;
                    long tp = d.ClassId == 1001 && d.Root["m_Modification"]?["m_TransformParent"] is YamlNode tpn ? ObjectRef.Parse(tpn).FileId : 0;
                    if ((go != 0 && fe.Removed.Contains(go)) || (father != 0 && fe.Removed.Contains(father)) || (tp != 0 && fe.Removed.Contains(tp)))
                    {
                        fe.Removed.Add(d.FileId); more = true;
                        if (d.ClassId == 4 || d.ClassId == 224) { var g = d.Root["m_GameObject"]; if (g != null) fe.Removed.Add(ObjectRef.Parse(g).FileId); }
                        if (d.ClassId == 1001) RemoveInstanceInner(fe, d.FileId);
                    }
                }
            }
        }

        static void RemoveInstanceInner(FileEdit fe, long instanceDoc)
        {
            foreach (var d in fe.File.Documents)
                if (d.Stripped && d.Root != null && ObjectRef.Parse(d.Root["m_PrefabInstance"]).FileId == instanceDoc) fe.Removed.Add(d.FileId);
        }

        static void RemoveComponentDoc(string scene, long fileId, GameObject owner)
        {
            var fe = For(scene);
            if (fe == null) return;
            fe.Count++;
            fe.Removed.Add(fileId);
            if (owner && SceneSources.TryGet(owner, out var gs) && !gs.InPrefabInstance)
                List(fe, gs.FileId, "m_Component").RemoveAll(x => RefId(x) == fileId);
        }

        // ---- adding

        static void AddObject(GameObject go)
        {
            var parent = go.transform.parent;
            string scene = parent && SceneSources.TryGet(parent.gameObject, out var ps) ? ps.ScenePath : AuthoredScene(go);
            if (string.IsNullOrEmpty(scene)) { Log.Warn($"edit: {go.name} isn't in a scene file; not saved"); return; }
            var fe = For(scene);
            if (fe == null) return;
            fe.Count++;
            // ids for the whole subtree first, so references inside it resolve
            AssignIds(fe, go, scene);
            long tr = Id(go.transform);
            if (parent && SceneSources.TryGet(parent, out var pts) && !pts.InPrefabInstance)
            {
                var children = List(fe, pts.FileId, "m_Children");
                int at = Math.Min(go.transform.GetSiblingIndex(), children.Count);
                children.Insert(at, $"{{fileID: {tr}}}");
            }
            else if (!parent)
            {
                foreach (var d in fe.File.Documents)
                    if (d.ClassId == 1660057539) { List(fe, d.FileId, "m_Roots").Add($"{{fileID: {tr}}}"); break; }
            }
            WriteTree(fe, go, parent && SceneSources.TryGet(parent, out var p2) ? p2.FileId : 0);
        }

        static long Id(Object o) => SceneSources.TryGet(o, out var s) ? s.FileId : 0;

        static void AssignIds(FileEdit fe, GameObject go, string scene)
        {
            long id = NewId(fe); SceneSources.Own(go, scene, id); fe.Owned.Add((go, id));
            foreach (var c in go.GetComponents<Component>())
            {
                if (c == null || !Writable(c)) continue;
                long cid = NewId(fe); SceneSources.Own(c, scene, cid); fe.Owned.Add((c, cid));
            }
            for (int i = 0; i < go.transform.childCount; i++) AssignIds(fe, go.transform.GetChild(i).gameObject, scene);
        }

        static void WriteTree(FileEdit fe, GameObject go, long fatherId)
        {
            var t = go.transform;
            var comps = new StringBuilder();
            foreach (var c in go.GetComponents<Component>())
                if (c != null && SceneSources.TryGet(c, out var cs)) comps.Append("- component: {fileID: ").Append(cs.FileId).Append("}\n");
            var g = new StringBuilder();
            Header(g, 0);
            g.Append("serializedVersion: 6\n");
            g.Append("m_Component:\n").Append(comps);
            g.Append("m_Layer: ").Append(go.layer).Append('\n');
            g.Append("m_Name: ").Append(UnityYaml.FormatString(go.name, 2, "\n")).Append('\n');
            g.Append("m_TagString: ").Append(go.tag).Append('\n');
            g.Append("m_Icon: {fileID: 0}\nm_NavMeshLayer: 0\nm_StaticEditorFlags: 0\n");
            g.Append("m_IsActive: ").Append(go.activeSelf ? 1 : 0);
            fe.Ed.AddDocument(1, Id(go), "GameObject", g.ToString());

            foreach (var c in go.GetComponents<Component>())
            {
                if (c == null || !SceneSources.TryGet(c, out var cs)) continue;
                if (c is Transform tr) WriteTransform(fe, tr, fatherId);
                else WriteComponent(fe, c, cs.FileId, Id(go));
            }
            for (int i = 0; i < t.childCount; i++) WriteTree(fe, t.GetChild(i).gameObject, Id(t));
        }

        static void Header(StringBuilder b, long gameObject)
        {
            b.Append("m_ObjectHideFlags: 0\nm_CorrespondingSourceObject: {fileID: 0}\nm_PrefabInstance: {fileID: 0}\nm_PrefabAsset: {fileID: 0}\n");
            if (gameObject != 0) b.Append("m_GameObject: {fileID: ").Append(gameObject).Append("}\n");
        }

        static string F(float f) => UnityYaml.FormatFloat(f);
        static string V3(Vector3 v) => $"{{x: {F(v.x)}, y: {F(v.y)}, z: {F(v.z)}}}";
        static string V2(Vector2 v) => $"{{x: {F(v.x)}, y: {F(v.y)}}}";

        static void WriteTransform(FileEdit fe, Transform t, long fatherId)
        {
            var b = new StringBuilder();
            Header(b, Id(t.gameObject));
            var q = t.localRotation;
            b.Append("serializedVersion: 2\n");
            b.Append("m_LocalRotation: {x: ").Append(F(q.x)).Append(", y: ").Append(F(q.y)).Append(", z: ").Append(F(q.z)).Append(", w: ").Append(F(q.w)).Append("}\n");
            b.Append("m_LocalPosition: ").Append(V3(t.localPosition)).Append('\n');
            b.Append("m_LocalScale: ").Append(V3(t.localScale)).Append('\n');
            b.Append("m_ConstrainProportionsScale: 0\n");
            b.Append("m_Children:");
            if (t.childCount == 0) b.Append(" []\n");
            else { b.Append('\n'); for (int i = 0; i < t.childCount; i++) b.Append("- {fileID: ").Append(Id(t.GetChild(i))).Append("}\n"); }
            b.Append("m_Father: {fileID: ").Append(fatherId).Append("}\n");
            if (t is RectTransform rt)
            {
                b.Append("m_AnchorMin: ").Append(V2(rt.anchorMin)).Append('\n');
                b.Append("m_AnchorMax: ").Append(V2(rt.anchorMax)).Append('\n');
                b.Append("m_AnchoredPosition: ").Append(V2(rt.anchoredPosition)).Append('\n');
                b.Append("m_SizeDelta: ").Append(V2(rt.sizeDelta)).Append('\n');
                b.Append("m_Pivot: ").Append(V2(rt.pivot)).Append('\n');
            }
            else b.Append("m_LocalEulerAnglesHint: ").Append(V3(t.localEulerAngles)).Append('\n');
            fe.Ed.AddDocument(t is RectTransform ? 224 : 4, Id(t), t is RectTransform ? "RectTransform" : "Transform", b.ToString());
        }

        static readonly Dictionary<Type, (int id, string name)> classIds = new Dictionary<Type, (int, string)>
        {
            { typeof(Light), (108, "Light") }, { typeof(Camera), (20, "Camera") }, { typeof(MeshRenderer), (23, "MeshRenderer") },
            { typeof(MeshFilter), (33, "MeshFilter") }, { typeof(BoxCollider), (65, "BoxCollider") }, { typeof(SphereCollider), (135, "SphereCollider") },
            { typeof(CapsuleCollider), (136, "CapsuleCollider") }, { typeof(MeshCollider), (64, "MeshCollider") }, { typeof(Rigidbody), (54, "Rigidbody") },
            { typeof(AudioSource), (82, "AudioSource") }, { typeof(Terrain), (218, "Terrain") }, { typeof(TerrainCollider), (154, "TerrainCollider") },
        };

        /// <summary>Components Save can write: scripts, and the engine components listed above.</summary>
        public static bool Writable(Component c) => c is Transform || c is MonoBehaviour || classIds.ContainsKey(c.GetType());
        public static bool Writable(Type t) => typeof(MonoBehaviour).IsAssignableFrom(t) || classIds.ContainsKey(t);

        static void AddComponentDoc(Component c, SceneSource gs)
        {
            if (!Writable(c)) { Log.NotYet($"saving an added {c.GetType().Name}"); return; }
            var fe = For(gs.ScenePath);
            if (fe == null) return;
            fe.Count++;
            long id = NewId(fe);
            SceneSources.Own(c, gs.ScenePath, id); fe.Owned.Add((c, id));
            List(fe, gs.FileId, "m_Component").Add($"component: {{fileID: {id}}}");
            WriteComponent(fe, c, id, gs.FileId);
        }

        static void WriteComponent(FileEdit fe, Component c, long id, long goId)
        {
            var b = new StringBuilder();
            Header(b, goId);
            if (c is MonoBehaviour mb)
            {
                var guid = ScriptTypes.GuidOf(c.GetType());
                if (guid == null) { Log.NotYet($"saving {c.GetType().Name}: its script file isn't found"); return; }
                b.Append("m_Enabled: ").Append(mb.enabled ? 1 : 0).Append('\n');
                b.Append("m_EditorHideFlags: 0\n");
                b.Append("m_Script: {fileID: 11500000, guid: ").Append(guid).Append(", type: 3}\n");
                b.Append("m_Name: \nm_EditorClassIdentifier: \n");
                foreach (var f in EditCommands.SerializedFieldsOf(c.GetType()))
                {
                    var y = EditCommands.FormatValue(f.GetValue(c), f.FieldType, fe.AssetPath);
                    if (y == null) { Log.NotYet($"saving {c.GetType().Name}.{f.Name} of a new object"); continue; }
                    AppendKey(b, f.Name, y);
                }
                fe.Ed.AddDocument(114, id, "MonoBehaviour", b.ToString());
                return;
            }
            if (!classIds.TryGetValue(c.GetType(), out var cls)) return;
            // engine values, nested keys (m_Shadows.m_Type) grouped under their parent
            var groups = new List<(string key, List<(string sub, string yaml)> items)>();
            foreach (var p in EngineProps.For(c.GetType()))
            {
                var y = EditCommands.FormatValue(p.Get(c), p.Type, fe.AssetPath);
                if (y == null) continue;
                int dot = p.Path.IndexOf('.');
                string key = dot < 0 ? p.Path : p.Path.Substring(0, dot);
                var g = groups.Find(x => x.key == key);
                if (g.items == null) { g = (key, new List<(string, string)>()); groups.Add(g); }
                g.items.Add((dot < 0 ? null : p.Path.Substring(dot + 1), y));
            }
            bool hasEnabled = groups.Exists(x => x.key == "m_Enabled");
            if (!hasEnabled && c is Behaviour bh) b.Append("m_Enabled: ").Append(bh.enabled ? 1 : 0).Append('\n');
            foreach (var (key, items) in groups)
            {
                if (items.Count == 1 && items[0].sub == null) { AppendKey(b, key, items[0].yaml); continue; }
                b.Append(key).Append(":\n");
                foreach (var (sub, yaml) in items) { b.Append("  "); AppendKey(b, sub, yaml, 2); }
            }
            fe.Ed.AddDocument(cls.id, id, cls.name, b.ToString());
        }

        static void AppendKey(StringBuilder b, string key, string y, int indent = 0)
        {
            b.Append(key).Append(':');
            if (UnityYamlEditor.IsBlockYaml(y) || y.Contains('\n'))
            {
                string pad = new string(' ', indent);
                string body = y.StartsWith("- ", StringComparison.Ordinal) ? y : "  " + y.Replace("\n", "\n  ");
                b.Append('\n').Append(pad).Append(body.Replace("\n", "\n" + pad));
            }
            else b.Append(' ').Append(y);
            b.Append('\n');
        }
    }
}
