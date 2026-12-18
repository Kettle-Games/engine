using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Kettle.Compat
{
    /// <summary>The frame: Start → FixedUpdate×N (+physics) → Update → coroutines → LateUpdate → render → end of frame.
    /// Scripts are kept in buckets by execution order; iteration is by index so scripts may enable/disable others mid-loop.
    /// No per-frame allocation.</summary>
    public static class PlayerLoop
    {
        sealed class Bucket
        {
            public int Order;
            public readonly List<MonoBehaviour> Items = new List<MonoBehaviour>();
            public int Removed;
        }

        sealed class Phase
        {
            public readonly Func<ScriptMessages, MethodInfo> Pick;
            public string Name;
            public readonly List<Bucket> Buckets = new List<Bucket>();
            public readonly Dictionary<MonoBehaviour, Action> Delegates = new Dictionary<MonoBehaviour, Action>();
            public Phase(Func<ScriptMessages, MethodInfo> pick) { Pick = pick; }
        }

        static readonly Phase update = new Phase(m => m.Update) { Name = "Update" };
        static readonly Phase lateUpdate = new Phase(m => m.LateUpdate) { Name = "LateUpdate" };
        static readonly Phase fixedUpdate = new Phase(m => m.FixedUpdate) { Name = "FixedUpdate" };
        static readonly List<MonoBehaviour> pendingStart = new List<MonoBehaviour>();
        static readonly List<MonoBehaviour> startScratch = new List<MonoBehaviour>();
        static readonly List<Object> destroyQueue = new List<Object>();
        static readonly List<Object> destroyScratch = new List<Object>();
        static readonly List<(Object obj, double at)> timedDestroys = new List<(Object, double)>();
        static readonly List<MonoBehaviour> all = new List<MonoBehaviour>();

        /// <summary>Hooks the host and engine subsystems fill in (physics step, input, rendering...).</summary>
        public static Action BeforeFixedUpdate, PhysicsStep, AfterPhysics, EarlyUpdate, PreLateUpdate, Render, EndOfFrame;
        public static bool Paused;
        public static int StepFrames;      // >0: advance this many frames while paused
        static double fixedAccumulator;
        static readonly Action tickFixed = () => Coroutines.Tick(Coroutines.Phase.FixedUpdate);
        static readonly Action tickUpdate = () => Coroutines.Tick(Coroutines.Phase.Update);
        static readonly Action tickEnd = () => Coroutines.Tick(Coroutines.Phase.EndOfFrame);

        public static IReadOnlyList<MonoBehaviour> AllScripts => all;

        public static void Register(MonoBehaviour mb)
        {
            var m = mb.messages;
            all.Add(mb);
            if (!mb.started && (m.Start != null)) pendingStart.Add(mb);
            else if (!mb.started) mb.started = true;
            Add(update, mb, m);
            Add(lateUpdate, mb, m);
            Add(fixedUpdate, mb, m);
        }

        /// <summary>Hot reload: a script's messages found again; an Update / LateUpdate / FixedUpdate it gained starts running.</summary>
        internal static void Refresh(MonoBehaviour mb, ScriptMessages fresh)
        {
            var old = mb.messages;
            mb.messages = fresh;
            if (old == null || !all.Contains(mb)) return;
            foreach (var p in new[] { update, lateUpdate, fixedUpdate })
            {
                var was = p.Pick(old); var now = p.Pick(fresh);
                if (was == now) continue;
                if (was != null) { Remove(p, mb); p.Delegates.Remove(mb); }   // gone or replaced: stop calling the old one
                if (now != null) Add(p, mb, fresh);
            }
        }

        public static void Unregister(MonoBehaviour mb)
        {
            all.Remove(mb);
            Remove(update, mb);
            Remove(lateUpdate, mb);
            Remove(fixedUpdate, mb);
        }

        static void Add(Phase p, MonoBehaviour mb, ScriptMessages m)
        {
            var mi = p.Pick(m);
            if (mi == null) return;
            if (!p.Delegates.ContainsKey(mb))
                p.Delegates[mb] = (Action)Delegate.CreateDelegate(typeof(Action), mb, mi);
            Bucket b = null;
            int i = 0;
            for (; i < p.Buckets.Count; i++)
            {
                if (p.Buckets[i].Order == m.ExecutionOrder) { b = p.Buckets[i]; break; }
                if (p.Buckets[i].Order > m.ExecutionOrder) break;
            }
            if (b == null) { b = new Bucket { Order = m.ExecutionOrder }; p.Buckets.Insert(i, b); }
            b.Items.Add(mb);
        }

        static void Remove(Phase p, MonoBehaviour mb)
        {
            if (!p.Delegates.ContainsKey(mb)) return;
            foreach (var b in p.Buckets)
            {
                int idx = b.Items.IndexOf(mb);
                if (idx >= 0) { b.Items[idx] = null; b.Removed++; break; }
            }
        }

        static void Run(Phase p)
        {
            var buckets = p.Buckets;
            for (int bi = 0; bi < buckets.Count; bi++)
            {
                var items = buckets[bi].Items;
                for (int i = 0; i < items.Count; i++)
                {
                    var mb = items[i];
                    if ((object)mb == null) continue;
                    if (!mb.started) continue;   // added during this loop: Start comes first (next RunStarts), as in Unity
                    long a0 = AllocProfile.On ? AllocProfile.Now() : 0;
                    try { p.Delegates[mb](); }
                    catch (Exception e) { Log.Exception(e, $"{mb.GetType().Name} on '{SafeName(mb)}'"); }
                    if (AllocProfile.On) AllocProfile.Add(p.Name, mb.GetType(), a0);
                }
            }
            // compact after the loop
            for (int bi = 0; bi < buckets.Count; bi++)
            {
                var b = buckets[bi];
                if (b.Removed == 0) continue;
                for (int i = b.Items.Count - 1; i >= 0; i--)
                    if ((object)b.Items[i] == null) b.Items.RemoveAt(i);
                b.Removed = 0;
            }
            // drop delegates of destroyed/disabled scripts occasionally
            if (p.Delegates.Count > 2 * all.Count + 64)
            {
                var keep = new HashSet<MonoBehaviour>(all);
                var dead = new List<MonoBehaviour>();
                foreach (var k in p.Delegates.Keys) if (!keep.Contains(k)) dead.Add(k);
                foreach (var k in dead) p.Delegates.Remove(k);
            }
        }
        static string SafeName(MonoBehaviour mb) { try { return mb.go?.name; } catch { return "?"; } }

        static void RunStarts()
        {
            while (pendingStart.Count > 0)
            {
                startScratch.Clear();
                startScratch.AddRange(pendingStart);
                pendingStart.Clear();
                startScratch.Sort((a, b) => a.messages.ExecutionOrder.CompareTo(b.messages.ExecutionOrder));
                foreach (var mb in startScratch)
                {
                    if (mb.started || mb.destroyed || !mb.enabledCalled) { if (!mb.started && !mb.destroyed && mb.awoken) pendingStart.Remove(mb); continue; }
                    mb.started = true;
                    if (mb.messages.StartIsCoroutine)
                    {
                        try { mb.StartCoroutine((System.Collections.IEnumerator)mb.messages.Start.Invoke(mb, null)); }
                        catch (Exception e) { Log.Exception(e is TargetInvocationException t ? t.InnerException : e, mb.GetType().Name + ".Start"); }
                    }
                    else Lifecycle.Call(mb, mb.messages.Start);
                }
            }
            startScratch.Clear();
        }

        // ---- destroy queue ----
        public static void QueueDestroy(Object o) => destroyQueue.Add(o);
        public static void DestroyLater(Object o, float t) => timedDestroys.Add((o, Time.timeD + t));
        public static void FlushDestroys()
        {
            for (int i = timedDestroys.Count - 1; i >= 0; i--)
                if (timedDestroys[i].at <= Time.timeD) { Object.Destroy(timedDestroys[i].obj); timedDestroys.RemoveAt(i); }
            while (destroyQueue.Count > 0)
            {
                destroyScratch.Clear();
                destroyScratch.AddRange(destroyQueue);
                destroyQueue.Clear();
                foreach (var o in destroyScratch) if (!o.destroyed) o.DestroyNow();
            }
        }

        /// <summary>Runs one frame. dt is the real elapsed time (or the fixed step in headless mode).</summary>
        public static void Frame(float realDt)
        {
            bool paused = Paused && StepFrames <= 0;
            if (Paused && StepFrames > 0) StepFrames--;
            float raw = Math.Min(realDt, Time.maximumDeltaTime);
            Time.unscaledDt = realDt;
            Time.unscaledTimeD += realDt;
            Time.dt = paused ? 0 : raw * Time.timeScale;
            Time.timeD += Time.dt;
            Time.frame++;

            UnityEngine.SceneManagement.SceneManager.ProcessPendingLoads();
            RunStarts();

            // Fixed steps
            if (!paused)
            {
                fixedAccumulator += Time.dt;
                int guard = 0;
                while (fixedAccumulator >= Time.fixedDeltaTime && guard++ < 10)
                {
                    fixedAccumulator -= Time.fixedDeltaTime;
                    Time.fixedTimeD += Time.fixedDeltaTime;
                    Time.fixedUnscaledTimeD += Time.fixedDeltaTime;
                    Time.inFixedStep = true;
                    try
                    {
                        AllocProfile.Run("BeforeFixedUpdate hooks", BeforeFixedUpdate);
                        long tf = FrameTimes.Now();
                        Run(fixedUpdate);
                        FrameTimes.Add(FrameTimes.Section.FixedScripts, tf);
                        tf = FrameTimes.Now();
                        AllocProfile.Run("physics step", PhysicsStep);
                        FrameTimes.Add(FrameTimes.Section.Physics, tf);
                        AllocProfile.Run("AfterPhysics hooks", AfterPhysics);
                        AllocProfile.Run("fixed coroutines", tickFixed);
                    }
                    finally { Time.inFixedStep = false; }
                }
                if (guard >= 10) fixedAccumulator = 0;
            }

            HotReload.Tick();
            AllocProfile.Run("EarlyUpdate hooks", EarlyUpdate);
            long tu = FrameTimes.Now();
            Run(update);
            AllocProfile.Run("coroutines", tickUpdate);
            FrameTimes.Add(FrameTimes.Section.Scripts, tu);
            AllocProfile.Run("Invoke", Invoker.Tick);
            FlushDestroys();
            RunStarts();
            AllocProfile.Run("PreLateUpdate hooks", PreLateUpdate);
            tu = FrameTimes.Now();
            Run(lateUpdate);
            FrameTimes.Add(FrameTimes.Section.LateScripts, tu);
            FlushDestroys();
            AllocProfile.Run("onBeforeRender", Application.RaiseBeforeRender);
            tu = FrameTimes.Now();
            AllocProfile.Run("render", Render);
            FrameTimes.Add(FrameTimes.Section.Render, tu);
            AllocProfile.Run("end-of-frame coroutines", tickEnd);
            AllocProfile.Run("EndOfFrame hooks", EndOfFrame);
            FlushDestroys();
            AllocProfile.EndFrame();
        }

        /// <summary>Calls a message on every live script that has it (OnApplicationQuit, OnApplicationFocus...).</summary>
        public static void Broadcast(Func<ScriptMessages, MethodInfo> pick, object arg = null)
        {
            foreach (var mb in all.ToArray())
            {
                var mi = pick(mb.messages);
                if (mi == null) continue;
                try { mi.Invoke(mb, mi.GetParameters().Length == 0 ? null : new[] { arg }); }
                catch (TargetInvocationException e) { Log.Exception(e.InnerException, mb.GetType().Name + "." + mi.Name); }
            }
        }

        public static void ResetAll()
        {
            update.Buckets.Clear(); update.Delegates.Clear();
            lateUpdate.Buckets.Clear(); lateUpdate.Delegates.Clear();
            fixedUpdate.Buckets.Clear(); fixedUpdate.Delegates.Clear();
            pendingStart.Clear(); destroyQueue.Clear(); timedDestroys.Clear(); all.Clear();
        }
    }
}
