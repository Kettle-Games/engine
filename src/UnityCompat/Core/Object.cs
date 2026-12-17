using System;
using System.Collections.Generic;
using Kettle.Compat;

namespace UnityEngine
{
    [Flags]
    public enum HideFlags { None = 0, HideInHierarchy = 1, HideInInspector = 2, DontSaveInEditor = 4, NotEditable = 8, DontSaveInBuild = 16, DontUnloadUnusedAsset = 32, DontSave = 52, HideAndDontSave = 61 }
    public enum FindObjectsSortMode { None, InstanceID }
    public enum FindObjectsInactive { Exclude, Include }

    /// <summary>Base of everything Unity-like. Destroyed objects compare equal to null (Unity's "fake null").</summary>
    public class Object
    {
        static int nextInstanceId = 1;
        internal int instanceId;
        internal bool destroyed;
        internal bool destroyQueued;
        string objectName;
        public HideFlags hideFlags { get; set; }

        public Object() { instanceId = nextInstanceId++; }

        public virtual string name
        {
            get => objectName ?? "";
            set => objectName = value;
        }

        public int GetInstanceID() => instanceId;
        public override int GetHashCode() => instanceId;
        public override bool Equals(object other) => other is Object o ? this == o : other == null && !IsAlive(this);
        public override string ToString() => IsAlive(this) ? $"{name} ({GetType().FullName})" : "null";

        internal static bool IsAlive(Object o) => (object)o != null && !o.destroyed;

        public static bool operator ==(Object a, Object b)
        {
            bool aNull = (object)a == null || a.destroyed, bNull = (object)b == null || b.destroyed;
            if (aNull || bNull) return aNull && bNull;
            return ReferenceEquals(a, b);
        }
        public static bool operator !=(Object a, Object b) => !(a == b);
        public static implicit operator bool(Object o) => (object)o != null && !o.destroyed;

        // ---- destruction ----
        public static void Destroy(Object obj) => Destroy(obj, 0f);
        public static void Destroy(Object obj, float t)
        {
            if (!IsAlive(obj)) return;
            if (t > 0) { PlayerLoop.DestroyLater(obj, t); return; }
            if (obj.destroyQueued) return;
            obj.destroyQueued = true;
            PlayerLoop.QueueDestroy(obj);
        }
        public static void DestroyImmediate(Object obj) => DestroyImmediate(obj, false);
        public static void DestroyImmediate(Object obj, bool allowDestroyingAssets)
        {
            if (!IsAlive(obj)) return;
            obj.DestroyNow();
        }
        public static void DontDestroyOnLoad(Object target)
        {
            var go = target as GameObject ?? (target as Component)?.gameObject;
            if (go != null) SceneRegistry.MoveToDontDestroy(go.transform.root.gameObject);
        }

        /// <summary>Instantiate of a non-GameObject (Material, Mesh, ScriptableObject...): a copy with serialized state.</summary>
        internal virtual Object CloneAsset()
        {
            var copy = (Object)MemberwiseClone();
            copy.instanceId = nextInstanceId++;
            copy.destroyed = false; copy.destroyQueued = false;
            if (this is ScriptableObject) Cloner.CopySerialized(this, copy, null);
            return copy;
        }

        /// <summary>Actually destroys (called from the destroy queue or DestroyImmediate).</summary>
        internal virtual void DestroyNow()
        {
            destroyed = true;
            ObjectRegistry.Unregister(this);
        }

        // ---- instantiation ----
        public static T Instantiate<T>(T original) where T : Object => (T)Cloner.Instantiate(original, null, false, null, null);
        public static T Instantiate<T>(T original, Transform parent) where T : Object => (T)Cloner.Instantiate(original, parent, false, null, null);
        public static T Instantiate<T>(T original, Transform parent, bool worldPositionStays) where T : Object => (T)Cloner.Instantiate(original, parent, worldPositionStays, null, null);
        public static T Instantiate<T>(T original, Vector3 position, Quaternion rotation) where T : Object => (T)Cloner.Instantiate(original, null, false, position, rotation);
        public static T Instantiate<T>(T original, Vector3 position, Quaternion rotation, Transform parent) where T : Object => (T)Cloner.Instantiate(original, parent, false, position, rotation);
        public static Object Instantiate(Object original) => Cloner.Instantiate(original, null, false, null, null);
        public static Object Instantiate(Object original, Transform parent) => Cloner.Instantiate(original, parent, false, null, null);
        public static Object Instantiate(Object original, Transform parent, bool instantiateInWorldSpace) => Cloner.Instantiate(original, parent, instantiateInWorldSpace, null, null);
        public static Object Instantiate(Object original, Vector3 position, Quaternion rotation) => Cloner.Instantiate(original, null, false, position, rotation);
        public static Object Instantiate(Object original, Vector3 position, Quaternion rotation, Transform parent) => Cloner.Instantiate(original, parent, false, position, rotation);

        // ---- finding ----
        public static T FindFirstObjectByType<T>() where T : Object => (T)ObjectRegistry.FindFirst(typeof(T), false);
        public static T FindFirstObjectByType<T>(FindObjectsInactive inactive) where T : Object => (T)ObjectRegistry.FindFirst(typeof(T), inactive == FindObjectsInactive.Include);
        public static T FindAnyObjectByType<T>() where T : Object => (T)ObjectRegistry.FindFirst(typeof(T), false);
        public static T FindAnyObjectByType<T>(FindObjectsInactive inactive) where T : Object => (T)ObjectRegistry.FindFirst(typeof(T), inactive == FindObjectsInactive.Include);
        public static Object FindFirstObjectByType(Type type) => ObjectRegistry.FindFirst(type, false);
        public static Object FindAnyObjectByType(Type type) => ObjectRegistry.FindFirst(type, false);
        public static Object FindFirstObjectByType(Type type, FindObjectsInactive inactive) => ObjectRegistry.FindFirst(type, inactive == FindObjectsInactive.Include);
        public static Object FindAnyObjectByType(Type type, FindObjectsInactive inactive) => ObjectRegistry.FindFirst(type, inactive == FindObjectsInactive.Include);
        public static T[] FindObjectsByType<T>(FindObjectsSortMode sortMode) where T : Object => ObjectRegistry.FindAll<T>(false, sortMode);
        public static T[] FindObjectsByType<T>(FindObjectsInactive inactive, FindObjectsSortMode sortMode) where T : Object => ObjectRegistry.FindAll<T>(inactive == FindObjectsInactive.Include, sortMode);
        public static Object[] FindObjectsByType(Type type, FindObjectsSortMode sortMode) => ObjectRegistry.FindAll(type, false, sortMode);
        public static Object[] FindObjectsByType(Type type, FindObjectsInactive inactive, FindObjectsSortMode sortMode) => ObjectRegistry.FindAll(type, inactive == FindObjectsInactive.Include, sortMode);
        [Obsolete] public static T FindObjectOfType<T>() where T : Object => FindFirstObjectByType<T>();
        [Obsolete] public static T FindObjectOfType<T>(bool includeInactive) where T : Object => (T)ObjectRegistry.FindFirst(typeof(T), includeInactive);
        [Obsolete] public static T[] FindObjectsOfType<T>() where T : Object => ObjectRegistry.FindAll<T>(false, FindObjectsSortMode.None);
        [Obsolete] public static T[] FindObjectsOfType<T>(bool includeInactive) where T : Object => ObjectRegistry.FindAll<T>(includeInactive, FindObjectsSortMode.None);
        [Obsolete] public static Object FindObjectOfType(Type t) => ObjectRegistry.FindFirst(t, false);
        [Obsolete] public static Object[] FindObjectsOfType(Type t) => ObjectRegistry.FindAll(t, false, FindObjectsSortMode.None);
    }
}
