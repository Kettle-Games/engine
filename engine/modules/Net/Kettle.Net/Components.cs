using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Reflection;

namespace Kettle.Net;

/// <summary>Makes its object networked: the same object on every machine, with one owner (the host, client 0,
/// unless it was spawned for a player). A scene's own networked objects keep their saved ID as network ID; spawned
/// ones get theirs from the host. Without a session (single player) this machine is host and owner of everything.
/// It's spawned (<see cref="IsSpawned"/>; its networked behaviours get OnNetworkSpawn) before any behaviour's Start, as
/// in Unity's Netcode, and despawned when it goes away.</summary>
[Order(-1000)]
public sealed class NetworkObject : Behaviour
{
    /// <summary>The network ID (the same on every machine).</summary>
    public ulong netId { get; internal set; }
    public int ownerClientId { get; internal set; }
    /// <summary>The prefab it was spawned from (null for a scene's own object).</summary>
    public string prefab { get; internal set; }

    internal NetworkSession session;
    internal NetworkTransform netTransform;
    internal readonly List<NetworkBehaviour> behaviours = new();

    public bool IsOwner => session == null || !session.IsConnected || session.LocalClientId == ownerClientId;
    public bool IsServer => session == null || !session.IsConnected || session.IsServer;
    public bool IsClient => session == null || session.IsClient;
    public bool IsHost => session == null || !session.IsConnected || session.IsHost;
    /// <summary>Spawned on the network (offline too: there this machine is the whole network).</summary>
    public bool IsSpawned { get; private set; }
    /// <summary>This machine's own player object.</summary>
    public bool IsLocalPlayer => IsOwner && prefab != null && session != null && prefab == session.PlayerPrefab;

    protected override void Awake()
    {
        // every networked behaviour on the object, in component order: the same index on every machine
        foreach (var b in entity.components)
            if (b is NetworkBehaviour nb) { nb.index = behaviours.Count; behaviours.Add(nb); }
        netTransform = GetComponent<NetworkTransform>();
    }

    protected override void OnEnable()
    {
        session = NetworkSession.Of(this);
        session?.Register(this);
    }

    protected override void Start()
    {
        if (IsSpawned) return;
        IsSpawned = true;
        foreach (var b in behaviours) if (!b.isDestroyed) b.CallNetwork(spawn: true);
    }

    protected override void OnDestroy()
    {
        if (IsSpawned)
        {
            IsSpawned = false;
            foreach (var b in behaviours) b.CallNetwork(spawn: false);
        }
        session?.Unregister(this);
    }
}

/// <summary>Sends its object's pose from the one who moves it (the owner, or the host) to everyone else, who play it
/// back <see cref="interpolationDelay"/> behind the newest pose they have, gliding between poses, so late and lost
/// packets don't show. Poses carry the mover's clock: a late one never overrides a newer one. When the object comes to
/// rest, its last pose goes once more reliably, so everyone sees exactly where it stopped. Nothing allocates per frame.</summary>
public sealed class NetworkTransform : Behaviour
{
    /// <summary>The owner sends the pose (on), or the host does (off).</summary>
    public bool ownerAuthority = true;
    /// <summary>Poses sent per second.</summary>
    public float sendRate = 30;
    /// <summary>0: followers jump straight to each pose as it arrives (no interpolation).</summary>
    public float smoothing = 15;
    /// <summary>How far behind the newest pose followers play (seconds). About three send intervals rides out a lost
    /// packet and jitter. 0: no buffer; followers ease towards the newest pose at <see cref="smoothing"/>.</summary>
    public float interpolationDelay = 0.1f;
    /// <summary>Two poses further apart than this are a teleport: followers jump instead of gliding across.</summary>
    public float teleportDistance = 5;

    internal const byte SendMoving = 1, SendRest = 2;

    struct Snap { public double T; public Vector3 P; public Quaternion R; }

    NetworkObject net;
    double nextSend;
    Vector3 lastSentPos, targetPos;
    Quaternion lastSentRot = Quaternion.Identity, targetRot = Quaternion.Identity;
    bool haveTarget, restSent;
    // followers: the newest poses, oldest first (a ring), and where in the mover's time we're playing
    readonly Snap[] snaps = new Snap[16];
    int first, count;
    double playAt;

    protected override void Awake() => net = GetComponent<NetworkObject>();

    internal bool HasAuthority => net == null || (ownerAuthority ? net.IsOwner : net.IsServer);
    bool Interpolating => smoothing > 0 && interpolationDelay > 0;
    /// <summary>The mover's time of the newest pose received (followers).</summary>
    internal double NewestTime => count > 0 ? snaps[(first + count - 1) % snaps.Length].T : 0;

    /// <summary>Whether to send now: a pose while moving (at <see cref="sendRate"/>), and once more when at rest.</summary>
    internal byte Due(double now)
    {
        if (now < nextSend) return 0;
        var p = transform.position;
        var r = transform.rotation;
        double interval = 1.0 / Math.Max(1, sendRate);
        if (nextSend > 0 && Vector3.DistanceSquared(p, lastSentPos) < 1e-8f && MathF.Abs(Quaternion.Dot(r, lastSentRot)) > 0.999999f)
        {
            if (restSent) return 0;
            restSent = true;
            nextSend = now + interval;
            return SendRest;
        }
        restSent = false;
        nextSend = now + interval;
        lastSentPos = p;
        lastSentRot = r;
        return SendMoving;
    }

    /// <summary>A pose from the mover, stamped with its clock. False (and ignored) when it's older than one we have.</summary>
    internal bool Receive(double time, Vector3 pos, Quaternion rot)
    {
        if (count > 0 && time <= NewestTime) return false;
        if (!Interpolating)
        {
            snaps[0] = new Snap { T = time, P = pos, R = rot };
            first = 0; count = 1;
            targetPos = pos;
            targetRot = rot;
            if (!haveTarget || smoothing <= 0) { transform.position = pos; transform.rotation = rot; }
            haveTarget = true;
            return true;
        }
        bool teleport = count > 0 && Vector3.DistanceSquared(pos, snaps[(first + count - 1) % snaps.Length].P) > teleportDistance * teleportDistance;
        if (count == 0 || teleport)
        {
            first = 0; count = 0;
            playAt = time - interpolationDelay;
            transform.position = pos;
            transform.rotation = rot;
        }
        if (count == snaps.Length) { first = (first + 1) % snaps.Length; count--; }
        snaps[(first + count) % snaps.Length] = new Snap { T = time, P = pos, R = rot };
        count++;
        haveTarget = true;
        return true;
    }

    protected override void LateUpdate()
    {
        if (!haveTarget || HasAuthority || smoothing <= 0) return;
        if (!Interpolating)
        {
            float t = 1 - MathF.Exp(-smoothing * Time.deltaTime);
            var p = Vector3.Lerp(transform.position, targetPos, t);
            // close enough: land exactly (the last pose of a stopped player)
            transform.position = Vector3.DistanceSquared(p, targetPos) < 1e-6f ? targetPos : p;
            transform.rotation = Quaternion.Slerp(transform.rotation, targetRot, t);
            return;
        }
        // play interpolationDelay behind the newest pose: a little faster when behind, slower when ahead, a jump when
        // far behind (after a stall); never past the newest (it waits there: a stopped mover stays exactly put)
        double newest = NewestTime, want = newest - interpolationDelay, behind = want - playAt;
        if (behind > 3 * interpolationDelay + 0.1) playAt = want;
        else playAt += Time.deltaTime * (1 + Math.Clamp(behind * 2, -0.2, 0.2));
        if (playAt > newest) playAt = newest;
        // the two poses either side of playAt
        int n = snaps.Length;
        var a = snaps[first];
        if (playAt <= a.T) { Place(a.P, a.R); return; }
        for (int i = 1; i < count; i++)
        {
            var b = snaps[(first + i) % n];
            if (playAt <= b.T)
            {
                float f = (float)((playAt - a.T) / Math.Max(1e-6, b.T - a.T));
                Place(Vector3.Lerp(a.P, b.P, f), Quaternion.Slerp(a.R, b.R, f));
                // drop poses we're past (keep the one before playAt)
                while (i > 1) { first = (first + 1) % n; count--; i--; }
                return;
            }
            a = b;
        }
        Place(a.P, a.R);
    }

    void Place(Vector3 p, Quaternion r) { transform.position = p; transform.rotation = r; }
}

/// <summary>Marks an RPC handler that any player may call, not only the object's owner.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class AnyoneMayCallAttribute : Attribute { }

/// <summary>
/// A behaviour that knows the network: who owns its object, whether this machine is the host, network variables
/// (its <see cref="NetworkVariable{T}"/> fields, written by the host and seen by everyone) and RPCs:
/// <c>ServerRpc("Jumped")</c> runs <c>Jumped</c> on the host (by default only the owner may call it),
/// <c>ClientRpc("Cheer", w =&gt; w.WriteInt(3))</c> runs <c>Cheer</c> on every machine. An RPC handler is a method of
/// the behaviour taking no arguments, or a <see cref="NetReader"/>, or a reader and the caller's client ID.
/// Without a session both run at once on this machine.
/// </summary>
public abstract class NetworkBehaviour : Behaviour
{
    internal int index;
    internal readonly List<NetworkVariableBase> variables = new();
    internal bool anyDirty;
    NetworkObject net;
    Dictionary<string, MethodInfo> handlers;

    public NetworkObject NetworkObject => net ??= GetComponent<NetworkObject>();
    public bool IsOwner => NetworkObject?.IsOwner ?? true;
    public bool IsServer => NetworkObject?.IsServer ?? true;
    public bool IsClient => NetworkObject?.IsClient ?? true;
    public bool IsHost => NetworkObject?.IsHost ?? true;
    public bool IsSpawned => NetworkObject?.IsSpawned ?? false;
    public bool IsLocalPlayer => NetworkObject?.IsLocalPlayer ?? false;
    public int OwnerClientId => NetworkObject?.ownerClientId ?? 0;
    public ulong NetworkObjectId => NetworkObject?.netId ?? 0;

    /// <summary>Finds the variables (by field name, so every machine numbers them alike). A subclass that overrides
    /// Awake calls base.Awake().</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "a game's scripts are kept whole in the player (TrimmerRootAssembly), so their fields and methods are there")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "a game's scripts are kept whole in the player (TrimmerRootAssembly), so their fields and methods are there")]
    protected override void Awake()
    {
        var fields = GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(f => typeof(NetworkVariableBase).IsAssignableFrom(f.FieldType)).OrderBy(f => f.Name, StringComparer.Ordinal);
        foreach (var f in fields)
        {
            if (f.GetValue(this) is not NetworkVariableBase v) { v = (NetworkVariableBase)Activator.CreateInstance(f.FieldType)!; f.SetValue(this, v); }
            v.owner = this;
            v.name = f.Name;
            variables.Add(v);
        }
    }

    internal void MarkDirty() => anyDirty = true;

    /// <summary>Unity Netcode's: the object is now on the network (before Start); IsOwner, IsServer and the
    /// variables are ready.</summary>
    public virtual void OnNetworkSpawn() { }
    /// <summary>The object is leaving the network (before OnDestroy's turn for the object).</summary>
    public virtual void OnNetworkDespawn() { }

    internal void CallNetwork(bool spawn)
    {
        try { if (spawn) OnNetworkSpawn(); else OnNetworkDespawn(); }
        catch (Exception e) { Log.Warn($"{GetType().Name}.{(spawn ? nameof(OnNetworkSpawn) : nameof(OnNetworkDespawn))} threw: {e.Message}"); }
    }

    /// <summary>Runs <paramref name="name"/> on the host, with arguments written by <paramref name="args"/>.</summary>
    protected void ServerRpc(string name, Action<NetWriter> args = null)
    {
        var s = NetworkObject?.session;
        if (s == null || !s.IsConnected || s.IsServer) { RunHere(name, args, s?.LocalClientId ?? 0); return; }
        s.SendRpc(this, name, args, toServer: true);
    }

    /// <summary>Host only: runs <paramref name="name"/> on every machine (this one included).</summary>
    protected void ClientRpc(string name, Action<NetWriter> args = null)
    {
        var s = NetworkObject?.session;
        if (s == null || !s.IsConnected) { RunHere(name, args, 0); return; }
        if (!s.IsServer) { Log.Warn($"{name}: only the host sends a ClientRpc"); return; }
        s.SendRpc(this, name, args, toServer: false);
    }

    void RunHere(string name, Action<NetWriter> args, int sender)
    {
        var w = NetWriter.Rent();
        args?.Invoke(w);
        Invoke(name, new NetReader(w.Data, 0, w.Length), sender);
        NetWriter.Return(w);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "a game's scripts are kept whole in the player (TrimmerRootAssembly), so their fields and methods are there")]
    MethodInfo Handler(string name)
    {
        handlers ??= new Dictionary<string, MethodInfo>(StringComparer.Ordinal);
        if (handlers.TryGetValue(name, out var m)) return m;
        m = GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        handlers[name] = m;
        return m;
    }

    internal bool RequireOwnership(string name) => Handler(name)?.GetCustomAttribute<AnyoneMayCallAttribute>() == null;

    internal void Invoke(string name, NetReader args, int sender)
    {
        var m = Handler(name);
        if (m == null) { Log.Warn($"{GetType().Name}: no RPC method {name}"); return; }
        var ps = m.GetParameters();
        try
        {
            m.Invoke(this, ps.Length switch { 0 => null, 1 => new object[] { args }, _ => new object[] { args, sender } });
        }
        catch (TargetInvocationException e) { Log.Warn($"{GetType().Name}.{name} threw: {e.InnerException?.Message}"); }
    }
}

/// <summary>Who sees a network variable: everyone, or only the object's owner (and the host).</summary>
public enum NetworkVariableReadPermission { Everyone, Owner }
/// <summary>Who writes a network variable: the host, or the object's owner (the host checks and passes it on).</summary>
public enum NetworkVariableWritePermission { Server, Owner }

/// <summary>A value one machine writes and every machine sees (<c>NetworkVariable&lt;int&gt; score</c>), with
/// <see cref="NetworkVariable{T}.OnValueChanged"/> where it changes. The host writes it, unless it was made with
/// <see cref="NetworkVariableWritePermission.Owner"/>.</summary>
public abstract class NetworkVariableBase
{
    internal NetworkBehaviour owner;
    internal string name;
    internal bool dirty;
    /// <summary>The client whose write this is (not sent back to it); -1 when it's this machine's.</summary>
    internal int writer = -1;
    public NetworkVariableReadPermission ReadPerm { get; protected set; }
    public NetworkVariableWritePermission WritePerm { get; protected set; }

    internal bool CanWrite => owner == null || (WritePerm == NetworkVariableWritePermission.Owner ? owner.IsOwner : owner.IsServer);
    internal abstract void Write(NetWriter w);
    internal abstract void Read(NetReader r);
}

public sealed class NetworkVariable<T> : NetworkVariableBase where T : unmanaged, IEquatable<T>
{
    T value;

    public NetworkVariable() { }
    public NetworkVariable(T value = default, NetworkVariableReadPermission readPerm = NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission writePerm = NetworkVariableWritePermission.Server)
    {
        this.value = value;
        ReadPerm = readPerm;
        WritePerm = writePerm;
    }

    /// <summary>previous, current: on every machine where the value changed (the host when it writes it).</summary>
    public event Action<T, T> OnValueChanged;

    public T Value
    {
        get => value;
        set
        {
            if (!CanWrite)
            {
                Log.Warn($"{owner.GetType().Name}.{name}: only {(WritePerm == NetworkVariableWritePermission.Owner ? "the object's owner" : "the host")} writes this network variable");
                return;
            }
            if (this.value.Equals(value)) return;
            var was = this.value;
            this.value = value;
            dirty = true;
            writer = -1;
            owner?.MarkDirty();
            OnValueChanged?.Invoke(was, value);
        }
    }

    internal override void Write(NetWriter w) => w.WriteUnmanaged(value);

    internal override void Read(NetReader r)
    {
        var v = r.ReadUnmanaged<T>();
        if (v.Equals(value)) return;
        var was = value;
        value = v;
        OnValueChanged?.Invoke(was, v);
    }

    public override string ToString() => value.ToString();
}

/// <summary>Registers the module's components with a runtime and adds its session (idle until Host or Join).</summary>
public static class NetModule
{
    public static NetworkSession Register(Runtime runtime)
    {
        runtime.Types.Register<NetworkObject>();
        runtime.Types.Register<NetworkTransform>();
        return runtime.Add(new NetworkSession(runtime));
    }
}
