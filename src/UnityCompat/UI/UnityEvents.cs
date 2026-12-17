using Kettle;
using System;
using System.Collections.Generic;
using Kettle.Compat;

namespace UnityEngine.Events
{
    public delegate void UnityAction();
    public delegate void UnityAction<T0>(T0 arg0);
    public delegate void UnityAction<T0, T1>(T0 arg0, T1 arg1);
    public delegate void UnityAction<T0, T1, T2>(T0 arg0, T1 arg1, T2 arg2);
    public delegate void UnityAction<T0, T1, T2, T3>(T0 arg0, T1 arg1, T2 arg2, T3 arg3);

    public enum UnityEventCallState { Off, EditorAndRuntime, RuntimeOnly }
    public enum PersistentListenerMode { EventDefined, Void, Object, Int, Float, String, Bool }

    /// <summary>Runtime listeners only (persistent, inspector-wired calls are read from YAML by name into
    /// <see cref="m_PersistentCalls"/> but not invoked yet). Invoke iterates a snapshot so listeners may
    /// add/remove themselves; the snapshot array is reused (no allocation unless the listener set changed).</summary>
    [Serializable]
    public abstract class UnityEventBase
    {
        [SerializeField] internal PersistentCallGroup m_PersistentCalls = new PersistentCallGroup();
        internal readonly List<Delegate> listeners = new List<Delegate>();
        Delegate[] snapshot = Array.Empty<Delegate>();
        int snapshotCount;
        bool snapshotDirty;

        internal void AddDelegate(Delegate d) { if (d == null) return; listeners.Add(d); snapshotDirty = true; }
        internal void RemoveDelegate(Delegate d)
        {
            for (int i = listeners.Count - 1; i >= 0; i--)
                if (listeners[i].Equals(d)) { listeners.RemoveAt(i); snapshotDirty = true; return; }
        }
        public void RemoveAllListeners() { listeners.Clear(); snapshotDirty = true; }
        public int GetPersistentEventCount() => m_PersistentCalls?.m_Calls?.Count ?? 0;
        public string GetPersistentMethodName(int index) => m_PersistentCalls.m_Calls[index].m_MethodName;
        public Object GetPersistentTarget(int index) => m_PersistentCalls.m_Calls[index].m_Target;
        public void SetPersistentListenerState(int index, UnityEventCallState state) { }

        /// <summary>The current listeners; valid until the next Begin call.</summary>
        internal ReadOnlySpan<Delegate> Begin()
        {
            if (snapshotDirty)
            {
                if (snapshot.Length < listeners.Count) snapshot = new Delegate[Math.Max(4, listeners.Count * 2)];
                listeners.CopyTo(snapshot);
                for (int i = listeners.Count; i < snapshotCount; i++) snapshot[i] = null;
                snapshotCount = listeners.Count;
                snapshotDirty = false;
            }
            // copy into a stack-only view: listeners added during Invoke wait for the next one.
            return new ReadOnlySpan<Delegate>(snapshot, 0, snapshotCount);
        }

        internal static void Report(Exception e) => Log.Exception(e, "UnityEvent listener");
        public override string ToString() => base.ToString() + " " + GetType().FullName;
    }

    [Serializable]
    internal sealed class PersistentCallGroup { [SerializeField] internal List<PersistentCall> m_Calls = new List<PersistentCall>(); }

    [Serializable]
    internal sealed class PersistentCall
    {
        [SerializeField] internal Object m_Target;
        [SerializeField] internal string m_TargetAssemblyTypeName;
        [SerializeField] internal string m_MethodName;
        [SerializeField] internal PersistentListenerMode m_Mode;
        [SerializeField] internal UnityEventCallState m_CallState = UnityEventCallState.RuntimeOnly;
    }

    [Serializable]
    public class UnityEvent : UnityEventBase
    {
        public void AddListener(UnityAction call) => AddDelegate(call);
        public void RemoveListener(UnityAction call) => RemoveDelegate(call);
        public void Invoke()
        {
            var span = Begin();
            for (int i = 0; i < span.Length; i++)
            {
                try { ((UnityAction)span[i])(); }
                catch (Exception e) { Report(e); }
            }
        }
    }

    [Serializable]
    public class UnityEvent<T0> : UnityEventBase
    {
        public void AddListener(UnityAction<T0> call) => AddDelegate(call);
        public void RemoveListener(UnityAction<T0> call) => RemoveDelegate(call);
        public void Invoke(T0 arg0)
        {
            var span = Begin();
            for (int i = 0; i < span.Length; i++)
            {
                try { ((UnityAction<T0>)span[i])(arg0); }
                catch (Exception e) { Report(e); }
            }
        }
    }

    [Serializable]
    public class UnityEvent<T0, T1> : UnityEventBase
    {
        public void AddListener(UnityAction<T0, T1> call) => AddDelegate(call);
        public void RemoveListener(UnityAction<T0, T1> call) => RemoveDelegate(call);
        public void Invoke(T0 arg0, T1 arg1)
        {
            var span = Begin();
            for (int i = 0; i < span.Length; i++)
            {
                try { ((UnityAction<T0, T1>)span[i])(arg0, arg1); }
                catch (Exception e) { Report(e); }
            }
        }
    }

    [Serializable]
    public class UnityEvent<T0, T1, T2> : UnityEventBase
    {
        public void AddListener(UnityAction<T0, T1, T2> call) => AddDelegate(call);
        public void RemoveListener(UnityAction<T0, T1, T2> call) => RemoveDelegate(call);
        public void Invoke(T0 arg0, T1 arg1, T2 arg2)
        {
            var span = Begin();
            for (int i = 0; i < span.Length; i++)
            {
                try { ((UnityAction<T0, T1, T2>)span[i])(arg0, arg1, arg2); }
                catch (Exception e) { Report(e); }
            }
        }
    }
}
