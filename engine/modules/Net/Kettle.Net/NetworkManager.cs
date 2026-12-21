namespace Kettle.Net;

/// <summary>A connected player, as the host's <see cref="NetworkManager.ConnectedClients"/> lists it.</summary>
public sealed class NetworkClient
{
    public ulong ClientId { get; internal set; }
    /// <summary>Its player object (spawned with SpawnAsPlayerObject, or the session's player prefab), or null.</summary>
    public NetworkObject PlayerObject { get; internal set; }
}

/// <summary>Unity Netcode's spawn manager: the spawned objects by network ID, and players' objects.</summary>
public sealed class NetworkSpawnManager
{
    readonly NetworkSession session;
    internal NetworkSpawnManager(NetworkSession session) { this.session = session; }

    /// <summary>Every networked object on this machine, by network ID (the session's own table: don't change it).</summary>
    public Dictionary<ulong, NetworkObject> SpawnedObjects => session.objects;

    public NetworkObject GetPlayerNetworkObject(ulong clientId)
    {
        foreach (var o in session.objects.Values)
            if (o.isPlayerObject && o.ownerClientId == (int)clientId) return o;
        return null;
    }

    public NetworkObject GetLocalPlayerObject() => GetPlayerNetworkObject((ulong)session.LocalClientId);
}

/// <summary>
/// Unity Netcode's NetworkManager over Kettle's <see cref="NetworkSession"/> (one per runtime; <see cref="Singleton"/>
/// is the running game's). Unity's meanings: IsServer, IsClient and IsHost are false until a session starts;
/// <see cref="OnClientConnectedCallback"/> runs on the host for each player once it has the room (the host's own at
/// start too), and on a player for itself once it has the room; <see cref="OnClientDisconnectCallback"/> on the host
/// when a player leaves, and on a player when its link to the host ends.
/// </summary>
/// <summary>A point on the network's clock, in seconds and in ticks of <see cref="TickRate"/> a second (Unity's).</summary>
public readonly struct NetworkTime
{
    public readonly double Time;
    public readonly uint TickRate;

    public NetworkTime(uint tickRate, double time) { TickRate = Math.Max(1u, tickRate); Time = time; }
    public NetworkTime(uint tickRate, int tick, double tickOffset = 0) : this(tickRate, (tick + tickOffset) / Math.Max(1u, tickRate)) { }

    public float TimeAsFloat => (float)Time;
    public double FixedDeltaTime => 1.0 / TickRate;
    /// <summary>Whole ticks since the clock started.</summary>
    public int Tick => (int)Math.Floor(Time * TickRate + 1e-9);
    /// <summary>How far past <see cref="Tick"/>, in seconds.</summary>
    public double TickOffset => Time - Tick * FixedDeltaTime;
    /// <summary>The time of the last whole tick.</summary>
    public double FixedTime => Tick * FixedDeltaTime;
    public float FixedTimeAsFloat => (float)FixedTime;

    public static NetworkTime operator +(NetworkTime a, double seconds) => new(a.TickRate, a.Time + seconds);
    public static NetworkTime operator -(NetworkTime a, double seconds) => new(a.TickRate, a.Time - seconds);
    public static NetworkTime operator -(NetworkTime a, NetworkTime b) => new(a.TickRate, a.Time - b.Time);
    public override string ToString() => FormattableString.Invariant($"{Time:F3} s (tick {Tick} at {TickRate}/s)");
}

/// <summary>The manager's settings (Unity's NetworkConfig): only what Kettle uses.</summary>
public sealed class NetworkConfig
{
    /// <summary>Ticks a second of <see cref="NetworkManager.ServerTime"/> (Unity's default, 30). Kettle sends poses at
    /// each NetworkTransform's own rate; this only counts the clock's ticks.</summary>
    public uint TickRate = 30;
}

public sealed class NetworkManager
{
    public const ulong ServerClientId = 0;

    readonly NetworkSession session;
    readonly List<ulong> ids = new();
    readonly Dictionary<ulong, NetworkClient> clients = new();

    internal NetworkManager(NetworkSession session)
    {
        this.session = session;
        SpawnManager = new NetworkSpawnManager(session);
        SceneManager = new NetworkSceneManager(session);
    }

    /// <summary>The running game's manager (the runtime that last ran a frame), as in Unity: null until a scene's
    /// NetworkManager wakes (<see cref="NetworkManagerBehaviour"/>, a converted scene's), and again once it's destroyed.
    /// A session started through Kettle's own <see cref="NetworkSession.Host"/> or Join counts as one while it runs.
    /// So a game opened straight into a level with no manager in it plays alone (Bards' OfflinePlayerSpawner).</summary>
    public static NetworkManager Singleton => Runtime.Current?.System<NetworkSession>()?.Manager is { } m
        && (m.component != null || m.IsListening) ? m : null;

    /// <summary>The scene's manager object that claimed <see cref="Singleton"/> (the first to wake), or null.</summary>
    internal NetworkManagerBehaviour component;

    /// <summary>The Kettle session underneath.</summary>
    public NetworkSession Session => session;
    public bool IsServer => session.IsServer;
    public bool IsClient => session.IsClient && session.IsConnected;
    public bool IsHost => session.IsHost;
    /// <summary>A session is running (hosting, or joined or joining).</summary>
    public bool IsListening => session.Transport != null;
    public bool IsConnectedClient => session.IsConnected && session.Synced;
    public bool ShutdownInProgress => false;
    public bool IsDistributedAuthority => false;
    public bool ServerIsHost => true;
    public ulong LocalClientId => (ulong)session.LocalClientId;
    public NetworkConfig NetworkConfig { get; set; } = new();
    /// <summary>The host's clock: the host's own; on a player, its estimate of the host's now (kept in step once a
    /// second, half a round trip allowed for); offline, this machine's game time.</summary>
    public NetworkTime ServerTime => new(NetworkConfig.TickRate, session.ServerSeconds);
    /// <summary>A player's own clock (Unity's): the host's, ahead by a round trip, the time at which what it sends now
    /// reaches the host and comes back. The host's (and offline) is its server time.</summary>
    public NetworkTime LocalTime => new(NetworkConfig.TickRate, session.ServerSeconds
        + (session.IsServer || !session.IsConnected || session.Transport == null ? 0 : session.Transport.RoundTripSeconds(NetworkSession.ServerClientId)));
    /// <summary>Why the session ended (empty while fine).</summary>
    public string DisconnectReason => session.Ended ?? refused ?? "";
    string refused, joinedCode;

    /// <summary>Every client in the room, the host (0) first: the host's list, which players get too.</summary>
    public IReadOnlyList<ulong> ConnectedClientsIds => ids;
    /// <summary>Host only (as in Unity): each client with its player object.</summary>
    public IReadOnlyDictionary<ulong, NetworkClient> ConnectedClients => clients;
    public NetworkClient LocalClient => clients.GetValueOrDefault(LocalClientId) ?? (localClient ??= new NetworkClient());
    NetworkClient localClient;

    public NetworkSpawnManager SpawnManager { get; }
    public NetworkSceneManager SceneManager { get; }

    public event Action<ulong> OnClientConnectedCallback;
    public event Action<ulong> OnClientDisconnectCallback;
    public event Action OnServerStarted;
    public event Action OnClientStarted;
    public event Action<bool> OnServerStopped;
    public event Action<bool> OnClientStopped;

    // ---- starting and stopping (Unity's names; the address and port are Kettle's) ----

    /// <summary>Where <see cref="StartClient"/> goes, and the port <see cref="StartHost"/> listens on.</summary>
    public string Address = "127.0.0.1";
    public int Port = 7777;
    /// <summary>The connection layer to use (null: UDP). A new manager takes <see cref="DefaultTransport"/>.</summary>
    public Func<IPeerTransport> Transport = DefaultTransport;

    /// <summary>The connection layer every manager made from now on starts with: the player sets Steam's here when the
    /// game runs with Steam, so a game's own Host and Join buttons go through Steam's relay (rooms are Steam lobbies
    /// holding the same six-character codes) without the game knowing. Null: UDP, rooms by LAN code.</summary>
    public static Func<IPeerTransport> DefaultTransport;

    public bool StartHost() => session.Host(Port, "0.0.0.0", via: Transport?.Invoke());
    /// <summary>Opens a room for at most <paramref name="maxPlayers"/> (the host included): through <see cref="Transport"/>
    /// when one is set, else on <see cref="Port"/>. <see cref="RoomCode"/> is its code: at once on a LAN, once the
    /// lobby opens through Steam.</summary>
    public bool HostRoom(int maxPlayers) { refused = null; return session.Host(Port, "0.0.0.0", maxPlayers, Transport?.Invoke()); }
    /// <summary>Kettle's host always plays too: a server is a host.</summary>
    public bool StartServer() => StartHost();
    public bool StartClient() => session.Join(Address, Port, Transport?.Invoke());
    public void Shutdown(bool discardMessageQueue = false) { joinedCode = null; session.Shutdown(); }

    // ---- room codes (Kettle's) ----

    /// <summary>The code others type to join this room, or null. A host's is known at once on a LAN, and once Steam's
    /// lobby opens through Steam (poll it, or wait for it to turn non-null); a player's is the code it joined.</summary>
    public string RoomCode => session.RoomCode ?? (session.Transport != null ? joinedCode : null);

    /// <summary>Joins the room a code names, the same way whatever the connection: through <see cref="Transport"/>
    /// when one is set (Steam finds the room's lobby by its code), else a LAN code (<see cref="Net.RoomCode"/>; a
    /// typed "a.b.c.d[:port]" works too). Spaces and lower case are fine. False, with <see cref="DisconnectReason"/>,
    /// when the code isn't one or the start fails; true means joining has begun.</summary>
    public bool JoinRoom(string code)
    {
        refused = null;
        code = (code ?? "").Replace(" ", "").Replace("-", "").Trim().ToUpperInvariant();
        if (code.Length == 0) { refused = "no room code"; return false; }
        bool ok;
        if (Transport != null) ok = session.Join(code, 0, Transport());
        else if (Net.RoomCode.TryDecode(code, out string address, out int port)) { Address = address; Port = port; ok = session.Join(address, port); }
        else { refused = $"\"{code}\" isn't a room code"; return false; }
        if (ok) joinedCode = code;
        return ok;
    }
    /// <summary>Host only: sends a player away.</summary>
    public void DisconnectClient(ulong clientId) => session.Kick((int)clientId);
    public void DisconnectClient(ulong clientId, string reason) => session.Kick((int)clientId);

    // ---- the session's news ----

    internal void Started(bool server)
    {
        ids.Clear();
        clients.Clear();
        if (server) { Raise(OnServerStarted); Raise(OnClientStarted); }
        else Raise(OnClientStarted);
    }

    internal void Peers(IReadOnlyList<int> all)
    {
        ids.Clear();
        foreach (int c in all) ids.Add((ulong)c);
    }

    internal void Joined(int client, bool raise)
    {
        if (!ids.Contains((ulong)client)) ids.Add((ulong)client);
        if (session.IsServer && !clients.ContainsKey((ulong)client)) clients[(ulong)client] = new NetworkClient { ClientId = (ulong)client };
        if (raise) Raise(OnClientConnectedCallback, (ulong)client);
    }

    internal void Left(int client, bool raise)
    {
        ids.Remove((ulong)client);
        clients.Remove((ulong)client);
        if (raise) Raise(OnClientDisconnectCallback, (ulong)client);
    }

    internal void Player(NetworkObject o)
    {
        if (clients.TryGetValue((ulong)o.ownerClientId, out var c)) c.PlayerObject = o;
        if (o.ownerClientId == session.LocalClientId) LocalClient.PlayerObject = o;
    }

    internal void Stopped(bool server, int local)
    {
        if (!server) Raise(OnClientDisconnectCallback, (ulong)local);
        ids.Clear();
        clients.Clear();
        localClient = null;
        if (server) Raise(OnServerStopped, true);
        Raise(OnClientStopped, server);
    }

    static void Raise(Action a) { try { a?.Invoke(); } catch (Exception e) { Log.Error("net: a NetworkManager event threw: " + e.Message); } }
    static void Raise<T>(Action<T> a, T v) { try { a?.Invoke(v); } catch (Exception e) { Log.Error("net: a NetworkManager event threw: " + e.Message); } }
}

public enum SceneEventType : byte { Load, Unload, Synchronize, ReSynchronize, LoadEventCompleted, UnloadEventCompleted, LoadComplete, UnloadComplete, SynchronizeComplete, ActiveSceneChanged, ObjectSceneChanged }

public enum SceneEventProgressStatus { None, Started, SceneNotLoaded, SceneEventInProgress, InvalidSceneName, SceneFailedVerification, InternalNetcodeError, SceneManagementNotEnabled, ServerOnlyAction }

/// <summary>What <see cref="NetworkSceneManager.OnSceneEvent"/> reports.</summary>
public sealed class SceneEvent
{
    public SceneEventType SceneEventType;
    public LoadSceneMode LoadSceneMode;
    public string SceneName;
    public LiveScene Scene;
    /// <summary>Who it's about: the client that loaded or synchronized (the host's events name each player).</summary>
    public ulong ClientId;
    /// <summary>For LoadEventCompleted: who finished loading (everyone, unless one left).</summary>
    public List<ulong> ClientsThatCompleted;
    public List<ulong> ClientsThatTimedOut;
}

/// <summary>
/// Unity Netcode's scene manager: the host loads a scene for everyone (<see cref="LoadScene"/>), and a player that
/// joins loads the host's scene first. <see cref="OnSceneEvent"/> reports, as in Unity: Load and LoadComplete on each
/// machine for itself (and on the host for each player), then LoadEventCompleted everywhere once all have it;
/// Synchronize and SynchronizeComplete for a player that joined (on it and on the host).
/// </summary>
public sealed class NetworkSceneManager
{
    readonly NetworkSession session;
    internal NetworkSceneManager(NetworkSession session) { this.session = session; }

    public delegate void SceneEventDelegate(SceneEvent sceneEvent);
    public event SceneEventDelegate OnSceneEvent;
    public delegate void OnSynchronizeCompleteDelegateHandler(ulong clientId);
    public event OnSynchronizeCompleteDelegateHandler OnSynchronizeComplete;
    public delegate void OnEventCompletedDelegateHandler(string sceneName, LoadSceneMode loadSceneMode, List<ulong> clientsCompleted, List<ulong> clientsTimedOut);
    public event OnEventCompletedDelegateHandler OnLoadEventCompleted;
    public delegate void OnLoadCompleteDelegateHandler(ulong clientId, string sceneName, LoadSceneMode loadSceneMode);
    public event OnLoadCompleteDelegateHandler OnLoadComplete;

    public LoadSceneMode ClientSynchronizationMode { get; private set; } = LoadSceneMode.Single;
    public void SetClientSynchronizationMode(LoadSceneMode mode) => ClientSynchronizationMode = mode;
    public bool ActiveSceneSynchronizationEnabled { get; set; }
    public void DisableValidationWarnings(bool disabled) { }

    /// <summary>Host only: loads <paramref name="sceneName"/> on every machine.</summary>
    public SceneEventProgressStatus LoadScene(string sceneName, LoadSceneMode loadSceneMode)
    {
        if (!session.IsServer) { Log.Warn($"net: only the host loads a scene for everyone ({sceneName})"); return SceneEventProgressStatus.ServerOnlyAction; }
        return session.LoadSceneForAll(sceneName, loadSceneMode);
    }

    internal void Raise(SceneEventType type, string scene, LoadSceneMode mode, int client, LiveScene live = null, List<ulong> completed = null)
    {
        var e = new SceneEvent
        {
            SceneEventType = type, SceneName = scene, LoadSceneMode = mode, ClientId = (ulong)client, Scene = live,
            ClientsThatCompleted = completed ?? new List<ulong>(), ClientsThatTimedOut = new List<ulong>(),
        };
        try
        {
            OnSceneEvent?.Invoke(e);
            if (type == SceneEventType.SynchronizeComplete) OnSynchronizeComplete?.Invoke(e.ClientId);
            if (type == SceneEventType.LoadComplete) OnLoadComplete?.Invoke(e.ClientId, scene, mode);
            if (type == SceneEventType.LoadEventCompleted) OnLoadEventCompleted?.Invoke(scene, mode, e.ClientsThatCompleted, e.ClientsThatTimedOut);
        }
        catch (Exception x) { Log.Error($"net: a scene event handler threw: {x.Message}"); }
    }
}

/// <summary>Unity Netcode's NetworkManager as a scene's component (converted scenes name it): while one is loaded,
/// <see cref="NetworkManager.Singleton"/> is its runtime's manager. The first to wake claims it; another (the menu's copy
/// when the menu loads again) stays inert, as in Unity. Its settings are Kettle's session's (none to read here).</summary>
[PlayOnly]   // waits for Play: stopped, the editor shows it but it doesn't act
public sealed class NetworkManagerBehaviour : Behaviour
{
    NetworkSession session;

    protected override void Awake()
    {
        session = NetworkSession.Of(this);
        if (session != null && session.Manager.component == null) session.Manager.component = this;
    }

    protected override void OnDestroy()
    {
        if (session != null && session.Manager.component == this) session.Manager.component = null;
    }
}
