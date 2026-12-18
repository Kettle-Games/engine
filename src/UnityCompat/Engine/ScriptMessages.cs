using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace Kettle.Compat
{
    /// <summary>Which Unity messages a script type implements (found once per type by reflection) and its execution order.</summary>
    public sealed class ScriptMessages
    {
        public MethodInfo Awake, OnEnable, Start, Update, FixedUpdate, LateUpdate, OnDisable, OnDestroy, OnApplicationQuit, OnApplicationFocus, OnApplicationPause, OnValidate, OnGUI, OnTransformParentChanged, OnTransformChildrenChanged, OnAudioFilterRead, OnRectTransformDimensionsChange, OnDrawGizmos, OnDrawGizmosSelected, Reset, OnBeforeTransformParentChanged, OnCanvasGroupChanged;
        public int ExecutionOrder;
        public bool StartIsCoroutine;

        static readonly Dictionary<Type, ScriptMessages> cache = new Dictionary<Type, ScriptMessages>();
        /// <summary>Extra execution orders (from script .meta files), by type full name.</summary>
        public static readonly Dictionary<string, int> MetaExecutionOrder = new Dictionary<string, int>();

        public static ScriptMessages For(Type t)
        {
            if (cache.TryGetValue(t, out var m)) return m;
            m = new ScriptMessages();
            foreach (var f in typeof(ScriptMessages).GetFields())
            {
                if (f.FieldType != typeof(MethodInfo)) continue;
                f.SetValue(m, Find(t, f.Name));
            }
            m.StartIsCoroutine = m.Start != null && m.Start.ReturnType == typeof(System.Collections.IEnumerator);
            var order = t.GetCustomAttribute<DefaultExecutionOrder>(true);
            if (order != null) m.ExecutionOrder = order.order;
            if (MetaExecutionOrder.TryGetValue(t.FullName, out int mo)) m.ExecutionOrder = mo;
            cache[t] = m;
            return m;
        }

        static readonly Dictionary<Type, ScriptMessages> soCache = new Dictionary<Type, ScriptMessages>();
        public static ScriptMessages ForScriptable(Type t)
        {
            if (soCache.TryGetValue(t, out var m)) return m;
            m = new ScriptMessages();
            foreach (var name in new[] { "Awake", "OnEnable", "OnDisable", "OnDestroy", "OnValidate" })
            {
                MethodInfo found = null;
                for (var x = t; x != null && x != typeof(ScriptableObject) && found == null; x = x.BaseType)
                    foreach (var mi in x.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                        if (mi.Name == name && mi.GetParameters().Length == 0 && !mi.IsAbstract) { found = mi; break; }
                typeof(ScriptMessages).GetField(name).SetValue(m, found);
            }
            soCache[t] = m;
            return m;
        }

        public static void ClearCache() { cache.Clear(); soCache.Clear(); }

        static MethodInfo Find(Type t, string name)
        {
            for (var x = t; x != null && x != typeof(MonoBehaviour) && x != typeof(Behaviour); x = x.BaseType)
            {
                foreach (var mi in x.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (mi.Name != name || mi.IsAbstract || mi.ContainsGenericParameters) continue;
                    int pc = mi.GetParameters().Length;
                    if (name == "OnAudioFilterRead" ? pc == 2 : name == "OnApplicationFocus" || name == "OnApplicationPause" ? pc == 1 : pc == 0)
                        return mi;
                }
            }
            return null;
        }
    }
}
