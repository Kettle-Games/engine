using System;
using System.Collections.Generic;
using Kettle.Compat;

namespace UnityEngine
{
    public class Component : Object
    {
        internal GameObject go;
        public GameObject gameObject => go;
        public Transform transform => go?.transform;
        public string tag { get => go.tag; set => go.tag = value; }
        public override string name { get => go != null ? go.name : base.name; set { if (go != null) go.name = value; else base.name = value; } }
        public bool CompareTag(string t) => go.CompareTag(t);

        public T GetComponent<T>() => go.GetComponent<T>();
        public Component GetComponent(Type type) => go.GetComponent(type);
        public Component GetComponent(string type) => go.GetComponent(type);
        public bool TryGetComponent<T>(out T component) => go.TryGetComponent(out component);
        public bool TryGetComponent(Type type, out Component component) => go.TryGetComponent(type, out component);
        public T GetComponentInChildren<T>() => go.GetComponentInChildren<T>();
        public T GetComponentInChildren<T>(bool includeInactive) => go.GetComponentInChildren<T>(includeInactive);
        public Component GetComponentInChildren(Type t) => go.GetComponentInChildren(t);
        public Component GetComponentInChildren(Type t, bool includeInactive) => go.GetComponentInChildren(t, includeInactive);
        public T GetComponentInParent<T>() => go.GetComponentInParent<T>();
        public T GetComponentInParent<T>(bool includeInactive) => go.GetComponentInParent<T>(includeInactive);
        public Component GetComponentInParent(Type t) => go.GetComponentInParent(t);
        public T[] GetComponents<T>() => go.GetComponents<T>();
        public void GetComponents<T>(List<T> results) => go.GetComponents(results);
        public Component[] GetComponents(Type t) => go.GetComponents(t);
        public T[] GetComponentsInChildren<T>() => go.GetComponentsInChildren<T>();
        public T[] GetComponentsInChildren<T>(bool includeInactive) => go.GetComponentsInChildren<T>(includeInactive);
        public void GetComponentsInChildren<T>(List<T> results) => go.GetComponentsInChildren(false, results);
        public void GetComponentsInChildren<T>(bool includeInactive, List<T> results) => go.GetComponentsInChildren(includeInactive, results);
        public T[] GetComponentsInParent<T>() => go.GetComponentsInParent<T>();
        public T[] GetComponentsInParent<T>(bool includeInactive) => go.GetComponentsInParent<T>(includeInactive);
        public void SendMessage(string methodName) => go.SendMessage(methodName);
        public void SendMessage(string methodName, object value) => go.SendMessage(methodName, value);
        public void SendMessage(string methodName, SendMessageOptions options) => go.SendMessage(methodName, null, options);
        public void SendMessage(string methodName, object value, SendMessageOptions options) => go.SendMessage(methodName, value, options);
        public void BroadcastMessage(string methodName) => go.BroadcastMessage(methodName);

        internal virtual void OnAddedToGameObject() { }

        // ---- engine hooks (for built-in components: renderers, colliders, audio, ...) ----
        /// <summary>True while the component is enabled on an active GameObject (and its OnEngineEnable ran).</summary>
        internal bool live;
        /// <summary>The component's own enabled flag (Renderer/Collider override; MonoBehaviours use Behaviour.enabled).</summary>
        internal virtual bool EngineEnabled => true;
        internal virtual void OnEngineEnable() { }
        internal virtual void OnEngineDisable() { }
        internal virtual void OnEngineDestroy() { }
        /// <summary>Instantiate support: copy this component's state into a fresh instance of the same type.
        /// Scripts copy their serialized fields; built-in components copy all their fields (override for anything special).</summary>
        internal virtual void CopyTo(Component target, Cloner.Map map)
        {
            if (this is MonoBehaviour) Cloner.CopySerialized(this, target, map);
            else Cloner.CopyAllFields(this, target, map, typeof(Component));
        }
        internal void MarkDestroyedRaw() { destroyed = true; ObjectRegistry.Unregister(this); }

        internal override void DestroyNow()
        {
            if (destroyed) return;
            if (this is Transform) { go?.DestroyNow(); return; }
            Lifecycle.DestroyComponent(this);
            base.DestroyNow();
        }
    }

    public enum SendMessageOptions { RequireReceiver, DontRequireReceiver }

    public class Behaviour : Component
    {
        internal bool enabledFlag = true;
        internal override bool EngineEnabled => enabledFlag;
        public bool enabled
        {
            get => enabledFlag;
            set
            {
                if (enabledFlag == value) return;
                enabledFlag = value;
                Lifecycle.EnabledChanged(this);
            }
        }
        public bool isActiveAndEnabled => enabledFlag && go != null && go.activeInHierarchy && (!(this is MonoBehaviour mb) || mb.awoken);
    }
}
