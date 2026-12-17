using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Kettle.Compat
{
    /// <summary>All live objects, for FindObjectsByType and the editor. Creation order is kept.</summary>
    public static class ObjectRegistry
    {
        static readonly List<GameObject> gameObjects = new List<GameObject>(4096);
        static readonly List<ScriptableObject> scriptables = new List<ScriptableObject>(256);
        static readonly List<Object> others = new List<Object>(1024);
        static int removedSinceCompact;

        public static void Register(Object o)
        {
            switch (o)
            {
                case GameObject go: gameObjects.Add(go); break;
                case Component _: break;   // reached through their GameObject
                case ScriptableObject so: scriptables.Add(so); break;
                default: others.Add(o); break;
            }
        }
        public static void Unregister(Object o)
        {
            if (o is GameObject || o is ScriptableObject) { removedSinceCompact++; if (removedSinceCompact > 256) Compact(); }
        }
        static void Compact()
        {
            gameObjects.RemoveAll(g => g.destroyed);
            scriptables.RemoveAll(s => s.destroyed);
            others.RemoveAll(s => s.destroyed);
            removedSinceCompact = 0;
        }

        /// <summary>Live GameObjects in scenes (not prefab assets), in creation order. Safe against changes while iterating (snapshot of count).</summary>
        public static IEnumerable<GameObject> AllGameObjects()
        {
            int n = gameObjects.Count;
            for (int i = 0; i < n && i < gameObjects.Count; i++)
            {
                var g = gameObjects[i];
                if (!g.destroyed && g.sceneData != null) yield return g;
            }
        }
        public static IReadOnlyList<ScriptableObject> ScriptableObjects => scriptables;

        public static Object FindFirst(Type type, bool includeInactive)
        {
            if (typeof(ScriptableObject).IsAssignableFrom(type))
            {
                foreach (var s in scriptables) if (!s.destroyed && type.IsInstanceOfType(s)) return s;
                return null;
            }
            foreach (var go in AllGameObjects())
            {
                if (!includeInactive && !go.activeInHierarchyCached) continue;
                if (type == typeof(GameObject)) return go;
                var c = go.GetComponent(type);
                if (c != null) return c;
            }
            return null;
        }

        public static T[] FindAll<T>(bool includeInactive, FindObjectsSortMode sort) where T : Object
        {
            var list = new List<T>();
            var type = typeof(T);
            if (typeof(ScriptableObject).IsAssignableFrom(type) || type == typeof(Object))
                foreach (var s in scriptables) if (!s.destroyed && s is T t) list.Add(t);
            foreach (var go in AllGameObjects())
            {
                if (!includeInactive && !go.activeInHierarchyCached) continue;
                if (go is T g) { list.Add(g); continue; }
                var comps = go.components;
                for (int i = 0; i < comps.Count; i++) if (comps[i] is T c && !comps[i].destroyed) list.Add(c);
            }
            if (sort == FindObjectsSortMode.InstanceID) list.Sort((a, b) => a.GetInstanceID().CompareTo(b.GetInstanceID()));
            return list.ToArray();
        }

        public static Object[] FindAll(Type type, bool includeInactive, FindObjectsSortMode sort)
        {
            var list = new List<Object>();
            foreach (var s in scriptables) if (!s.destroyed && type.IsInstanceOfType(s)) list.Add(s);
            foreach (var go in AllGameObjects())
            {
                if (!includeInactive && !go.activeInHierarchyCached) continue;
                if (type.IsInstanceOfType(go)) { list.Add(go); continue; }
                foreach (var c in go.components) if (type.IsInstanceOfType(c) && !c.destroyed) list.Add(c);
            }
            if (sort == FindObjectsSortMode.InstanceID) list.Sort((a, b) => a.GetInstanceID().CompareTo(b.GetInstanceID()));
            return list.ToArray();
        }
    }

    /// <summary>Creates components and ScriptableObjects (runs field initializers and constructors, like Unity).</summary>
    public static class ComponentFactory
    {
        public static object Create(Type type) => Activator.CreateInstance(type, nonPublic: true);
    }

    public static class TypeCache
    {
        static Dictionary<string, Type> byName;
        public static System.Collections.Generic.List<System.Reflection.Assembly> GameAssemblies = new System.Collections.Generic.List<System.Reflection.Assembly>();
        public static Type FindType(string name)
        {
            if (byName == null)
            {
                byName = new Dictionary<string, Type>();
                foreach (var asm in GameAssemblies)
                    foreach (var t in asm.GetTypes()) { byName[t.Name] = t; if (t.FullName != null) byName[t.FullName] = t; }
                foreach (var t in typeof(Object).Assembly.GetTypes()) { byName.TryAdd(t.Name, t); if (t.FullName != null) byName.TryAdd(t.FullName, t); }
            }
            return byName.TryGetValue(name, out var r) ? r : null;
        }
        public static void Reset() => byName = null;
    }
}
