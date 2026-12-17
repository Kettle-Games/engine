using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Kettle.Compat
{
    /// <summary>Coroutine scheduler. Nested IEnumerators run inline (a stack per coroutine).</summary>
    public static class Coroutines
    {
        public enum Phase { Update, FixedUpdate, EndOfFrame }
        static readonly List<Coroutine> active = new List<Coroutine>();
        static readonly List<Coroutine> scratch = new List<Coroutine>();

        public static Coroutine Start(MonoBehaviour owner, IEnumerator routine)
        {
            var c = new Coroutine { owner = owner, root = routine };
            c.stack.Push(routine);
            (owner.coroutines ??= new List<Coroutine>()).Add(c);
            active.Add(c);
            Step(c);   // runs synchronously up to the first yield, like Unity
            return c;
        }

        public static void Stop(MonoBehaviour owner, Coroutine c) { c.done = true; owner.coroutines?.Remove(c); }
        public static void Stop(MonoBehaviour owner, IEnumerator routine)
        {
            if (owner.coroutines == null) return;
            foreach (var c in owner.coroutines.ToArray()) if (c.root == routine || c.stack.Contains(routine)) Stop(owner, c);
        }
        public static void StopByName(MonoBehaviour owner, string name)
        {
            if (owner.coroutines == null) return;
            foreach (var c in owner.coroutines.ToArray()) if (c.root.GetType().Name.Contains("<" + name + ">")) Stop(owner, c);
        }
        public static void StopAll(MonoBehaviour owner)
        {
            if (owner.coroutines == null) return;
            foreach (var c in owner.coroutines) c.done = true;
            owner.coroutines.Clear();
        }

        static Phase PhaseOf(object w) => w is WaitForFixedUpdate ? Phase.FixedUpdate : w is WaitForEndOfFrame ? Phase.EndOfFrame : Phase.Update;

        public static void Tick(Phase phase)
        {
            if (active.Count == 0) return;
            scratch.Clear();
            scratch.AddRange(active);
            foreach (var c in scratch)
            {
                if (c.done) continue;
                if (PhaseOf(c.waitingOn) != phase) continue;
                if (!Ready(c)) continue;
                Step(c);
            }
            active.RemoveAll(c => c.done);
            scratch.Clear();
        }

        static bool Ready(Coroutine c)
        {
            switch (c.waitingOn)
            {
                case null: return true;
                case WaitForSeconds _: return Time.timeD >= c.resumeTime;
                case Coroutine other: return other.done;
                case AsyncOperation op: return op.isDone;
                case IEnumerator _: return true;
                default: return true;
            }
        }

        static void Step(Coroutine c)
        {
            if (c.owner == null || c.owner.destroyed) { c.done = true; return; }
            while (c.stack.Count > 0)
            {
                var top = c.stack.Peek();
                bool moved;
                try { moved = top.MoveNext(); }
                catch (Exception e) { Log.Exception(e, "Coroutine in " + c.owner.GetType().Name); c.done = true; c.owner.coroutines?.Remove(c); return; }
                if (!moved) { c.stack.Pop(); c.waitingOn = null; continue; }
                var y = top.Current;
                switch (y)
                {
                    case IEnumerator nested when !(y is CustomYieldInstruction):
                        c.stack.Push(nested); continue;
                    case CustomYieldInstruction cy:
                        if (!cy.keepWaiting) continue;
                        c.stack.Push(cy); c.waitingOn = null; return;
                    case WaitForSeconds w:
                        c.waitingOn = w; c.resumeTime = Time.timeD + w.seconds; return;
                    default:
                        c.waitingOn = y; return;
                }
            }
            c.done = true;
            c.owner.coroutines?.Remove(c);
        }
    }

    /// <summary>MonoBehaviour.Invoke / InvokeRepeating.</summary>
    public static class Invoker
    {
        sealed class Entry { public MonoBehaviour mb; public string method; public double at; public float repeat; public System.Reflection.MethodInfo mi; }
        static readonly List<Entry> entries = new List<Entry>();

        public static void Add(MonoBehaviour mb, string method, float delay, float repeat)
        {
            var mi = mb.GetType().GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            if (mi == null) { Debug.LogError($"Trying to Invoke method: {mb.GetType().Name}.{method} couldn't be called."); return; }
            entries.Add(new Entry { mb = mb, method = method, at = Time.timeD + delay, repeat = repeat, mi = mi });
        }
        public static void Cancel(MonoBehaviour mb, string method) => entries.RemoveAll(e => e.mb == (object)mb && (method == null || e.method == method));
        public static bool IsInvoking(MonoBehaviour mb, string method) => entries.Exists(e => e.mb == (object)mb && (method == null || e.method == method));

        public static void Tick()
        {
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (e.at > Time.timeD) continue;
                if (e.mb.destroyed) { entries.RemoveAt(i--); continue; }
                if (e.mb.isActiveAndEnabled || e.repeat < 0)
                {
                    try { e.mi.Invoke(e.mb, null); }
                    catch (System.Reflection.TargetInvocationException ex) { Log.Exception(ex.InnerException, "Invoke " + e.method); }
                }
                if (e.repeat >= 0) e.at += Math.Max(e.repeat, 0.0001f);
                else { entries.Remove(e); i--; }
            }
        }
    }
}
