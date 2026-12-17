using System;
using System.Collections;
using System.Collections.Generic;
using Kettle.Net;

namespace Unity.Netcode
{
    public enum NetworkVariableReadPermission { Everyone, Owner }
    public enum NetworkVariableWritePermission { Server, Owner }
    public enum NetworkVariableUpdateTraits { }

    /// <summary>
    /// Replicated state on a NetworkBehaviour. Unspawned (offline) it is a plain local value: writes always
    /// succeed. Spawned, only the server or the owner (per WritePerm) may write; the writer's changes are sent at
    /// the next network tick and applied remotely, raising the change callbacks there.
    /// </summary>
    public abstract class NetworkVariableBase : IDisposable
    {
        internal NetworkBehaviour m_NetworkBehaviour;
        internal int Index;
        internal bool Queued;
        bool m_IsDirty;

        public NetworkVariableReadPermission ReadPerm;
        public NetworkVariableWritePermission WritePerm;
        public string Name { get; internal set; }

        protected NetworkVariableBase(NetworkVariableReadPermission readPerm = NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission writePerm = NetworkVariableWritePermission.Server)
        {
            ReadPerm = readPerm;
            WritePerm = writePerm;
        }

        public NetworkBehaviour GetBehaviour() => m_NetworkBehaviour;
        public void Initialize(NetworkBehaviour networkBehaviour) { m_NetworkBehaviour = networkBehaviour; }

        public virtual void SetDirty(bool isDirty)
        {
            m_IsDirty = isDirty;
            if (isDirty) MarkNetworkDirty();
        }
        public virtual bool IsDirty() => m_IsDirty;
        public virtual void ResetDirty() => m_IsDirty = false;

        public bool CanSend() => true;

        public bool CanClientRead(ulong clientId) => ReadPerm == NetworkVariableReadPermission.Everyone || clientId == OwnerClientId() || clientId == NetworkManager.ServerClientId;
        public bool CanClientWrite(ulong clientId) => WritePerm == NetworkVariableWritePermission.Server ? clientId == NetworkManager.ServerClientId : clientId == OwnerClientId();
        /// <summary>True when this machine may write now (always true unspawned).</summary>
        public bool CanWrite() => !IsLive || CanClientWrite(m_NetworkBehaviour.NetworkManager.LocalClientId);

        protected ulong OwnerClientId() => m_NetworkBehaviour != null && m_NetworkBehaviour.NetworkObject != null ? m_NetworkBehaviour.NetworkObject.OwnerClientId : NetworkManager.ServerClientId;

        internal bool IsLive => m_NetworkBehaviour != null && m_NetworkBehaviour.IsSpawned && m_NetworkBehaviour.NetworkManager != null && m_NetworkBehaviour.NetworkManager.IsListening;

        /// <summary>Permission check before a local write; logs like NGO and returns false when not allowed.</summary>
        internal bool CheckWrite()
        {
            if (!IsLive) return true;
            if (CanClientWrite(m_NetworkBehaviour.NetworkManager.LocalClientId)) return true;
            Kettle.Log.Error($"[Netcode] Client {m_NetworkBehaviour.NetworkManager.LocalClientId} is not allowed to write to {GetType().Name.Split('`')[0]} '{Name}' on {m_NetworkBehaviour.GetType().Name} (write permission: {WritePerm}).");
            return false;
        }

        internal void MarkNetworkDirty()
        {
            if (!Queued && IsLive) m_NetworkBehaviour.NetworkManager.QueueDirty(this);
        }

        public abstract void WriteDelta(FastBufferWriter writer);
        public abstract void WriteField(FastBufferWriter writer);
        public abstract void ReadField(FastBufferReader reader);
        public abstract void ReadDelta(FastBufferReader reader, bool keepDirtyDelta);

        public virtual void Dispose() { }
    }

    public class NetworkVariable<T> : NetworkVariableBase
    {
        public delegate void OnValueChangedDelegate(T previousValue, T newValue);
        /// <summary>Raised on the writer when it sets a new value and on every other machine when the change arrives.</summary>
        public OnValueChangedDelegate OnValueChanged;
        public Func<T, T, bool> CheckExceedsDirtinessThreshold;

        protected T m_InternalValue;
        T m_PreviousValue;

        public NetworkVariable(T value = default, NetworkVariableReadPermission readPerm = NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission writePerm = NetworkVariableWritePermission.Server)
            : base(readPerm, writePerm)
        {
            m_InternalValue = value;
            m_PreviousValue = value;
        }

        public virtual T Value
        {
            get => m_InternalValue;
            set
            {
                if (!CheckWrite()) return;
                if (NetSerializer<T>.AreEqual(m_InternalValue, value)) return;
                Set(value);
            }
        }

        public T PreviousValue => m_PreviousValue;

        void Set(T value)
        {
            var previous = m_InternalValue;
            m_InternalValue = value;
            m_PreviousValue = previous;
            SetDirty(true);
            OnValueChanged?.Invoke(previous, m_InternalValue);
        }

        /// <summary>For values changed in place (collections, classes): marks dirty if the value differs from the last one sent.</summary>
        public bool CheckDirtyState(bool forceCheck = false)
        {
            if (forceCheck || !NetSerializer<T>.AreEqual(m_PreviousValue, m_InternalValue))
            {
                if (!CheckWrite()) return false;
                SetDirty(true);
                OnValueChanged?.Invoke(m_PreviousValue, m_InternalValue);
                m_PreviousValue = m_InternalValue;
                return true;
            }
            return false;
        }

        public override void ResetDirty()
        {
            base.ResetDirty();
            m_PreviousValue = m_InternalValue;
        }

        public override void WriteField(FastBufferWriter writer) => NetSerializer<T>.Write(writer.W, m_InternalValue);
        public override void WriteDelta(FastBufferWriter writer) => WriteField(writer);
        public override void ReadField(FastBufferReader reader)
        {
            m_InternalValue = NetSerializer<T>.Read(reader.R);
            m_PreviousValue = m_InternalValue;
        }
        public override void ReadDelta(FastBufferReader reader, bool keepDirtyDelta)
        {
            var previous = m_InternalValue;
            m_InternalValue = NetSerializer<T>.Read(reader.R);
            m_PreviousValue = previous;
            if (keepDirtyDelta) SetDirty(true);
            OnValueChanged?.Invoke(previous, m_InternalValue);
        }

        public override string ToString() => m_InternalValue?.ToString() ?? "null";
    }

    public struct NetworkListEvent<T>
    {
        public enum EventType : byte { Add, Insert, Remove, RemoveAt, Value, Clear, Full }
        public EventType Type;
        public T Value;
        public T PreviousValue;
        public int Index;
    }

    /// <summary>Replicated list. Changes are sent as events (add, insert, remove, set, clear); a joiner gets the whole list.</summary>
    public class NetworkList<T> : NetworkVariableBase, IEnumerable<T> where T : unmanaged, IEquatable<T>
    {
        public delegate void OnListChangedDelegate(NetworkListEvent<T> changeEvent);
        public event OnListChangedDelegate OnListChanged;

        readonly List<T> list = new List<T>();
        readonly List<NetworkListEvent<T>> dirtyEvents = new List<NetworkListEvent<T>>();

        public NetworkList() : this(null) { }
        public NetworkList(IEnumerable<T> values = default, NetworkVariableReadPermission readPerm = NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission writePerm = NetworkVariableWritePermission.Server)
            : base(readPerm, writePerm)
        {
            if (values != null) list.AddRange(values);
        }

        public int Count => list.Count;
        public int LastModifiedTick => 0;

        public T this[int index]
        {
            get => list[index];
            set
            {
                if (!CheckWrite()) return;
                var previous = list[index];
                list[index] = value;
                Raise(new NetworkListEvent<T> { Type = NetworkListEvent<T>.EventType.Value, Index = index, Value = value, PreviousValue = previous });
            }
        }

        public void Add(T item)
        {
            if (!CheckWrite()) return;
            list.Add(item);
            Raise(new NetworkListEvent<T> { Type = NetworkListEvent<T>.EventType.Add, Index = list.Count - 1, Value = item });
        }

        public void Insert(int index, T item)
        {
            if (!CheckWrite()) return;
            list.Insert(index, item);
            Raise(new NetworkListEvent<T> { Type = NetworkListEvent<T>.EventType.Insert, Index = index, Value = item });
        }

        public bool Remove(T item)
        {
            if (!CheckWrite()) return false;
            int index = list.IndexOf(item);
            if (index < 0) return false;
            list.RemoveAt(index);
            Raise(new NetworkListEvent<T> { Type = NetworkListEvent<T>.EventType.Remove, Index = index, Value = item });
            return true;
        }

        public void RemoveAt(int index)
        {
            if (!CheckWrite()) return;
            var value = list[index];
            list.RemoveAt(index);
            Raise(new NetworkListEvent<T> { Type = NetworkListEvent<T>.EventType.RemoveAt, Index = index, Value = value });
        }

        public void Clear()
        {
            if (!CheckWrite()) return;
            list.Clear();
            dirtyEvents.Clear();
            Raise(new NetworkListEvent<T> { Type = NetworkListEvent<T>.EventType.Clear });
        }

        public bool Contains(T item) => list.Contains(item);
        public int IndexOf(T item) => list.IndexOf(item);
        public void SetDirty() => SetDirty(true);

        public List<T>.Enumerator GetEnumerator() => list.GetEnumerator();
        IEnumerator<T> IEnumerable<T>.GetEnumerator() => list.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => list.GetEnumerator();

        void Raise(NetworkListEvent<T> e)
        {
            if (IsLive) dirtyEvents.Add(e);
            SetDirty(true);
            OnListChanged?.Invoke(e);
        }

        public override bool IsDirty() => base.IsDirty() || dirtyEvents.Count > 0;
        public override void ResetDirty() { base.ResetDirty(); dirtyEvents.Clear(); }

        public override void WriteField(FastBufferWriter writer)
        {
            var w = writer.W;
            w.WriteVarUInt((ulong)list.Count);
            for (int i = 0; i < list.Count; i++) NetSerializer<T>.Write(w, list[i]);
        }

        public override void ReadField(FastBufferReader reader)
        {
            var r = reader.R;
            int n = (int)r.ReadVarUInt();
            list.Clear();
            for (int i = 0; i < n; i++) list.Add(NetSerializer<T>.Read(r));
        }

        public override void WriteDelta(FastBufferWriter writer)
        {
            var w = writer.W;
            // A dirty mark with no events (SetDirty by hand) or a long backlog: send the whole list.
            if (dirtyEvents.Count == 0 || dirtyEvents.Count > list.Count + 8)
            {
                w.WriteVarUInt(1);
                w.WriteByte((byte)NetworkListEvent<T>.EventType.Full);
                WriteField(writer);
                return;
            }
            w.WriteVarUInt((ulong)dirtyEvents.Count);
            for (int i = 0; i < dirtyEvents.Count; i++)
            {
                var e = dirtyEvents[i];
                w.WriteByte((byte)e.Type);
                switch (e.Type)
                {
                    case NetworkListEvent<T>.EventType.Add: NetSerializer<T>.Write(w, e.Value); break;
                    case NetworkListEvent<T>.EventType.Insert:
                    case NetworkListEvent<T>.EventType.Value: w.WriteVarUInt((ulong)e.Index); NetSerializer<T>.Write(w, e.Value); break;
                    case NetworkListEvent<T>.EventType.Remove:
                    case NetworkListEvent<T>.EventType.RemoveAt: w.WriteVarUInt((ulong)e.Index); break;
                    case NetworkListEvent<T>.EventType.Clear: break;
                }
            }
        }

        public override void ReadDelta(FastBufferReader reader, bool keepDirtyDelta)
        {
            var r = reader.R;
            int n = (int)r.ReadVarUInt();
            for (int k = 0; k < n; k++)
            {
                var type = (NetworkListEvent<T>.EventType)r.ReadByte();
                var e = new NetworkListEvent<T> { Type = type };
                switch (type)
                {
                    case NetworkListEvent<T>.EventType.Add:
                        e.Value = NetSerializer<T>.Read(r); list.Add(e.Value); e.Index = list.Count - 1; break;
                    case NetworkListEvent<T>.EventType.Insert:
                        e.Index = (int)r.ReadVarUInt(); e.Value = NetSerializer<T>.Read(r);
                        list.Insert(Math.Min(e.Index, list.Count), e.Value); break;
                    case NetworkListEvent<T>.EventType.Value:
                        e.Index = (int)r.ReadVarUInt(); e.Value = NetSerializer<T>.Read(r);
                        if (e.Index < list.Count) { e.PreviousValue = list[e.Index]; list[e.Index] = e.Value; }
                        break;
                    case NetworkListEvent<T>.EventType.Remove:
                    case NetworkListEvent<T>.EventType.RemoveAt:
                        e.Index = (int)r.ReadVarUInt();
                        if (e.Index < list.Count) { e.Value = list[e.Index]; list.RemoveAt(e.Index); }
                        break;
                    case NetworkListEvent<T>.EventType.Clear: list.Clear(); break;
                    case NetworkListEvent<T>.EventType.Full: ReadField(reader); break;
                }
                if (keepDirtyDelta) dirtyEvents.Add(e);
                OnListChanged?.Invoke(e);
            }
            if (keepDirtyDelta) base.SetDirty(true);
        }

        public override void Dispose() { list.Clear(); dirtyEvents.Clear(); }
    }
}
