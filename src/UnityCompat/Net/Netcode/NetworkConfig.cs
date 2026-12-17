using System;
using System.Collections.Generic;
using UnityEngine;

namespace Unity.Netcode
{
    public enum NetworkTopologyTypes { ClientServer, DistributedAuthority }
    public enum LogLevel { Developer, Normal, Error, Nothing }
    public enum NetworkPrefabOverride { None, Prefab, Hash }

    /// <summary>NetworkManager's serialized settings (field names as in the scene YAML).</summary>
    [Serializable]
    public class NetworkConfig
    {
        public ushort ProtocolVersion;
        public NetworkTransport NetworkTransport;
        public GameObject PlayerPrefab;
        public NetworkPrefabs Prefabs = new NetworkPrefabs();
        public uint TickRate = 30;
        public int ClientConnectionBufferTimeout = 10;
        public bool ConnectionApproval;
        public byte[] ConnectionData = Array.Empty<byte>();
        public bool EnableTimeResync;
        public int TimeResyncInterval = 30;
        public bool EnsureNetworkVariableLengthSafety;
        public bool EnableSceneManagement = true;
        public bool ForceSamePrefabs = true;
        public bool RecycleNetworkIds = true;
        public float NetworkIdRecycleDelay = 120f;
        public int RpcHashSize;
        public int LoadSceneTimeOut = 120;
        public float SpawnTimeout = 10f;
        public bool EnableNetworkLogs = true;
        public NetworkTopologyTypes NetworkTopology;
        public bool UseCMBService;
        public bool AutoSpawnPlayerPrefabClientSide = true;
        public bool NetworkProfilingMetrics = true;
        public List<NetworkPrefab> OldPrefabList = new List<NetworkPrefab>();
    }

    [Serializable]
    public class NetworkPrefabs
    {
        public List<NetworkPrefabsList> NetworkPrefabsLists = new List<NetworkPrefabsList>();
        [NonSerialized] readonly List<NetworkPrefab> runtimeAdded = new List<NetworkPrefab>();

        /// <summary>All prefabs: the lists' entries plus any added at runtime.</summary>
        public IReadOnlyList<NetworkPrefab> Prefabs
        {
            get
            {
                var all = new List<NetworkPrefab>();
                foreach (var l in NetworkPrefabsLists) if (l != null && l.List != null) all.AddRange(l.List);
                all.AddRange(runtimeAdded);
                return all;
            }
        }
        public bool Add(NetworkPrefab prefab) { runtimeAdded.Add(prefab); return true; }
        public void Remove(GameObject prefab) => runtimeAdded.RemoveAll(p => p.Prefab == prefab);
        public bool Contains(GameObject prefab)
        {
            foreach (var p in Prefabs) if (p.Prefab == prefab) return true;
            return false;
        }
    }

    [Serializable]
    public class NetworkPrefab
    {
        public NetworkPrefabOverride Override;
        public GameObject Prefab;
        public GameObject SourcePrefabToOverride;
        public uint SourceHashToOverride;
        public GameObject OverridingTargetPrefab;

        public uint SourcePrefabGlobalObjectIdHash
        {
            get
            {
                if (Override == NetworkPrefabOverride.Hash) return SourceHashToOverride;
                var src = Override == NetworkPrefabOverride.Prefab ? SourcePrefabToOverride : Prefab;
                var no = src != null ? src.GetComponent<NetworkObject>() : null;
                return no != null ? no.GlobalObjectIdHash : 0;
            }
        }
        public uint TargetPrefabGlobalObjectIdHash
        {
            get
            {
                var dst = Override == NetworkPrefabOverride.None ? Prefab : OverridingTargetPrefab;
                var no = dst != null ? dst.GetComponent<NetworkObject>() : null;
                return no != null ? no.GlobalObjectIdHash : 0;
            }
        }
    }

    /// <summary>A prefab list asset (DefaultNetworkPrefabs.asset).</summary>
    public class NetworkPrefabsList : ScriptableObject
    {
        public bool IsDefault;
        [SerializeField] internal List<NetworkPrefab> List = new List<NetworkPrefab>();
        public IReadOnlyList<NetworkPrefab> PrefabList => List;
        public void Add(NetworkPrefab prefab) => List.Add(prefab);
        public void Remove(NetworkPrefab prefab) => List.Remove(prefab);
    }
}
