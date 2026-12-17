using System;
using System.Collections.Generic;
using System.Reflection;
using Kettle.Compat;
using UnityEngine.SceneManagement;

namespace UnityEngine
{
    public enum PrimitiveType { Sphere, Capsule, Cylinder, Cube, Plane, Quad }

    public sealed class GameObject : Object
    {
        internal readonly List<Component> components = new List<Component>(4);
        internal Transform transformRef;
        internal bool activeSelfFlag = true;
        internal bool activeInHierarchyCached;
        internal int layerValue;
        internal string tagValue = "Untagged";
        internal SceneRegistry.SceneData sceneData;
        /// <summary>Where it came from (scene/prefab file and fileID) for the editor's Save.</summary>
        public object sourceInfo;
        /// <summary>True for objects that live in a prefab asset (templates, never in a scene, never updated).</summary>
        internal bool isPrefabAsset;

        public GameObject() : this("New Game Object") { }
        public GameObject(string name) : this(name, (Type[])null) { }
        public GameObject(string name, params Type[] components)
        {
            this.name = name;
            ObjectRegistry.Register(this);
            transformRef = new Transform();
            AttachComponent(transformRef);
            SceneRegistry.AddRoot(this, SceneRegistry.CreationScene);
            activeInHierarchyCached = true;
            if (components != null) foreach (var t in components) AddComponent(t);
        }

        /// <summary>Engine-internal constructor (scene/prefab loading, cloning): optionally with a RectTransform, not in any scene yet, inactive until placed.</summary>
        internal GameObject(string name, Transform transform, bool asPrefabAsset)
        {
            this.name = name;
            isPrefabAsset = asPrefabAsset;
            if (!asPrefabAsset) ObjectRegistry.Register(this);
            transformRef = transform;
            AttachComponent(transformRef);
            activeInHierarchyCached = false;
        }

        public Transform transform => transformRef;
        public GameObject gameObject => this;
        public bool activeSelf => activeSelfFlag;
        public bool activeInHierarchy => activeInHierarchyCached;
        [Obsolete] public bool active { get => activeInHierarchyCached; set => SetActive(value); }
        public int layer { get => layerValue; set => layerValue = value; }
        public string tag { get => tagValue; set => tagValue = value ?? "Untagged"; }
        public bool isStatic { get; set; }
        public Scene scene => sceneData != null ? new Scene(sceneData) : default;
        public ulong sceneCullingMask => ulong.MaxValue;
        public bool CompareTag(string t) => tagValue == t;

        public void SetActive(bool value)
        {
            if (activeSelfFlag == value) return;
            activeSelfFlag = value;
            Lifecycle.RefreshActive(this);
        }

        internal void AttachComponent(Component c)
        {
            c.go = this;
            components.Add(c);
        }

        // ---- AddComponent ----
        public T AddComponent<T>() where T : Component => (T)AddComponent(typeof(T));
        public Component AddComponent(Type type)
        {
            if (type == typeof(Transform)) return transformRef;
            if (type.IsAbstract) { Debug.LogError($"Cannot add abstract component {type.Name}"); return null; }
            foreach (RequireComponent req in type.GetCustomAttributes(typeof(RequireComponent), true))
            {
                foreach (var rt in new[] { req.m_Type0, req.m_Type1, req.m_Type2 })
                    if (rt != null && GetComponent(rt) == null && !rt.IsAbstract && rt != typeof(Transform))
                    {
                        if (rt == typeof(RectTransform)) { ReplaceTransformWithRect(); continue; }
                        AddComponent(rt);
                    }
            }
            if (type == typeof(RectTransform)) return ReplaceTransformWithRect();
            var c = (Component)ComponentFactory.Create(type);
            ObjectRegistry.Register(c);
            AttachComponent(c);
            c.OnAddedToGameObject();
            Lifecycle.ComponentAdded(c);
            return c;
        }

        internal RectTransform ReplaceTransformWithRect()
        {
            if (transformRef is RectTransform rt) return rt;
            var old = transformRef;
            rt = new RectTransform();
            old.CopyInto(rt);
            components[components.IndexOf(old)] = rt;
            rt.go = this;
            transformRef = rt;
            old.destroyed = true;
            return rt;
        }

        // ---- GetComponent family ----
        public T GetComponent<T>()
        {
            var list = components;
            for (int i = 0; i < list.Count; i++) if (list[i] is T t && !list[i].destroyed) return t;
            return default;
        }
        public Component GetComponent(Type type)
        {
            var list = components;
            for (int i = 0; i < list.Count; i++) if (type.IsInstanceOfType(list[i]) && !list[i].destroyed) return list[i];
            return null;
        }
        public Component GetComponent(string typeName)
        {
            foreach (var c in components) if (c.GetType().Name == typeName && !c.destroyed) return c;
            return null;
        }
        public bool TryGetComponent<T>(out T component) { component = GetComponent<T>(); return component != null && (!(component is Object o) || o); }
        public bool TryGetComponent(Type type, out Component component) { component = GetComponent(type); return component != null; }

        public T[] GetComponents<T>() { var l = new List<T>(); GetComponents(l); return l.ToArray(); }
        public void GetComponents<T>(List<T> results)
        {
            results.Clear();
            foreach (var c in components) if (c is T t && !c.destroyed) results.Add(t);
        }
        public Component[] GetComponents(Type type) { var l = new List<Component>(); foreach (var c in components) if (type.IsInstanceOfType(c) && !c.destroyed) l.Add(c); return l.ToArray(); }
        public void GetComponents(Type type, List<Component> results) { results.Clear(); foreach (var c in components) if (type.IsInstanceOfType(c) && !c.destroyed) results.Add(c); }

        public T GetComponentInChildren<T>() => GetComponentInChildren<T>(false);
        public T GetComponentInChildren<T>(bool includeInactive)
        {
            if (!includeInactive && !activeInHierarchyCached) return default;
            var mine = GetComponent<T>();
            if (mine != null) return mine;
            var tr = transformRef;
            for (int i = 0; i < tr.children.Count; i++)
            {
                var r = tr.children[i].go.GetComponentInChildren<T>(includeInactive);
                if (r != null) return r;
            }
            return default;
        }
        public Component GetComponentInChildren(Type type) => GetComponentInChildren(type, false);
        public Component GetComponentInChildren(Type type, bool includeInactive)
        {
            if (!includeInactive && !activeInHierarchyCached) return null;
            var mine = GetComponent(type);
            if (mine != null) return mine;
            foreach (var ch in transformRef.children) { var r = ch.go.GetComponentInChildren(type, includeInactive); if (r != null) return r; }
            return null;
        }
        public T GetComponentInParent<T>() => GetComponentInParent<T>(false);
        public T GetComponentInParent<T>(bool includeInactive)
        {
            for (var t = transformRef; t != null; t = t.parentRef)
            {
                if (!includeInactive && !t.go.activeInHierarchyCached) continue;
                var c = t.go.GetComponent<T>();
                if (c != null) return c;
            }
            return default;
        }
        public Component GetComponentInParent(Type type) => GetComponentInParent(type, false);
        public Component GetComponentInParent(Type type, bool includeInactive)
        {
            for (var t = transformRef; t != null; t = t.parentRef)
            {
                if (!includeInactive && !t.go.activeInHierarchyCached) continue;
                var c = t.go.GetComponent(type);
                if (c != null) return c;
            }
            return null;
        }
        public T[] GetComponentsInChildren<T>() => GetComponentsInChildren<T>(false);
        public T[] GetComponentsInChildren<T>(bool includeInactive) { var l = new List<T>(); GetComponentsInChildren(includeInactive, l); return l.ToArray(); }
        public void GetComponentsInChildren<T>(List<T> results) => GetComponentsInChildren(false, results);
        public void GetComponentsInChildren<T>(bool includeInactive, List<T> results) { results.Clear(); CollectChildren(includeInactive, results); }
        void CollectChildren<T>(bool includeInactive, List<T> results)
        {
            if (!includeInactive && !activeInHierarchyCached) return;
            foreach (var c in components) if (c is T t && !c.destroyed) results.Add(t);
            var ch = transformRef.children;
            for (int i = 0; i < ch.Count; i++) ch[i].go.CollectChildren(includeInactive, results);
        }
        public Component[] GetComponentsInChildren(Type type, bool includeInactive = false)
        {
            var l = new List<Component>(); CollectChildren(includeInactive, l);
            l.RemoveAll(c => !type.IsInstanceOfType(c));
            return l.ToArray();
        }
        public T[] GetComponentsInParent<T>() => GetComponentsInParent<T>(false);
        public T[] GetComponentsInParent<T>(bool includeInactive)
        {
            var l = new List<T>();
            for (var t = transformRef; t != null; t = t.parentRef)
            {
                if (!includeInactive && !t.go.activeInHierarchyCached) continue;
                foreach (var c in t.go.components) if (c is T x && !c.destroyed) l.Add(x);
            }
            return l.ToArray();
        }
        public void GetComponentsInParent<T>(bool includeInactive, List<T> results) { results.Clear(); results.AddRange(GetComponentsInParent<T>(includeInactive)); }

        // ---- messages ----
        public void SendMessage(string methodName) => SendMessage(methodName, null, SendMessageOptions.RequireReceiver);
        public void SendMessage(string methodName, object value) => SendMessage(methodName, value, SendMessageOptions.RequireReceiver);
        public void SendMessage(string methodName, object value, SendMessageOptions options)
        {
            foreach (var c in components.ToArray())
            {
                if (!(c is MonoBehaviour)) continue;
                var m = c.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (m == null) continue;
                m.Invoke(c, m.GetParameters().Length == 0 ? null : new[] { value });
            }
        }
        public void BroadcastMessage(string methodName) { SendMessage(methodName, null, SendMessageOptions.DontRequireReceiver); foreach (var ch in transformRef.children.ToArray()) ch.go.BroadcastMessage(methodName); }

        // ---- statics ----
        public static GameObject Find(string name)
        {
            foreach (var go in ObjectRegistry.AllGameObjects())
                if (go.activeInHierarchyCached && go.name == name) return go;
            // Unity also accepts paths "a/b/c"
            if (name.Contains('/'))
                foreach (var go in ObjectRegistry.AllGameObjects())
                    if (go.activeInHierarchyCached && go.transform.parentRef == null) { var t = go.transform.Find(name.Substring(name.IndexOf('/') + 1)); if (t != null && go.name == name.Substring(0, name.IndexOf('/'))) return t.go; }
            return null;
        }
        public static GameObject FindWithTag(string tag) => FindGameObjectWithTag(tag);
        public static GameObject FindGameObjectWithTag(string tag)
        {
            foreach (var go in ObjectRegistry.AllGameObjects()) if (go.activeInHierarchyCached && go.tagValue == tag) return go;
            return null;
        }
        public static GameObject[] FindGameObjectsWithTag(string tag)
        {
            var l = new List<GameObject>();
            foreach (var go in ObjectRegistry.AllGameObjects()) if (go.activeInHierarchyCached && go.tagValue == tag) l.Add(go);
            return l.ToArray();
        }
        public static GameObject CreatePrimitive(PrimitiveType type) => Primitives.Create(type);

        internal override void DestroyNow()
        {
            if (destroyed) return;
            Lifecycle.DestroyGameObject(this);
        }
        internal void MarkDestroyed() => base.DestroyNow();
    }
}
