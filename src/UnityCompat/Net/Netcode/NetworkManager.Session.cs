using System;
using System.Collections.Generic;
using Kettle.Compat.Net;
using Kettle.Net;
using Unity.Netcode.Components;
using UnityEngine;
using UnitySceneManager = UnityEngine.SceneManagement.SceneManager;
using LoadSceneMode = UnityEngine.SceneManagement.LoadSceneMode;
using Scene = UnityEngine.SceneManagement.Scene;

namespace Unity.Netcode
{
    /// <summary>Wire message kinds. Every LiteNetLib packet is one message: [kind byte][body].</summary>
    internal enum MsgType : byte
    {
        Approved = 1,           // S→C  ulong clientId, uint tickRate, double serverTime
        ClientList,             // S→C  varuint n, ulong ids…
        Synchronize,            // S→C  string activeScene        (then Spawn…, Transform…)
        SynchronizeEnd,         // S→C
        SynchronizeComplete,    // C→S
        LoadScene,              // S→C  uint eventId, string scene, byte mode   (then Spawn… for its in-scene objects)
        LoadSceneEnd,           // S→C  uint eventId
        LoadSceneComplete,      // C→S  uint eventId
        Spawn,                  // S→C  see WriteSpawn
        Despawn,                // S→C  ulong id, bool destroy
        Ownership,              // S→C  ulong id, ulong owner
        VarDelta,               // both ulong id, ushort behaviour, ushort variable, delta
        Rpc,                    // C→S  ulong id, ushort behaviour, uint rpc, byte sendTo, args
                                // S→C  ulong id, ushort behaviour, uint rpc, ulong sender, args
        Transform,              // both ulong id, ushort behaviour, NetworkTransform.State
        Time,                   // S→C  double serverTime
    }

    public partial class NetworkManager
    {
        /// <summary>The manager with a running session (or one shutting down), driven by NetSystems.</summary>
        internal static NetworkManager Running;

        IPeerTransport udp;
        bool pendingShutdown;
        readonly Dictionary<int, ulong> connToClient = new Dictionary<int, ulong>();
        readonly Dictionary<ulong, int> clientToConn = new Dictionary<ulong, int>();
        ulong nextClientId = 1, nextObjectId = 1;
        readonly List<NetworkObject> spawnOrder = new List<NetworkObject>();
        readonly List<NetworkVariableBase> dirtyVars = new List<NetworkVariableBase>(256);
        readonly List<NetworkTransform> transforms = new List<NetworkTransform>();
        readonly Dictionary<uint, GameObject> prefabsByHash = new Dictionary<uint, GameObject>();
        readonly Dictionary<uint, List<NetworkObject>> sceneCandidates = new Dictionary<uint, List<NetworkObject>>();
        readonly List<NetworkObject> scratchObjects = new List<NetworkObject>();
        readonly HashSet<uint> warnedRpcIds = new HashSet<uint>();

        double serverTimeBase, clientOffset, serverNow, rtt;

        /// <summary>Kettle: message counters for this session (diagnostics: --net-host / --net-join print them).</summary>
        internal struct Counters { public int VarsSent, VarsReceived, RpcsSent, RpcsReceived, TransformsSent, TransformsReceived, Spawns, Despawns; }
        internal Counters Stats;
        /// <summary>Kettle: log the first delta of each variable and the first call of each RPC from each sender that arrives (diagnostics).</summary>
        internal static bool TraceFirstMessages;
        readonly HashSet<NetworkVariableBase> tracedVars = new HashSet<NetworkVariableBase>();
        readonly HashSet<(uint rpc, ulong sender)> tracedRpcs = new HashSet<(uint, ulong)>();
        bool timeSynced;
        int lastTick = int.MinValue;
        double connectStarted;

        void ResetSession()
        {
            connToClient.Clear(); clientToConn.Clear();
            connectedClients.Clear(); connectedIds.Clear(); connectedList.Clear();
            spawnOrder.Clear(); dirtyVars.Clear(); transforms.Clear(); sceneCandidates.Clear();
            SpawnManager.SpawnedObjects.Clear(); SpawnManager.SpawnedObjectsList.Clear();
            nextClientId = 1; nextObjectId = 1;
            timeSynced = false; clientOffset = 0; rtt = 0; serverNow = 0; lastTick = int.MinValue;
            IsApproved = false; IsConnectedClient = false; DisconnectReason = "";
            SceneManager = new NetworkSceneManager(this);
            NetworkTickSystem = new NetworkTickSystem(Math.Max(1u, NetworkConfig.TickRate), 0, 0);
            connectStarted = Time.realtimeSinceStartupAsDouble;
            pendingShutdown = false;
            Stats = default;
            tracedVars.Clear(); tracedRpcs.Clear();
        }

        // =====================================================================================
        // Player-loop entry points (NetSystems)
        // =====================================================================================

        /// <summary>EarlyUpdate: receive, scene events, apply remote transforms.</summary>
        internal void NetworkEarlyUpdate()
        {
            if (pendingShutdown) { ShutdownInternal(); return; }
            if (!IsListening) return;
            UpdateTime();
            udp?.Poll();
            if (pendingShutdown || !IsListening) return;
            UpdateTime();
            if (IsServer) ProcessSceneEvents();
            double renderTime = serverNow - InterpolationDelay;
            for (int i = 0; i < transforms.Count; i++)
            {
                var nt = transforms[i];
                if ((object)nt != null && nt && !nt.CanCommitToTransform) nt.ApplyRemote(renderTime);
            }
        }

        /// <summary>End of frame: on each new network tick, send transforms and dirty variables.</summary>
        internal void NetworkEndOfFrame()
        {
            if (!IsListening || pendingShutdown) return;
            UpdateTime();
            int tick = NetworkTickSystem.ServerTime.Tick;
            if (tick == lastTick) return;
            bool first = lastTick == int.MinValue;
            lastTick = tick;
            SendTransforms(first);
            FlushDirty();
            if (IsServer && tick % 3 == 0) SendTimeToClients();
            NetworkTickSystem.RaiseTick();
        }

        double InterpolationDelay => 2.0 / Math.Max(1u, NetworkConfig.TickRate) + 0.03 + rtt * 0.25;

        void UpdateTime()
        {
            double real = Time.realtimeSinceStartupAsDouble;
            if (IsServer) { serverNow = real - serverTimeBase; rtt = 0; }
            else
            {
                rtt = udp != null ? udp.RoundTripSeconds(0) : 0;
                serverNow = timeSynced ? real + clientOffset : 0;
            }
            NetworkTickSystem.ServerTime = new NetworkTime(NetworkTickSystem.TickRate, serverNow);
            NetworkTickSystem.LocalTime = new NetworkTime(NetworkTickSystem.TickRate, IsServer ? serverNow : serverNow + rtt);
        }

        void SyncClock(double serverTimeSent)
        {
            double real = Time.realtimeSinceStartupAsDouble;
            double half = (udp != null ? udp.RoundTripSeconds(0) : 0) * 0.5;
            double measured = serverTimeSent + half - real;
            if (!timeSynced || Math.Abs(measured - clientOffset) > 0.25) clientOffset = measured;
            else clientOffset += (measured - clientOffset) * 0.05;
            timeSynced = true;
        }

        void ShutdownInternal()
        {
            bool wasServer = IsServer, wasClient = IsClient, wasHost = IsHost, wasListening = IsListening;
            ShutdownInProgress = true;
            pendingShutdown = false;
            if (wasListening)
            {
                // Despawn everything; objects spawned at runtime go away, in-scene ones stay (unspawned) like NGO.
                scratchObjects.Clear();
                scratchObjects.AddRange(spawnOrder);
                for (int i = scratchObjects.Count - 1; i >= 0; i--)
                {
                    var no = scratchObjects[i];
                    if ((object)no == null) continue;
                    bool dynamic = !no.sceneObject;
                    LocalDespawn(no);
                    if (dynamic && no) Destroy(no.gameObject);
                }
                scratchObjects.Clear();
            }
            udp?.Shutdown();
            udp = null;
            TransportOverride = null;
            try { SessionEnded?.Invoke(); } catch (Exception e) { Kettle.Log.Exception(e, "[Netcode] session ended"); }
            ResetSessionTables();
            IsListening = false; IsServer = false; IsClient = false; IsConnectedClient = false; IsApproved = false;
            LocalClientId = ServerClientId;
            LocalClient = null;
            if (Running == this) Running = null;
            if (wasListening) Kettle.Log.Info($"[Netcode] {(wasHost ? "Host" : wasServer ? "Server" : "Client")} stopped.");
            try
            {
                if (wasClient) OnClientStopped?.Invoke(wasHost);
            }
            catch (Exception e) { Kettle.Log.Exception(e, "NetworkManager.OnClientStopped"); }
            try
            {
                if (wasServer) OnServerStopped?.Invoke(wasHost);
            }
            catch (Exception e) { Kettle.Log.Exception(e, "NetworkManager.OnServerStopped"); }
            ShutdownInProgress = false;
        }

        void ResetSessionTables()
        {
            connToClient.Clear(); clientToConn.Clear();
            connectedClients.Clear(); connectedIds.Clear(); connectedList.Clear();
            spawnOrder.Clear(); dirtyVars.Clear(); transforms.Clear(); sceneCandidates.Clear();
            SpawnManager.SpawnedObjects.Clear(); SpawnManager.SpawnedObjectsList.Clear();
        }

        // =====================================================================================
        // Transport events
        // =====================================================================================

        void OnTransportConnected(int conn)
        {
            if (!IsServer) return; // a client waits for Approved
            // Anything already dirty goes to the existing clients first, so the snapshot below is not followed by stale deltas.
            FlushDirty();
            ulong id = nextClientId++;
            connToClient[conn] = id;
            clientToConn[id] = conn;
            AddClient(id);
            Kettle.Log.Info($"[Netcode] Client {id} connected.");

            var w = Begin(MsgType.Approved);
            w.WriteULong(id);
            w.WriteUInt(NetworkTickSystem.TickRate);
            UpdateTime();
            w.WriteDouble(serverNow);
            SendAndReturn(id, w, NetDelivery.Reliable);
            BroadcastClientList();

            // Scene synchronization: the active scene, then every spawned object (and transform poses), then the end marker.
            string scene = UnitySceneManager.GetActiveScene().name;
            SceneManager.Raise(SceneEventType.Synchronize, scene, LoadSceneMode.Single, id);
            w = Begin(MsgType.Synchronize);
            w.WriteString(scene);
            SendAndReturn(id, w, NetDelivery.Reliable);
            for (int i = 0; i < spawnOrder.Count; i++) SendSpawn(spawnOrder[i], id);
            for (int i = 0; i < transforms.Count; i++)
            {
                var nt = transforms[i];
                if ((object)nt == null || !nt) continue;
                var s = nt.CurrentState(serverNow, teleport: true);
                SendTransformState(nt, s, id);
            }
            SendAndReturn(id, Begin(MsgType.SynchronizeEnd), NetDelivery.Reliable);
            SpawnDefaultPlayer(id);
            RaiseClientConnected(id);
        }

        /// <summary>NGO's default: with a PlayerPrefab set, every approved client (the host's own included) gets an instance
        /// spawned as its player object before OnClientConnectedCallback. Games that spawn their own players leave
        /// PlayerPrefab empty. (Connection approval callbacks are not yet: every client is approved with a player.)</summary>
        void SpawnDefaultPlayer(ulong clientId)
        {
            var prefab = NetworkConfig.PlayerPrefab;
            if (prefab == null) return;
            try
            {
                var go = UnityEngine.Object.Instantiate(prefab);
                var no = go.GetComponent<NetworkObject>();
                if (no == null) { Kettle.Log.Error($"[Netcode] PlayerPrefab '{prefab.name}' has no NetworkObject."); UnityEngine.Object.Destroy(go); return; }
                no.SpawnAsPlayerObject(clientId);
            }
            catch (Exception e) { Kettle.Log.Exception(e, "[Netcode] spawning the player prefab"); }
        }

        void OnTransportDisconnected(int conn, string reason)
        {
            if (IsServer)
            {
                if (!connToClient.TryGetValue(conn, out ulong id)) return;
                connToClient.Remove(conn);
                clientToConn.Remove(id);
                var client = connectedClients.TryGetValue(id, out var c) ? c : null;
                RemoveClient(id);
                Kettle.Log.Info($"[Netcode] Client {id} disconnected ({reason}).");
                if (SceneManager.loadInProgress && SceneManager.waitingFor.Remove(id)) CheckLoadEventDone();
                if (client != null)
                {
                    scratchObjects.Clear();
                    scratchObjects.AddRange(client.ownedObjects);
                    foreach (var no in scratchObjects)
                    {
                        if (!no || !no.spawnedFlag) continue;
                        if (no.DontDestroyWithOwner) ServerChangeOwnership(no, ServerClientId);
                        else ServerDespawn(no, true);
                    }
                    scratchObjects.Clear();
                }
                BroadcastClientList();
                RaiseClientDisconnected(id);
                return;
            }

            // client side: the server went away (or we never got in)
            DisconnectReason = reason;
            bool joined = IsApproved;
            Kettle.Log.Info(joined ? $"[Netcode] Disconnected from the server ({reason})." : $"[Netcode] Could not connect ({reason}).");
            if (!joined)
            {
                try { ClientJoinResult?.Invoke(false, reason); } catch (Exception e) { Kettle.Log.Exception(e); }
                RaiseTransportFailure();
            }
            RaiseClientDisconnected(LocalClientId);
            Shutdown();
        }

        void OnTransportReceived(int conn, NetReader r, NetDelivery delivery)
        {
            var type = (MsgType)r.ReadByte();
            if (IsServer)
            {
                if (!connToClient.TryGetValue(conn, out ulong sender)) return;
                switch (type)
                {
                    case MsgType.SynchronizeComplete:
                        SceneManager.Raise(SceneEventType.SynchronizeComplete, UnitySceneManager.GetActiveScene().name, LoadSceneMode.Single, sender);
                        break;
                    case MsgType.LoadSceneComplete:
                        {
                            uint ev = r.ReadUInt();
                            var sm = SceneManager;
                            if (!sm.loadInProgress || ev != sm.activeEventId) break;
                            sm.Raise(SceneEventType.LoadComplete, sm.activeScene, sm.activeMode, sender);
                            if (sm.waitingFor.Remove(sender)) sm.completed.Add(sender);
                            CheckLoadEventDone();
                            break;
                        }
                    case MsgType.VarDelta: ReceiveVarDelta(r, sender); break;
                    case MsgType.Rpc: ServerReceiveRpc(r, sender, delivery); break;
                    case MsgType.Transform: ReceiveTransform(r, sender, delivery); break;
                    default: Kettle.Log.Warn($"[Netcode] Server got unexpected message {type} from client {sender}"); break;
                }
                return;
            }

            switch (type)
            {
                case MsgType.Approved:
                    LocalClientId = r.ReadULong();
                    uint tickRate = r.ReadUInt();
                    double st = r.ReadDouble();
                    NetworkTickSystem = new NetworkTickSystem(tickRate, 0, 0);
                    SyncClock(st);
                    UpdateTime();
                    IsApproved = true;
                    IsConnectedClient = true;
                    LocalClient = new NetworkClient { ClientId = LocalClientId, IsConnected = true, IsApproved = true };
                    BuildPrefabTable();
                    Kettle.Log.Info($"[Netcode] Approved as client {LocalClientId}.");
                    break;
                case MsgType.ClientList:
                    {
                        int n = (int)r.ReadVarUInt();
                        connectedIds.Clear();
                        for (int i = 0; i < n; i++) connectedIds.Add(r.ReadULong());
                        break;
                    }
                case MsgType.Synchronize:
                    {
                        string scene = r.ReadString();
                        SceneManager.Raise(SceneEventType.Synchronize, scene, LoadSceneMode.Single, LocalClientId);
                        if (UnitySceneManager.GetActiveScene().name != scene) LoadSceneLocally(scene, LoadSceneMode.Single);
                        else CollectSceneCandidates(null);
                        break;
                    }
                case MsgType.SynchronizeEnd:
                    SendAndReturn(ServerClientId, Begin(MsgType.SynchronizeComplete), NetDelivery.Reliable);
                    SceneManager.Raise(SceneEventType.SynchronizeComplete, UnitySceneManager.GetActiveScene().name, LoadSceneMode.Single, LocalClientId);
                    for (int i = 0; i < spawnOrder.Count; i++)
                    {
                        var bs = spawnOrder[i].ChildBehaviours;
                        for (int k = 0; k < bs.Count; k++)
                            try { bs[k].OnNetworkSessionSynchronized(); } catch (Exception e) { Kettle.Log.Exception(e, bs[k].GetType().Name + ".OnNetworkSessionSynchronized"); }
                    }
                    RaiseClientConnected(LocalClientId);
                    try { ClientJoinResult?.Invoke(true, null); } catch (Exception e) { Kettle.Log.Exception(e); }
                    break;
                case MsgType.LoadScene:
                    {
                        uint ev = r.ReadUInt();
                        string scene = r.ReadString();
                        var mode = (LoadSceneMode)r.ReadByte();
                        SceneManager.Raise(SceneEventType.Load, scene, mode, LocalClientId);
                        LoadSceneLocally(scene, mode);
                        break;
                    }
                case MsgType.LoadSceneEnd:
                    {
                        uint ev = r.ReadUInt();
                        var w = Begin(MsgType.LoadSceneComplete);
                        w.WriteUInt(ev);
                        SendAndReturn(ServerClientId, w, NetDelivery.Reliable);
                        var scene = UnitySceneManager.GetActiveScene();
                        SceneManager.Raise(SceneEventType.LoadComplete, scene.name, LoadSceneMode.Single, LocalClientId);
                        break;
                    }
                case MsgType.Spawn: ClientReceiveSpawn(r); break;
                case MsgType.Despawn:
                    {
                        ulong id = r.ReadULong();
                        bool destroy = r.ReadBool();
                        if (!SpawnManager.SpawnedObjects.TryGetValue(id, out var no)) break;
                        LocalDespawn(no);
                        if (destroy && no) Destroy(no.gameObject);
                        break;
                    }
                case MsgType.Ownership:
                    {
                        ulong id = r.ReadULong();
                        ulong owner = r.ReadULong();
                        if (SpawnManager.SpawnedObjects.TryGetValue(id, out var no)) ApplyOwnership(no, owner);
                        break;
                    }
                case MsgType.VarDelta: ReceiveVarDelta(r, ServerClientId); break;
                case MsgType.Rpc: ClientReceiveRpc(r); break;
                case MsgType.Transform: ReceiveTransform(r, ServerClientId, delivery); break;
                case MsgType.Time: SyncClock(r.ReadDouble()); break;
                default: Kettle.Log.Warn($"[Netcode] Client got unexpected message {type}"); break;
            }
        }

        // =====================================================================================
        // Sending helpers
        // =====================================================================================

        static NetWriter Begin(MsgType t)
        {
            var w = NetWriter.Rent();
            w.WriteByte((byte)t);
            return w;
        }

        void Send(ulong clientId, NetWriter w, NetDelivery d)
        {
            if (udp == null) return;
            if (IsServer)
            {
                if (clientId == ServerClientId) return;   // never to ourselves
                if (clientToConn.TryGetValue(clientId, out int conn))
                {
                    if (d == NetDelivery.Unreliable && w.Length > udp.MaxUnreliableSize(conn)) d = NetDelivery.Reliable;
                    udp.Send(conn, w.Span, d);
                }
            }
            else
            {
                if (d == NetDelivery.Unreliable && w.Length > udp.MaxUnreliableSize(0)) d = NetDelivery.Reliable;
                udp.Send(0, w.Span, d);
            }
        }

        void SendAndReturn(ulong clientId, NetWriter w, NetDelivery d)
        {
            Send(clientId, w, d);
            NetWriter.Return(w);
        }

        void SendToClients(NetWriter w, NetDelivery d, ulong except)
        {
            for (int i = 0; i < connectedIds.Count; i++)
            {
                ulong id = connectedIds[i];
                if (id == ServerClientId || id == except) continue;
                Send(id, w, d);
            }
        }

        void BroadcastClientList()
        {
            var w = Begin(MsgType.ClientList);
            w.WriteVarUInt((ulong)connectedIds.Count);
            for (int i = 0; i < connectedIds.Count; i++) w.WriteULong(connectedIds[i]);
            SendToClients(w, NetDelivery.Reliable, ulong.MaxValue);
            NetWriter.Return(w);
        }

        void SendTimeToClients()
        {
            var w = Begin(MsgType.Time);
            w.WriteDouble(serverNow);
            SendToClients(w, NetDelivery.Unreliable, ulong.MaxValue);
            NetWriter.Return(w);
        }

        // =====================================================================================
        // Prefabs and in-scene objects
        // =====================================================================================

        void BuildPrefabTable()
        {
            prefabsByHash.Clear();
            try
            {
                foreach (var p in NetworkConfig.Prefabs.Prefabs)
                {
                    if (p == null) continue;
                    var target = p.Override == NetworkPrefabOverride.None ? p.Prefab : p.OverridingTargetPrefab;
                    EnsurePrefabHash(p.Prefab); EnsurePrefabHash(target);
                    uint hash = p.SourcePrefabGlobalObjectIdHash;
                    if (target != null && hash != 0) prefabsByHash[hash] = target;
                }
            }
            catch (Exception e) { Kettle.Log.Exception(e, "[Netcode] reading the prefab lists"); }
            if (NetworkConfig.PlayerPrefab != null)
            {
                EnsurePrefabHash(NetworkConfig.PlayerPrefab);
                var no = NetworkConfig.PlayerPrefab.GetComponent<NetworkObject>();
                if (no != null) prefabsByHash[no.GlobalObjectIdHash] = NetworkConfig.PlayerPrefab;
            }
        }

        /// <summary>Unity's editor stamps each prefab's NetworkObject with GlobalObjectIdHash; a prefab made elsewhere (a Kettle
        /// project, a hand-written file) has 0. Such a prefab gets one from its asset id (FNV-1a of guid and fileID), the
        /// same on every machine that has the project.</summary>
        static void EnsurePrefabHash(GameObject prefab)
        {
            var no = prefab != null ? prefab.GetComponent<NetworkObject>() : null;
            if (no == null || no.GlobalObjectIdHash != 0) return;
            if (!Kettle.Compat.Loading.AssetLoader.TryFindRef(prefab, out var guid, out var fileId)) return;
            uint h = 2166136261;
            foreach (char c in guid + ":" + fileId) { h ^= c; h *= 16777619; }
            no.GlobalObjectIdHash = h == 0 ? 1u : h;
        }

        GameObject ResolvePrefab(uint hash)
        {
            if (prefabsByHash.TryGetValue(hash, out var p) && p != null) return p;
            var resolver = Kettle.Compat.NetSystems.PrefabResolver;
            if (resolver != null)
            {
                p = resolver(hash);
                if (p != null) { prefabsByHash[hash] = p; return p; }
            }
            return null;
        }

        static void CollectNetworkObjects(Scene scene, List<NetworkObject> into)
        {
            if (!scene.IsValid()) return;
            foreach (var root in scene.GetRootGameObjects())
                if (root) into.AddRange(root.GetComponentsInChildren<NetworkObject>(true));
        }

        void SpawnInSceneObjectsOfLoadedScenes()
        {
            for (int i = 0; i < UnitySceneManager.sceneCount; i++) SpawnInSceneObjects(UnitySceneManager.GetSceneAt(i));
        }

        void SpawnInSceneObjects(Scene scene)
        {
            scratchObjects.Clear();
            CollectNetworkObjects(scene, scratchObjects);
            foreach (var no in scratchObjects)
                if (no && !no.spawnedFlag) ServerSpawn(no, ServerClientId, false, true, true);
            scratchObjects.Clear();
        }

        /// <summary>Client: in-scene NetworkObjects waiting to be matched with the server's spawns (by hash, hierarchy order).</summary>
        void CollectSceneCandidates(Scene? only)
        {
            sceneCandidates.Clear();
            scratchObjects.Clear();
            if (only.HasValue) CollectNetworkObjects(only.Value, scratchObjects);
            else for (int i = 0; i < UnitySceneManager.sceneCount; i++) CollectNetworkObjects(UnitySceneManager.GetSceneAt(i), scratchObjects);
            foreach (var no in scratchObjects)
            {
                if (!no || no.spawnedFlag) continue;
                if (!sceneCandidates.TryGetValue(no.GlobalObjectIdHash, out var list)) sceneCandidates[no.GlobalObjectIdHash] = list = new List<NetworkObject>();
                list.Add(no);
            }
            scratchObjects.Clear();
        }

        NetworkObject TakeSceneCandidate(uint hash)
        {
            if (!sceneCandidates.TryGetValue(hash, out var list)) return null;
            while (list.Count > 0)
            {
                var no = list[0];
                list.RemoveAt(0);
                if (no && !no.spawnedFlag) return no;
            }
            return null;
        }

        /// <summary>Despawns (locally, no messages) every spawned object outside DontDestroyOnLoad: a Single scene load is about to destroy them.</summary>
        void DespawnForSingleLoad()
        {
            scratchObjects.Clear();
            scratchObjects.AddRange(spawnOrder);
            for (int i = scratchObjects.Count - 1; i >= 0; i--)
            {
                var no = scratchObjects[i];
                if (!no) continue;
                var scene = no.gameObject.scene;
                if (scene.name == "DontDestroyOnLoad") continue;
                LocalDespawn(no);
            }
            scratchObjects.Clear();
        }

        void LoadSceneLocally(string scene, LoadSceneMode mode)
        {
            if (mode == LoadSceneMode.Single) DespawnForSingleLoad();
            Scene loaded;
            try { loaded = UnitySceneManager.LoadNow(UnitySceneManager.ResolvePath(scene), mode); }
            catch (Exception e) { Kettle.Log.Exception(e, "[Netcode] loading scene " + scene); return; }
            if (IsServer) SpawnInSceneObjects(loaded);
            else CollectSceneCandidates(loaded);
        }

        // =====================================================================================
        // Server scene events
        // =====================================================================================

        void ProcessSceneEvents()
        {
            var sm = SceneManager;
            if (sm.pendingScene != null)
            {
                string scene = sm.pendingScene;
                var mode = sm.pendingMode;
                sm.pendingScene = null;
                FlushDirty();
                uint ev = ++sm.eventCounter;
                sm.activeEventId = ev; sm.activeScene = scene; sm.activeMode = mode;
                sm.loadInProgress = true;
                sm.activeStarted = Time.realtimeSinceStartupAsDouble;
                sm.waitingFor.Clear(); sm.completed.Clear();
                for (int i = 0; i < connectedIds.Count; i++) if (connectedIds[i] != ServerClientId) sm.waitingFor.Add(connectedIds[i]);

                sm.Raise(SceneEventType.Load, scene, mode, ServerClientId);
                var w = Begin(MsgType.LoadScene);
                w.WriteUInt(ev); w.WriteString(scene); w.WriteByte((byte)mode);
                SendToClients(w, NetDelivery.Reliable, ulong.MaxValue);
                NetWriter.Return(w);

                LoadSceneLocally(scene, mode);   // spawns the scene's NetworkObjects (each sends its Spawn)

                w = Begin(MsgType.LoadSceneEnd);
                w.WriteUInt(ev);
                SendToClients(w, NetDelivery.Reliable, ulong.MaxValue);
                NetWriter.Return(w);

                sm.Raise(SceneEventType.LoadComplete, scene, mode, ServerClientId);
                sm.completed.Add(ServerClientId);
                CheckLoadEventDone();
            }
            if (sm.loadInProgress && Time.realtimeSinceStartupAsDouble - sm.activeStarted > Math.Max(1, NetworkConfig.LoadSceneTimeOut))
            {
                var timedOut = new List<ulong>(sm.waitingFor);
                sm.waitingFor.Clear();
                sm.loadInProgress = false;
                sm.Raise(SceneEventType.LoadEventCompleted, sm.activeScene, sm.activeMode, ServerClientId, new List<ulong>(sm.completed), timedOut);
            }
        }

        void CheckLoadEventDone()
        {
            var sm = SceneManager;
            if (!sm.loadInProgress || sm.waitingFor.Count > 0) return;
            sm.loadInProgress = false;
            sm.Raise(SceneEventType.LoadEventCompleted, sm.activeScene, sm.activeMode, ServerClientId, new List<ulong>(sm.completed), new List<ulong>());
        }

        // =====================================================================================
        // Spawning
        // =====================================================================================

        internal void ServerSpawn(NetworkObject no, ulong owner, bool asPlayer, bool sceneObject, bool destroyWithScene)
        {
            if (no == null) return;
            if (no.spawnedFlag) { Kettle.Log.Error($"[Netcode] '{no.name}' is already spawned."); return; }
            if (!sceneObject && no.GlobalObjectIdHash == 0) Kettle.Log.Warn($"[Netcode] '{no.name}' has no GlobalObjectIdHash; clients cannot find its prefab.");
            no.Manager = this;
            no.NetworkObjectId = nextObjectId++;
            no.OwnerClientId = owner;
            no.playerObject = asPlayer;
            no.sceneObject = sceneObject;
            no.destroyWithScene = destroyWithScene;
            no.Behaviours = null;
            RegisterSpawned(no);
            no.InvokeSpawn();
            no.ResetAllDirty();
            Stats.Spawns++;
            no.InvokeOnNetworkSpawn();
            if (!no.spawnedFlag) return;   // despawned inside OnNetworkSpawn
            for (int i = 0; i < connectedIds.Count; i++)
                if (connectedIds[i] != ServerClientId) SendSpawn(no, connectedIds[i]);
            no.ResetAllDirty();
        }

        void RegisterSpawned(NetworkObject no)
        {
            no.spawnedFlag = true;
            SpawnManager.SpawnedObjects[no.NetworkObjectId] = no;
            SpawnManager.SpawnedObjectsList.Add(no);
            spawnOrder.Add(no);
            if (connectedClients.TryGetValue(no.OwnerClientId, out var c))
            {
                c.ownedObjects.Add(no);
                if (no.playerObject) c.PlayerObject = no;
            }
            if (!IsServer && no.playerObject && no.OwnerClientId == LocalClientId && LocalClient != null) LocalClient.PlayerObject = no;
            var bs = no.ChildBehaviours;
            for (int i = 0; i < bs.Count; i++) if (bs[i] is NetworkTransform nt) transforms.Add(nt);
        }

        void SendSpawn(NetworkObject no, ulong clientId)
        {
            var w = Begin(MsgType.Spawn);
            WriteSpawn(w, no, clientId);
            SendAndReturn(clientId, w, NetDelivery.Reliable);
        }

        void WriteSpawn(NetWriter w, NetworkObject no, ulong forClient)
        {
            w.WriteULong(no.NetworkObjectId);
            w.WriteULong(no.OwnerClientId);
            w.WriteUInt(no.GlobalObjectIdHash);
            w.WriteByte((byte)((no.sceneObject ? 1 : 0) | (no.playerObject ? 2 : 0) | (no.destroyWithScene ? 4 : 0) | (no.DontDestroyWithOwner ? 8 : 0)));
            var t = no.transform;
            w.WriteRaw(t.position);
            w.WriteRaw(t.rotation);
            w.WriteRaw(t.localScale);
            var parent = t.parent != null ? t.parent.GetComponentInParent<NetworkObject>() : null;
            w.WriteULong(parent != null && parent.spawnedFlag ? parent.NetworkObjectId : 0);
            var bs = no.ChildBehaviours;
            w.WriteUShort((ushort)bs.Count);
            var fw = new FastBufferWriter(w);
            for (int i = 0; i < bs.Count; i++)
            {
                var vars = bs[i].NetworkVariableFields;
                int n = vars?.Count ?? 0;
                w.WriteUShort((ushort)n);
                for (int k = 0; k < n; k++)
                {
                    int at = w.ReserveLength();
                    var v = vars[k];
                    if (v != null && v.CanClientRead(forClient)) v.WriteField(fw);
                    w.PatchLength(at);
                }
            }
        }

        void ClientReceiveSpawn(NetReader r)
        {
            ulong id = r.ReadULong();
            ulong owner = r.ReadULong();
            uint hash = r.ReadUInt();
            byte flags = r.ReadByte();
            var pos = r.ReadRaw<Vector3>();
            var rot = r.ReadRaw<Quaternion>();
            var scale = r.ReadRaw<Vector3>();
            ulong parentId = r.ReadULong();
            bool scene = (flags & 1) != 0;
            if (SpawnManager.SpawnedObjects.ContainsKey(id)) { Kettle.Log.Warn($"[Netcode] Spawn for object {id}, which already exists."); return; }

            NetworkObject no;
            if (scene)
            {
                no = TakeSceneCandidate(hash);
                if (no == null) { Kettle.Log.Error($"[Netcode] No in-scene NetworkObject with GlobalObjectIdHash {hash} in the loaded scene."); return; }
                if (no.SynchronizeTransform) { no.transform.SetPositionAndRotation(pos, rot); no.transform.localScale = scale; }
            }
            else
            {
                var prefab = ResolvePrefab(hash);
                if (prefab == null) { Kettle.Log.Error($"[Netcode] No network prefab with GlobalObjectIdHash {hash} (add it to the NetworkPrefabsList, or set NetSystems.PrefabResolver)."); return; }
                var go = Instantiate(prefab, pos, rot);
                go.transform.localScale = scale;
                if (!go.activeSelf) go.SetActive(true);
                no = go.GetComponent<NetworkObject>();
                if (no == null) { Kettle.Log.Error($"[Netcode] Prefab '{prefab.name}' has no NetworkObject."); Destroy(go); return; }
            }
            if (parentId != 0 && SpawnManager.SpawnedObjects.TryGetValue(parentId, out var parent)) no.transform.SetParent(parent.transform, true);

            no.Manager = this;
            no.NetworkObjectId = id;
            no.OwnerClientId = owner;
            no.sceneObject = scene;
            no.playerObject = (flags & 2) != 0;
            no.destroyWithScene = (flags & 4) != 0;
            no.DontDestroyWithOwner = (flags & 8) != 0;
            no.Behaviours = null;
            RegisterSpawned(no);
            var bs = no.ChildBehaviours;
            for (int i = 0; i < bs.Count; i++) bs[i].InitializeVariables();

            // variable state
            int behaviourCount = r.ReadUShort();
            if (behaviourCount != bs.Count) Kettle.Log.Warn($"[Netcode] '{no.name}': {behaviourCount} NetworkBehaviours on the server, {bs.Count} here.");
            var fr = new FastBufferReader(r);
            int savedEnd = r.End;
            for (int i = 0; i < behaviourCount; i++)
            {
                int varCount = r.ReadUShort();
                var vars = i < bs.Count ? bs[i].NetworkVariableFields : null;
                for (int k = 0; k < varCount; k++)
                {
                    int len = r.ReadInt();
                    int end = r.Position + len;
                    var v = vars != null && k < vars.Count ? vars[k] : null;
                    if (v != null && len > 0)
                    {
                        r.End = end;
                        try { v.ReadField(fr); }
                        catch (Exception e) { Kettle.Log.Exception(e, $"[Netcode] reading {bs[i].GetType().Name}.{v.Name}"); }
                        r.End = savedEnd;
                    }
                    r.Position = end;
                }
            }
            no.ResetAllDirty();
            Stats.Spawns++;
            for (int i = 0; i < bs.Count; i++)
                try { bs[i].InternalOnNetworkSpawn(); } catch (Exception e) { Kettle.Log.Exception(e, bs[i].GetType().Name + ".InternalOnNetworkSpawn"); }
            no.InvokeOnNetworkSpawn();
        }

        internal void ServerDespawn(NetworkObject no, bool destroy)
        {
            var w = Begin(MsgType.Despawn);
            w.WriteULong(no.NetworkObjectId);
            w.WriteBool(destroy);
            SendToClients(w, NetDelivery.Reliable, ulong.MaxValue);
            NetWriter.Return(w);
            LocalDespawn(no);
            if (destroy && no) Destroy(no.gameObject);
        }

        /// <summary>Runs the despawn callbacks and forgets the object here (no messages).</summary>
        void LocalDespawn(NetworkObject no)
        {
            if (!no.spawnedFlag || no.despawning) return;
            Stats.Despawns++;
            no.despawning = true;
            try { no.InvokeDespawn(); }
            finally { no.despawning = false; }
            SpawnManager.SpawnedObjects.Remove(no.NetworkObjectId);
            SpawnManager.SpawnedObjectsList.Remove(no);
            spawnOrder.Remove(no);
            if (connectedClients.TryGetValue(no.OwnerClientId, out var c))
            {
                c.ownedObjects.Remove(no);
                if (c.PlayerObject == no) c.PlayerObject = null;
            }
            if (LocalClient != null && LocalClient.PlayerObject == no) LocalClient.PlayerObject = null;
            for (int i = transforms.Count - 1; i >= 0; i--)
                if ((object)transforms[i] == null || transforms[i].NetworkObjectRef == no) transforms.RemoveAt(i);
            no.spawnedFlag = false;
            no.playerObject = false;
            no.Manager = null;
        }

        /// <summary>A spawned object's GameObject is being destroyed (scene unload, Destroy). The server tells the clients.</summary>
        internal void OnSpawnedObjectDestroyed(NetworkObject no)
        {
            if (IsServer && IsListening && !ShutdownInProgress)
            {
                var w = Begin(MsgType.Despawn);
                w.WriteULong(no.NetworkObjectId);
                w.WriteBool(true);
                SendToClients(w, NetDelivery.Reliable, ulong.MaxValue);
                NetWriter.Return(w);
            }
            LocalDespawn(no);
        }

        internal void ServerChangeOwnership(NetworkObject no, ulong newOwner)
        {
            if (no.OwnerClientId == newOwner) return;
            var w = Begin(MsgType.Ownership);
            w.WriteULong(no.NetworkObjectId);
            w.WriteULong(newOwner);
            SendToClients(w, NetDelivery.Reliable, ulong.MaxValue);
            NetWriter.Return(w);
            ApplyOwnership(no, newOwner);
        }

        void ApplyOwnership(NetworkObject no, ulong newOwner)
        {
            ulong previous = no.OwnerClientId;
            if (previous == newOwner) return;
            if (connectedClients.TryGetValue(previous, out var pc)) { pc.ownedObjects.Remove(no); if (pc.PlayerObject == no) pc.PlayerObject = null; }
            no.OwnerClientId = newOwner;
            if (connectedClients.TryGetValue(newOwner, out var nc)) { nc.ownedObjects.Add(no); if (no.playerObject) nc.PlayerObject = no; }
            var bs = no.ChildBehaviours;
            for (int i = 0; i < bs.Count; i++)
            {
                var b = bs[i];
                if (b is NetworkTransform nt) nt.RefreshAuthority();
                try
                {
                    if (previous == LocalClientId) b.OnLostOwnership();
                    if (newOwner == LocalClientId) b.OnGainedOwnership();
                }
                catch (Exception e) { Kettle.Log.Exception(e, b.GetType().Name + " ownership callback"); }
                b.InvokeOwnershipChanged(previous, newOwner);
            }
        }

        // =====================================================================================
        // NetworkVariables
        // =====================================================================================

        internal void QueueDirty(NetworkVariableBase v)
        {
            v.Queued = true;
            dirtyVars.Add(v);
        }

        /// <summary>Sends every dirty variable this machine is allowed to write (deltas) and clears them.</summary>
        void FlushDirty()
        {
            if (dirtyVars.Count == 0) return;
            for (int i = 0; i < dirtyVars.Count; i++)
            {
                var v = dirtyVars[i];
                v.Queued = false;
                if (!v.IsDirty()) continue;
                var b = v.m_NetworkBehaviour;
                if (b == null || !b.IsSpawned || !v.CanClientWrite(LocalClientId)) { v.ResetDirty(); continue; }
                var no = b.NetworkObject;
                var w = Begin(MsgType.VarDelta);
                w.WriteULong(no.NetworkObjectId);
                w.WriteUShort(b.BehaviourIndex);
                w.WriteUShort((ushort)v.Index);
                v.WriteDelta(new FastBufferWriter(w));
                if (IsServer)
                {
                    for (int k = 0; k < connectedIds.Count; k++)
                    {
                        ulong id = connectedIds[k];
                        if (id != ServerClientId && v.CanClientRead(id)) Send(id, w, NetDelivery.Reliable);
                    }
                }
                else Send(ServerClientId, w, NetDelivery.Reliable);
                Stats.VarsSent++;
                NetWriter.Return(w);
                v.ResetDirty();
            }
            dirtyVars.Clear();
        }

        void ReceiveVarDelta(NetReader r, ulong sender)
        {
            int start = r.Position - 1;
            ulong id = r.ReadULong();
            int beh = r.ReadUShort();
            int index = r.ReadUShort();
            if (!SpawnManager.SpawnedObjects.TryGetValue(id, out var no)) return;
            var b = no.GetNetworkBehaviourAtOrderIndex((ushort)beh);
            var vars = b?.NetworkVariableFields;
            if (vars == null || index >= vars.Count || vars[index] == null) return;
            var v = vars[index];
            if (IsServer && !v.CanClientWrite(sender))
            {
                Kettle.Log.Warn($"[Netcode] Client {sender} tried to write {b.GetType().Name}.{v.Name} without permission.");
                return;
            }
            Stats.VarsReceived++;
            if (TraceFirstMessages && tracedVars.Add(v)) Kettle.Log.Info($"[Netcode] first {b.GetType().Name}.{v.Name} delta on '{no.name}' (#{id}) from client {sender}");
            try { v.ReadDelta(new FastBufferReader(r), false); }
            catch (Exception e) { Kettle.Log.Exception(e, $"[Netcode] applying {b.GetType().Name}.{v.Name}"); return; }
            if (!IsServer) return;
            // relay the same bytes to everyone else who may read it
            var w = NetWriter.Rent();
            w.WriteBytes(new ReadOnlySpan<byte>(r.Data, start, r.End - start));
            for (int k = 0; k < connectedIds.Count; k++)
            {
                ulong cid = connectedIds[k];
                if (cid != ServerClientId && cid != sender && v.CanClientRead(cid)) Send(cid, w, NetDelivery.Reliable);
            }
            NetWriter.Return(w);
        }

        // =====================================================================================
        // RPCs
        // =====================================================================================

        /// <summary>Does this machine run the body, and does anything go on the wire?</summary>
        internal void RpcRoute(NetworkBehaviour b, RpcRuntime.Info info, out bool local, out bool send)
        {
            ulong me = LocalClientId, owner = b.OwnerClientId;
            switch (info.SendTo)
            {
                case SendTo.Me: local = true; send = false; break;
                case SendTo.NotMe: local = false; send = true; break;
                case SendTo.Everyone: local = true; send = true; break;
                case SendTo.ClientsAndHost: local = IsClient; send = true; break;
                case SendTo.Server:
                case SendTo.Authority: local = IsServer; send = !IsServer; break;
                case SendTo.NotServer:
                case SendTo.NotAuthority: local = !IsServer && IsClient; send = true; break;
                case SendTo.Owner: local = owner == me; send = owner != me; break;
                case SendTo.NotOwner: local = owner != me; send = true; break;
                default:
                    Kettle.Log.NotYet("SendTo.SpecifiedInParams");
                    local = false; send = false; break;
            }
            if (send && IsServer && connectedIds.Count <= (IsHost ? 1 : 0)) send = false;   // nobody to send to
        }

        /// <summary>Is client k (k != server) a target of an RPC sent by `sender`?</summary>
        static bool ClientIsTarget(SendTo to, ulong sender, ulong owner, ulong k)
        {
            switch (to)
            {
                case SendTo.Owner: return k == owner;
                case SendTo.NotOwner: return k != owner;
                case SendTo.Server: case SendTo.Authority: return false;
                case SendTo.NotServer: case SendTo.NotAuthority: return true;
                case SendTo.Me: return k == sender;
                case SendTo.NotMe: return k != sender;
                case SendTo.Everyone: case SendTo.ClientsAndHost: return true;
                default: return false;
            }
        }

        bool ServerIsTarget(SendTo to, ulong sender, ulong owner)
        {
            switch (to)
            {
                case SendTo.Owner: return owner == ServerClientId;
                case SendTo.NotOwner: return owner != ServerClientId;
                case SendTo.Server: case SendTo.Authority: return true;
                case SendTo.NotServer: case SendTo.NotAuthority: return false;
                case SendTo.Me: return sender == ServerClientId;
                case SendTo.NotMe: return sender != ServerClientId;
                case SendTo.Everyone: return true;
                case SendTo.ClientsAndHost: return IsHost;
                default: return false;
            }
        }

        internal NetWriter BeginRpcMessage(NetworkBehaviour b, RpcRuntime.Info info)
        {
            var w = Begin(MsgType.Rpc);
            w.WriteULong(b.NetworkObjectId);
            w.WriteUShort(b.BehaviourIndex);
            w.WriteUInt(info.Id);
            if (IsServer) w.WriteULong(LocalClientId);
            else w.WriteByte((byte)info.SendTo);
            return w;
        }

        internal void EndRpcMessage(NetworkBehaviour b, RpcRuntime.Info info, NetWriter w)
        {
            var d = info.Delivery == RpcDelivery.Unreliable ? NetDelivery.Unreliable : NetDelivery.Reliable;
            Stats.RpcsSent++;
            if (!IsServer) { Send(ServerClientId, w, d); return; }
            ulong owner = b.OwnerClientId;
            for (int i = 0; i < connectedIds.Count; i++)
            {
                ulong k = connectedIds[i];
                if (k == ServerClientId) continue;
                if (ClientIsTarget(info.SendTo, LocalClientId, owner, k)) Send(k, w, d);
            }
        }

        void ServerReceiveRpc(NetReader r, ulong sender, NetDelivery delivery)
        {
            ulong id = r.ReadULong();
            ushort beh = r.ReadUShort();
            uint rpcId = r.ReadUInt();
            var to = (SendTo)r.ReadByte();
            int argsAt = r.Position;
            if (!SpawnManager.SpawnedObjects.TryGetValue(id, out var no)) return;
            var b = no.GetNetworkBehaviourAtOrderIndex(beh);
            if (b == null || !RpcRuntime.TryGet(rpcId, out var info) || !info.DeclaringType.IsInstanceOfType(b)) { WarnUnknownRpc(rpcId); return; }
            if (info.RequireOwnership && sender != no.OwnerClientId)
            {
                Kettle.Log.Warn($"[Netcode] Client {sender} called {info.Name} without owning '{no.name}'; dropped.");
                return;
            }
            ulong owner = no.OwnerClientId;
            // forward to the other target clients first (the local invoke below consumes the reader)
            NetWriter fw = null;
            for (int i = 0; i < connectedIds.Count; i++)
            {
                ulong k = connectedIds[i];
                if (k == ServerClientId || k == sender || !ClientIsTarget(to, sender, owner, k)) continue;
                if (fw == null)
                {
                    fw = Begin(MsgType.Rpc);
                    fw.WriteULong(id); fw.WriteUShort(beh); fw.WriteUInt(rpcId); fw.WriteULong(sender);
                    fw.WriteBytes(new ReadOnlySpan<byte>(r.Data, argsAt, r.End - argsAt));
                }
                Send(k, fw, delivery);
            }
            if (fw != null) NetWriter.Return(fw);
            if (ServerIsTarget(to, sender, owner)) InvokeRpc(b, info, r, sender);
        }

        void ClientReceiveRpc(NetReader r)
        {
            ulong id = r.ReadULong();
            ushort beh = r.ReadUShort();
            uint rpcId = r.ReadUInt();
            ulong sender = r.ReadULong();
            if (!SpawnManager.SpawnedObjects.TryGetValue(id, out var no)) return;
            var b = no.GetNetworkBehaviourAtOrderIndex(beh);
            if (b == null || !RpcRuntime.TryGet(rpcId, out var info) || !info.DeclaringType.IsInstanceOfType(b)) { WarnUnknownRpc(rpcId); return; }
            InvokeRpc(b, info, r, sender);
        }

        void InvokeRpc(NetworkBehaviour b, RpcRuntime.Info info, NetReader r, ulong sender)
        {
            Stats.RpcsReceived++;
            if (TraceFirstMessages && tracedRpcs.Add((info.Id, sender))) Kettle.Log.Info($"[Netcode] first {info.Name} on '{b.name}' (#{b.NetworkObjectId}) from client {sender}");
            try { info.Invoke(b, new FastBufferReader(r), new RpcParams { Receive = new RpcReceiveParams { SenderClientId = sender } }); }
            catch (Exception e) { Kettle.Log.Exception(e, $"{info.Name} on '{b.name}'"); }
        }

        void WarnUnknownRpc(uint rpcId)
        {
            if (warnedRpcIds.Add(rpcId)) Kettle.Log.Warn($"[Netcode] Received unknown RPC id {rpcId:X8} (is the RPC generator wired into the game build? see src/Kettle.Net/Generators).");
        }

        // =====================================================================================
        // NetworkTransform
        // =====================================================================================

        void SendTransforms(bool force)
        {
            for (int i = 0; i < transforms.Count; i++)
            {
                var nt = transforms[i];
                if ((object)nt == null || !nt || !nt.CanCommitToTransform) continue;
                if (!nt.TakeStateIfChanged(serverNow, force, out var s)) continue;
                if (IsServer) SendTransformState(nt, s, ulong.MaxValue);
                else SendTransformState(nt, s, ServerClientId);
            }
        }

        /// <summary>to = a client id, ServerClientId (client → server), or ulong.MaxValue (server → every client).</summary>
        void SendTransformState(NetworkTransform nt, in NetworkTransform.State s, ulong to)
        {
            var w = Begin(MsgType.Transform);
            w.WriteULong(nt.NetworkObjectRef.NetworkObjectId);
            w.WriteUShort(nt.BehaviourIndex);
            nt.WriteState(w, s);
            var d = nt.UseUnreliableDeltas && (s.Flags & NetworkTransform.State.Teleport) == 0 ? NetDelivery.Unreliable : NetDelivery.Reliable;
            if (to != ulong.MaxValue || connectedIds.Count > (IsHost ? 1 : 0)) Stats.TransformsSent++;
            if (to == ulong.MaxValue) SendToClients(w, d, ulong.MaxValue);
            else Send(to, w, d);
            NetWriter.Return(w);
        }

        void ReceiveTransform(NetReader r, ulong sender, NetDelivery delivery)
        {
            int start = r.Position - 1;
            ulong id = r.ReadULong();
            ushort beh = r.ReadUShort();
            if (!SpawnManager.SpawnedObjects.TryGetValue(id, out var no)) return;
            if (!(no.GetNetworkBehaviourAtOrderIndex(beh) is NetworkTransform nt)) return;
            var s = nt.ReadState(r);
            Stats.TransformsReceived++;
            if (IsServer)
            {
                // only the owner of an owner-authoritative transform may move it
                if (nt.IsServerAuthoritative() || no.OwnerClientId != sender) return;
                nt.PushState(s);
                var w = NetWriter.Rent();
                w.WriteBytes(new ReadOnlySpan<byte>(r.Data, start, r.End - start));
                SendToClients(w, delivery, sender);
                NetWriter.Return(w);
            }
            else if (!nt.CanCommitToTransform) nt.PushState(s);
        }
    }
}
