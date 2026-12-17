using System;
using System.Collections.Generic;
using UnityEngine;

namespace Unity.Netcode
{
    /// <summary>
    /// Identity of a replicated object. Field names mirror NGO's serialized fields so the YAML loader fills them
    /// (GlobalObjectIdHash is how a prefab or an in-scene object is found on the other machines).
    /// </summary>
    public sealed class NetworkObject : MonoBehaviour
    {
        [Flags] public enum OwnershipStatus { None = 0, Distributable = 1, Transferable = 2, RequestRequired = 4, SessionOwner = 8 }

        [HideInInspector, SerializeField] internal uint GlobalObjectIdHash;
        [HideInInspector, SerializeField] internal uint InScenePlacedSourceGlobalObjectIdHash;
        [HideInInspector, SerializeField] internal int DeferredDespawnTick;
        [SerializeField] internal OwnershipStatus Ownership = OwnershipStatus.Distributable;
        public bool AlwaysReplicateAsRoot;
        public bool SynchronizeTransform = true;
        public bool ActiveSceneSynchronization;
        public bool SceneMigrationSynchronization = true;
        public bool SpawnWithObservers = true;
        public bool DontDestroyWithOwner;
        public bool AutoObjectParentSync = true;
        public bool SyncOwnerTransformWhenParented = true;
        public bool AllowOwnerToParent;

        // ---- runtime state ----
        internal NetworkManager Manager;
        internal List<NetworkBehaviour> Behaviours;
        internal bool spawnedFlag;
        internal bool playerObject;
        internal bool sceneObject;
        internal bool destroyWithScene;
        internal bool despawning;

        public uint PrefabIdHash => GlobalObjectIdHash;
        public ulong NetworkObjectId { get; internal set; }
        public ulong OwnerClientId { get; internal set; }
        public bool IsSpawned => spawnedFlag;
        public bool IsPlayerObject => playerObject;
        public bool? IsSceneObject => spawnedFlag ? sceneObject : (bool?)null;
        public bool DestroyWithScene { get => destroyWithScene; set => destroyWithScene = value; }
        public NetworkManager NetworkManager => Manager != null ? Manager : NetworkManager.Singleton;
        public bool IsOwner => spawnedFlag && Manager != null && OwnerClientId == Manager.LocalClientId;
        public bool IsOwnedByServer => OwnerClientId == NetworkManager.ServerClientId;
        public bool IsLocalPlayer => playerObject && IsOwner;
        public bool HasOwnershipStatus(OwnershipStatus status) => (Ownership & status) != 0;
        public bool IsNetworkVisibleTo(ulong clientId) => true;

        /// <summary>Behaviours replicated by this object: NetworkBehaviours below it, not under a nested NetworkObject.</summary>
        internal List<NetworkBehaviour> ChildBehaviours
        {
            get
            {
                if (Behaviours != null) return Behaviours;
                Behaviours = new List<NetworkBehaviour>();
                foreach (var b in GetComponentsInChildren<NetworkBehaviour>(true))
                    if (b.NetworkObject == this) { b.BehaviourIndex = (ushort)Behaviours.Count; Behaviours.Add(b); }
                return Behaviours;
            }
        }
        public NetworkBehaviour GetNetworkBehaviourAtOrderIndex(ushort index) => index < ChildBehaviours.Count ? ChildBehaviours[index] : null;

        // ---- server API ----
        public void Spawn(bool destroyWithScene = false) => SpawnInternal(NetworkManager.ServerClientId, false, destroyWithScene);
        public void SpawnWithOwnership(ulong clientId, bool destroyWithScene = false) => SpawnInternal(clientId, false, destroyWithScene);
        public void SpawnAsPlayerObject(ulong clientId, bool destroyWithScene = false) => SpawnInternal(clientId, true, destroyWithScene);

        void SpawnInternal(ulong owner, bool asPlayer, bool withScene)
        {
            var m = NetworkManager.Singleton;
            if (m == null || !m.IsListening) { Kettle.Log.Error($"[Netcode] NetworkManager is not listening, start a server or host before spawning '{name}'."); return; }
            if (!m.IsServer) { Kettle.Log.Error($"[Netcode] Only the server can spawn NetworkObjects ('{name}')."); return; }
            m.ServerSpawn(this, owner, asPlayer, false, withScene);
        }

        public static NetworkObject InstantiateAndSpawn(GameObject networkPrefab, NetworkManager networkManager, ulong ownerClientId = NetworkManager.ServerClientId, bool destroyWithScene = false, bool isPlayerObject = false, bool forceOverride = false, Vector3 position = default, Quaternion rotation = default)
            => networkManager.SpawnManager.InstantiateAndSpawn(networkPrefab.GetComponent<NetworkObject>(), ownerClientId, destroyWithScene, isPlayerObject, forceOverride, position, rotation);
        public NetworkObject InstantiateAndSpawn(NetworkManager networkManager, ulong ownerClientId = NetworkManager.ServerClientId, bool destroyWithScene = false, bool isPlayerObject = false, bool forceOverride = false, Vector3 position = default, Quaternion rotation = default)
            => networkManager.SpawnManager.InstantiateAndSpawn(this, ownerClientId, destroyWithScene, isPlayerObject, forceOverride, position, rotation);

        public void Despawn(bool destroy = true)
        {
            if (!spawnedFlag) { Kettle.Log.Error($"[Netcode] Object '{name}' is not spawned."); return; }
            if (!Manager.IsServer) { Kettle.Log.Error("[Netcode] Only the server can despawn NetworkObjects."); return; }
            Manager.ServerDespawn(this, destroy);
        }

        public void ChangeOwnership(ulong newOwnerClientId)
        {
            if (!spawnedFlag || Manager == null || !Manager.IsServer) { Kettle.Log.Error("[Netcode] Only the server can change ownership of a spawned object."); return; }
            Manager.ServerChangeOwnership(this, newOwnerClientId);
        }
        public void RemoveOwnership() => ChangeOwnership(NetworkManager.ServerClientId);

        public bool TrySetParent(Transform parent, bool worldPositionStays = true) { transform.SetParent(parent, worldPositionStays); return true; }
        public bool TrySetParent(GameObject parent, bool worldPositionStays = true) => TrySetParent(parent != null ? parent.transform : null, worldPositionStays);
        public bool TrySetParent(NetworkObject parent, bool worldPositionStays = true) => TrySetParent(parent != null ? parent.transform : null, worldPositionStays);
        public bool TryRemoveParent(bool worldPositionStays = true) => TrySetParent((Transform)null, worldPositionStays);
        public void NetworkShow(ulong clientId) => Kettle.Log.NotYet("NetworkObject.NetworkShow");
        public void NetworkHide(ulong clientId) => Kettle.Log.NotYet("NetworkObject.NetworkHide");
        public void DeferDespawn(int tickOffset, bool destroy = true) => Despawn(destroy);

        // ---- engine side ----
        internal void InvokeSpawn()
        {
            var bs = ChildBehaviours;
            for (int i = 0; i < bs.Count; i++) bs[i].InitializeVariables();
            for (int i = 0; i < bs.Count; i++)
                try { bs[i].InternalOnNetworkSpawn(); } catch (Exception e) { Kettle.Log.Exception(e, bs[i].GetType().Name + ".InternalOnNetworkSpawn"); }
        }

        internal void InvokeOnNetworkSpawn()
        {
            var bs = ChildBehaviours;
            for (int i = 0; i < bs.Count; i++)
                try { bs[i].OnNetworkSpawn(); } catch (Exception e) { Kettle.Log.Exception(e, bs[i].GetType().Name + ".OnNetworkSpawn"); }
            for (int i = 0; i < bs.Count; i++)
                try { bs[i].OnNetworkPostSpawn(); } catch (Exception e) { Kettle.Log.Exception(e, bs[i].GetType().Name + ".OnNetworkPostSpawn"); }
        }

        internal void InvokeDespawn()
        {
            var bs = ChildBehaviours;
            for (int i = 0; i < bs.Count; i++)
                try { bs[i].OnNetworkPreDespawn(); } catch (Exception e) { Kettle.Log.Exception(e, bs[i].GetType().Name + ".OnNetworkPreDespawn"); }
            for (int i = 0; i < bs.Count; i++)
                try { bs[i].OnNetworkDespawn(); } catch (Exception e) { Kettle.Log.Exception(e, bs[i].GetType().Name + ".OnNetworkDespawn"); }
            for (int i = 0; i < bs.Count; i++)
                try { bs[i].InternalOnNetworkDespawn(); } catch (Exception e) { Kettle.Log.Exception(e, bs[i].GetType().Name + ".InternalOnNetworkDespawn"); }
        }

        internal void ResetAllDirty()
        {
            var bs = ChildBehaviours;
            for (int i = 0; i < bs.Count; i++)
            {
                var vars = bs[i].NetworkVariableFields;
                if (vars == null) continue;
                for (int k = 0; k < vars.Count; k++) vars[k]?.ResetDirty();
            }
        }

        void OnDestroy()
        {
            if (spawnedFlag && Manager != null) Manager.OnSpawnedObjectDestroyed(this);
        }
    }
}
