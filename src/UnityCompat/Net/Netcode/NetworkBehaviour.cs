using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace Unity.Netcode
{
    /// <summary>
    /// A script that takes part in replication. Unspawned (offline, or before the server spawns it) every
    /// network property reads "not networked": IsSpawned/IsOwner/IsServer/IsClient false, OwnerClientId 0, and
    /// NetworkVariables behave as plain local values. That is the path Bards' Play Offline relies on.
    /// </summary>
    public abstract class NetworkBehaviour : MonoBehaviour
    {
        NetworkObject cachedObject;
        internal List<NetworkVariableBase> NetworkVariableFields;
        internal ushort BehaviourIndex;

        public NetworkObject NetworkObject
        {
            get
            {
                if ((object)cachedObject != null && cachedObject) return cachedObject;
                cachedObject = go != null ? GetComponentInParent<NetworkObject>(true) : null;
                return cachedObject;
            }
        }
        public bool HasNetworkObject => NetworkObject != null;

        public NetworkManager NetworkManager
        {
            get
            {
                var no = NetworkObject;
                return no != null && no.IsSpawned && no.Manager != null ? no.Manager : NetworkManager.Singleton;
            }
        }

        public bool IsSpawned { get { var no = NetworkObject; return no != null && no.IsSpawned; } }
        public bool IsOwner { get { var no = NetworkObject; return no != null && no.IsSpawned && no.IsOwner; } }
        public bool IsLocalPlayer { get { var no = NetworkObject; return no != null && no.IsSpawned && no.IsLocalPlayer; } }
        public bool IsOwnedByServer { get { var no = NetworkObject; return no == null || no.IsOwnedByServer; } }
        public bool IsServer { get { var m = NetworkManager; return m != null && m.IsListening && m.IsServer; } }
        public bool IsClient { get { var m = NetworkManager; return m != null && m.IsListening && m.IsClient; } }
        public bool IsHost { get { var m = NetworkManager; return m != null && m.IsListening && m.IsHost; } }
        public bool HasAuthority => IsServer;
        public bool IsSessionOwner => IsServer;
        public ulong OwnerClientId { get { var no = NetworkObject; return no != null ? no.OwnerClientId : NetworkManager.ServerClientId; } }
        public ulong NetworkObjectId { get { var no = NetworkObject; return no != null ? no.NetworkObjectId : 0; } }
        public ushort NetworkBehaviourId => BehaviourIndex;

        public virtual void OnNetworkSpawn() { }
        public virtual void OnNetworkPostSpawn() { }
        public virtual void OnNetworkSessionSynchronized() { }
        public virtual void OnInSceneObjectsSpawned() { }
        public virtual void OnNetworkDespawn() { }
        public virtual void OnNetworkPreDespawn() { }
        public virtual void OnGainedOwnership() { }
        public virtual void OnLostOwnership() { }
        protected virtual void OnOwnershipChanged(ulong previous, ulong current) { }
        public virtual void OnNetworkObjectParentChanged(NetworkObject parentNetworkObject) { }
        protected virtual void OnSynchronize<T>(ref BufferSerializer<T> serializer) where T : IReaderWriter { }
        protected virtual void OnNetworkPreSpawn(ref NetworkManager networkManager) { }

        protected NetworkBehaviour GetNetworkBehaviour(ushort behaviourId) => NetworkObject != null ? NetworkObject.GetNetworkBehaviourAtOrderIndex(behaviourId) : null;
        protected NetworkObject GetNetworkObject(ulong networkId) => NetworkManager != null && NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(networkId, out var o) ? o : null;

        // ---- engine side ----

        /// <summary>Before OnNetworkSpawn: built-in behaviours (NetworkTransform) set themselves up here.</summary>
        internal virtual void InternalOnNetworkSpawn() { }
        internal virtual void InternalOnNetworkDespawn() { }
        internal void InvokeOwnershipChanged(ulong previous, ulong current)
        {
            try { OnOwnershipChanged(previous, current); } catch (Exception e) { Kettle.Log.Exception(e, GetType().Name + ".OnOwnershipChanged"); }
        }

        static readonly Dictionary<Type, FieldInfo[]> variableFields = new Dictionary<Type, FieldInfo[]>();
        internal static void ClearFieldCache() => variableFields.Clear();

        /// <summary>Finds this behaviour's NetworkVariable / NetworkList fields (base classes first, declaration order) and binds them.</summary>
        internal void InitializeVariables()
        {
            var fields = VariableFieldsOf(GetType());
            if (NetworkVariableFields == null) NetworkVariableFields = new List<NetworkVariableBase>(fields.Length);
            NetworkVariableFields.Clear();
            for (int i = 0; i < fields.Length; i++)
            {
                var v = (NetworkVariableBase)fields[i].GetValue(this);
                if (v == null)
                {
                    Kettle.Log.Warn($"[Netcode] {GetType().Name}.{fields[i].Name} is null at spawn (create NetworkVariables in a field initializer or Awake)");
                    NetworkVariableFields.Add(null);
                    continue;
                }
                v.Initialize(this);
                v.Index = i;
                v.Name = fields[i].Name;
                NetworkVariableFields.Add(v);
            }
        }

        internal static FieldInfo[] VariableFieldsOf(Type t)
        {
            if (variableFields.TryGetValue(t, out var r)) return r;
            var chain = new List<Type>();
            for (var x = t; x != null && x != typeof(NetworkBehaviour); x = x.BaseType) chain.Add(x);
            chain.Reverse();
            var list = new List<FieldInfo>();
            foreach (var x in chain)
            {
                var fs = x.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                Array.Sort(fs, (a, b) => a.MetadataToken.CompareTo(b.MetadataToken));
                foreach (var f in fs) if (typeof(NetworkVariableBase).IsAssignableFrom(f.FieldType)) list.Add(f);
            }
            r = list.ToArray();
            variableFields[t] = r;
            return r;
        }
    }
}
