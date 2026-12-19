using System;
using System.Collections.Generic;
using Kettle.Net;
using Unity.Netcode.Transports.UTP;
using UnityEngine;

namespace Unity.Netcode
{
    public enum ConnectionEvent { ClientConnected, PeerConnected, ClientDisconnected, PeerDisconnected }
    public struct ConnectionEventData
    {
        public ConnectionEvent EventType;
        public ulong ClientId;
        public IReadOnlyList<ulong> PeerClientIds;
    }

    public class NetworkClient
    {
        public bool IsConnected { get; internal set; }
        public bool IsApproved { get; internal set; }
        public ulong ClientId;
        public NetworkObject PlayerObject;
        public List<NetworkObject> OwnedObjects => ownedObjects;
        internal readonly List<NetworkObject> ownedObjects = new List<NetworkObject>();
    }

    public class NetworkSpawnManager
    {
        readonly NetworkManager manager;
        internal NetworkSpawnManager(NetworkManager manager) { this.manager = manager; }
        public readonly Dictionary<ulong, NetworkObject> SpawnedObjects = new Dictionary<ulong, NetworkObject>();
        public readonly HashSet<NetworkObject> SpawnedObjectsList = new HashSet<NetworkObject>();

        public NetworkObject GetPlayerNetworkObject(ulong clientId)
        {
            foreach (var o in SpawnedObjectsList) if (o.IsPlayerObject && o.OwnerClientId == clientId) return o;
            return null;
        }
        public NetworkObject GetLocalPlayerObject() => GetPlayerNetworkObject(manager.LocalClientId);
        public NetworkObject[] GetClientOwnedObjects(ulong clientId)
        {
            var list = new List<NetworkObject>();
            foreach (var o in SpawnedObjectsList) if (o.OwnerClientId == clientId) list.Add(o);
            return list.ToArray();
        }
        public NetworkObject InstantiateAndSpawn(NetworkObject networkPrefab, ulong ownerClientId = NetworkManager.ServerClientId, bool destroyWithScene = false, bool isPlayerObject = false, bool forceOverride = false, Vector3 position = default, Quaternion rotation = default)
        {
            if (!manager.IsServer) { Kettle.Log.Error("[Netcode] Only the server can InstantiateAndSpawn."); return null; }
            var instance = UnityEngine.Object.Instantiate(networkPrefab, position, rotation);
            manager.ServerSpawn(instance, ownerClientId, isPlayerObject, false, destroyWithScene);
            return instance;
        }
    }

    /// <summary>
    /// NGO's NetworkManager over Kettle's LiteNetLib transport. Client-server topology: the host is client 0 and
    /// the server; clients get ids 1, 2, ... in connection order. Runs on the player loop through
    /// <see cref="Kettle.Compat.NetSystems"/> (receive in EarlyUpdate, send on the network tick at end of frame).
    /// Serialized fields keep NGO's names so the Bards scene's Network Manager object loads as authored.
    /// </summary>
    public partial class NetworkManager : MonoBehaviour
    {
        public const ulong ServerClientId = 0;
        public static NetworkManager Singleton { get; private set; }
        public static event Action<NetworkManager> OnInstantiated;
        public static event Action<NetworkManager> OnDestroying;

        // ---- serialized (names as in the scene YAML) ----
        public NetworkConfig NetworkConfig = new NetworkConfig();
        public bool RunInBackground = true;
        public LogLevel LogLevel = LogLevel.Normal;
        [SerializeField] internal bool NetworkManagerExpanded;

        // ---- state ----
        public bool IsServer { get; private set; }
        public bool IsClient { get; private set; }
        public bool IsHost => IsServer && IsClient;
        public bool IsListening { get; private set; }
        public bool IsConnectedClient { get; private set; }
        public bool IsApproved { get; private set; }
        public bool ShutdownInProgress { get; private set; }
        public bool IsDistributedAuthority => false;
        public ulong LocalClientId { get; private set; }
        public string DisconnectReason { get; private set; } = "";
        public NetworkClient LocalClient { get; private set; }
        public NetworkSpawnManager SpawnManager { get; private set; }
        public NetworkSceneManager SceneManager { get; private set; }
        public NetworkTickSystem NetworkTickSystem { get; private set; }
        public NetworkTime LocalTime => NetworkTickSystem?.LocalTime ?? default;
        public NetworkTime ServerTime => NetworkTickSystem?.ServerTime ?? default;
        public bool ServerIsHost => IsHost;
        public NetworkTransport NetworkTransport => NetworkConfig?.NetworkTransport;

        public IReadOnlyDictionary<ulong, NetworkClient> ConnectedClients => connectedClients;
        public IReadOnlyList<ulong> ConnectedClientsIds => connectedIds;
        public IReadOnlyList<NetworkClient> ConnectedClientsList => connectedList;

        public event Action<ulong> OnClientConnectedCallback;
        public event Action<ulong> OnClientDisconnectCallback;
        public event Action OnServerStarted;
        public event Action<bool> OnServerStopped;
        public event Action OnClientStarted;
        public event Action<bool> OnClientStopped;
        public event Action OnTransportFailure;
        public event Action<NetworkManager, ConnectionEventData> OnConnectionEvent;
        public event Action OnSessionOwnerPromoted;

        /// <summary>Kettle: raised on a client once it is approved and synchronized (true) or when connecting failed (false, reason).</summary>
        internal event Action<bool, string> ClientJoinResult;
        /// <summary>Kettle: most clients a server accepts (set from SessionOptions.MaxPlayers).</summary>
        internal int MaxRemoteClients = 64;

        readonly Dictionary<ulong, NetworkClient> connectedClients = new Dictionary<ulong, NetworkClient>();
        readonly List<ulong> connectedIds = new List<ulong>();
        readonly List<NetworkClient> connectedList = new List<NetworkClient>();

        public NetworkManager() { SpawnManager = new NetworkSpawnManager(this); }

        void Awake()
        {
            Kettle.Compat.NetSystems.Init();
            try { OnInstantiated?.Invoke(this); } catch (Exception e) { Kettle.Log.Exception(e); }
        }

        void OnEnable()
        {
            if (RunInBackground) Application.runInBackground = true;
            if (Singleton == null) Singleton = this;
            if (transform.parent == null) DontDestroyOnLoad(gameObject);
        }

        void OnDestroy()
        {
            try { OnDestroying?.Invoke(this); } catch (Exception e) { Kettle.Log.Exception(e); }
            if (IsListening || ShutdownInProgress) ShutdownInternal();
            if (Singleton == this) Singleton = null;
        }

        public void SetSingleton() => Singleton = this;

        // ---- start / stop ----
        public bool StartServer() => StartServerInternal(false);
        public bool StartHost() => StartServerInternal(true);

        public bool StartClient()
        {
            if (!CanStart()) return false;
            var transport = EnsureTransport();
            ResetSession();
            udp = CreateUdp(transport);
            if (!udp.StartClient(transport.ConnectAddress, transport.Port, ConnectionKey))
            {
                udp = null;
                Kettle.Log.Error("[Netcode] Client failed to start.");
                RaiseTransportFailure();
                return false;
            }
            IsClient = true;
            IsServer = false;
            IsListening = true;
            LocalClientId = ServerClientId;
            LocalClient = new NetworkClient { ClientId = ServerClientId };
            Running = this;
            Invoke(OnClientStarted, "OnClientStarted");
            return true;
        }

        /// <summary>Stops the session at the start of the next network update (NGO defers it the same way); callbacks fire then.</summary>
        public void Shutdown(bool discardMessageQueue = false)
        {
            if (!IsListening && udp == null) return;
            ShutdownInProgress = true;
            pendingShutdown = true;
        }

        public void DisconnectClient(ulong clientId) => DisconnectClient(clientId, null);
        public void DisconnectClient(ulong clientId, string reason)
        {
            if (!IsServer) { Kettle.Log.Error("[Netcode] Only the server can disconnect clients."); return; }
            if (clientToConn.TryGetValue(clientId, out int conn)) udp.Disconnect(conn);
        }

        public void AddNetworkPrefab(GameObject prefab)
        {
            NetworkConfig.Prefabs.Add(new NetworkPrefab { Prefab = prefab });
            var no = prefab != null ? prefab.GetComponent<NetworkObject>() : null;
            if (no != null) prefabsByHash[no.GlobalObjectIdHash] = prefab;
        }
        public void RemoveNetworkPrefab(GameObject prefab) => NetworkConfig.Prefabs.Remove(prefab);

        bool CanStart()
        {
            if (IsListening || ShutdownInProgress)
            {
                Kettle.Log.Error("[Netcode] Cannot start: a session is already running (or still shutting down).");
                return false;
            }
            return true;
        }

        NetworkTransport EnsureTransport()
        {
            var t = NetworkConfig.NetworkTransport;
            if (t == null) t = GetComponent<NetworkTransport>();
            if (t == null) t = gameObject.AddComponent<UnityTransport>();
            NetworkConfig.NetworkTransport = t;
            if (t is UnityTransport ut && (ut.UseWebSockets || ut.UseEncryption)) Kettle.Log.NotYet("UnityTransport websockets / encryption");
            return t;
        }

        /// <summary>Kettle: the connection layer for the next start, when not UDP (set by a room backend such as Steam's
        /// relay for the session it opened or joined; cleared at shutdown).</summary>
        public static Func<IPeerTransport> TransportOverride;
        /// <summary>Kettle: raised after a session shuts down (a room backend leaves its lobby).</summary>
        public static event Action SessionEnded;

        IPeerTransport CreateUdp(NetworkTransport t)
        {
            IPeerTransport u = TransportOverride != null ? TransportOverride() : new UdpTransport { DisconnectTimeoutMs = t.DisconnectTimeoutMs, MaxConnectAttempts = t.ConnectAttempts };
            u.Connected += OnTransportConnected;
            u.Disconnected += OnTransportDisconnected;
            u.Received += OnTransportReceived;
            u.Failed += _ => { };
            return u;
        }

        string ConnectionKey => "Kettle.Netcode/" + NetworkConfig.ProtocolVersion;

        bool StartServerInternal(bool host)
        {
            if (!CanStart()) return false;
            var transport = EnsureTransport();
            ResetSession();
            udp = CreateUdp(transport);
            if (!udp.StartServer(transport.ListenAddress, transport.Port, MaxRemoteClients, ConnectionKey))
            {
                udp = null;
                Kettle.Log.Error($"[Netcode] Server failed to start on {transport.ListenAddress}:{transport.Port}.");
                RaiseTransportFailure();
                return false;
            }
            IsServer = true;
            IsClient = host;
            IsListening = true;
            IsApproved = true;
            LocalClientId = ServerClientId;
            Running = this;
            serverTimeBase = Time.realtimeSinceStartupAsDouble;
            UpdateTime();
            if (host)
            {
                LocalClient = AddClient(ServerClientId);
                IsConnectedClient = true;
            }
            BuildPrefabTable();
            SpawnInSceneObjectsOfLoadedScenes();
            Kettle.Log.Info($"[Netcode] {(host ? "Host" : "Server")} started on port {udp.LocalPort} (tick rate {NetworkConfig.TickRate}).");
            Invoke(OnServerStarted, "OnServerStarted");
            if (host)
            {
                Invoke(OnClientStarted, "OnClientStarted");
                SpawnDefaultPlayer(ServerClientId);
                RaiseClientConnected(ServerClientId);
            }
            return true;
        }

        /// <summary>The UDP port the running server listens on (0 when not running).</summary>
        internal int ListeningPort => udp != null && IsServer ? udp.LocalPort : 0;

        void Invoke(Action a, string what)
        {
            try { a?.Invoke(); } catch (Exception e) { Kettle.Log.Exception(e, "NetworkManager." + what); }
        }

        void RaiseTransportFailure()
        {
            try { OnTransportFailure?.Invoke(); } catch (Exception e) { Kettle.Log.Exception(e, "NetworkManager.OnTransportFailure"); }
        }

        void RaiseClientConnected(ulong clientId)
        {
            try { OnClientConnectedCallback?.Invoke(clientId); } catch (Exception e) { Kettle.Log.Exception(e, "NetworkManager.OnClientConnectedCallback"); }
            try { OnConnectionEvent?.Invoke(this, new ConnectionEventData { EventType = ConnectionEvent.ClientConnected, ClientId = clientId, PeerClientIds = connectedIds }); } catch (Exception e) { Kettle.Log.Exception(e, "NetworkManager.OnConnectionEvent"); }
        }

        void RaiseClientDisconnected(ulong clientId)
        {
            try { OnClientDisconnectCallback?.Invoke(clientId); } catch (Exception e) { Kettle.Log.Exception(e, "NetworkManager.OnClientDisconnectCallback"); }
            try { OnConnectionEvent?.Invoke(this, new ConnectionEventData { EventType = ConnectionEvent.ClientDisconnected, ClientId = clientId, PeerClientIds = connectedIds }); } catch (Exception e) { Kettle.Log.Exception(e, "NetworkManager.OnConnectionEvent"); }
        }

        NetworkClient AddClient(ulong id)
        {
            var c = new NetworkClient { ClientId = id, IsConnected = true, IsApproved = true };
            connectedClients[id] = c;
            connectedIds.Add(id);
            connectedList.Add(c);
            return c;
        }

        void RemoveClient(ulong id)
        {
            if (!connectedClients.TryGetValue(id, out var c)) return;
            connectedClients.Remove(id);
            connectedIds.Remove(id);
            connectedList.Remove(c);
            c.IsConnected = false;
        }
    }
}
