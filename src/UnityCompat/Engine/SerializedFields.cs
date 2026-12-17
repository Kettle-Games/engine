using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace Kettle.Compat
{
    /// <summary>Unity's serialization rules: which fields of a type are serialized (YAML loading, Instantiate, the inspector).</summary>
    public static class SerializedFields
    {
        static readonly Dictionary<Type, FieldInfo[]> cache = new Dictionary<Type, FieldInfo[]>();

        public static FieldInfo[] Of(Type t)
        {
            if (cache.TryGetValue(t, out var r)) return r;
            var list = new List<FieldInfo>();
            var chain = new List<Type>();
            for (var x = t; x != null && x != typeof(object) && x != typeof(MonoBehaviour) && x != typeof(ScriptableObject) && x != typeof(Behaviour) && x != typeof(Component) && x != typeof(UnityEngine.Object); x = x.BaseType)
                chain.Add(x);
            chain.Reverse();   // base class fields first, like Unity
            foreach (var x in chain)
                foreach (var f in x.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (IsSerialized(f)) list.Add(f);
            r = list.ToArray();
            cache[t] = r;
            return r;
        }

        public static bool IsSerialized(FieldInfo f)
        {
            if (f.IsStatic || f.IsInitOnly || f.IsLiteral || f.IsNotSerialized) return false;
            bool attr = f.IsDefined(typeof(SerializeField), false) || f.IsDefined(typeof(SerializeReference), false);
            if (!f.IsPublic && !attr) return false;
            if (f.Name.EndsWith(">k__BackingField") && !attr) return false;
            return IsSerializableType(f.FieldType, f.IsDefined(typeof(SerializeReference), false));
        }

        public static bool IsSerializableType(Type t, bool serializeReference = false, int depth = 0)
        {
            if (t.IsPrimitive || t.IsEnum || t == typeof(string)) return true;
            if (typeof(UnityEngine.Object).IsAssignableFrom(t)) return true;
            if (t.IsArray) return depth == 0 && t.GetArrayRank() == 1 && IsSerializableType(t.GetElementType(), serializeReference, depth + 1);
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>)) return depth == 0 && IsSerializableType(t.GetGenericArguments()[0], serializeReference, depth + 1);
            if (t.Namespace == "UnityEngine" && (t.IsValueType || t == typeof(AnimationCurve) || t == typeof(Gradient) || t == typeof(RectOffset))) return true;
            if (t.IsDefined(typeof(SerializableAttribute), false) && !t.IsAbstract && !typeof(Delegate).IsAssignableFrom(t)) return true;
            if (serializeReference && !t.IsValueType) return true;
            if (t.FullName != null && t.FullName.StartsWith("UnityEngine.Events.UnityEvent")) return true;
            return false;
        }

        public static void ClearCache() => cache.Clear();
    }

    /// <summary>Object.Instantiate: deep-copies a GameObject hierarchy (serialized fields, references inside the hierarchy remapped)
    /// or clones an asset-like object.</summary>
    public static class Cloner
    {
        public sealed class Map : Dictionary<UnityEngine.Object, UnityEngine.Object> { }

        public static UnityEngine.Object Instantiate(UnityEngine.Object original, Transform parent, bool worldSpace, Vector3? pos, Quaternion? rot)
        {
            if (!UnityEngine.Object.IsAlive(original)) throw new ArgumentException("The Object you want to instantiate is null.");
            GameObject srcGo = original as GameObject ?? (original as Component)?.gameObject;
            if (srcGo == null) return CloneAsset(original);

            var map = new Map();
            var cloneRoot = CloneHierarchy(srcGo, map);
            CopyComponents(srcGo, map);
            var t = cloneRoot.transformRef;
            // Placement: the root keeps the original's local values, then parent/pos/rot apply.
            if (parent != null)
            {
                if (pos.HasValue) { t.SetParent(parent, false); t.position = pos.Value; t.rotation = rot.Value; }
                else t.SetParent(parent, worldSpace);
            }
            else
            {
                SceneRegistry.AddRoot(cloneRoot, SceneRegistry.CreationScene);
                if (pos.HasValue) { t.localPos = pos.Value; t.localRot = rot.Value; t.MarkDirty(); }
            }
            if (cloneRoot.sceneData == null) SceneRegistry.AddRoot(cloneRoot, SceneRegistry.CreationScene);
            Lifecycle.ActivateHierarchy(cloneRoot);
            return original is Component c ? map[c] : cloneRoot;
        }

        /// <summary>Clones a prefab template for a prefab instance being loaded: no placement, no activation, names kept.</summary>
        public static GameObject CloneTemplate(GameObject template, Map map, bool asPrefabAsset)
        {
            var root = CloneHierarchy(template, map, asPrefabAsset, false);
            CopyComponents(template, map);
            return root;
        }

        static GameObject CloneHierarchy(GameObject src, Map map, bool asPrefabAsset = false, bool appendClone = true)
        {
            var st = src.transformRef;
            Transform nt = st is RectTransform ? new RectTransform() : new Transform();
            bool isRoot = map.Count == 0;
            var g = new GameObject(isRoot && appendClone ? src.name + "(Clone)" : src.name, nt, asPrefabAsset);
            g.activeSelfFlag = src.activeSelfFlag;
            g.layerValue = src.layerValue; g.tagValue = src.tagValue; g.isStatic = src.isStatic;
            g.sourceInfo = src.sourceInfo;
            nt.localPos = st.localPos; nt.localRot = st.localRot; nt.localScl = st.localScl;
            st.CopyEngineState(nt);
            map[src] = g; map[st] = nt;
            foreach (var ch in st.children)
            {
                var cg = CloneHierarchy(ch.go, map, asPrefabAsset, appendClone);
                cg.transformRef.parentRef = nt;
                nt.children.Add(cg.transformRef);
            }
            foreach (var c in src.components)
            {
                if (c is Transform || c.destroyed) continue;
                var nc = (Component)ComponentFactory.Create(c.GetType());
                if (!asPrefabAsset) ObjectRegistry.Register(nc);
                g.AttachComponent(nc);
                map[c] = nc;
            }
            nt.MarkDirty();
            return g;
        }

        static void CopyComponents(GameObject src, Map map)
        {
            foreach (var c in src.components)
            {
                if (c is Transform || c.destroyed) continue;
                var nc = (Component)map[c];
                if (c is Behaviour b) ((Behaviour)nc).enabledFlag = b.enabledFlag;
                c.CopyTo(nc, map);
                nc.OnAddedToGameObject();
            }
            foreach (var ch in src.transformRef.children) CopyComponents(ch.go, map);
        }

        static UnityEngine.Object CloneAsset(UnityEngine.Object original)
        {
            var copy = original.CloneAsset();
            copy.name = original.name + "(Clone)";
            ObjectRegistry.Register(copy);
            if (copy is ScriptableObject so) ScriptableObjectLifecycle.Created(so);
            return copy;
        }

        /// <summary>Copies serialized fields (scripts) — deep for serializable classes, arrays and lists; Object references remapped.</summary>
        public static void CopySerialized(object src, object dst, Map map)
        {
            foreach (var f in SerializedFields.Of(src.GetType()))
                f.SetValue(dst, CloneValue(f.GetValue(src), map, f.IsDefined(typeof(SerializeReference), false)));
        }

        /// <summary>Copies every instance field declared below Component (built-in components): arrays cloned, Object refs remapped.</summary>
        public static void CopyAllFields(object src, object dst, Map map, Type stopAt)
        {
            for (var t = src.GetType(); t != null && t != stopAt && t != typeof(Component) && t != typeof(Behaviour); t = t.BaseType)
                foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (f.IsInitOnly && !f.FieldType.IsValueType) continue;
                    if (typeof(Delegate).IsAssignableFrom(f.FieldType)) continue;
                    var v = f.GetValue(src);
                    if (v is UnityEngine.Object o && map.TryGetValue(o, out var m)) v = m;
                    else if (v is Array a) { var na = (Array)a.Clone(); RemapArray(na, map); v = na; }
                    f.SetValue(dst, v);
                }
        }
        static void RemapArray(Array a, Map map)
        {
            if (!typeof(UnityEngine.Object).IsAssignableFrom(a.GetType().GetElementType())) return;
            for (int i = 0; i < a.Length; i++) if (a.GetValue(i) is UnityEngine.Object o && map.TryGetValue(o, out var m)) a.SetValue(m, i);
        }

        public static object CloneValue(object v, Map map, bool byReference = false)
        {
            switch (v)
            {
                case null: return null;
                case string _: return v;
                case UnityEngine.Object o: return map != null && map.TryGetValue(o, out var m) ? m : o;
            }
            var t = v.GetType();
            if (t.IsPrimitive || t.IsEnum) return v;
            if (v is Array arr)
            {
                var na = Array.CreateInstance(t.GetElementType(), arr.Length);
                for (int i = 0; i < arr.Length; i++) na.SetValue(CloneValue(arr.GetValue(i), map), i);
                return na;
            }
            if (v is IList list && t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>))
            {
                var nl = (IList)Activator.CreateInstance(t, list.Count);
                foreach (var x in list) nl.Add(CloneValue(x, map));
                return nl;
            }
            if (t.Namespace == "UnityEngine" && t.IsValueType) return v;
            if (v is AnimationCurve curve) return new AnimationCurve(curve.keys) { preWrapMode = curve.preWrapMode, postWrapMode = curve.postWrapMode };
            if (v is Gradient g) { var ng = new Gradient(); ng.SetKeys(g.colorKeys, g.alphaKeys); ng.mode = g.mode; return ng; }
            if (t.IsDefined(typeof(SerializableAttribute), false) || byReference)
            {
                if (t.IsValueType && SerializedFields.Of(t).Length == 0) return v;
                object n;
                try { n = Activator.CreateInstance(t, nonPublic: true); }
                catch { n = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(t); }
                foreach (var f in SerializedFields.Of(t)) f.SetValue(n, CloneValue(f.GetValue(v), map));
                return n;
            }
            return v;
        }
    }
}
