using System;
using System.Collections;
using System.Collections.Generic;
using Kettle.Compat;

namespace UnityEngine
{
    public class MonoBehaviour : Behaviour
    {
        internal bool awoken, started, enabledCalled;
        internal ScriptMessages messages;
        internal List<Coroutine> coroutines;
        public bool useGUILayout { get; set; } = true;
        public bool runInEditMode { get; set; }
        public System.Threading.CancellationToken destroyCancellationToken => default;

        public static void print(object message) => Debug.Log(message);

        public Coroutine StartCoroutine(IEnumerator routine)
        {
            if (routine == null) return null;
            if (!isActiveAndEnabled && go != null && !go.activeInHierarchy)
            {
                Debug.LogError($"Coroutine couldn't be started because the game object '{name}' is inactive!");
                return null;
            }
            return Coroutines.Start(this, routine);
        }
        public Coroutine StartCoroutine(string methodName) => StartCoroutine(methodName, null);
        public Coroutine StartCoroutine(string methodName, object value)
        {
            var m = GetType().GetMethod(methodName, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            return StartCoroutine((IEnumerator)m.Invoke(this, m.GetParameters().Length == 0 ? null : new[] { value }));
        }
        public void StopCoroutine(Coroutine routine) { if (routine != null) Coroutines.Stop(this, routine); }
        public void StopCoroutine(IEnumerator routine) { if (routine != null) Coroutines.Stop(this, routine); }
        public void StopCoroutine(string methodName) => Coroutines.StopByName(this, methodName);
        public void StopAllCoroutines() => Coroutines.StopAll(this);

        public void Invoke(string methodName, float time) => Invoker.Add(this, methodName, time, -1);
        public void InvokeRepeating(string methodName, float time, float repeatRate) => Invoker.Add(this, methodName, time, repeatRate);
        public void CancelInvoke() => Invoker.Cancel(this, null);
        public void CancelInvoke(string methodName) => Invoker.Cancel(this, methodName);
        public bool IsInvoking() => Invoker.IsInvoking(this, null);
        public bool IsInvoking(string methodName) => Invoker.IsInvoking(this, methodName);
    }


    public class ScriptableObject : Object
    {
        public static T CreateInstance<T>() where T : ScriptableObject => (T)CreateInstance(typeof(T));
        public static ScriptableObject CreateInstance(Type type)
        {
            var so = (ScriptableObject)ComponentFactory.Create(type);
            so.name = "";
            ObjectRegistry.Register(so);
            ScriptableObjectLifecycle.Created(so);
            return so;
        }
        public static ScriptableObject CreateInstance(string className)
        {
            var t = TypeCache.FindType(className);
            return t != null ? CreateInstance(t) : null;
        }
        public void SetDirty() { }
        internal override void DestroyNow()
        {
            if (destroyed) return;
            ScriptableObjectLifecycle.Destroyed(this);
            base.DestroyNow();
        }
    }

    // ---- coroutines & yield instructions ----
    public class YieldInstruction { }
    public sealed class Coroutine : YieldInstruction
    {
        internal MonoBehaviour owner;
        internal readonly Stack<IEnumerator> stack = new Stack<IEnumerator>();
        internal IEnumerator root;
        internal object waitingOn;
        internal double resumeTime;
        internal bool realtime;
        internal bool done;
    }
    public sealed class WaitForSeconds : YieldInstruction { internal float seconds; public WaitForSeconds(float seconds) { this.seconds = seconds; } }
    public sealed class WaitForFixedUpdate : YieldInstruction { }
    public sealed class WaitForEndOfFrame : YieldInstruction { }
    public abstract class CustomYieldInstruction : IEnumerator
    {
        public abstract bool keepWaiting { get; }
        public object Current => null;
        public bool MoveNext() => keepWaiting;
        public virtual void Reset() { }
    }
    public sealed class WaitForSecondsRealtime : CustomYieldInstruction
    {
        double until;
        public float waitTime { get; set; }
        public WaitForSecondsRealtime(float time) { waitTime = time; until = Time.realtimeSinceStartupAsDouble + time; }
        public override bool keepWaiting => Time.realtimeSinceStartupAsDouble < until;
        public override void Reset() { until = Time.realtimeSinceStartupAsDouble + waitTime; }
    }
    public sealed class WaitUntil : CustomYieldInstruction { readonly Func<bool> p; public WaitUntil(Func<bool> predicate) { p = predicate; } public override bool keepWaiting => !p(); }
    public sealed class WaitWhile : CustomYieldInstruction { readonly Func<bool> p; public WaitWhile(Func<bool> predicate) { p = predicate; } public override bool keepWaiting => p(); }

    public class AsyncOperation : YieldInstruction
    {
        internal bool done;
        internal float progressValue;
        public bool isDone => done;
        public float progress => done ? 1f : progressValue;
        public int priority { get; set; }
        public bool allowSceneActivation { get; set; } = true;
        public event Action<AsyncOperation> completed
        {
            add { if (done) value(this); else completedHandlers += value; }
            remove { completedHandlers -= value; }
        }
        internal Action<AsyncOperation> completedHandlers;
        internal void Complete() { done = true; progressValue = 1; completedHandlers?.Invoke(this); completedHandlers = null; }
    }
}
