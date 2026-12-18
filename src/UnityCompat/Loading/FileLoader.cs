using System;
using System.Collections.Generic;
using Kettle.Assets;
using Kettle.Serialization;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Kettle.Compat.Loading
{
    /// <summary>Source info kept on loaded GameObjects/components so the editor can write changes back.</summary>
    public sealed class SourceInfo
    {
        public string AssetPath;
        public long FileId;
        public UnityYamlFile File;
        public override string ToString() => $"{AssetPath}#{FileId}";
    }

    /// <summary>Loads one .unity or .prefab file into live objects. Scenes: objects go into a scene (activated by the
    /// caller). Prefabs: a template hierarchy that is never active (Instantiate clones it).</summary>
    public sealed class FileLoader
    {
        const long FileIdMask = 0x7FFFFFFFFFFFFFFF;
        public readonly string AssetPath;
        public readonly UnityYamlFile File;
        readonly bool asPrefab;
        /// <summary>fileID (in this file) → live object, including objects inside prefab instances ((instance ^ source) & mask).</summary>
        public readonly Dictionary<long, Object> Objects = new Dictionary<long, Object>();
        public readonly List<GameObject> Roots = new List<GameObject>();
        public GameObject PrefabRoot;
        readonly List<(UnityYamlDocument doc, Object obj)> toFill = new List<(UnityYamlDocument, Object)>();

        public FileLoader(string assetPath, UnityYamlFile file, bool asPrefab)
        {
            AssetPath = assetPath; File = file; this.asPrefab = asPrefab;
        }

        /// <summary>Resolves a local reference to a non-GameObject document of the same file (an embedded Mesh...): set by the importers.</summary>
        public static Func<FileLoader, long, Type, Object> EmbeddedAssetResolver;

        Object Resolve(ObjectRef r, Type expected)
        {
            if (r.IsLocal) return Objects.TryGetValue(r.FileId, out var o) ? o : EmbeddedAssetResolver?.Invoke(this, r.FileId, expected);
            return AssetLoader.Load(r, expected);
        }

        public void Load()
        {
            var docs = File.Documents;
            // 1. Components and transforms (objects without GameObjects yet)
            var compByFileId = new Dictionary<long, Component>();
            foreach (var d in docs)
            {
                if (d.Stripped || d.ClassId == 1 || d.ClassId == 1001 || d.Root == null) continue;
                if (!d.Root.TryGet("m_GameObject", out _)) continue;   // scene settings etc.
                var c = CreateComponent(d);
                if (c == null) continue;
                compByFileId[d.FileId] = c;
                Objects[d.FileId] = c;
                if (!asPrefab) Editing.SceneSources.Own(c, AssetPath, d.FileId);
                toFill.Add((d, c));
            }
            // 2. GameObjects
            foreach (var d in docs)
            {
                if (d.Stripped || d.ClassId != 1) continue;
                var b = d.Root;
                var compList = b["m_Component"];
                Transform tr = null;
                var others = new List<Component>();
                if (compList != null)
                    for (int i = 0; i < compList.Count; i++)
                    {
                        var cn = compList[i]["component"];
                        if (cn == null || !ObjectRef.TryParse(cn, out var cr)) continue;
                        if (!compByFileId.TryGetValue(cr.FileId, out var comp)) continue;
                        if (comp is Transform t && tr == null) tr = t; else others.Add(comp);
                    }
                tr ??= new Transform();
                var go = new GameObject(b.GetString("m_Name", ""), tr, asPrefab);
                go.activeSelfFlag = b.GetInt("m_IsActive", 1) != 0;
                go.layerValue = b.GetInt("m_Layer", 0);
                go.tagValue = b.GetString("m_TagString", "Untagged");
                go.sourceInfo = new SourceInfo { AssetPath = AssetPath, FileId = d.FileId, File = File };
                if (!asPrefab) { Editing.SceneSources.Own(go, AssetPath, d.FileId);}
                foreach (var c in others) { go.AttachComponent(c); if (!asPrefab) ObjectRegistry.Register(c); }
                Objects[d.FileId] = go;
            }
            // 3. Prefab instances (create clones; their inner objects get (instance ^ source) ids)
            var instances = new List<(UnityYamlDocument doc, PrefabTemplate tpl, Cloner.Map map, GameObject root)>();
            foreach (var d in docs)
            {
                if (d.ClassId != 1001 || d.Stripped) continue;
                var src = ObjectRef.Parse(d.Root["m_SourcePrefab"]);
                var tpl = AssetLoader.LoadPrefabTemplate(src.Guid);
                if (tpl == null) { Log.Warn($"{AssetPath}: missing prefab {src.Guid}"); continue; }
                var map = new Cloner.Map();
                var root = Cloner.CloneTemplate(tpl.Root, map, asPrefab);
                foreach (var kv in tpl.Loader.Objects)
                    if (map.TryGetValue(kv.Value, out var clone))
                    {
                        Objects[(d.FileId ^ kv.Key) & FileIdMask] = clone;
                        if (!asPrefab) Editing.SceneSources.InInstance(clone, AssetPath, d.FileId, src.Guid, kv.Key);
                    }
                instances.Add((d, tpl, map, root));
            }
            // stripped docs: explicit mapping (same ids, but be safe)
            foreach (var d in docs)
            {
                if (!d.Stripped || Objects.ContainsKey(d.FileId)) continue;
                var corr = ObjectRef.Parse(d.Root?["m_CorrespondingSourceObject"]);
                var inst = ObjectRef.Parse(d.Root?["m_PrefabInstance"]);
                if (Objects.TryGetValue((inst.FileId ^ corr.FileId) & FileIdMask, out var o)) Objects[d.FileId] = o;
            }
            // 4. Components added to objects inside prefab instances: attach to their (stripped) GameObject
            foreach (var (d, obj) in toFill)
            {
                if (!(obj is Component c) || c.go != null) continue;
                var goRef = ObjectRef.Parse(d.Root["m_GameObject"]);
                if (Objects.TryGetValue(goRef.FileId, out var g) && g is GameObject go)
                {
                    if (c is Transform) continue;
                    go.AttachComponent(c);
                    if (!asPrefab) ObjectRegistry.Register(c);
                }
            }
            // 5. Fill fields
            foreach (var (d, obj) in toFill)
            {
                if (obj is Transform t) FillTransform(t, d.Root);
                else
                {
                    if (obj is Behaviour beh) beh.enabledFlag = d.Root.GetInt("m_Enabled", 1) != 0;
                    YamlValues.ApplyMapping(obj, d.Root, Resolve);
                }
                AssetLoader.AfterFill?.Invoke(obj);
            }
            // 6. Hierarchy (own transforms)
            foreach (var (d, obj) in toFill)
            {
                if (!(obj is Transform t) || t.go == null) continue;
                var father = ObjectRef.Parse(d.Root["m_Father"]);
                if (father.FileId != 0 && Objects.TryGetValue(father.FileId, out var p) && p is Transform pt) Link(t, pt);
            }
            // children order from m_Children lists
            foreach (var (d, obj) in toFill)
            {
                if (!(obj is Transform t)) continue;
                var ch = d.Root["m_Children"];
                if (ch == null || ch.Count == 0) continue;
                var ordered = new List<Transform>();
                for (int i = 0; i < ch.Count; i++)
                    if (Objects.TryGetValue(ObjectRef.Parse(ch[i]).FileId, out var c) && c is Transform ct && ct.parentRef == t) ordered.Add(ct);
                foreach (var x in t.children) if (!ordered.Contains(x)) ordered.Add(x);
                t.children.Clear(); t.children.AddRange(ordered);
            }
            // 7. Prefab instance placement, overrides, removed components
            foreach (var (d, tpl, map, root) in instances)
            {
                var mod = d.Root["m_Modification"];
                var parentRef = ObjectRef.Parse(mod?["m_TransformParent"]);
                if (parentRef.FileId != 0 && Objects.TryGetValue(parentRef.FileId, out var p) && p is Transform pt) Link(root.transformRef, pt);
                var mods = mod?["m_Modifications"];
                if (mods != null)
                    for (int i = 0; i < mods.Count; i++)
                    {
                        var m = mods[i];
                        var target = ObjectRef.Parse(m["target"]);
                        if (!tpl.Loader.Objects.TryGetValue(target.FileId, out var srcObj) || !map.TryGetValue(srcObj, out var clone)) continue;
                        PropertyPath.Apply(clone, m.GetString("propertyPath", ""), m["value"]?.Value, m["objectReference"], Resolve);
                    }
                var removed = mod?["m_RemovedComponents"];
                if (removed != null)
                    for (int i = 0; i < removed.Count; i++)
                    {
                        var r = ObjectRef.Parse(removed[i]);
                        if (tpl.Loader.Objects.TryGetValue(r.FileId, out var srcObj) && map.TryGetValue(srcObj, out var clone) && clone is Component rc)
                        { rc.go?.components.Remove(rc); rc.MarkDestroyedRaw(); }
                    }
                var removedGos = mod?["m_RemovedGameObjects"];
                if (removedGos != null)
                    for (int i = 0; i < removedGos.Count; i++)
                    {
                        var r = ObjectRef.Parse(removedGos[i]);
                        if (tpl.Loader.Objects.TryGetValue(r.FileId, out var srcObj) && map.TryGetValue(srcObj, out var clone) && clone is GameObject rg)
                        { var tt = rg.transformRef; tt.parentRef?.children.Remove(tt); tt.parentRef = null; }
                    }
                foreach (var o in map.Values) if (o is Transform tt) tt.MarkDirty();
            }
            // 8. Roots
            foreach (var o in Objects.Values)
                if (o is GameObject go && go.transformRef.parentRef == null && !go.destroyed && !Roots.Contains(go)) Roots.Add(go);
            var sceneRoots = File.Documents.Find(x => x.ClassId == 1660057539)?.Root?["m_Roots"];
            if (sceneRoots != null)
            {
                var order = new Dictionary<GameObject, int>();
                for (int i = 0; i < sceneRoots.Count; i++)
                {
                    var r = ObjectRef.Parse(sceneRoots[i]);
                    Object o = null;
                    if (Objects.TryGetValue(r.FileId, out o) || false) { }
                    var g = o as GameObject ?? (o as Component)?.gameObject;
                    if (g == null) { var inst = instances.Find(x => x.doc.FileId == r.FileId); g = inst.root; }
                    if (g != null && !order.ContainsKey(g)) order[g] = i;
                }
                Roots.Sort((a, b) => (order.TryGetValue(a, out var ia) ? ia : int.MaxValue).CompareTo(order.TryGetValue(b, out var ib) ? ib : int.MaxValue));
            }
            if (asPrefab) PrefabRoot = Roots.Count > 0 ? Roots[0] : null;
            foreach (var r in Roots) r.transformRef.MarkDirty();
        }

        static void Link(Transform child, Transform parent)
        {
            if (child.parentRef == parent) return;
            child.parentRef?.children.Remove(child);
            child.parentRef = parent;
            parent.children.Add(child);
        }

        void FillTransform(Transform t, YamlNode b)
        {
            t.localPos = YamlValues.Vec3(b["m_LocalPosition"]);
            var r = b["m_LocalRotation"];
            t.localRot = r != null ? new Quaternion(r.GetFloat("x", 0), r.GetFloat("y", 0), r.GetFloat("z", 0), r.GetFloat("w", 1)) : Quaternion.identity;
            var s = b["m_LocalScale"];
            t.localScl = s != null ? YamlValues.Vec3(s) : Vector3.one;
            if (t is RectTransform)
            {
                foreach (var k in new[] { "m_AnchorMin", "m_AnchorMax", "m_AnchoredPosition", "m_SizeDelta", "m_Pivot" })
                    if (b.TryGet(k, out var n)) YamlValues.SetMember(t, t.GetType(), k, n, Resolve);
            }
            t.MarkDirty();
        }

        Component CreateComponent(UnityYamlDocument d)
        {
            Type type;
            if (d.ClassId == 114)
            {
                var script = ObjectRef.Parse(d.Root["m_Script"]);
                type = ScriptTypes.Resolve(script.Guid);
                if (type == null) { Log.NotYet($"script {AssetLoader.Db?.GetPath(script.Guid) ?? script.Guid} (in {AssetPath})"); return null; }
            }
            else
            {
                type = BuiltinTypes.Get(d.ClassId, d.TypeName);
                if (type == null) { Log.NotYet($"component {d.TypeName} ({d.ClassId})"); return null; }
            }
            if (!typeof(Component).IsAssignableFrom(type)) { Log.Warn($"{type.Name} is not a component ({AssetPath})"); return null; }
            if (type.IsAbstract) { Log.NotYet("abstract component " + type.Name); return null; }
            if (type == typeof(Transform)) return new Transform();
            if (type == typeof(RectTransform)) return new RectTransform();
            var c = (Component)ComponentFactory.Create(type);
            return c;
        }
    }
}
