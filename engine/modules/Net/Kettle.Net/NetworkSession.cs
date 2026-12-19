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
    enum Msg : byte { Hello = 1, Welcome, Spawn, Despawn, Pose, Var, Rpc }

    public const int ServerClientId = 0;
    const string Key = "kettle-net-2";   // up with each change on the wire (2: poses carry the mover's time)

    readonly Runtime runtime;
    IPeerTransport transport;
    readonly Dictionary<ulong, NetworkObject> objects = new();
    readonly List<int> clients = new();          // remote players' ids (host side)
    readonly List<NetworkObject> scratch = new();
    ulong nextNetId = 1;

    /// <summary>Loads a prefab by its path in the game's content (the player host sets it).</summary>
    public Func<string, SceneData> Prefabs;
    /// <summary>The prefab each player gets when it joins (the host's own too), or null for none.</summary>
    public string PlayerPrefab;
    /// <summary>Where the first player's object goes; each next one stands <see cref="PlayerSpacing"/> further on.</summary>
    public Vector3 PlayerStart = new(0, 1, -3);
    public Vector3 PlayerSpacing = new(2, 0, 0);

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

    public NetworkSession(Runtime runtime) { this.runtime = runtime; }

    /// <summary>The session of the runtime this behaviour runs in (null offline).</summary>
    public static NetworkSession Of(Behaviour b) => b.entity?.scene?.runtime.System<NetworkSession>();

    // ---- starting and stopping ----

    /// <summary>Hosts a room on <paramref name="port"/> (0: any free port) and spawns the host's own player.</summary>
    public bool Host(int port, string address = "0.0.0.0", int maxPlayers = 8, IPeerTransport via = null)
    {
        Use(via ?? new UdpTransport());
        if (!transport.StartServer(address, port, maxPlayers, Key)) { Ended = $"couldn't listen on port {port}"; return false; }
        IsServer = IsClient = true;
        LocalClientId = ServerClientId;
        SpawnPlayer(ServerClientId);
        return true;
    }

    /// <summary>Joins a host; <see cref="IsConnected"/> turns true once it has sent the room's objects.</summary>
    public bool Join(string address, int port, IPeerTransport via = null)
    {
        Use(via ?? new UdpTransport());
        IsClient = true;
        if (!transport.StartClient(address, port, Key)) { Ended = $"couldn't reach {address}:{port}"; return false; }
        return true;
    }

    /// <summary>Polls until joined, and this machine's own player (<see cref="PlayerPrefab"/>) has arrived, or
    /// <paramref name="seconds"/> pass (a player's start, before the game loop: on a lossy network the player's object
    /// can come a resend after the welcome).</summary>
    public bool WaitJoined(double seconds)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while ((!ready || (PlayerPrefab != null && !HasOwnPlayer())) && Ended == null && DateTime.UtcNow < until) { Poll(); Thread.Sleep(5); }
        return ready;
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

    public void Shutdown()
    {
        if (transport == null) return;
        Log.Info("net: " + Describe());
        transport.Shutdown();
        transport = null;
        IsServer = IsClient = ready = false;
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
        t.Failed += e => Log.Warn("net: " + e);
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
        transport?.Shutdown();
        transport = null;
        IsServer = IsClient = ready = false;
        LocalClientId = ServerClientId;
        if (!was) return;
        scratch.Clear();
        foreach (var o in objects.Values) if (o.prefab != null) scratch.Add(o);
        foreach (var o in scratch) Remove(o);
        HostLeft?.Invoke(Ended);
    }

    void IRuntimeSystem.FrameEnd(float dt)
    {
        if (transport == null) return;
        Poll();
        if (!IsConnected) return;
        double now = runtime.Seconds;
        foreach (var o in objects.Values)
        {
            var t = o.netTransform;
            byte due = t != null && t.HasAuthority ? t.Due(now) : (byte)0;
            if (due != 0) SendPose(o, -1, o.transform.position, o.transform.rotation, now, due == NetworkTransform.SendRest ? NetDelivery.Reliable : NetDelivery.Unreliable);
            for (int i = 0; i < o.behaviours.Count; i++) FlushVariables(o, i);
        }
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
    public NetworkObject Spawn(string prefab, int owner, Vector3 position)
    {
        if (!IsServer) throw new InvalidOperationException("only the host spawns networked objects");
        var o = Make(nextNetId++, prefab, owner, position, Quaternion.Identity);
        if (o == null) return null;
        foreach (int c in clients) SendSpawn(c, o);
        return o;
    }

    /// <summary>Host only: removes a spawned object everywhere.</summary>
    public void Despawn(NetworkObject o)
    {
        if (!IsServer) throw new InvalidOperationException("only the host despawns networked objects");
        var w = NetWriter.Rent();
        w.WriteByte((byte)Msg.Despawn);
        w.WriteULong(o.netId);
        foreach (int c in clients) transport.Send(c, w.Data, w.Length, NetDelivery.Reliable);
        NetWriter.Return(w);
        Remove(o);
    }

    void Remove(NetworkObject o)
    {
        objects.Remove(o.netId);
        if (!o.entity.destroyed) o.entity.scene.Destroy(o.entity);
    }

    NetworkObject Make(ulong netId, string prefab, int owner, Vector3 position, Quaternion rotation)
    {
        var scene = runtime.Scenes.Count > 0 ? runtime.Scenes[0] : null;
        var data = scene == null ? null : Prefabs?.Invoke(prefab);
        if (data == null) { Log.Warn($"net: can't spawn {prefab}: {(scene == null ? "no scene" : "no such prefab")}"); return null; }
        // the same IDs on every machine: the network ID mixed into each saved ID
        var e = scene.SpawnPrefab(data, id => new ObjectId(Mix(netId, id.Value)), position);
        e.transform.rotation = rotation;
        var o = e.GetComponent<NetworkObject>();
        if (o == null) { Log.Warn($"net: {prefab} has no NetworkObject on its root"); scene.Destroy(e); return null; }
        objects.Remove(o.netId);
        o.netId = netId;
        o.ownerClientId = owner;
        o.prefab = prefab;
        objects[netId] = o;
        return o;
    }

    static ulong Mix(ulong a, ulong b)
    {
        ulong x = a * 0x9E3779B97F4A7C15UL ^ b;
        x ^= x >> 31; x *= 0xBF58476D1CE4E5B9UL; x ^= x >> 29;
        return x == 0 ? 1 : x;
    }

    void SpawnPlayer(int client)
    {
        if (PlayerPrefab == null) return;
        int n = 0;
        foreach (var o in objects.Values) if (o.prefab == PlayerPrefab) n++;
        Spawn(PlayerPrefab, client, PlayerStart + PlayerSpacing * n);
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
        transport.Send(0, w.Data, w.Length, NetDelivery.Reliable);
        NetWriter.Return(w);
    }

    void OnDisconnected(int connection, string reason)
    {
        if (!IsServer)
        {
            hostGone = reason ?? "the link closed";
            return;
        }
        if (!clients.Remove(connection)) return;
        scratch.Clear();
        foreach (var o in objects.Values) if (o.ownerClientId == connection) scratch.Add(o);
        foreach (var o in scratch)
        {
            var p = o.transform.position;
            Log.Info(FormattableString.Invariant($"net: player {connection} left; its {o.name} was at ({p.X:F2}, {p.Y:F2}, {p.Z:F2})"));
            Despawn(o);
        }
        PlayerLeft?.Invoke(connection);
    }

    void OnReceived(int from, NetReader r, NetDelivery delivery)
    {
        if (r.Remaining < 1) return;
        var msg = (Msg)r.ReadByte();
        switch (msg)
        {
            case Msg.Hello when IsServer:
                if (clients.Contains(from)) return;
                clients.Add(from);
                var w = NetWriter.Rent();
                w.WriteByte((byte)Msg.Welcome);
                w.WriteInt(from);
                transport.Send(from, w.Data, w.Length, NetDelivery.Reliable);
                NetWriter.Return(w);
                // what's already in the room: its objects, where they are, and their variables
                foreach (var o in objects.Values.OrderBy(o => o.netId))
                {
                    if (o.prefab != null) SendSpawn(from, o);
                    else SendPoseTo(o, from);
                    for (int i = 0; i < o.behaviours.Count; i++) SendVariables(o, i, from, all: true);
                }
                Log.Info($"net: player {from} joined");
                SpawnPlayer(from);
                PlayerJoined?.Invoke(from);
                break;
            case Msg.Welcome when !IsServer:
                LocalClientId = r.ReadInt();
                ready = true;
                Log.Info($"net: joined as player {LocalClientId}");
                break;
            case Msg.Spawn when !IsServer:
            {
                ulong id = r.ReadULong();
                int owner = r.ReadInt();
                string prefab = r.ReadString();
                var pos = r.ReadUnmanaged<Vector3>();
                var rot = r.ReadUnmanaged<Quaternion>();
                if (!objects.ContainsKey(id)) Make(id, prefab, owner, pos, rot);
                break;
            }
            case Msg.Despawn when !IsServer:
                if (objects.TryGetValue(r.ReadULong(), out var gone)) Remove(gone);
                break;
            case Msg.Pose:
            {
                ulong id = r.ReadULong();
                double time = r.ReadUnmanaged<double>();
                var pos = r.ReadUnmanaged<Vector3>();
                var rot = r.ReadUnmanaged<Quaternion>();
                if (!objects.TryGetValue(id, out var o) || o.netTransform == null) return;
                // a player may move only what it owns
                if (IsServer && o.ownerClientId != from) return;
                if (o.netTransform.HasAuthority) return;
                // a pose older than one we have (late, or out of order) is dropped, and not passed on
                if (!o.netTransform.Receive(time, pos, rot)) return;
                if (IsServer) SendPose(o, from, pos, rot, time, delivery);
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
                    if (v >= nb.variables.Count) return;
                    var variable = nb.variables[v];
                    if (IsServer && variable.WritePerm != NetworkVariableWritePermission.Owner) { Log.Warn($"net: player {from} wrote {nb.GetType().Name}.{variable.name}, which only the host writes"); return; }
                    variable.Read(r);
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
        }
    }

    // ---- sending ----

    void SendSpawn(int client, NetworkObject o)
    {
        var w = NetWriter.Rent();
        w.WriteByte((byte)Msg.Spawn);
        w.WriteULong(o.netId);
        w.WriteInt(o.ownerClientId);
        w.WriteString(o.prefab);
        w.WriteUnmanaged(o.transform.position);
        w.WriteUnmanaged(o.transform.rotation);
        transport.Send(client, w.Data, w.Length, NetDelivery.Reliable);
        NetWriter.Return(w);
    }

    /// <summary>The pose as it is now, to one player that just joined (stamped with the mover's clock: ours if we
    /// move it, else the time of the newest pose we have from its mover).</summary>
    void SendPoseTo(NetworkObject o, int client)
    {
        var t = o.netTransform;
        double time = t == null || t.HasAuthority ? runtime.Seconds : t.NewestTime;
        SendPose(o, -1, o.transform.position, o.transform.rotation, time, NetDelivery.Reliable, client);
    }

    void SendPose(NetworkObject o, int exceptClient, Vector3 pos, Quaternion rot, double time, NetDelivery delivery, int onlyClient = -1)
    {
        var w = NetWriter.Rent();
        w.WriteByte((byte)Msg.Pose);
        w.WriteULong(o.netId);
        w.WriteUnmanaged(time);
        w.WriteUnmanaged(pos);
        w.WriteUnmanaged(rot);
        if (!IsServer) transport.Send(0, w.Data, w.Length, delivery);
        else if (onlyClient >= 0) transport.Send(onlyClient, w.Data, w.Length, NetDelivery.Reliable);
        else foreach (int c in clients) if (c != exceptClient && c != o.ownerClientId) transport.Send(c, w.Data, w.Length, delivery);
        NetWriter.Return(w);
    }

    void FlushVariables(NetworkObject o, int b)
    {
        var nb = o.behaviours[b];
        if (!nb.anyDirty) return;
        nb.anyDirty = false;
        if (IsServer) foreach (int c in clients) SendVariables(o, b, c, all: false);
        else SendVariables(o, b, ServerClientId, all: false);   // the owner's own writes, to the host
        for (int i = 0; i < nb.variables.Count; i++) nb.variables[i].dirty = false;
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
            v.Write(w);
            n++;
        }
        w.Data[countAt] = (byte)n;
        if (n > 0) transport.Send(client, w.Data, w.Length, NetDelivery.Reliable);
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
        if (toServer) transport.Send(0, w.Data, w.Length, NetDelivery.Reliable);
        else foreach (int c in clients) transport.Send(c, w.Data, w.Length, NetDelivery.Reliable);
        // the host runs it too, from the same bytes
        if (!toServer && IsHost)
        {
            var r = new NetReader(w.Data, argsAt, w.Length - argsAt);
            nb.Invoke(name, r, ServerClientId);
        }
        NetWriter.Return(w);
    }
}
