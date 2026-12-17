using System;
using System.Collections.Generic;
using UnityEngine;

namespace Kettle.Compat
{
    /// <summary>Awake / OnEnable / OnDisable / OnDestroy, active-state propagation, and engine-component enable hooks.</summary>
    public static class Lifecycle
    {
        static readonly List<Component> scratch = new List<Component>(256);
        static int batchDepth;

        /// <summary>Invoke a no-arg message, logging (not throwing) exceptions — like Unity.</summary>
        public static void Call(MonoBehaviour mb, System.Reflection.MethodInfo m)
        {
            if (m == null) return;
            try { m.Invoke(mb, null); }
            catch (System.Reflection.TargetInvocationException e) { Log.Exception(e.InnerException ?? e, $"{mb.GetType().Name}.{m.Name} on '{SafeName(mb)}'"); }
            catch (Exception e) { Log.Exception(e, $"{mb.GetType().Name}.{m.Name}"); }
        }
        static string SafeName(Component c) { try { return c.go?.name; } catch { return "?"; } }

        static bool ComputeActive(GameObject go)
        {
            if (go.isPrefabAsset || go.sceneData == null || !go.activeSelfFlag) return false;
            var p = go.transformRef.parentRef;
            return p == null || p.go.activeInHierarchyCached;
        }

        /// <summary>Re-evaluates activeInHierarchy for go's subtree and fires the messages for what changed.</summary>
        public static void RefreshActive(GameObject go)
        {
            var list = new List<Component>();
            Collect(go, list);
            SyncAll(list);
        }
        static void Collect(GameObject go, List<Component> changed)
        {
            bool now = ComputeActive(go);
            if (now != go.activeInHierarchyCached)
            {
                go.activeInHierarchyCached = now;
                changed.AddRange(go.components);
            }
            var ch = go.transformRef.children;
            for (int i = 0; i < ch.Count; i++) Collect(ch[i].go, changed);
        }

        /// <summary>Activates freshly loaded/instantiated hierarchies: Awake+OnEnable in execution order.</summary>
        public static void ActivateHierarchy(GameObject root) => ActivateHierarchies(new[] { root });
        public static void ActivateHierarchies(IList<GameObject> roots)
        {
            var list = new List<Component>();
            foreach (var r in roots) Collect(r, list);
            SyncAll(list);
        }

        static void SyncAll(List<Component> list)
        {
            if (list.Count == 0) return;
            // Stable sort by script execution order (engine components first, order 0 bucket keeps hierarchy order).
            var keyed = new List<(int order, int idx, Component c)>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                int order = list[i] is MonoBehaviour mb ? ScriptMessages.For(mb.GetType()).ExecutionOrder : int.MinValue;
                keyed.Add((order, i, list[i]));
            }
            keyed.Sort((a, b) => a.order != b.order ? a.order.CompareTo(b.order) : a.idx.CompareTo(b.idx));
            foreach (var k in keyed) if (!k.c.destroyed) Sync(k.c);
        }

        /// <summary>Brings one component's live state in line with its GameObject and enabled flag.</summary>
        public static void Sync(Component c)
        {
            var go = c.go;
            if (go == null || c.destroyed) return;
            bool goActive = go.activeInHierarchyCached;
            if (c is MonoBehaviour mb)
            {
                if (goActive && !mb.awoken)
                {
                    mb.awoken = true;
                    mb.messages = ScriptMessages.For(mb.GetType());
                    Call(mb, mb.messages.Awake);
                    if (mb.destroyed || !go.activeInHierarchyCached) return;
                }
                bool live = goActive && mb.enabledFlag && mb.awoken;
                if (live == mb.enabledCalled) return;
                mb.enabledCalled = live;
                if (live)
                {
                    PlayerLoop.Register(mb);
                    Call(mb, mb.messages.OnEnable);
                }
                else
                {
                    PlayerLoop.Unregister(mb);
                    Coroutines.StopAll(mb);
                    Call(mb, mb.messages.OnDisable);
                }
            }
            else
            {
                bool live = goActive && c.EngineEnabled;
                if (live == c.live) return;
                c.live = live;
                try { if (live) c.OnEngineEnable(); else c.OnEngineDisable(); }
                catch (Exception e) { Log.Exception(e, c.GetType().Name + (live ? ".OnEnable" : ".OnDisable")); }
            }
        }

        public static void EnabledChanged(Component c) => Sync(c);

        public static void ComponentAdded(Component c) => Sync(c);

        public static void DestroyComponent(Component c)
        {
            var go = c.go;
            if (c is MonoBehaviour mb)
            {
                if (mb.enabledCalled) { mb.enabledCalled = false; PlayerLoop.Unregister(mb); Call(mb, mb.messages?.OnDisable); }
                Coroutines.StopAll(mb);
                Invoker.Cancel(mb, null);
                if (mb.awoken) Call(mb, mb.messages?.OnDestroy);
            }
            else
            {
                if (c.live) { c.live = false; try { c.OnEngineDisable(); } catch (Exception e) { Log.Exception(e); } }
                try { c.OnEngineDestroy(); } catch (Exception e) { Log.Exception(e); }
            }
            go?.components.Remove(c);
        }

        public static void DestroyGameObject(GameObject go)
        {
            // Unity: OnDisable for the whole subtree, then OnDestroy, children before... we go depth-first parent-first.
            var all = new List<GameObject>();
            void Gather(GameObject g) { all.Add(g); foreach (var ch in g.transformRef.children) Gather(ch.go); }
            Gather(go);
            foreach (var g in all) g.activeInHierarchyCached = false;
            foreach (var g in all)
                foreach (var c in g.components.ToArray()) if (!(c is Transform)) Sync(c);
            foreach (var g in all)
                foreach (var c in g.components.ToArray())
                    if (!(c is Transform) && !c.destroyed) { DestroyComponent(c); c.MarkDestroyedRaw(); }
            var t = go.transformRef;
            if (t.parentRef != null) { t.parentRef.children.Remove(t); ParentChildrenChanged(t.parentRef); }
            else SceneRegistry.RemoveRoot(go);
            foreach (var g in all)
            {
                g.transformRef.MarkDestroyedRaw();
                g.MarkDestroyed();
                g.sceneData = null;
            }
        }

        public static void ParentChanged(Transform t)
        {
            foreach (var c in t.go.components)
                if (c is MonoBehaviour mb && mb.enabledCalled) Call(mb, mb.messages.OnTransformParentChanged);
            t.OnEngineParentChanged();
        }
        public static void SiblingsChanged(Transform parent) => ParentChildrenChanged(parent);
        static void ParentChildrenChanged(Transform parent)
        {
            foreach (var c in parent.go.components)
                if (c is MonoBehaviour mb && mb.enabledCalled) Call(mb, mb.messages.OnTransformChildrenChanged);
            parent.OnEngineChildrenChanged();
        }
    }

    public static class ScriptableObjectLifecycle
    {
        public static void Created(ScriptableObject so)
        {
            var m = ScriptMessages.ForScriptable(so.GetType());
            CallSO(so, m.Awake);
            CallSO(so, m.OnEnable);
        }
        public static void Destroyed(ScriptableObject so)
        {
            var m = ScriptMessages.ForScriptable(so.GetType());
            CallSO(so, m.OnDisable);
            CallSO(so, m.OnDestroy);
        }
        static void CallSO(ScriptableObject so, System.Reflection.MethodInfo mi)
        {
            if (mi == null) return;
            try { mi.Invoke(so, null); }
            catch (System.Reflection.TargetInvocationException e) { Log.Exception(e.InnerException ?? e, $"{so.GetType().Name}.{mi.Name}"); }
        }
    }
}
