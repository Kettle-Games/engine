using System.Numerics;

namespace Kettle.Net;

/// <summary>
/// One machine's part of a networked game: the host (server and a player: client 0) or a player that joined it.
/// The host is the authority: it spawns objects (one player object per client, from <see cref="PlayerPrefab"/>),
/// owns variables, and relays what each player moves. A player owns what it steers: its transforms go to the host,
/// which passes them on. Messages flow at the end of each frame (<see cref="IRuntimeSystem.FrameEnd"/>), from the
/// main thread; nothing here allocates per frame once warm.
/// </summary>
public sealed class NetworkSession : IRuntimeSystem
{
    internal static string MessageName(int i) => Enum.IsDefined(typeof(Msg), (byte)i) ? ((Msg)(byte)i).ToString() : i.ToString();
    enum Msg : byte { Hello = 1, Welcome, Spawn, Despawn, Pose, Var, Rpc, Call, Owner, Peer, Ready, Synced, Scene, SceneDone, SceneAll, Input, State, Clock }

    public const int ServerClientId = 0;
    // up with each change on the wire (2: poses carry the mover's time; 3: Unity's RPCs, ownership, scenes, lists;
    // 4: predicted movement's inputs and states; 5: the host's clock; 6: compact poses)
    const string Key = "kettle-net-6";

    readonly Runtime runtime;
    IPeerTransport transport;
    internal readonly Dictionary<ulong, NetworkObject> objects = new();
    readonly List<int> clients = new();          // remote players' ids (host side), once they have the room
    readonly List<int> joining = new();          // welcomed, still loading the host's scene (host side)
    readonly List<int> peers = new();            // everyone in the room, the host first (both sides)
    readonly List<NetworkObject> scratch = new();
    ulong nextNetId = 1;

    /// <summary>Loads a prefab by its path in the game's content (the player host sets it).</summary>
    public Func<string, SceneData> Prefabs;
    /// <summary>The prefab each player gets when it joins (the host's own too), or null for none.</summary>
    public string PlayerPrefab;
    /// <summary>Where the first player's object goes; each next one stands <see cref="PlayerSpacing"/> further on.</summary>
    public Vector3 PlayerStart = new(0, 1, -3);
    public Vector3 PlayerSpacing = new(2, 0, 0);

    /// <summary>Interest (host side): another player gets a moving object's poses at its full rate within
    /// <see cref="NearDistance"/> metres of their own player, at <see cref="FarRate"/> a second out to
    /// <see cref="FarDistance"/>, and none further off (where it stops, and teleports, still go to everyone). 0 for
    /// <see cref="FarDistance"/>: everything at its full rate to everyone.</summary>
    public float NearDistance = 50, FarDistance = 200, FarRate = 5;
    // each client's player position this frame, by its place in clients (host side)
    Vector3[] clientAt = new Vector3[4];
    bool[] clientHasAt = new bool[4];

    public bool IsServer { get; private set; }
    public bool IsClient { get; private set; }
    public bool IsHost => IsServer && IsClient;
    public bool IsConnected => IsServer || ready;
    public int LocalClientId { get; private set; }
    public IReadOnlyList<int> Clients => clients;
    public IReadOnlyDictionary<ulong, NetworkObject> Objects => objects;
    public int Port => transport?.LocalPort ?? 0;
    /// <summary>The code others type to join this room: the transport's own (Steam), else this machine's LAN address
    /// and port packed by <see cref="Net.RoomCode"/> (host only). Null until known.</summary>
    public string RoomCode => transport is IRoomCodes r ? r.RoomCode
        : IsServer && transport != null ? Net.RoomCode.Encode(Net.RoomCode.LocalLanAddress(), transport.LocalPort) : null;
    /// <summary>The connection layer in use (null offline).</summary>
    public IPeerTransport Transport => transport;
    /// <summary>Why the session ended or failed (null while fine).</summary>
    public string Ended { get; private set; }
    bool ready;

    public event Action<int> PlayerJoined, PlayerLeft;
    /// <summary>A player's host went away (it closed the room, or stopped answering), with why. By then this machine is
    /// offline and its own host again: the room's spawned objects are gone (their OnNetworkDespawn ran), the scene's
    /// own objects stay, so the game can carry on alone or go back to its menu.</summary>
    public event Action<string> HostLeft;
    string hostGone;

    /// <summary>Unity Netcode's face of this session.</summary>
    public NetworkManager Manager { get; }
    /// <summary>A player has the whole room (its scene, objects and variables); the host always.</summary>
    public bool Synced => IsServer || synced;
    bool synced;

    public NetworkSession(Runtime runtime)
    {
        this.runtime = runtime;
        Manager = new NetworkManager(this);
    }

    /// <summary>The session of the runtime this behaviour runs in (null offline).</summary>
    public static NetworkSession Of(Behaviour b) => b.entity?.scene?.runtime.System<NetworkSession>();

    // ---- starting and stopping ----

    /// <summary>Hosts a room on <paramref name="port"/> (0: any free port) and spawns the host's own player.</summary>
    public bool Host(int port, string address = "0.0.0.0", int maxPlayers = 8, IPeerTransport via = null)
    {
        Use(via ?? new UdpTransport());
        if (!transport.StartServer(address, port, maxPlayers, Key)) { Ended = $"couldn't listen on port {port}"; Leave(); return false; }
        IsServer = IsClient = true;
        LocalClientId = ServerClientId;
        peers.Clear();
        peers.Add(ServerClientId);
        Manager.Started(server: true);
        Manager.Joined(ServerClientId, raise: true);
        SpawnPlayer(ServerClientId);
        if (transport is not IRoomCodes) Log.Info($"net: room open on port {transport.LocalPort}, code {RoomCode}");
        return true;
    }

    /// <summary>Joins a host; <see cref="IsConnected"/> turns true once it has sent the room's objects.</summary>
    public bool Join(string address, int port, IPeerTransport via = null)
    {
        Use(via ?? new UdpTransport());
        IsClient = true;
        synced = false;
        if (!transport.StartClient(address, port, Key)) { Ended = $"couldn't reach {address}:{port}"; IsClient = false; Leave(); return false; }
        Manager.Started(server: false);
        return true;
    }

    /// <summary>Polls until joined, and this machine's own player (<see cref="PlayerPrefab"/>) has arrived, or
    /// <paramref name="seconds"/> pass (a player's start, before the game loop: on a lossy network the player's object
    /// can come a resend after the welcome).</summary>
    public bool WaitJoined(double seconds)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while ((!ready || !synced || (PlayerPrefab != null && !HasOwnPlayer())) && Ended == null && DateTime.UtcNow < until) { Poll(); Thread.Sleep(5); }
        return ready && synced;
    }

    bool HasOwnPlayer()
    {
        foreach (var o in objects.Values) if (o.prefab == PlayerPrefab && o.ownerClientId == LocalClientId) return true;
        return false;
    }

    /// <summary>Polls until <paramref name="players"/> remote players have joined or <paramref name="seconds"/> pass.</summary>
    public bool WaitPlayers(int players, double seconds)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (clients.Count < players && DateTime.UtcNow < until) { Poll(); Thread.Sleep(5); }
        return clients.Count >= players;
    }

    /// <summary>Polls until every remote player has left or <paramref name="seconds"/> pass.</summary>
    public bool WaitAlone(double seconds, Action tick = null)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (clients.Count > 0 && DateTime.UtcNow < until) { if (tick != null) tick(); else Poll(); Thread.Sleep(5); }
        return clients.Count == 0;
    }

    /// <summary>Keeps playing (<paramref name="tick"/> once a frame, at the game's pace) until no networked object has
    /// moved for <paramref name="still"/> seconds, or <paramref name="limit"/> seconds pass: a run that ends on
    /// everyone having stopped, not on a frame count. True if they did.</summary>
    public bool WaitStill(double still, double limit, Action tick)
    {
        var where = new Dictionary<ulong, Vector3>();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        double quietSince = 0;
        while (clock.Elapsed.TotalSeconds < limit && IsConnected)
        {
            tick();
            bool moved = false;
            foreach (var o in objects.Values)
            {
                var p = o.transform.position;
                if (!where.TryGetValue(o.netId, out var was) || Vector3.DistanceSquared(was, p) > 1e-10f) { where[o.netId] = p; moved = true; }
            }
            if (moved) quietSince = clock.Elapsed.TotalSeconds;
            else if (clock.Elapsed.TotalSeconds - quietSince >= still) return true;
            Thread.Sleep(Math.Max(1, (int)(runtime.FrameStep * 1000)));
        }
        return false;
    }

    public void Shutdown()
    {
        if (transport == null) return;
        Log.Info("net: " + Describe());
        Leave().Shutdown();
        bool server = IsServer;
        IsServer = IsClient = ready = synced = false;
        Reset();
        Manager.Stopped(server, LocalClientId);
    }

    /// <summary>Host only: sends a player away.</summary>
    public void Kick(int client)
    {
        if (!IsServer || client == ServerClientId) return;
        transport?.Disconnect(client);
    }

    void Reset()
    {
        haveClock = false;
        clockOffset = 0;
        nextClock = 0;
        clients.Clear();
        playerSpots.Clear();
        joining.Clear();
        peers.Clear();
        sceneLoad = null;
        localLoad = null;
        held.Clear();
    }

    /// <summary>Every networked object and where it is ("player 1 Hero at (2.0, 1.0, -3.0)"), for logs and checks.</summary>
    public string Describe()
    {
        var parts = new List<string>();
        foreach (var (id, o) in objects.OrderBy(p => p.Key))
        {
            var p = o.transform.position;
            parts.Add(FormattableString.Invariant($"#{id} {o.name} of player {o.ownerClientId} at ({p.X:F2}, {p.Y:F2}, {p.Z:F2})"));
        }
        return $"{(IsHost ? "host" : "player " + LocalClientId)} sees {objects.Count} object(s): {string.Join("; ", parts)}";
    }

    void Use(IPeerTransport t)
    {
        Shutdown();
        Ended = null;
        transport = t;
        t.Connected += OnConnected;
        t.Disconnected += OnDisconnected;
        t.Received += OnReceived;
        t.Failed += Failed;
    }

    static void Failed(string why) => Log.Warn("net: " + why);

    /// <summary>Stops listening to the transport and lets go of it: what it still has to deliver (a game that shuts down
    /// from inside an RPC is in the middle of its poll) is no longer this session's.</summary>
    IPeerTransport Leave()
    {
        var t = transport;
        transport = null;
        if (t == null) return null;
        t.Connected -= OnConnected;
        t.Disconnected -= OnDisconnected;
        t.Received -= OnReceived;
        t.Failed -= Failed;
        return t;
    }

    static void Tell<T>(Action<T> handlers, T value, string what)
    {
        foreach (var h in Delegate.EnumerateInvocationList(handlers))
            try { h(value); }
            catch (Exception e) { Runtime.CallbackThrew(h.Target, what, e); }
    }

    // ---- the frame ----

    public void Poll()
    {
        transport?.Poll();
        if (hostGone != null) HostGone();
    }

    /// <summary>A player's link to the host ended (handled after the transport's poll, never inside its callback).</summary>
    void HostGone()
    {
        string reason = hostGone switch
        {
            "RemoteConnectionClose" => "the host closed the room",
            "Timeout" => "the host stopped answering",
            "ConnectionFailed" => "no answer from the host",
            var other => other,
        };
        hostGone = null;
        bool was = ready;
        Ended = (was ? "the host went away: " : "couldn't join: ") + reason;
        Log.Warn("net: " + Ended);
        Leave()?.Shutdown();
        IsServer = IsClient = ready = synced = false;
        int local = LocalClientId;
        LocalClientId = ServerClientId;
        Reset();
        if (!was) return;
        scratch.Clear();
        foreach (var o in objects.Values) if (o.prefab != null) scratch.Add(o);
        foreach (var o in scratch.ToArray()) if (!o.isDestroyed) Remove(o);
        Manager.Stopped(server: false, local);
        Tell(HostLeft, Ended, "HostLeft");
    }

    void IRuntimeSystem.FrameEnd(float dt)
    {
        if (!NetAllocations.On) { FrameEnd(); return; }
        long before = GC.GetAllocatedBytesForCurrentThread(), handled = NetAllocations.HandledTotal;
        long polled = FrameEnd();
        long all = GC.GetAllocatedBytesForCurrentThread() - before, inHandlers = NetAllocations.HandledTotal - handled;
        NetAllocations.Transport += polled - inHandlers;
        NetAllocations.Sending += all - polled;
    }

    /// <summary>The frame's network work; returns what the poll allocated (handlers included), when measuring.</summary>
    long FrameEnd()
    {
        if (transport == null) return 0;
        if (localLoad != null) SceneArrived();
        long before = NetAllocations.On ? GC.GetAllocatedBytesForCurrentThread() : 0;
        Poll();
        long polled = NetAllocations.On ? GC.GetAllocatedBytesForCurrentThread() - before : 0;
        if (!IsConnected) return polled;
        double now = runtime.Seconds;
        if (IsServer && now >= nextClock)
        {
            nextClock = now + 1;
            foreach (int c in clients) SendClock(c);
        }
        if (IsServer) WherePlayersAre();
        foreach (var o in objects.Values)
        {
            for (int k = 0; k < o.transforms.Count; k++)
            {
                var t = o.transforms[k];
                byte due = t.HasAuthority && o.IsSpawned && t.isActiveAndEnabled ? t.Due(now) : (byte)0;
                if (due != 0) SendPose(o, k, -1, t.Mover, t.SentPosition, t.SentRotation, now, due,
                    due == NetworkTransform.SendMoving ? NetDelivery.Unreliable : NetDelivery.Reliable);
            }
            for (int i = 0; i < o.behaviours.Count; i++) FlushVariables(o, i);
        }
        return polled;
    }

    /// <summary>Where each other player is (their player object's first networked transform: the part that walks),
    /// for interest.</summary>
    void WherePlayersAre()
    {
        if (clientAt.Length < clients.Count)
        {
            clientAt = new Vector3[clients.Count * 2];
            clientHasAt = new bool[clients.Count * 2];
        }
        Array.Clear(clientHasAt);
        foreach (var o in objects.Values)
        {
            if (!o.isPlayerObject || !o.IsSpawned) continue;
            int slot = clients.IndexOf(o.ownerClientId);
            if (slot < 0) continue;
            clientAt[slot] = o.transforms.Count > 0 ? o.transforms[0].transform.position : o.transform.position;
            clientHasAt[slot] = true;
        }
    }

    /// <summary>Whether a moving pose goes to the client in that place of clients now (interest; see
    /// <see cref="NearDistance"/>).</summary>
    bool Wanted(NetworkTransform t, int slot, int client, double now)
    {
        if (FarDistance <= 0 || slot >= clientAt.Length || !clientHasAt[slot]) return true;
        float d2 = Vector3.DistanceSquared(clientAt[slot], t.transform.position);
        if (d2 <= NearDistance * NearDistance) return true;
        if (d2 > FarDistance * FarDistance) return false;
        ref double next = ref t.NextTo(client);
        if (now < next) return false;
        next = now + 1.0 / Math.Max(0.1f, FarRate);
        return true;
    }

    void FlushAll()
    {
        foreach (var o in objects.Values)
            for (int i = 0; i < o.behaviours.Count; i++) FlushVariables(o, i);
    }

    void IRuntimeSystem.SceneUnloaded(LiveScene scene)
    {
        scratch.Clear();
        foreach (var o in objects.Values) if (o.entity.scene == scene) scratch.Add(o);
        foreach (var o in scratch) objects.Remove(o.netId);
    }

    // ---- objects ----

    internal void Register(NetworkObject o)
    {
        // a scene's own object: the same ID on every machine, owned by the host
        if (o.netId == 0) o.netId = o.entity.id.Value;
        objects[o.netId] = o;
    }

    internal void Unregister(NetworkObject o)
    {
        if (objects.TryGetValue(o.netId, out var had) && had == o) objects.Remove(o.netId);
    }

    /// <summary>Host only: spawns a prefab for every machine, owned by <paramref name="owner"/>.</summary>
    public NetworkObject Spawn(string prefab, int owner, Vector3 position) => Spawn(prefab, owner, position, player: false);

    NetworkObject Spawn(string prefab, int owner, Vector3 position, bool player)
    {
        if (!IsServer) throw new InvalidOperationException("only the host spawns networked objects");
        var o = Make(nextNetId++, prefab, owner, position, Quaternion.Identity, player);
        if (o == null) return null;
        foreach (int c in clients) SendSpawn(c, o);
        return o;
    }

    /// <summary>Host: a copy of a prefab the game made (Unity's Instantiate, then Spawn) goes on the network.</summary>
    internal bool SpawnExisting(NetworkObject o, int owner, bool player)
    {
        if (o.prefab == null) { Log.Error($"net: can't spawn {o.name}: it isn't a copy of a prefab, so the players can't make it"); return false; }
        o.netId = nextNetId++;
        o.ownerClientId = owner;
        o.isPlayerObject = player;
        o.session = this;
        objects[o.netId] = o;
        if (player) Manager.Player(o);
        foreach (int c in clients) SendSpawn(c, o);
        return true;
    }

    /// <summary>Host only: removes a spawned object everywhere.</summary>
    public void Despawn(NetworkObject o) => Despawn(o, destroy: true);

    internal void Despawn(NetworkObject o, bool destroy)
    {
        if (!IsServer) throw new InvalidOperationException("only the host despawns networked objects");
        SendDespawn(o);
        if (destroy) Remove(o);
        else { objects.Remove(o.netId); o.Unspawn(); }
    }

    void SendDespawn(NetworkObject o)
    {
        var w = NetWriter.Rent();
        w.WriteByte((byte)Msg.Despawn);
        w.WriteULong(o.netId);
        foreach (int c in clients) Send(c, w.Data, w.Length, NetDelivery.Reliable);
        NetWriter.Return(w);
    }

    /// <summary>A networked object is being destroyed: on the host, a spawned one goes from every machine (Unity's
    /// Destroy of a spawned object).</summary>
    internal void Destroyed(NetworkObject o)
    {
        if (!IsServer || transport == null || o.prefab == null || !o.IsSpawned) return;
        if (!objects.TryGetValue(o.netId, out var had) || had != o) return;
        SendDespawn(o);
        objects.Remove(o.netId);
    }

    /// <summary>Host only: gives an object to another client, everywhere.</summary>
    internal void ChangeOwner(NetworkObject o, int owner)
    {
        if (owner != ServerClientId && !clients.Contains(owner)) { Log.Warn($"net: can't give {o.name} to player {owner}: no such player"); return; }
        int was = o.ownerClientId;
        var w = NetWriter.Rent();
        w.WriteByte((byte)Msg.Owner);
        w.WriteULong(o.netId);
        w.WriteInt(owner);
        foreach (int c in clients) Send(c, w.Data, w.Length, NetDelivery.Reliable);
        NetWriter.Return(w);
        o.OwnerChanged(was, owner, LocalClientId);
    }

    void Remove(NetworkObject o)
    {
        objects.Remove(o.netId);
        if (!o.entity.destroyed) o.entity.scene.Destroy(o.entity);
    }

    NetworkObject Make(ulong netId, string prefab, int owner, Vector3 position, Quaternion rotation, bool player)
    {
        var scene = runtime.ActiveScene;
        var data = scene == null ? null : Prefabs?.Invoke(prefab) ?? runtime.FindPrefab?.Invoke(prefab);
        if (data == null) { Log.Error($"net: can't spawn {prefab}: {(scene == null ? "no scene" : "no such prefab")}"); return null; }
        // the same IDs on every machine: the network ID mixed into each saved ID
        var e = scene.SpawnPrefab(data, id => new ObjectId(Mix(netId, id.Value)), position);
        e.transform.rotation = rotation;
        var o = e.GetComponent<NetworkObject>();
        if (o == null) { Log.Error($"net: {prefab} has no NetworkObject on its root"); scene.Destroy(e); return null; }
        objects.Remove(o.netId);
        o.netId = netId;
        o.ownerClientId = owner;
        o.prefab = prefab;
        o.isPlayerObject = player;
        objects[netId] = o;
        if (player) Manager.Player(o);
        return o;
    }

    static ulong Mix(ulong a, ulong b)
    {
        ulong x = a * 0x9E3779B97F4A7C15UL ^ b;
        x ^= x >> 31; x *= 0xBF58476D1CE4E5B9UL; x ^= x >> 29;
        return x == 0 ? 1 : x;
    }

    readonly Dictionary<int, int> playerSpots = new();   // host: client → which spot along PlayerSpacing it stands on

    /// <summary>A player's object stands on the spot of its client number (the host 0, the first to join 1, …), not
    /// in the order they finish loading, so where each starts doesn't depend on timing. Once that spot is taken (a
    /// rejoin, a long session) it gets the first free one.</summary>
    void SpawnPlayer(int client)
    {
        if (PlayerPrefab == null) return;
        int spot = client;
        if (client > 15 || playerSpots.ContainsValue(spot))
            for (spot = 0; playerSpots.ContainsValue(spot); spot++) { }
        playerSpots[client] = spot;
        Spawn(PlayerPrefab, client, PlayerStart + PlayerSpacing * spot, player: true);
    }

    // ---- connections ----

    void OnConnected(int connection)
    {
        if (!IsServer) { Hello(); return; }
        // the host welcomes a player when its Hello arrives
    }

    void Hello()
    {
        var w = NetWriter.Rent();
        w.WriteByte((byte)Msg.Hello);
        Send(0, w.Data, w.Length, NetDelivery.Reliable);
        NetWriter.Return(w);
    }

    void OnDisconnected(int connection, string reason)
    {
        if (!IsServer)
        {
            hostGone = reason ?? "the link closed";
            return;
        }
        joining.Remove(connection);
        if (!clients.Remove(connection)) return;
        playerSpots.Remove(connection);
        peers.Remove(connection);
        scratch.Clear();
        foreach (var o in objects.Values) if (o.ownerClientId == connection) scratch.Add(o);
        foreach (var o in scratch.ToArray())
        {
            // its going runs the game's OnNetworkDespawn, which may take others with it, unload the scene or shut down
            if (!IsServer) return;
            if (o.isDestroyed || !objects.TryGetValue(o.netId, out var there) || there != o) continue;
            var p = o.transform.position;
            if (o.DontDestroyWithOwner)
            {
                Log.Info(FormattableString.Invariant($"net: player {connection} left; the host takes over its {o.name} at ({p.X:F2}, {p.Y:F2}, {p.Z:F2})"));
                ChangeOwner(o, ServerClientId);
                continue;
            }
            Log.Info(FormattableString.Invariant($"net: player {connection} left; its {o.name} was at ({p.X:F2}, {p.Y:F2}, {p.Z:F2})"));
            Despawn(o);
        }
        SendPeer(connection, joined: false);
        if (sceneLoad != null && sceneLoad.Waiting.Remove(connection)) SceneMaybeDone();
        Manager.Left(connection, raise: true);
        Tell(PlayerLeft, connection, "PlayerLeft");
    }

    /// <summary>What this session handed its transport to send, and what it was given, in bytes (payload: no
    /// headers, acks or resends). Since it started; for measuring a game's bandwidth.</summary>
    public long BytesSent { get; private set; }
    public long BytesReceived { get; private set; }

    void Send(int connection, byte[] data, int length, NetDelivery delivery)
    {
        BytesSent += length;
        transport?.Send(connection, data, length, delivery);   // (none: a handler shut the session down)
    }

    void OnReceived(int from, NetReader r, NetDelivery delivery)
    {
        BytesReceived += r.Remaining;
        if (!NetAllocations.On || r.Remaining < 1) { Handle(from, r, delivery); return; }
        int kind = r.RemainingSpan[0] & 31;
        long before = GC.GetAllocatedBytesForCurrentThread();
        Handle(from, r, delivery);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        NetAllocations.Handling[kind] += bytes;
        NetAllocations.HandledTotal += bytes;
    }

    void Handle(int from, NetReader r, NetDelivery delivery)
    {
        if (r.Remaining < 1) return;
        // a player loading a scene keeps what comes meanwhile for when the scene is there
        if (localLoad != null && !IsServer)
        {
            held.Add((from, r.RemainingSpan.ToArray(), delivery));
            return;
        }
        var msg = (Msg)r.ReadByte();
        switch (msg)
        {
            case Msg.Hello when IsServer:
            {
                if (clients.Contains(from) || joining.Contains(from)) return;
                joining.Add(from);
                var w = NetWriter.Rent();
                w.WriteByte((byte)Msg.Welcome);
                w.WriteInt(from);
                w.WriteString(SceneName(runtime.ActiveScene) ?? "");
                Send(from, w.Data, w.Length, NetDelivery.Reliable);
                NetWriter.Return(w);
                break;
            }
            case Msg.Welcome when !IsServer:
            {
                LocalClientId = r.ReadInt();
                string scene = r.ReadString();
                ready = true;
                Log.Info($"net: joined as player {LocalClientId}");
                Manager.SceneManager.Raise(SceneEventType.Synchronize, scene, LoadSceneMode.Single, LocalClientId);
                // the host's scene first (unless it's the one here)
                if (scene.Length > 0 && !IsLoaded(scene) && runtime.FindScene?.Invoke(scene) != null) LoadHere(scene, LoadSceneMode.Single, syncing: true);
                else SendSimple(Msg.Ready);
                break;
            }
            case Msg.Ready when IsServer:
                if (!joining.Remove(from)) return;
                Admit(from);
                break;
            case Msg.Synced when !IsServer:
            {
                int n = r.ReadInt();
                peers.Clear();
                for (int i = 0; i < n; i++) peers.Add(r.ReadInt());
                synced = true;
                Manager.Peers(peers);
                Manager.SceneManager.Raise(SceneEventType.SynchronizeComplete, SceneName(runtime.ActiveScene), LoadSceneMode.Single, LocalClientId, runtime.ActiveScene);
                Manager.Joined(LocalClientId, raise: true);
                break;
            }
            case Msg.Peer when !IsServer:
            {
                bool joined = r.ReadBool();
                int id = r.ReadInt();
                if (joined) { if (!peers.Contains(id)) peers.Add(id); Manager.Joined(id, raise: false); }
                else { peers.Remove(id); Manager.Left(id, raise: false); }
                break;
            }
            case Msg.Spawn when !IsServer:
            {
                ulong id = r.ReadULong();
                int owner = r.ReadInt();
                bool player = r.ReadBool();
                string prefab = r.ReadString();
                var pos = r.ReadUnmanaged<Vector3>();
                var rot = r.ReadUnmanaged<Quaternion>();
                if (!objects.ContainsKey(id)) Make(id, prefab, owner, pos, rot, player);
                break;
            }
            case Msg.Despawn when !IsServer:
                if (objects.TryGetValue(r.ReadULong(), out var gone)) Remove(gone);
                break;
            case Msg.Owner when !IsServer:
            {
                ulong id = r.ReadULong();
                int owner = r.ReadInt();
                if (objects.TryGetValue(id, out var o)) o.OwnerChanged(o.ownerClientId, owner, LocalClientId);
                break;
            }
            case Msg.Pose:
            {
                ulong id = r.ReadULong();
                int head = r.ReadByte(), index = head & 63;
                byte kind = (byte)(head >> 6);
                int mover = (int)r.ReadVarUInt();
                double time = r.ReadUInt() / 10000.0;
                var pos = r.ReadUnmanaged<Vector3>();
                var rot = kind == NetworkTransform.SendMoving ? UnpackRotation(r.ReadUInt()) : r.ReadUnmanaged<Quaternion>();
                if (!objects.TryGetValue(id, out var o) || index >= o.transforms.Count) return;
                var t = o.transforms[index];
                // only its mover's poses count (a player may move only what it owns), and only the current mover's:
                // one from before a change of hands is dropped
                if (IsServer && from != mover) return;
                if (mover != t.Mover || t.HasAuthority || t.predicted) return;
                // a pose older than one we have (late, or out of order) is dropped, and not passed on
                if (!t.Receive(time, pos, rot, kind == NetworkTransform.SendTeleport, kind == NetworkTransform.SendRest)) return;
                if (IsServer) SendPose(o, index, from, mover, pos, rot, time, kind, delivery);
                break;
            }
            case Msg.Var:
            {
                ulong id = r.ReadULong();
                int b = r.ReadByte();
                if (!objects.TryGetValue(id, out var o) || b >= o.behaviours.Count) return;
                var nb = o.behaviours[b];
                // the host takes a player's write only for an owner-written variable of an object it owns, and passes it on
                if (IsServer && o.ownerClientId != from) { Log.Warn($"net: player {from} wrote a variable of {o.name}, which it doesn't own"); return; }
                int n = r.ReadByte();
                for (int k = 0; k < n; k++)
                {
                    int v = r.ReadByte();
                    bool whole = r.ReadBool();
                    if (v >= nb.variables.Count) return;
                    var variable = nb.variables[v];
                    if (IsServer && variable.WritePerm != NetworkVariableWritePermission.Owner) { Log.Warn($"net: player {from} wrote {nb.GetType().Name}.{variable.name}, which only the host writes"); return; }
                    if (whole) variable.Read(r);
                    else variable.ReadDelta(r, pass: IsServer);
                    if (IsServer) { variable.dirty = true; variable.writer = from; nb.MarkDirty(); }
                }
                break;
            }
            case Msg.Rpc:
            {
                ulong id = r.ReadULong();
                int b = r.ReadByte();
                bool toServer = r.ReadBool();
                string name = r.ReadString();
                if (!objects.TryGetValue(id, out var o) || b >= o.behaviours.Count) return;
                var nb = o.behaviours[b];
                if (toServer)
                {
                    if (!IsServer) return;
                    if (nb.RequireOwnership(name) && o.ownerClientId != from) { Log.Warn($"net: player {from} called {name} on {o.name}, which it doesn't own"); return; }
                    nb.Invoke(name, r, from);
                }
                else if (!IsServer) nb.Invoke(name, r, ServerClientId);
                break;
            }
            case Msg.Call:
                ReceiveCall(from, r, delivery);
                break;
            case Msg.Clock when !IsServer:
                HeardClock(r.ReadUnmanaged<double>());
                break;
            case Msg.Input when IsServer:
            case Msg.State when !IsServer:
            {
                ulong id = r.ReadULong();
                int b = r.ReadByte();
                if (!objects.TryGetValue(id, out var o) || b >= o.behaviours.Count || o.behaviours[b] is not PredictedBase p) return;
                if (msg == Msg.Input)
                {
                    if (o.ownerClientId != from) return;   // only its owner steers it
                    p.ReadInputs(r);
                }
                else p.ReadState(r);
                break;
            }
            case Msg.Scene when !IsServer:
            {
                string scene = r.ReadString();
                var mode = (LoadSceneMode)r.ReadByte();
                if (runtime.FindScene?.Invoke(scene) == null)
                {
                    // it would wait for ever, holding everything the host sends, and the host for it
                    Log.Error($"net: the host loads the scene {scene}, which isn't here (an older build?); staying in this one");
                    SendSceneDone(scene);
                    break;
                }
                Manager.SceneManager.Raise(SceneEventType.Load, scene, mode, LocalClientId);
                LoadHere(scene, mode, syncing: false);
                break;
            }
            case Msg.SceneDone when IsServer:
            {
                string scene = r.ReadString();
                if (sceneLoad == null || sceneLoad.Name != scene || !sceneLoad.Waiting.Remove(from)) return;
                sceneLoad.Completed.Add((ulong)from);
                Manager.SceneManager.Raise(SceneEventType.LoadComplete, scene, sceneLoad.Mode, from);
                SceneMaybeDone();
                break;
            }
            case Msg.SceneAll when !IsServer:
            {
                string scene = r.ReadString();
                var mode = (LoadSceneMode)r.ReadByte();
                int n = r.ReadInt();
                if (n < 0 || n > r.Remaining / 4) throw new FormatException($"{n} players in a message of {r.Remaining} bytes");
                var done = new List<ulong>(n);
                for (int i = 0; i < n; i++) done.Add((ulong)r.ReadInt());
                Manager.SceneManager.Raise(SceneEventType.LoadEventCompleted, scene, mode, ServerClientId, runtime.ActiveScene, done);
                break;
            }
        }
    }

    /// <summary>Host: a player has the host's scene; it gets the room (objects, where they are, their variables), its
    /// player object, and joins.</summary>
    void Admit(int client)
    {
        FlushAll();   // what changed this frame goes to those already here, before the newcomer gets the whole room
        SendPeer(client, joined: true);
        clients.Add(client);
        peers.Add(client);
        foreach (var o in objects.Values.OrderBy(o => o.netId))
        {
            if (o.prefab != null) SendSpawn(client, o);
            else SendPoseTo(o, client);
            for (int i = 0; i < o.behaviours.Count; i++) SendVariables(o, i, client, all: true);
        }
        var w = NetWriter.Rent();
        w.WriteByte((byte)Msg.Synced);
        w.WriteInt(peers.Count);
        foreach (int p in peers) w.WriteInt(p);
        Send(client, w.Data, w.Length, NetDelivery.Reliable);
        NetWriter.Return(w);
        SendClock(client);
        Log.Info($"net: player {client} joined");
        SpawnPlayer(client);
        Manager.Joined(client, raise: true);
        Manager.SceneManager.Raise(SceneEventType.SynchronizeComplete, SceneName(runtime.ActiveScene), LoadSceneMode.Single, client, runtime.ActiveScene);
        Tell(PlayerJoined, client, "PlayerJoined");
    }

    void SendPeer(int client, bool joined)
    {
        var w = NetWriter.Rent();
        w.WriteByte((byte)Msg.Peer);
        w.WriteBool(joined);
        w.WriteInt(client);
        foreach (int c in clients) if (c != client) Send(c, w.Data, w.Length, NetDelivery.Reliable);
        NetWriter.Return(w);
    }

    void SendSimple(Msg msg)
    {
        var w = NetWriter.Rent();
        w.WriteByte((byte)msg);
        Send(0, w.Data, w.Length, NetDelivery.Reliable);
        NetWriter.Return(w);
    }

    // ---- sending ----

    void SendSpawn(int client, NetworkObject o)
    {
        var w = NetWriter.Rent();
        w.WriteByte((byte)Msg.Spawn);
        w.WriteULong(o.netId);
        w.WriteInt(o.ownerClientId);
        w.WriteBool(o.isPlayerObject);
        w.WriteString(o.prefab);
        w.WriteUnmanaged(o.transform.position);
        w.WriteUnmanaged(o.transform.rotation);
        Send(client, w.Data, w.Length, NetDelivery.Reliable);
        NetWriter.Return(w);
    }

    /// <summary>The pose as it is now, to one player that just joined (stamped with the mover's clock: ours if we
    /// move it, else the time of the newest pose we have from its mover).</summary>
    void SendPoseTo(NetworkObject o, int client)
    {
        for (int k = 0; k < o.transforms.Count; k++)
        {
            var t = o.transforms[k];
            double time = t.HasAuthority ? runtime.Seconds : t.NewestTime;
            SendPose(o, k, -1, t.Mover, t.SentPosition, t.SentRotation, time, NetworkTransform.SendRest, NetDelivery.Reliable, client);
        }
    }

    // A pose on the wire: netId (8), kind in the top 2 bits and the transform's index below (1), mover (varint), the
    // mover's time in 0.1 ms (4), position (12), rotation: a moving pose's in 4 bytes (smallest three), a rest's or a
    // teleport's whole (16), so a stop lands exactly. 31 bytes moving, 43 at rest (51 and 51 before).
    void SendPose(NetworkObject o, int index, int exceptClient, int mover, Vector3 pos, Quaternion rot, double time, byte kind, NetDelivery delivery, int onlyClient = -1)
    {
        var w = NetWriter.Rent();
        w.WriteByte((byte)Msg.Pose);
        w.WriteULong(o.netId);
        w.WriteByte((byte)(kind << 6 | index & 63));
        w.WriteVarUInt((uint)mover);
        w.WriteUInt(PoseTime(time));
        w.WriteUnmanaged(pos);
        if (kind == NetworkTransform.SendMoving) w.WriteUInt(PackRotation(rot));
        else w.WriteUnmanaged(rot);
        if (!IsServer) Send(0, w.Data, w.Length, delivery);
        else if (onlyClient >= 0) Send(onlyClient, w.Data, w.Length, NetDelivery.Reliable);
        else
        {
            double now = runtime.Seconds;
            var t = o.transforms[index];
            for (int slot = 0; slot < clients.Count; slot++)
            {
                int c = clients[slot];
                if (c == exceptClient || c == mover) continue;
                if (kind == NetworkTransform.SendMoving && !Wanted(t, slot, c, now)) continue;
                Send(c, w.Data, w.Length, delivery);
            }
        }
        NetWriter.Return(w);
    }

    /// <summary>A pose's time on the wire: tenths of a millisecond (119 hours before it wraps).</summary>
    internal static uint PoseTime(double seconds) => (uint)Math.Round(Math.Max(0, seconds) * 10000);

    /// <summary>A unit rotation in 32 bits: which component is largest (2 bits), and the other three in 10 bits each
    /// (they lie within ±1/√2), the largest made positive. About 0.1° off.</summary>
    public static uint PackRotation(Quaternion q)
    {
        q = Quaternion.Normalize(q);
        float x = q.X, y = q.Y, z = q.Z, w = q.W;
        float ax = MathF.Abs(x), ay = MathF.Abs(y), az = MathF.Abs(z), aw = MathF.Abs(w);
        uint largest = 0; float big = ax;
        if (ay > big) { largest = 1; big = ay; }
        if (az > big) { largest = 2; big = az; }
        if (aw > big) { largest = 3; }
        float sign = (largest switch { 0 => x, 1 => y, 2 => z, _ => w }) < 0 ? -1 : 1;
        float a, b, c;
        switch (largest)
        {
            case 0: a = y; b = z; c = w; break;
            case 1: a = x; b = z; c = w; break;
            case 2: a = x; b = y; c = w; break;
            default: a = x; b = y; c = z; break;
        }
        return largest << 30 | Ten(a * sign) << 20 | Ten(b * sign) << 10 | Ten(c * sign);
    }

    public static Quaternion UnpackRotation(uint v)
    {
        float a = Unten(v >> 20), b = Unten(v >> 10), c = Unten(v);
        float d = MathF.Sqrt(MathF.Max(0, 1 - a * a - b * b - c * c));
        return (v >> 30) switch
        {
            0 => Quaternion.Normalize(new Quaternion(d, a, b, c)),
            1 => Quaternion.Normalize(new Quaternion(a, d, b, c)),
            2 => Quaternion.Normalize(new Quaternion(a, b, d, c)),
            _ => Quaternion.Normalize(new Quaternion(a, b, c, d)),
        };
    }

    const float RotationRange = 0.70710678f;
    static uint Ten(float v) => (uint)Math.Clamp((int)MathF.Round((v / RotationRange * 0.5f + 0.5f) * 1023), 0, 1023);
    static float Unten(uint v) => ((v & 1023) / 1023f * 2 - 1) * RotationRange;

    // ---- the host's clock ----

    double clockOffset, nextClock;
    bool haveClock;

    /// <summary>The host's game clock in seconds, as this machine best knows it: the host's own; a player's estimate
    /// (the host sends its clock once a second; each reading, plus half the round trip, nudges the estimate); offline,
    /// this machine's.</summary>
    public double ServerSeconds => IsServer || !IsConnected ? runtime.Seconds : runtime.Seconds + clockOffset;

    void SendClock(int client)
    {
        var w = NetWriter.Rent();
        w.WriteByte((byte)Msg.Clock);
        w.WriteUnmanaged(runtime.Seconds);
        Send(client, w.Data, w.Length, NetDelivery.Unreliable);
        NetWriter.Return(w);
    }

    void HeardClock(double hostSeconds)
    {
        double sample = hostSeconds + transport.RoundTripSeconds(ServerClientId) / 2 - runtime.Seconds;
        // the first reading, or one far off (a stall, a hitch): take it; otherwise ease towards it, so the clock never
        // jumps for jitter
        if (!haveClock || Math.Abs(sample - clockOffset) > 0.25) clockOffset = sample;
        else clockOffset += (sample - clockOffset) * 0.2;
        haveClock = true;
    }

    /// <summary>Predicted movement: an input (owner to host) or a state (host to owner), sent unreliably.</summary>
    internal NetWriter BeginPredicted(NetworkBehaviour nb, bool input)
    {
        var w = NetWriter.Rent();
        w.WriteByte((byte)(input ? Msg.Input : Msg.State));
        w.WriteULong(nb.NetworkObject.netId);
        w.WriteByte((byte)nb.index);
        return w;
    }

    internal void EndPredicted(NetWriter w, int to)
    {
        transport?.Send(to, w.Data, w.Length, NetDelivery.Unreliable);
        NetWriter.Return(w);
    }

    void FlushVariables(NetworkObject o, int b)
    {
        var nb = o.behaviours[b];
        if (!nb.anyDirty) return;
        nb.anyDirty = false;
        if (IsServer) foreach (int c in clients) SendVariables(o, b, c, all: false);
        else SendVariables(o, b, ServerClientId, all: false);   // the owner's own writes, to the host
        for (int i = 0; i < nb.variables.Count; i++)
        {
            if (!nb.variables[i].dirty) continue;
            nb.variables[i].dirty = false;
            nb.variables[i].Sent();
        }
    }

    void SendVariables(NetworkObject o, int b, int client, bool all)
    {
        var nb = o.behaviours[b];
        if (nb.variables.Count == 0) return;
        var w = NetWriter.Rent();
        w.WriteByte((byte)Msg.Var);
        w.WriteULong(o.netId);
        w.WriteByte((byte)b);
        int countAt = w.Length;
        w.WriteByte(0);
        int n = 0;
        for (int i = 0; i < nb.variables.Count; i++)
        {
            var v = nb.variables[i];
            if (!all && !v.dirty) continue;
            if (IsServer)
            {
                if (v.ReadPerm == NetworkVariableReadPermission.Owner && client != o.ownerClientId) continue;
                if (!all && v.writer == client) continue;   // its own write: it has it
            }
            else if (v.WritePerm != NetworkVariableWritePermission.Owner) continue;
            w.WriteByte((byte)i);
            w.WriteBool(all);
            if (all) v.Write(w);
            else v.WriteDelta(w);
            n++;
        }
        w.Data[countAt] = (byte)n;
        if (n > 0) Send(client, w.Data, w.Length, NetDelivery.Reliable);
        NetWriter.Return(w);
    }

    internal void SendRpc(NetworkBehaviour nb, string name, Action<NetWriter> args, bool toServer)
    {
        var o = nb.NetworkObject;
        var w = NetWriter.Rent();
        w.WriteByte((byte)Msg.Rpc);
        w.WriteULong(o.netId);
        w.WriteByte((byte)nb.index);
        w.WriteBool(toServer);
        w.WriteString(name);
        int argsAt = w.Length;
        args?.Invoke(w);
        if (toServer) Send(0, w.Data, w.Length, NetDelivery.Reliable);
        else foreach (int c in clients) Send(c, w.Data, w.Length, NetDelivery.Reliable);
        // the host runs it too, from the same bytes
        if (!toServer && IsHost)
        {
            var r = new NetReader(w.Data, argsAt, w.Length - argsAt);
            nb.Invoke(name, r, ServerClientId);
        }
        NetWriter.Return(w);
    }

    // ---- Unity's RPCs ([Rpc(SendTo.…)]) ----

    // Call: msg, object, behaviour, the method's hash, target, sender, then the arguments
    const int CallTargetAt = 1 + 8 + 1 + 4, CallSenderAt = CallTargetAt + 1, CallArgsAt = CallSenderAt + 4;

    internal NetWriter BeginCall(NetworkBehaviour nb, RpcInfo info)
    {
        var w = NetWriter.Rent();
        w.WriteByte((byte)Msg.Call);
        w.WriteULong(nb.NetworkObject.netId);
        w.WriteByte((byte)nb.index);
        w.WriteUInt(info.Hash);
        w.WriteByte(0);
        w.WriteInt(LocalClientId);
        return w;
    }

    /// <summary>Sends a call to its targets (a player's go by way of the host); true when it runs here too.</summary>
    internal bool EndCall(NetworkBehaviour nb, RpcInfo info, NetWriter w, SendTo target, ref RpcParams p)
    {
        try
        {
            var o = nb.NetworkObject;
            int me = LocalClientId;
            if (info.RequireOwnership && o.ownerClientId != me) { Log.Warn($"{nb.GetType().Name}.{info.Name}: only the object's owner calls it"); return false; }
            w.Data[CallTargetAt] = (byte)target;
            var delivery = info.Delivery == RpcDelivery.Unreliable ? NetDelivery.Unreliable : NetDelivery.Reliable;
            if (IsServer)
            {
                foreach (int c in clients)
                    if (RpcTable.Includes(target, c, me, o.ownerClientId)) Send(c, w.Data, w.Length, delivery);
            }
            else if (!(target == SendTo.Me || target == SendTo.Owner && o.ownerClientId == me))
                Send(0, w.Data, w.Length, delivery);
            bool here = RpcTable.Includes(target, me, me, o.ownerClientId);
            if (here) p.Receive.SenderClientId = (ulong)me;
            return here;
        }
        finally { NetWriter.Return(w); }
    }

    void ReceiveCall(int from, NetReader r, NetDelivery delivery)
    {
        int start = r.Position - 1;
        ulong id = r.ReadULong();
        int b = r.ReadByte();
        uint hash = r.ReadUInt();
        var target = (SendTo)r.ReadByte();
        int sender = r.ReadInt();
        if (!objects.TryGetValue(id, out var o) || b >= o.behaviours.Count) return;
        var nb = o.behaviours[b];
        var info = RpcTable.Find(nb.GetType(), hash);
        if (info == null) { Log.Error($"net: {nb.GetType().Name} has no RPC {hash:x8} (different code on the two machines?)"); return; }
        if (!IsServer) { nb.Receive(info, r, sender); return; }
        // the host: from whom it really came, whether they may, and on to the other targets
        sender = from;
        if (info.RequireOwnership && o.ownerClientId != from) { Log.Warn($"net: player {from} called {info.Name} on {o.name}, which it doesn't own"); return; }
        if (target > SendTo.NotAuthority) return;
        var w = NetWriter.Rent();
        w.WriteBytes(new ReadOnlySpan<byte>(r.Data, start, r.End - start));
        BinaryPrimitivesWriteInt(w.Data, start: CallSenderAt, from);
        foreach (int c in clients)
            if (c != from && RpcTable.Includes(target, c, from, o.ownerClientId)) Send(c, w.Data, w.Length, delivery);
        NetWriter.Return(w);
        if (RpcTable.Includes(target, ServerClientId, from, o.ownerClientId)) nb.Receive(info, r, from);
    }

    static void BinaryPrimitivesWriteInt(byte[] data, int start, int v) => System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(start), v);

    // ---- scenes (Unity's NetworkSceneManager) ----

    sealed class SceneLoad
    {
        public string Name;
        public LoadSceneMode Mode;
        public readonly List<int> Waiting = new();
        public readonly List<ulong> Completed = new();
        public bool HostDone;
    }

    sealed class LocalLoad
    {
        public string Name;
        public LoadSceneMode Mode;
        public bool Syncing;
        public List<LiveScene> Before;
    }

    SceneLoad sceneLoad;          // host: a load for everyone, until all have it
    LocalLoad localLoad;          // this machine's load, until the scene is here
    readonly List<(int from, byte[] bytes, NetDelivery delivery)> held = new();

    static string SceneName(LiveScene s) => s == null ? null : Runtime.SceneName(s.path) is { Length: > 0 } n ? n : s.name;
    static bool Named(LiveScene s, string name) => s != null && (Runtime.SceneName(s.path) == Runtime.SceneName(name) || s.name == name);
    bool IsLoaded(string name) => Named(runtime.ActiveScene, name);

    internal SceneEventProgressStatus LoadSceneForAll(string name, LoadSceneMode mode)
    {
        if (sceneLoad != null || localLoad != null) return SceneEventProgressStatus.SceneEventInProgress;
        if (runtime.FindScene?.Invoke(name) == null) { Log.Warn($"net: no scene called {name} to load"); return SceneEventProgressStatus.InvalidSceneName; }
        sceneLoad = new SceneLoad { Name = name, Mode = mode };
        sceneLoad.Waiting.AddRange(clients);
        var w = NetWriter.Rent();
        w.WriteByte((byte)Msg.Scene);
        w.WriteString(name);
        w.WriteByte((byte)mode);
        foreach (int c in clients) Send(c, w.Data, w.Length, NetDelivery.Reliable);
        NetWriter.Return(w);
        Manager.SceneManager.Raise(SceneEventType.Load, name, mode, LocalClientId);
        LoadHere(name, mode, syncing: false);
        return SceneEventProgressStatus.Started;
    }

    /// <summary>Loads a scene on this machine (the runtime does it at the start of the next frame).</summary>
    void LoadHere(string name, LoadSceneMode mode, bool syncing)
    {
        localLoad = new LocalLoad { Name = name, Mode = mode, Syncing = syncing, Before = new List<LiveScene>(runtime.Scenes) };
        if (Runtime.Current == runtime) Kettle.SceneManager.LoadScene(name, mode);
        else
        {
            // another runtime is current (several in one process): load straight away
            if (runtime.FindScene?.Invoke(name) is not { } f) { Log.Warn($"net: no scene called {name} to load"); localLoad = null; return; }
            if (mode == LoadSceneMode.Single) foreach (var s in runtime.Scenes.ToList()) runtime.Unload(s);
            var made = runtime.Load(f.data, f.path);
            if (mode == LoadSceneMode.Single) runtime.ActiveScene = made;
        }
    }

    /// <summary>Checks (each frame while loading) whether the scene is here; then tells the host, and handles what
    /// came meanwhile.</summary>
    void SceneArrived()
    {
        var load = localLoad;
        LiveScene made = null;
        foreach (var s in runtime.Scenes) if (!load.Before.Contains(s) && Named(s, load.Name)) { made = s; break; }
        if (made == null) return;
        localLoad = null;
        if (load.Mode == LoadSceneMode.Single) runtime.ActiveScene = made;
        if (transport == null) return;
        if (load.Syncing) SendSimple(Msg.Ready);
        else
        {
            Manager.SceneManager.Raise(SceneEventType.LoadComplete, load.Name, load.Mode, LocalClientId, made);
            if (transport == null) return;   // the game shut down on hearing it
            if (IsServer)
            {
                if (sceneLoad == null) return;
                sceneLoad.HostDone = true;
                sceneLoad.Completed.Insert(0, (ulong)ServerClientId);
                SceneMaybeDone();
            }
            else SendSceneDone(load.Name);
        }
        // what the host sent while the scene loaded (if it starts another load, the rest waits again)
        var later = held.ToArray();
        held.Clear();
        foreach (var (from, bytes, delivery) in later)
        {
            if (transport == null) return;
            try { OnReceived(from, new NetReader(bytes), delivery); }
            catch (Exception e) { Log.Error("net: receive: " + e); }   // one bad message, as in the transport's own poll
        }
    }

    void SendSceneDone(string scene)
    {
        var w = NetWriter.Rent();
        w.WriteByte((byte)Msg.SceneDone);
        w.WriteString(scene);
        Send(0, w.Data, w.Length, NetDelivery.Reliable);
        NetWriter.Return(w);
    }

    /// <summary>Host: once it and every player have the scene, everyone hears LoadEventCompleted.</summary>
    void SceneMaybeDone()
    {
        var load = sceneLoad;
        if (load == null || !load.HostDone || load.Waiting.Count > 0) return;
        sceneLoad = null;
        var w = NetWriter.Rent();
        w.WriteByte((byte)Msg.SceneAll);
        w.WriteString(load.Name);
        w.WriteByte((byte)load.Mode);
        w.WriteInt(load.Completed.Count);
        foreach (ulong c in load.Completed) w.WriteInt((int)c);
        foreach (int c in clients) Send(c, w.Data, w.Length, NetDelivery.Reliable);
        NetWriter.Return(w);
        Manager.SceneManager.Raise(SceneEventType.LoadEventCompleted, load.Name, load.Mode, ServerClientId, runtime.ActiveScene, new List<ulong>(load.Completed));
    }
}
